using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FutureFrame.Rendering;

/// <summary>
/// Direct3D 11 wrapper for the NVIDIA Optical Flow SDK 5.0 (nvofapi64.dll), running motion
/// estimation on the dedicated Optical Flow Accelerator (OFA) silicon inside RTX 20/30/40/50 GPUs.
/// Produces 4x4 grid S10.5 sub-pixel motion vectors (1/32-pixel precision) with ~0% 3D shader load.
/// </summary>
internal sealed unsafe class NvidiaOpticalFlow : IDisposable
{
    private const uint NV_OF_API_VERSION = (5u << 4) | 0u; // SDK 5.0 (0x50)
    private const uint NV_OF_SUCCESS = 0;

    private const uint NV_OF_MODE_OPTICALFLOW = 1;
    /// <summary>
    /// The slower level (10) is more accurate on average, but on an RTX 4060 Ti (driver 32.0.16.2147) it now and then
    /// returned corrupt vectors for the same pair of frames, whatever the synchronisation.
    /// </summary>
    private const uint NV_OF_PERF_LEVEL_BALANCED = 20;
    private const uint NV_OF_OUTPUT_VECTOR_GRID_SIZE_4 = 4;
    private const uint NV_OF_BUFFER_FORMAT_GRAYSCALE8 = 1;
    private const uint NV_OF_PRED_DIRECTION_FORWARD = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct NvOfD3D11ApiFunctionList
    {
        public IntPtr nvCreateOpticalFlowD3D11;
        public IntPtr nvOFInit;
        public IntPtr nvOFGetSurfaceFormatCountD3D11;
        public IntPtr nvOFGetSurfaceFormatD3D11;
        public IntPtr nvOFRegisterResourceD3D11;
        public IntPtr nvOFUnregisterResourceD3D11;
        public IntPtr nvOFExecute;
        public IntPtr nvOFDestroy;
        public IntPtr nvOFGetLastError;
        public IntPtr nvOFGetCaps;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvOfInitParams
    {
        public uint width;
        public uint height;
        public uint outGridSize;
        public uint hintGridSize;
        public uint mode;
        public uint perfLevel;
        public uint enableExternalHints;
        public uint enableOutputCost;
        public IntPtr hPrivData;
        public uint disparityRange;
        public uint enableRoi;
        public uint predDirection;
        public uint enableGlobalFlow;
        public uint inputBufferFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvOfExecuteInputParams
    {
        public IntPtr inputFrame;
        public IntPtr referenceFrame;
        public IntPtr externalHints;
        public uint disableTemporalHints;
        public uint padding;
        public IntPtr hPrivData;
        public uint padding2;
        public uint numRois;
        public IntPtr roiData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvOfExecuteOutputParams
    {
        public IntPtr outputBuffer;
        public IntPtr outputCostBuffer;
        public IntPtr hPrivData;
        public IntPtr bwdOutputBuffer;
        public IntPtr bwdOutputCostBuffer;
        public IntPtr globalFlowBuffer;
    }

    private readonly GpuContext _gpu;
    private readonly IntPtr _dll;
    private readonly NvOfD3D11ApiFunctionList _fn;
    private IntPtr _handle;

    private RenderTexture?[] _lumaInputs = [null, null];
    private IntPtr[] _inHandles = [IntPtr.Zero, IntPtr.Zero];
    // [0] = previous -> current, [1] = current -> previous.
    private readonly ID3D11Texture2D?[] _flowOutTex = [null, null];
    private readonly ID3D11ShaderResourceView?[] _flowOutSrv = [null, null];
    private readonly IntPtr[] _outHandles = [IntPtr.Zero, IntPtr.Zero];
    private int _width, _height;
    private int _gridW, _gridH;
    private bool _initialized;
    private bool _sizeRejected;
    private bool _handleUsed;
    private bool _disposed;

    public int GridWidth => _gridW;
    public int GridHeight => _gridH;

    /// <summary>Vectors of the last <see cref="Execute"/> in the given direction.</summary>
    public ID3D11ShaderResourceView? FlowOutput(bool backward) => _flowOutSrv[backward ? 1 : 0];

    private NvidiaOpticalFlow(GpuContext gpu, IntPtr dll, NvOfD3D11ApiFunctionList fn, IntPtr handle)
    {
        _gpu = gpu;
        _dll = dll;
        _fn = fn;
        _handle = handle;
    }

    /// <summary>Attempts to create a hardware NVIDIA OFA instance on <paramref name="gpu"/>. Returns null on non-RTX or WARP.</summary>
    public static NvidiaOpticalFlow? TryCreate(GpuContext gpu)
    {
        if (gpu.IsWarp) return null;
        if (!NativeLibrary.TryLoad("nvofapi64.dll", out IntPtr dll))
            return null;

        try
        {
            if (!NativeLibrary.TryGetExport(dll, "NvOFAPICreateInstanceD3D11", out IntPtr createInstPtr))
            {
                NativeLibrary.Free(dll);
                return null;
            }

            var createInst = (delegate* unmanaged[Stdcall]<uint, NvOfD3D11ApiFunctionList*, uint>)createInstPtr;
            NvOfD3D11ApiFunctionList fn = default;
            if (createInst(NV_OF_API_VERSION, &fn) != NV_OF_SUCCESS || fn.nvCreateOpticalFlowD3D11 == IntPtr.Zero)
            {
                NativeLibrary.Free(dll);
                return null;
            }

            IntPtr handle = CreateHandle(gpu, fn);
            if (handle == IntPtr.Zero)
            {
                NativeLibrary.Free(dll);
                return null;
            }

            return new NvidiaOpticalFlow(gpu, dll, fn, handle);
        }
        catch
        {
            NativeLibrary.Free(dll);
            return null;
        }
    }

    private static IntPtr CreateHandle(GpuContext gpu, in NvOfD3D11ApiFunctionList fn)
    {
        var createOf = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, uint>)fn.nvCreateOpticalFlowD3D11;
        IntPtr handle = IntPtr.Zero;
        return createOf(gpu.Device.NativePointer, gpu.Context.NativePointer, &handle) == NV_OF_SUCCESS ? handle : IntPtr.Zero;
    }

    private void DestroyHandle()
    {
        if (_handle != IntPtr.Zero && _fn.nvOFDestroy != IntPtr.Zero)
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)_fn.nvOFDestroy)(_handle);
        _handle = IntPtr.Zero;
    }

    /// <summary>Quick probe used by the UI to show whether NVIDIA RTX OFA hardware is available on this PC.</summary>
    public static bool IsHardwareAvailable()
    {
        try
        {
            using var gpu = GpuContext.Create(useWarp: false);
            using var ofa = TryCreate(gpu);
            return ofa != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Ensures OFA session and registered D3D11 input/output surfaces match <paramref name="width"/> x <paramref name="height"/>.</summary>
    public bool EnsureSize(int width, int height)
    {
        if (_disposed || width < 32 || height < 32) return false;
        if (_width == width && _height == height)
        {
            if (_initialized) return true;
            if (_sizeRejected) return false; // already tried: do not pay for a failing init on every frame
        }

        ReleaseSurfaces();
        _width = width;
        _height = height;
        _sizeRejected = true;

        // A session can be initialized only once: another size (window resized) needs a new one.
        if (_handleUsed)
        {
            DestroyHandle();
            _handle = CreateHandle(_gpu, _fn);
        }
        if (_handle == IntPtr.Zero) return false;
        _handleUsed = true;

        var initParams = new NvOfInitParams
        {
            width = (uint)width,
            height = (uint)height,
            outGridSize = NV_OF_OUTPUT_VECTOR_GRID_SIZE_4,
            hintGridSize = 0,
            mode = NV_OF_MODE_OPTICALFLOW,
            perfLevel = NV_OF_PERF_LEVEL_BALANCED,
            enableExternalHints = 0,
            enableOutputCost = 0,
            hPrivData = IntPtr.Zero,
            disparityRange = 0,
            enableRoi = 0,
            predDirection = NV_OF_PRED_DIRECTION_FORWARD,
            enableGlobalFlow = 0,
            inputBufferFormat = NV_OF_BUFFER_FORMAT_GRAYSCALE8,
        };

        var initFn = (delegate* unmanaged[Stdcall]<IntPtr, NvOfInitParams*, uint>)_fn.nvOFInit;
        if (initFn(_handle, &initParams) != NV_OF_SUCCESS)
            return false;

        _gridW = (width + 3) / 4;
        _gridH = (height + 3) / 4;

        var regFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, uint>)_fn.nvOFRegisterResourceD3D11;

        for (int i = 0; i < 2; i++)
        {
            _lumaInputs[i] = new RenderTexture(_gpu.Device, width, height, Format.R8_UNorm);
            IntPtr h = IntPtr.Zero;
            if (regFn(_handle, _lumaInputs[i]!.Texture.NativePointer, &h) != NV_OF_SUCCESS || h == IntPtr.Zero)
            {
                ReleaseSurfaces();
                return false;
            }
            _inHandles[i] = h;
        }

        for (int i = 0; i < 2; i++)
        {
            var tex = _gpu.Device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)_gridW,
                Height = (uint)_gridH,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.R16G16_SInt,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            });
            _flowOutTex[i] = tex;
            _flowOutSrv[i] = _gpu.Device.CreateShaderResourceView(tex);

            IntPtr outH = IntPtr.Zero;
            if (regFn(_handle, tex.NativePointer, &outH) != NV_OF_SUCCESS || outH == IntPtr.Zero)
            {
                ReleaseSurfaces();
                return false;
            }
            _outHandles[i] = outH;
        }
        _initialized = true;
        _sizeRejected = false;
        return true;
    }

    public RenderTexture GetInputSurface(int slot) => _lumaInputs[slot & 1]!;

    /// <summary>
    /// Runs hardware optical flow estimation from <paramref name="prevSlot"/> to <paramref name="curSlot"/>, or the
    /// opposite way when <paramref name="backward"/> is set. Temporal hints are off because both directions alternate
    /// on the same session, which would seed each one with vectors of the other.
    /// </summary>
    public bool Execute(int prevSlot, int curSlot, bool backward)
    {
        if (!_initialized || _disposed) return false;

        var inParams = new NvOfExecuteInputParams
        {
            inputFrame = _inHandles[(backward ? curSlot : prevSlot) & 1],
            referenceFrame = _inHandles[(backward ? prevSlot : curSlot) & 1],
            externalHints = IntPtr.Zero,
            disableTemporalHints = 1,
            padding = 0,
            hPrivData = IntPtr.Zero,
            padding2 = 0,
            numRois = 0,
            roiData = IntPtr.Zero,
        };

        var outParams = new NvOfExecuteOutputParams
        {
            outputBuffer = _outHandles[backward ? 1 : 0],
            outputCostBuffer = IntPtr.Zero,
            hPrivData = IntPtr.Zero,
            bwdOutputBuffer = IntPtr.Zero,
            bwdOutputCostBuffer = IntPtr.Zero,
            globalFlowBuffer = IntPtr.Zero,
        };

        var execFn = (delegate* unmanaged[Stdcall]<IntPtr, NvOfExecuteInputParams*, NvOfExecuteOutputParams*, uint>)_fn.nvOFExecute;
        return execFn(_handle, &inParams, &outParams) == NV_OF_SUCCESS;
    }

    private void ReleaseSurfaces()
    {
        _initialized = false;
        var unregFn = _fn.nvOFUnregisterResourceD3D11 != IntPtr.Zero
            ? (delegate* unmanaged[Stdcall]<IntPtr, uint>)_fn.nvOFUnregisterResourceD3D11
            : null;

        if (unregFn != null)
        {
            for (int i = 0; i < 2; i++)
            {
                if (_outHandles[i] != IntPtr.Zero) { unregFn(_outHandles[i]); _outHandles[i] = IntPtr.Zero; }
                if (_inHandles[i] != IntPtr.Zero) { unregFn(_inHandles[i]); _inHandles[i] = IntPtr.Zero; }
            }
        }

        for (int i = 0; i < 2; i++)
        {
            _flowOutSrv[i]?.Dispose(); _flowOutSrv[i] = null;
            _flowOutTex[i]?.Dispose(); _flowOutTex[i] = null;
            _lumaInputs[i]?.Dispose(); _lumaInputs[i] = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseSurfaces();
        DestroyHandle();
        if (_dll != IntPtr.Zero)
            NativeLibrary.Free(_dll);
    }
}
