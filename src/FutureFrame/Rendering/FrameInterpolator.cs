using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace FutureFrame.Rendering;

/// <summary>
/// Generates intermediate frames between two real frames using GPU hierarchical optical flow
/// with edge-aware spatial smoothing and automatic scene-cut detection.
/// Usage: call <see cref="PushFrame"/> for every new real frame, then <see cref="Interpolate"/>
/// one or more times (e.g. t=0.5 for 2x, or t=1/3 and t=2/3 for 3x; flow is computed once per pair).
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
        public float CutThreshold;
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
    public const float SceneCutThreshold = 0.25f;

    private readonly GpuContext _gpu;
    private readonly Pyramid[] _pyramids = [new(), new()];
    private RenderTexture? _sceneCut;
    private RenderTexture? _flowCoarse;
    private RenderTexture? _flowFine;
    private RenderTexture? _flowSmooth;
    private int _current = -1;
    private int _frames;
    private int _width, _height;
    private bool _flowValid;

    public FrameInterpolator(GpuContext gpu)
    {
        _gpu = gpu;
    }

    /// <summary>True once two frames of the same size have been pushed.</summary>
    public bool CanInterpolate => _frames >= 2;

    public void Reset()
    {
        _frames = 0;
        _current = -1;
        _flowValid = false;
    }

    private static int Eighth(int v) => Math.Max(1, (v + 7) / 8);
    private static int Quarter(int v) => Math.Max(1, (v + 3) / 4);

    private static Vector4 SizeOf(RenderTexture t) => new(t.Width, t.Height, 1f / t.Width, 1f / t.Height);

    /// <summary>Registers a new real frame (its 1/8 + 1/32 luma pyramid is built immediately).</summary>
    public void PushFrame(ID3D11ShaderResourceView color, int width, int height)
    {
        if (width != _width || height != _height)
        {
            _width = width;
            _height = height;
            Reset();
        }

        _current = (_current + 1) & 1;
        _flowValid = false;
        var p = _pyramids[_current];
        // Cap L1 width at 160px for HD/4K games so optical flow stays <0.2ms on GPU without starving AAA games,
        // while keeping 1/4 pyramid on small windows (<640px) for fine-detail accuracy.
        int w1, h1;
        if (width >= 640)
        {
            w1 = Math.Min(160, Eighth(width));
            h1 = Math.Max(1, (int)Math.Round(height * (w1 / (double)width)));
        }
        else
        {
            w1 = Quarter(width);
            h1 = Quarter(height);
        }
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
    /// Computes scene-cut score and smoothed optical flow once for the current pair of pushed frames.
    /// Automatically called by <see cref="Interpolate"/> if not yet computed for this pair.
    /// </summary>
    public void EnsureFlowComputed()
    {
        if (_flowValid) return;
        if (!CanInterpolate) throw new InvalidOperationException("Need two frames before computing flow.");

        var prev = _pyramids[_current ^ 1];
        var cur = _pyramids[_current];
        var l2 = cur.L2!;
        var l1 = cur.L1!;

        // 0) 1x1 scene-cut detector on L2 luma.
        var cut = RenderTexture.Ensure(ref _sceneCut, _gpu.Device, 1, 1, Format.R16_Float);
        var cb = new Constants { InSize = SizeOf(l2), OutSize = SizeOf(cut) };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSSceneCut"), cut.Rtv,
            new Viewport(0, 0, 1, 1), cb, prev.L2!.Srv, l2.Srv);

        // 1) Coarse search on 1/16 luma.
        var coarse = RenderTexture.Ensure(ref _flowCoarse, _gpu.Device, l2.Width, l2.Height, Format.R32G32B32A32_Float);
        cb = new Constants { InSize = SizeOf(l2), OutSize = SizeOf(coarse), Radius = CoarseRadius, Lambda = Lambda };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSFlowCoarse"), coarse.Rtv,
            new Viewport(0, 0, coarse.Width, coarse.Height), cb, prev.L2!.Srv, l2.Srv);

        // 2) Refinement on 1/4 luma.
        var fine = RenderTexture.Ensure(ref _flowFine, _gpu.Device, l1.Width, l1.Height, Format.R32G32B32A32_Float);
        cb = new Constants { InSize = SizeOf(l1), OutSize = SizeOf(fine), Radius = RefineRadius, Lambda = Lambda };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSFlowRefine"), fine.Rtv,
            new Viewport(0, 0, fine.Width, fine.Height), cb, prev.L1!.Srv, l1.Srv, coarse.Srv);

        // 3) Edge-aware confidence-weighted smoothing on 1/4 flow field.
        var smooth = RenderTexture.Ensure(ref _flowSmooth, _gpu.Device, fine.Width, fine.Height, Format.R32G32B32A32_Float);
        cb = new Constants { InSize = SizeOf(fine), OutSize = SizeOf(smooth) };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSFlowSmooth"), smooth.Rtv,
            new Viewport(0, 0, smooth.Width, smooth.Height), cb, fine.Srv);

        _flowValid = true;
    }

    /// <summary>
    /// Writes the frame at position <paramref name="time"/> (0 = previous, 1 = current) into <paramref name="output"/>.
    /// <paramref name="previous"/> and <paramref name="current"/> must be the color textures of the last two pushed frames.
    /// </summary>
    public void Interpolate(ID3D11ShaderResourceView previous, ID3D11ShaderResourceView current, RenderTexture output,
        float time = 0.5f)
    {
        EnsureFlowComputed();

        var cb = new Constants
        {
            InSize = new Vector4(_width, _height, 1f / _width, 1f / _height),
            OutSize = SizeOf(output),
            Time = Math.Clamp(time, 0f, 1f),
            CutThreshold = SceneCutThreshold,
        };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSInterpolate"), output.Rtv,
            new Viewport(0, 0, output.Width, output.Height), cb, previous, current, _flowSmooth!.Srv, _sceneCut!.Srv);
    }

    public void Dispose()
    {
        foreach (var p in _pyramids) p.Dispose();
        _sceneCut?.Dispose();
        _flowCoarse?.Dispose();
        _flowFine?.Dispose();
        _flowSmooth?.Dispose();
        _sceneCut = _flowCoarse = _flowFine = _flowSmooth = null;
    }
}
