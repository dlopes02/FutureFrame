using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace FutureFrame.Rendering;

/// <summary>
/// Generates an intermediate frame between two real frames using GPU optical flow.
/// Usage: call <see cref="PushFrame"/> for every new real frame, then <see cref="Interpolate"/>
/// to synthesise the frame half-way between the previous and the current one.
/// </summary>
public sealed class FrameInterpolator : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Vector4 InSize;
        public Vector4 OutSize;
        public int Radius;
        public float Lambda;
        public float Time;
        public float Pad;
    }

    private sealed class Pyramid : IDisposable
    {
        public RenderTexture? L1;
        public RenderTexture? L2;
        public void Dispose() { L1?.Dispose(); L2?.Dispose(); L1 = L2 = null; }
    }

    public const int CoarseRadius = 6;   // texels at 1/16 resolution -> up to ~96 px of motion per frame
    public const int RefineRadius = 2;   // texels at 1/4 resolution
    public const float Lambda = 0.006f;

    private readonly GpuContext _gpu;
    private readonly Pyramid[] _pyramids = [new(), new()];
    private RenderTexture? _flowCoarse;
    private RenderTexture? _flowFine;
    private int _current = -1;
    private int _frames;
    private int _width, _height;

    public FrameInterpolator(GpuContext gpu)
    {
        _gpu = gpu;
    }

    /// <summary>True once two frames of the same size have been pushed.</summary>
    public bool CanInterpolate => _frames >= 2;

    internal RenderTexture? FlowFine => _flowFine;
    internal RenderTexture? FlowCoarse => _flowCoarse;

    public void Reset()
    {
        _frames = 0;
        _current = -1;
    }

    private static int Quarter(int v) => Math.Max(1, (v + 3) / 4);

    private static Vector4 SizeOf(RenderTexture t) => new(t.Width, t.Height, 1f / t.Width, 1f / t.Height);

    /// <summary>Registers a new real frame (its luma pyramid is built immediately).</summary>
    public void PushFrame(ID3D11ShaderResourceView color, int width, int height)
    {
        if (width != _width || height != _height)
        {
            _width = width;
            _height = height;
            Reset();
        }

        _current = (_current + 1) & 1;
        var p = _pyramids[_current];
        int w1 = Quarter(width), h1 = Quarter(height);
        int w2 = Quarter(w1), h2 = Quarter(h1);
        var l1 = RenderTexture.Ensure(ref p.L1, _gpu.Device, w1, h1, Format.R16_Float);
        var l2 = RenderTexture.Ensure(ref p.L2, _gpu.Device, w2, h2, Format.R16_Float);

        var cb = new Constants { InSize = new Vector4(width, height, 1f / width, 1f / height), OutSize = SizeOf(l1) };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSLumaDown4"), l1.Rtv, new Viewport(0, 0, w1, h1), cb, color);

        cb = new Constants { InSize = SizeOf(l1), OutSize = SizeOf(l2) };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSDown4"), l2.Rtv, new Viewport(0, 0, w2, h2), cb, l1.Srv);

        _frames = Math.Min(_frames + 1, 2);
    }

    /// <summary>
    /// Writes the frame at position <paramref name="time"/> (0 = previous, 1 = current) into <paramref name="output"/>.
    /// <paramref name="previous"/> and <paramref name="current"/> must be the color textures of the last two pushed frames.
    /// </summary>
    public void Interpolate(ID3D11ShaderResourceView previous, ID3D11ShaderResourceView current, RenderTexture output,
        float time = 0.5f)
    {
        if (!CanInterpolate) throw new InvalidOperationException("Need two frames before interpolating.");

        var prev = _pyramids[_current ^ 1];
        var cur = _pyramids[_current];

        // 1) Coarse search on 1/16 luma.
        var l2 = cur.L2!;
        var coarse = RenderTexture.Ensure(ref _flowCoarse, _gpu.Device, l2.Width, l2.Height, Format.R32G32B32A32_Float);
        var cb = new Constants { InSize = SizeOf(l2), OutSize = SizeOf(coarse), Radius = CoarseRadius, Lambda = Lambda };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSFlowCoarse"), coarse.Rtv,
            new Viewport(0, 0, coarse.Width, coarse.Height), cb, prev.L2!.Srv, l2.Srv);

        // 2) Refinement on 1/4 luma.
        var l1 = cur.L1!;
        var fine = RenderTexture.Ensure(ref _flowFine, _gpu.Device, l1.Width, l1.Height, Format.R32G32B32A32_Float);
        cb = new Constants { InSize = SizeOf(l1), OutSize = SizeOf(fine), Radius = RefineRadius, Lambda = Lambda };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSFlowRefine"), fine.Rtv,
            new Viewport(0, 0, fine.Width, fine.Height), cb, prev.L1!.Srv, l1.Srv, coarse.Srv);

        // 3) Motion-compensated blend at full resolution.
        cb = new Constants
        {
            InSize = new Vector4(_width, _height, 1f / _width, 1f / _height),
            OutSize = SizeOf(output),
            Time = Math.Clamp(time, 0f, 1f),
        };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSInterpolate"), output.Rtv,
            new Viewport(0, 0, output.Width, output.Height), cb, previous, current, fine.Srv);
    }

    public void Dispose()
    {
        foreach (var p in _pyramids) p.Dispose();
        _flowCoarse?.Dispose();
        _flowFine?.Dispose();
        _flowCoarse = _flowFine = null;
    }
}
