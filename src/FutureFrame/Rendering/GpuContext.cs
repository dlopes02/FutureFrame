using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace FutureFrame.Rendering;

/// <summary>
/// Owns the D3D11 device plus the tiny amount of shared state every pass needs:
/// samplers, the fullscreen vertex shader, a scratch constant buffer and a shader cache.
/// All methods must be called from the thread that owns the immediate context.
/// </summary>
public sealed class GpuContext : IDisposable
{
    private readonly ConcurrentDictionary<string, ID3D11PixelShader> _pixelShaders = new();
    private readonly ConcurrentDictionary<string, ID3D11ComputeShader> _computeShaders = new();
    private readonly ID3D11Buffer _constants;
    private const int ConstantBufferSize = 256;
    private const int InputSlots = 8;

    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public ID3D11SamplerState PointSampler { get; }
    public ID3D11SamplerState LinearSampler { get; }
    public ID3D11BlendState PremulAlphaBlend { get; }
    public ID3D11VertexShader FullscreenVS { get; }
    public bool IsWarp { get; }

    private GpuContext(ID3D11Device device, ID3D11DeviceContext context, bool warp)
    {
        Device = device;
        Context = context;
        IsWarp = warp;

        PointSampler = device.CreateSamplerState(SamplerDescription.PointClamp);
        LinearSampler = device.CreateSamplerState(SamplerDescription.LinearClamp);
        PremulAlphaBlend = device.CreateBlendState(BlendDescription.AlphaBlend);

        var vsCode = ShaderCompiler.Compile("Common.hlsl", "VSMain", "vs_5_0");
        FullscreenVS = device.CreateVertexShader(vsCode);

        _constants = device.CreateBuffer(new BufferDescription(ConstantBufferSize, BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic, CpuAccessFlags.Write));
    }

    /// <summary>Creates a hardware device, or a WARP (software) device when <paramref name="useWarp"/> is true.</summary>
    public static GpuContext Create(bool useWarp = false)
    {
        var flags = DeviceCreationFlags.BgraSupport;
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];

        if (!useWarp)
        {
            // On PCs with two GPUs the default adapter is often the integrated one, which would leave the RTX or
            // Radeon card unused (and NVIDIA OFA undetected).
            using var adapter = FindHighPerformanceAdapter();
            if (adapter != null &&
                D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, flags, levels,
                    out ID3D11Device? fast, out ID3D11DeviceContext? fastContext).Success &&
                fast != null && fastContext != null)
            {
                return new GpuContext(fast, fastContext, warp: false);
            }
        }

        var result = D3D11.D3D11CreateDevice(null, useWarp ? DriverType.Warp : DriverType.Hardware, flags, levels,
            out ID3D11Device? device, out ID3D11DeviceContext? context);
        if (result.Failure || device == null || context == null)
            throw new InvalidOperationException($"Failed to create a Direct3D 11 device ({result}).");

        return new GpuContext(device, context, useWarp);
    }

    private static IDXGIAdapter1? FindHighPerformanceAdapter()
    {
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory6>();
            for (uint i = 0; factory.EnumAdapterByGpuPreference(i, GpuPreference.HighPerformance, out IDXGIAdapter1? adapter).Success; i++)
            {
                if (adapter == null) break;
                if ((adapter.Description1.Flags & AdapterFlags.Software) == 0) return adapter;
                adapter.Dispose();
            }
        }
        catch (SharpGen.Runtime.SharpGenException) { /* before Windows 10 1803: use the default adapter */ }
        return null;
    }

    /// <summary>
    /// Asks Windows to run this device's work ahead of the game's. Without it, a game using the whole GPU delays the
    /// generated frames past the moment they should be shown.
    /// </summary>
    public void RaisePriority()
    {
        using var dxgiDevice = Device.QueryInterface<IDXGIDevice1>();
        try { dxgiDevice.SetGPUThreadPriority(7); } catch (SharpGen.Runtime.SharpGenException) { }
        try { dxgiDevice.MaximumFrameLatency = 2; } catch (SharpGen.Runtime.SharpGenException) { }
    }

    public ID3D11PixelShader GetPixelShader(string file, string entry)
    {
        return _pixelShaders.GetOrAdd(file + "|" + entry, _ =>
            Device.CreatePixelShader(ShaderCompiler.Compile(file, entry, "ps_5_0")));
    }

    public ID3D11ComputeShader GetComputeShader(string file, string entry)
    {
        return _computeShaders.GetOrAdd(file + "|" + entry, _ =>
            Device.CreateComputeShader(ShaderCompiler.Compile(file, entry, "cs_5_0")));
    }

    /// <summary>
    /// Runs one fullscreen pixel shader pass into <paramref name="target"/> restricted to <paramref name="viewport"/>.
    /// </summary>
    public unsafe void Draw<T>(ID3D11PixelShader ps, ID3D11RenderTargetView target, Viewport viewport, in T constants,
        params ID3D11ShaderResourceView?[] inputs) where T : unmanaged
        => Draw(ps, target, viewport, constants, alphaBlend: false, inputs);

    public unsafe void Draw<T>(ID3D11PixelShader ps, ID3D11RenderTargetView target, Viewport viewport, in T constants,
        bool alphaBlend, params ID3D11ShaderResourceView?[] inputs) where T : unmanaged
    {
        if (sizeof(T) > ConstantBufferSize) throw new ArgumentException("Constant buffer too large.");

        var mapped = Context.Map(_constants, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        Unsafe.Write((void*)mapped.DataPointer, constants);
        Context.Unmap(_constants, 0);

        var ctx = Context;
        // Unbind everything first so a texture used as an input in the previous pass can be a target now.
        ctx.PSSetShaderResources(0, new ID3D11ShaderResourceView[InputSlots]);
        ctx.OMSetRenderTargets(target);
        ctx.OMSetBlendState(alphaBlend ? PremulAlphaBlend : null);
        ctx.RSSetViewport(viewport);
        ctx.IASetInputLayout(null);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(FullscreenVS);
        ctx.PSSetShader(ps);
        ctx.PSSetConstantBuffer(0, _constants);
        ctx.PSSetSampler(0, PointSampler);
        ctx.PSSetSampler(1, LinearSampler);
        for (int i = 0; i < inputs.Length; i++)
            ctx.PSSetShaderResource((uint)i, inputs[i]!);
        ctx.Draw(3, 0);

        if (alphaBlend) ctx.OMSetBlendState(null);
        ctx.PSSetShaderResources(0, new ID3D11ShaderResourceView[InputSlots]);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView?)null!);
    }

    public void Dispose()
    {
        Context.ClearState();
        Context.Flush();
        foreach (var ps in _pixelShaders.Values) ps.Dispose();
        _pixelShaders.Clear();
        foreach (var cs in _computeShaders.Values) cs.Dispose();
        _computeShaders.Clear();
        _constants.Dispose();
        FullscreenVS.Dispose();
        PremulAlphaBlend.Dispose();
        PointSampler.Dispose();
        LinearSampler.Dispose();
        Context.Dispose();
        Device.Dispose();
    }
}

/// <summary>Compiles the embedded HLSL files. Common.hlsl is prepended to every file.</summary>
public static class ShaderCompiler
{
    private static readonly ConcurrentDictionary<string, byte[]> Cache = new();

    public static string LoadSource(string file)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("FutureFrame.Shaders." + file)
            ?? throw new FileNotFoundException("Embedded shader not found: " + file);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static byte[] Compile(string file, string entry, string profile)
    {
        return Cache.GetOrAdd($"{file}|{entry}|{profile}", _ =>
        {
            string source = file == "Common.hlsl"
                ? LoadSource(file)
                : LoadSource("Common.hlsl") + "\n#line 1 \"" + file + "\"\n" + LoadSource(file);

            var flags = ShaderFlags.OptimizationLevel3 | ShaderFlags.PackMatrixRowMajor;
            SharpGen.Runtime.Result hr = Compiler.Compile(source, [], null!, entry, file, profile, flags, EffectFlags.None,
                out Blob? blob, out Blob? errors);
            try
            {
                if (hr.Failure || blob == null)
                {
                    string message = errors?.AsString() ?? hr.ToString();
                    throw new InvalidOperationException($"Shader compilation failed ({file}:{entry}):\n{message}");
                }
                return blob.AsBytes();
            }
            finally
            {
                blob?.Dispose();
                errors?.Dispose();
            }
        });
    }
}
