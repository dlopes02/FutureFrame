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
/// - <see cref="FrameGenEngine.HlslFast"/>: lightweight HLSL optical flow (1/8 + 1/32 pyramid, one motion field)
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
        public float Anchor;
        public float Lambda;
        public float Time;
        public float CutThreshold;
    }

    /// <summary>Luma of one real frame at decreasing sizes. L3 is only used when L2 is still too large to search.</summary>
    private sealed class Pyramid : IDisposable
    {
        public RenderTexture? L1;
        public RenderTexture? L2;
        public RenderTexture? L3;
        public void Dispose() { L1?.Dispose(); L2?.Dispose(); L3?.Dispose(); L1 = L2 = L3 = null; }
    }

    /// <summary>Intermediate textures of one motion field (one per anchor frame).</summary>
    private sealed class FlowSet : IDisposable
    {
        public RenderTexture? Coarse;
        public RenderTexture? Middle;
        public RenderTexture? Fine;
        public RenderTexture? Smooth;
        public void Dispose()
        {
            Coarse?.Dispose(); Middle?.Dispose(); Fine?.Dispose(); Smooth?.Dispose();
            Coarse = Middle = Fine = Smooth = null;
        }
    }

    private const float CoarseLambda = 0.002f;
    private const float RefineLambda = 0.003f;
    /// <summary>Matching error after motion compensation (0 = perfect, 1 = unrelated images) that counts as a scene cut.</summary>
    public const float SceneCutThreshold = 0.4f;
    /// <summary>The exhaustive HLSL search matches even unrelated images fairly well, so its scores are lower.</summary>
    public const float HlslSceneCutThreshold = 0.24f;

    private const string Shader = "FrameGen.hlsl";

    private readonly GpuContext _gpu;
    private readonly NvidiaOpticalFlow? _nvOf;
    private readonly Pyramid[] _pyramids = [new(), new()];
    private readonly FlowSet[] _flows = [new(), new()];
    private RenderTexture? _sceneCut;
    private RenderTexture? _static;
    private RenderTexture? _projected;
    private FrameGenEngine _resolvedEngine;
    private int _current = -1;
    private int _frames;
    private int _width, _height;
    private bool _flowValid;
    private bool _ofaReady;
    private bool _ofaFailed;

    public FrameInterpolator(GpuContext gpu, FrameGenEngine engine = FrameGenEngine.Auto)
    {
        _gpu = gpu;
        _nvOf = NvidiaOpticalFlow.TryCreate(gpu);
        SetEngine(engine);
    }

    /// <summary>True if the NVIDIA RTX hardware Optical Flow Accelerator is active on this device.</summary>
    public bool IsNvidiaOfaAvailable => _nvOf != null;

    /// <summary>Actual backend currently executing (never <see cref="FrameGenEngine.Auto"/>).</summary>
    public FrameGenEngine ActiveEngine
        => _resolvedEngine == FrameGenEngine.NvidiaOfa && !_ofaReady && _width > 0 ? FrameGenEngine.HlslQuality : _resolvedEngine;

    /// <summary>Short badge label shown in the HUD and telemetry footer.</summary>
    public string ActiveEngineShortLabel => ActiveEngine switch
    {
        FrameGenEngine.NvidiaOfa => "OFA",
        FrameGenEngine.HlslQuality => "HLSL-Q",
        _ => "HLSL-F",
    };

    /// <summary>True once two frames of the same size have been pushed.</summary>
    public bool CanInterpolate => _frames >= 2;

    public void SetEngine(FrameGenEngine engine)
    {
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
    }

    private static int Eighth(int v) => Math.Max(1, (v + 7) / 8);
    private static int Quarter(int v) => Math.Max(1, (v + 3) / 4);
    private static Vector4 SizeOf(RenderTexture t) => new(t.Width, t.Height, 1f / t.Width, 1f / t.Height);
    private Vector4 SourceSize => new(_width, _height, 1f / _width, 1f / _height);

    private void Pass(string entry, RenderTexture target, in Constants constants, params ID3D11ShaderResourceView?[] inputs)
        => _gpu.Draw(_gpu.GetPixelShader(Shader, entry), target.Rtv, new Viewport(0, 0, target.Width, target.Height), constants, inputs);

    /// <summary>Registers a new real frame (builds the luma pyramid and, when OFA is active, OFA's R8 input).</summary>
    public void PushFrame(ID3D11ShaderResourceView color, int width, int height)
    {
        if (width != _width || height != _height)
        {
            _width = width;
            _height = height;
            _ofaFailed = false;
            Reset();
        }

        _current = (_current + 1) & 1;
        _flowValid = false;
        var p = _pyramids[_current];

        bool wasReady = _ofaReady;
        _ofaReady = _resolvedEngine == FrameGenEngine.NvidiaOfa && !_ofaFailed && _nvOf != null && _nvOf.EnsureSize(width, height);
        if (_ofaReady && !wasReady)
            _frames = 0; // the other OFA input does not hold the previous frame yet

        int w1 = ActiveEngine == FrameGenEngine.HlslQuality
            ? Math.Min(480, Quarter(width))
            : width >= 640 ? Math.Min(240, Eighth(width)) : Quarter(width);
        int h1 = Math.Max(1, (int)Math.Round(height * (w1 / (double)width)));
        var l1 = RenderTexture.Ensure(ref p.L1, _gpu.Device, w1, h1, Format.R16_Float);
        Pass("PSLumaDown4", l1, new Constants { InSize = SourceSize, OutSize = SizeOf(l1) }, color);

        if (_ofaReady)
        {
            var input = _nvOf!.GetInputSurface(_current);
            Pass("PSLumaCopy", input, new Constants { InSize = SourceSize, OutSize = SizeOf(input) }, color);
        }
        else
        {
            BuildSearchLevels(p);
        }

        // After switching between engines the previous pyramid can have another size: start a new pair.
        if (_pyramids[_current ^ 1].L1 is not { } other || !other.Matches(w1, h1, l1.Format))
            _frames = 0;

        _frames = Math.Min(_frames + 1, 2);
    }

    private static bool UsesThirdLevel(RenderTexture l2) => l2.Width > 80 || l2.Height > 80;

    /// <summary>Computes the motion fields and the scene-cut score once for the current pair of pushed frames.</summary>
    public void EnsureFlowComputed(ID3D11ShaderResourceView previous, ID3D11ShaderResourceView current)
    {
        if (_flowValid) return;
        if (!CanInterpolate) throw new InvalidOperationException("Need two frames before computing flow.");

        var prev = _pyramids[_current ^ 1];
        var cur = _pyramids[_current];

        if (_ofaReady && ComputeOfaFlow(backward: false) && ComputeOfaFlow(backward: true))
        {
            // Hardware vectors ready.
        }
        else
        {
            if (_ofaReady)
            {
                // The driver refused to run: use HLSL for this pair and until the source changes size.
                _ofaFailed = true;
                _ofaReady = false;
                BuildSearchLevels(prev);
                BuildSearchLevels(cur);
            }

            ComputeHlslFlow(_flows[0], prev, cur, 0f);
            ComputeHlslFlow(_flows[1], prev, cur, 1f);
        }

        var mask = RenderTexture.Ensure(ref _static, _gpu.Device, Quarter(_width), Quarter(_height), Format.R8_UNorm);
        Pass("PSStaticMask", mask, new Constants { InSize = SourceSize, OutSize = SizeOf(mask) }, previous, current);

        var cut = RenderTexture.Ensure(ref _sceneCut, _gpu.Device, 1, 1, Format.R16G16_Float);
        Pass("PSSceneCut", cut, new Constants { InSize = SizeOf(cur.L1!), OutSize = SizeOf(cut) },
            prev.L1!.Srv, cur.L1!.Srv, _flows[0].Smooth!.Srv, null, null, _flows[1].Smooth!.Srv, null, mask.Srv);

        _flowValid = true;
    }

    /// <summary>Smaller luma levels, only needed by the HLSL search.</summary>
    private void BuildSearchLevels(Pyramid p)
    {
        var l1 = p.L1!;
        var l2 = RenderTexture.Ensure(ref p.L2, _gpu.Device, Quarter(l1.Width), Quarter(l1.Height), Format.R16_Float);
        Pass("PSDown4", l2, new Constants { InSize = SizeOf(l1), OutSize = SizeOf(l2) }, l1.Srv);
        if (!UsesThirdLevel(l2)) return;

        var l3 = RenderTexture.Ensure(ref p.L3, _gpu.Device, Quarter(l2.Width), Quarter(l2.Height), Format.R16_Float);
        Pass("PSDown4", l3, new Constants { InSize = SizeOf(l2), OutSize = SizeOf(l3) }, l2.Srv);
    }

    private bool ComputeOfaFlow(bool backward)
    {
        if (!_nvOf!.Execute(_current ^ 1, _current, backward)) return false;

        var flow = _flows[backward ? 1 : 0];
        var fine = RenderTexture.Ensure(ref flow.Fine, _gpu.Device, _nvOf.GridWidth, _nvOf.GridHeight, Format.R32G32B32A32_Float);
        // The OFA S10.5 integer texture is bound at slot t4.
        Pass("PSConvertNvOf", fine, new Constants { InSize = SourceSize, OutSize = SizeOf(fine), Anchor = backward ? 1f : 0f },
            _nvOf.GetInputSurface(_current ^ 1).Srv, _nvOf.GetInputSurface(_current).Srv, null, null, _nvOf.FlowOutput(backward));
        Smooth(flow);
        return true;
    }

    private void ComputeHlslFlow(FlowSet flow, Pyramid prev, Pyramid cur, float anchor)
    {
        bool threeLevels = UsesThirdLevel(cur.L2!);
        var (topPrev, topCur) = threeLevels ? (prev.L3!, cur.L3!) : (prev.L2!, cur.L2!);

        var guide = RenderTexture.Ensure(ref flow.Coarse, _gpu.Device, topCur.Width, topCur.Height, Format.R32G32B32A32_Float);
        Pass("PSFlowCoarse", guide, new Constants { InSize = SizeOf(topCur), OutSize = SizeOf(guide), Anchor = anchor, Lambda = CoarseLambda },
            topPrev.Srv, topCur.Srv);

        if (threeLevels)
            guide = Refine(ref flow.Middle, prev.L2!, cur.L2!, guide, anchor);
        Refine(ref flow.Fine, prev.L1!, cur.L1!, guide, anchor);
        Smooth(flow);
    }

    private RenderTexture Refine(ref RenderTexture? target, RenderTexture prev, RenderTexture cur, RenderTexture guide, float anchor)
    {
        var refined = RenderTexture.Ensure(ref target, _gpu.Device, cur.Width, cur.Height, Format.R32G32B32A32_Float);
        Pass("PSFlowRefine", refined, new Constants { InSize = SizeOf(cur), OutSize = SizeOf(refined), Anchor = anchor, Lambda = RefineLambda },
            prev.Srv, cur.Srv, guide.Srv);
        return refined;
    }

    private void Smooth(FlowSet flow)
    {
        var fine = flow.Fine!;
        var smooth = RenderTexture.Ensure(ref flow.Smooth, _gpu.Device, fine.Width, fine.Height, Format.R32G32B32A32_Float);
        // Vectors are compared in units of the flow grid.
        Pass("PSFlowSmooth", smooth, new Constants { InSize = SizeOf(fine), OutSize = SizeOf(smooth) }, fine.Srv);
    }

    /// <summary>
    /// Writes the frame at position <paramref name="time"/> (0 = previous, 1 = current) into <paramref name="output"/>.
    /// </summary>
    public void Interpolate(ID3D11ShaderResourceView previous, ID3D11ShaderResourceView current, RenderTexture output,
        float time = 0.5f)
    {
        EnsureFlowComputed(previous, current);

        var flowA = _flows[0].Smooth!;
        var flowB = _flows[1].Smooth!;
        // One block per 4 pixels up to 1080p; larger sources use larger blocks to keep the cost per frame flat.
        int pw = Math.Min(480, flowA.Width);
        int ph = Math.Max(1, (int)Math.Round(pw * (_height / (double)_width)));
        var projected = RenderTexture.Ensure(ref _projected, _gpu.Device, pw, ph, Format.R32G32B32A32_Float);
        var cb = new Constants
        {
            InSize = SourceSize,
            OutSize = SizeOf(projected),
            Time = Math.Clamp(time, 0f, 1f),
            CutThreshold = ActiveEngine == FrameGenEngine.NvidiaOfa ? SceneCutThreshold : HlslSceneCutThreshold,
        };
        Pass("PSFlowProject", projected, cb, previous, current, flowA.Srv, null, null, flowB.Srv, null, _static!.Srv);

        cb.OutSize = SizeOf(output);
        Pass("PSInterpolate", output, cb, previous, current, flowA.Srv, _sceneCut!.Srv, null, flowB.Srv, projected.Srv, _static!.Srv);
    }

    public void Dispose()
    {
        _nvOf?.Dispose();
        foreach (var p in _pyramids) p.Dispose();
        foreach (var f in _flows) f.Dispose();
        _sceneCut?.Dispose();
        _static?.Dispose();
        _projected?.Dispose();
        _sceneCut = _static = _projected = null;
    }
}
