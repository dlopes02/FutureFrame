using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FutureFrame.Rendering;

/// <summary>
/// Hosts a DXGI Flip-Model composition swapchain on an overlay HWND via DirectComposition (dcomp.dll).
/// This allows WS_EX_NOREDIRECTIONBITMAP | WS_EX_LAYERED | WS_EX_TRANSPARENT so mouse clicks pass
/// completely through while still enabling Windows Hardware Independent Flip / MPO with minimal latency.
/// </summary>
internal sealed unsafe class DirectCompositionHost : IDisposable
{
    private static readonly Guid IID_IDCompositionDevice = new("C37EA93A-E7AA-450D-B16F-9746CB0407F3");

    [DllImport("dcomp.dll")]
    private static extern int DCompositionCreateDevice(IntPtr dxgiDevice, ref Guid iid, out IntPtr dcompositionDevice);

    private IntPtr _device;
    private IntPtr _target;
    private IntPtr _visual;
    private bool _disposed;

    private DirectCompositionHost(IntPtr device, IntPtr target, IntPtr visual)
    {
        _device = device;
        _target = target;
        _visual = visual;
    }

    public static DirectCompositionHost Create(ID3D11Device d3dDevice, IntPtr hwnd, IDXGISwapChain1 swapChain)
    {
        using var dxgiDevice = d3dDevice.QueryInterface<IDXGIDevice>();
        Guid iid = IID_IDCompositionDevice;
        Marshal.ThrowExceptionForHR(DCompositionCreateDevice(dxgiDevice.NativePointer, ref iid, out IntPtr compDevice));

        IntPtr target = IntPtr.Zero;
        IntPtr visual = IntPtr.Zero;
        try
        {
            void** devVtbl = *(void***)compDevice;
            // IDCompositionDevice::CreateTargetForHwnd (slot 6)
            var createTarget = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)devVtbl[6];
            Marshal.ThrowExceptionForHR(createTarget(compDevice, hwnd, 1, &target));

            // IDCompositionDevice::CreateVisual (slot 7)
            var createVisual = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)devVtbl[7];
            Marshal.ThrowExceptionForHR(createVisual(compDevice, &visual));

            // IDCompositionVisual::SetContent (slot 15)
            void** visVtbl = *(void***)visual;
            var setContent = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)visVtbl[15];
            Marshal.ThrowExceptionForHR(setContent(visual, swapChain.NativePointer));

            // IDCompositionTarget::SetRoot (slot 3)
            void** tgtVtbl = *(void***)target;
            var setRoot = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)tgtVtbl[3];
            Marshal.ThrowExceptionForHR(setRoot(target, visual));

            // IDCompositionDevice::Commit (slot 3)
            var commit = (delegate* unmanaged[Stdcall]<IntPtr, int>)devVtbl[3];
            Marshal.ThrowExceptionForHR(commit(compDevice));

            return new DirectCompositionHost(compDevice, target, visual);
        }
        catch
        {
            if (visual != IntPtr.Zero) Marshal.Release(visual);
            if (target != IntPtr.Zero) Marshal.Release(target);
            if (compDevice != IntPtr.Zero) Marshal.Release(compDevice);
            throw;
        }
    }

    public void Commit()
    {
        if (_disposed || _device == IntPtr.Zero) return;
        void** devVtbl = *(void***)_device;
        var commit = (delegate* unmanaged[Stdcall]<IntPtr, int>)devVtbl[3];
        commit(_device);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_visual != IntPtr.Zero) { Marshal.Release(_visual); _visual = IntPtr.Zero; }
        if (_target != IntPtr.Zero) { Marshal.Release(_target); _target = IntPtr.Zero; }
        if (_device != IntPtr.Zero) { Marshal.Release(_device); _device = IntPtr.Zero; }
    }
}
