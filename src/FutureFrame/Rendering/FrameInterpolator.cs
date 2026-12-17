using System.Numerics;
using System.Runtime.InteropServices;
using FutureFrame.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace FutureFrame.Rendering;

/// <summary>
/// Generates intermediate frames between two real frames using a selectable motion-estimation engine:
/// - <see cref="FrameGenEngine.NvidiaOfa"/>: dedicated NVIDIA RTX Optical Flow Accelerator hardware (nvofapi64.dll)
/// - <see cref="FrameGenEngine.HlslQuality"/>: higher-resolution HLSL optical flow + static HUD protection
/// - <see cref="FrameGenEngine.HlslFast"/>: ultra-lightweight HLSL optical flow (1/8 + 1/32 pyramid)
/// - <see cref="FrameGenEngine.Auto"/>: NVIDIA OFA on RTX GPUs, otherwise HLSL Quality
/// Flow is computed once per real frame pair and reused across all intermediate timestamps (2x..5x).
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

    public const int CoarseRadius = 6;
    public const int RefineRadius = 2;
    public const float Lambda = 0.005f;
    public const float SceneCutThreshold = 0.42f;

    private readonly GpuContext _gpu;
    private readonly NvidiaOpticalFlow? _nvOf;
    private readonly Pyramid[] _pyramids = [new(), new()];
    private RenderTexture? _sceneCut;
    private RenderTexture? _flowCoarse;
    private RenderTexture? _flowFine;
    private RenderTexture? _flowSmooth;
    private FrameGenEngine _requestedEngine = FrameGenEngine.Auto;
    private FrameGenEngine _resolvedEngine;
    private int _current = -1;
    private int _frames;
    private int _width, _height;
    private bool _flowValid;
    private bool _ofaFrameValid;

    public FrameInterpolator(GpuContext gpu, FrameGenEngine engine = FrameGenEngine.Auto)
    {
        _gpu = gpu;
        _nvOf = NvidiaOpticalFlow.TryCreate(gpu);
        SetEngine(engine);
    }

    /// <summary>True if the NVIDIA RTX hardware Optical Flow Accelerator is active on this device.</summary>
    public bool IsNvidiaOfaAvailable => _nvOf != null;

    /// <summary>Actual backend currently executing (never <see cref="FrameGenEngine.Auto"/>).</summary>
    public FrameGenEngine ActiveEngine => _resolvedEngine;

    /// <summary>Short badge label shown in the HUD and telemetry footer.</summary>
    public string ActiveEngineShortLabel => _resolvedEngine switch
    {
        FrameGenEngine.NvidiaOfa => "OFA",
        FrameGenEngine.HlslQuality => "HLSL-Q",
        _ => "HLSL-F",
    };

    /// <summary>True once two frames of the same size have been pushed.</summary>
    public bool CanInterpolate => _frames >= 2;

    public void SetEngine(FrameGenEngine engine)
    {
        _requestedEngine = engine;
        var resolved = engine switch
        {
            FrameGenEngine.Auto => _nvOf != null ? FrameGenEngine.NvidiaOfa : FrameGenEngine.HlslQuality,
            FrameGenEngine.NvidiaOfa => _nvOf != null ? FrameGenEngine.NvidiaOfa : FrameGenEngine.HlslQuality,
            FrameGenEngine.HlslQuality => FrameGenEngine.HlslQuality,
            _ => FrameGenEngine.HlslFast,
        };

        if (resolved != _resolvedEngine)
        {
            _resolvedEngine = resolved;
            Reset();
        }
    }

    public void Reset()
    {
        _frames = 0;
        _current = -1;
        _flowValid = false;
        _ofaFrameValid = false;
    }

    private static int Eighth(int v) => Math.Max(1, (v + 7) / 8);
    private static int Quarter(int v) => Math.Max(1, (v + 3) / 4);
    private static Vector4 SizeOf(RenderTexture t) => new(t.Width, t.Height, 1f / t.Width, 1f / t.Height);

    /// <summary>Registers a new real frame (builds luma pyramid and, when OFA is active, populates OFA's R8 input).</summary>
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

        int w1, h1;
        if (_resolvedEngine == FrameGenEngine.HlslQuality)
        {
            // Higher-resolution pyramid for sharper boundaries on universal GPUs.
            w1 = width >= 640 ? Math.Min(320, Quarter(width)) : Quarter(width);
            h1 = Math.Max(1, (int)Math.Round(height * (w1 / (double)width)));
        }
        else if (width >= 640)
        {
            w1 = Math.Min(240, Eighth(width));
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

        // When NVIDIA OFA hardware is selected, also populate its R8_UNorm grayscale input surface.
        if (_resolvedEngine == FrameGenEngine.NvidiaOfa && _nvOf != null && _nvOf.EnsureSize(width, height))
        {
            var ofaIn = _nvOf.GetInputSurface(_current);
            var ofaCb = new Constants { InSize = new Vector4(width, height, 1f / width, 1f / height), OutSize = SizeOf(ofaIn) };
            _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSLumaCopy"), ofaIn.Rtv,
                new Viewport(0, 0, width, height), ofaCb, color);
            _ofaFrameValid = true;
        }
        else
        {
            _ofaFrameValid = false;
        }

        _frames = Math.Min(_frames + 1, 2);
    }

    /// <summary>Computes scene-cut score and smoothed optical flow once for the current pair of pushed frames.</summary>
    public void EnsureFlowComputed()
    {
        if (_flowValid) return;
        if (!CanInterpolate) throw new InvalidOperationException("Need two frames before computing flow.");

        var prev = _pyramids[_current ^ 1];
        var cur = _pyramids[_current];
        var l2 = cur.L2!;
        var l1 = cur.L1!;

        // 0) 1x1 scene-cut detector on L2 luma (shared by all engines).
        var cut = RenderTexture.Ensure(ref _sceneCut, _gpu.Device, 1, 1, Format.R16_Float);
        var cb = new Constants { InSize = SizeOf(l2), OutSize = SizeOf(cut) };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSSceneCut"), cut.Rtv,
            new Viewport(0, 0, 1, 1), cb, prev.L2!.Srv, l2.Srv);

        // Path A: NVIDIA RTX Optical Flow Accelerator hardware (nvofapi64.dll)
        if (_resolvedEngine == FrameGenEngine.NvidiaOfa && _ofaFrameValid && _nvOf != null &&
            _nvOf.Execute(_current ^ 1, _current, disableTemporalHints: false) && _nvOf.FlowOutputSrv != null)
        {
            int gw = _nvOf.GridWidth, gh = _nvOf.GridHeight;
            var fine = RenderTexture.Ensure(ref _flowFine, _gpu.Device, gw, gh, Format.R32G32B32A32_Float);
            cb = new Constants
            {
                InSize = new Vector4(_width, _height, 1f / _width, 1f / _height),
                OutSize = SizeOf(fine),
            };
            // Bind NVIDIA OFA S10.5 integer texture at slot t4.
            _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSConvertNvOf"), fine.Rtv,
                new Viewport(0, 0, gw, gh), cb, null, null, null, null, _nvOf.FlowOutputSrv);

            var smooth = RenderTexture.Ensure(ref _flowSmooth, _gpu.Device, gw, gh, Format.R32G32B32A32_Float);
            cb = new Constants { InSize = SizeOf(fine), OutSize = SizeOf(smooth) };
            _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSFlowSmooth"), smooth.Rtv,
                new Viewport(0, 0, gw, gh), cb, fine.Srv);

            _flowValid = true;
            return;
        }

        // Path B: Universal HLSL Optical Flow (Quality or Fast)
        var coarse = RenderTexture.Ensure(ref _flowCoarse, _gpu.Device, l2.Width, l2.Height, Format.R32G32B32A32_Float);
        cb = new Constants { InSize = SizeOf(l2), OutSize = SizeOf(coarse), Radius = CoarseRadius, Lambda = Lambda };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSFlowCoarse"), coarse.Rtv,
            new Viewport(0, 0, coarse.Width, coarse.Height), cb, prev.L2!.Srv, l2.Srv);

        var hlslFine = RenderTexture.Ensure(ref _flowFine, _gpu.Device, l1.Width, l1.Height, Format.R32G32B32A32_Float);
        cb = new Constants { InSize = SizeOf(l1), OutSize = SizeOf(hlslFine), Radius = RefineRadius, Lambda = Lambda };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSFlowRefine"), hlslFine.Rtv,
            new Viewport(0, 0, hlslFine.Width, hlslFine.Height), cb, prev.L1!.Srv, l1.Srv, coarse.Srv);

        var hlslSmooth = RenderTexture.Ensure(ref _flowSmooth, _gpu.Device, hlslFine.Width, hlslFine.Height, Format.R32G32B32A32_Float);
        cb = new Constants { InSize = SizeOf(hlslFine), OutSize = SizeOf(hlslSmooth) };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSFlowSmooth"), hlslSmooth.Rtv,
            new Viewport(0, 0, hlslSmooth.Width, hlslSmooth.Height), cb, hlslFine.Srv);

        _flowValid = true;
    }

    /// <summary>
    /// Writes the frame at position <paramref name="time"/> (0 = previous, 1 = current) into <paramref name="output"/>.
    /// </summary>
    public void Interpolate(ID3D11ShaderResourceView previous, ID3D11ShaderResourceView current, RenderTexture output,
        float time = 0.5f)
    {
        EnsureFlowComputed();

        bool protectStaticHud = _resolvedEngine is FrameGenEngine.NvidiaOfa or FrameGenEngine.HlslQuality;
        var cb = new Constants
        {
            InSize = new Vector4(_width, _height, 1f / _width, 1f / _height),
            OutSize = SizeOf(output),
            Radius = protectStaticHud ? 1 : 0,
            Time = Math.Clamp(time, 0f, 1f),
            CutThreshold = SceneCutThreshold,
        };
        _gpu.Draw(_gpu.GetPixelShader("FrameGen.hlsl", "PSInterpolate"), output.Rtv,
            new Viewport(0, 0, output.Width, output.Height), cb, previous, current, _flowSmooth!.Srv, _sceneCut!.Srv);
    }

    public void Dispose()
    {
        _nvOf?.Dispose();
        foreach (var p in _pyramids) p.Dispose();
        _sceneCut?.Dispose();
        _flowCoarse?.Dispose();
        _flowFine?.Dispose();
        _flowSmooth?.Dispose();
        _sceneCut = _flowCoarse = _flowFine = _flowSmooth = null;
    }
}
