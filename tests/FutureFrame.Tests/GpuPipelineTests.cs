using System.Runtime.InteropServices;
using FutureFrame.Core;
using FutureFrame.Rendering;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Xunit;

namespace FutureFrame.Tests;

public class GpuPipelineTests
{
    [Theory]
    [InlineData("Common.hlsl", "VSMain", "vs_5_0")]
    [InlineData("Scale.hlsl", "PSPoint", "ps_5_0")]
    [InlineData("Scale.hlsl", "PSBilinear", "ps_5_0")]
    [InlineData("Scale.hlsl", "PSBicubic", "ps_5_0")]
    [InlineData("Fsr.hlsl", "PSEasu", "ps_5_0")]
    [InlineData("Fsr.hlsl", "PSRcas", "ps_5_0")]
    [InlineData("FrameGen.hlsl", "PSLumaCopy", "ps_5_0")]
    [InlineData("FrameGen.hlsl", "PSConvertNvOf", "ps_5_0")]
    [InlineData("FrameGen.hlsl", "PSLumaDown4", "ps_5_0")]
    [InlineData("FrameGen.hlsl", "PSDown4", "ps_5_0")]
    [InlineData("FrameGen.hlsl", "PSSceneCut", "ps_5_0")]
    [InlineData("FrameGen.hlsl", "PSFlowCoarse", "ps_5_0")]
    [InlineData("FrameGen.hlsl", "PSFlowRefine", "ps_5_0")]
    [InlineData("FrameGen.hlsl", "PSFlowSmooth", "ps_5_0")]
    [InlineData("FrameGen.hlsl", "PSInterpolate", "ps_5_0")]
    [InlineData("Nis.hlsl", "NisMain", "cs_5_0")]
    public void AllShaders_CompileWithoutErrors(string file, string entry, string profile)
    {
        byte[] bytecode = ShaderCompiler.Compile(file, entry, profile);
        Assert.NotEmpty(bytecode);
    }

    [Theory]
    [InlineData(ScalingType.Off, 0.0)]
    [InlineData(ScalingType.Nearest, 0.0)]
    [InlineData(ScalingType.Integer, 0.0)]
    [InlineData(ScalingType.Bilinear, 0.0)]
    [InlineData(ScalingType.Bilinear, 0.6)]
    [InlineData(ScalingType.Bicubic, 0.5)]
    [InlineData(ScalingType.Fsr, 0.0)]
    [InlineData(ScalingType.Fsr, 0.7)]
    [InlineData(ScalingType.Nis, 0.0)]
    [InlineData(ScalingType.Nis, 0.5)]
    [InlineData(ScalingType.Nis, 1.0)]
    public void Scaler_RendersEveryAlgorithm_OnWarpDevice(ScalingType type, double sharpness)
    {
        using var gpu = GpuContext.Create(useWarp: true);
        using var scaler = new Scaler(gpu);

        const int srcW = 32, srcH = 24;
        const int outW = 80, outH = 60;

        // Solid vibrant teal source (B=200, G=160, R=40, A=255)
        using var src = CreateTextureWithPixels(gpu, srcW, srcH, (_, _) => (200, 160, 40, 255));
        using var dst = new RenderTexture(gpu.Device, outW, outH, Format.B8G8R8A8_UNorm);

        gpu.Context.ClearRenderTargetView(dst.Rtv, new Color4(0, 0, 0, 1));
        var rect = new PixelRect(8, 6, 64, 48);
        var settings = new RenderSettings { ScalingType = type, Sharpness = sharpness };

        scaler.Render(src.Srv, srcW, srcH, dst.Rtv, rect, settings);

        byte[] pixels = ReadbackBgra(gpu, dst.Texture, outW, outH);

        // Top-left corner (outside dest rect) stays black.
        Assert.Equal(0, pixels[0]);
        Assert.Equal(0, pixels[1]);
        Assert.Equal(0, pixels[2]);

        // Center of dest rect (40, 30) matches the source color closely.
        int centerIdx = (30 * outW + 40) * 4;
        Assert.InRange(pixels[centerIdx + 0], 190, 210); // B
        Assert.InRange(pixels[centerIdx + 1], 150, 170); // G
        Assert.InRange(pixels[centerIdx + 2], 30, 50);   // R
    }

    [Theory]
    [InlineData(48, 36, 96, 72)]   // exactly 2x: native NIS path
    [InlineData(16, 12, 64, 48)]   // 4x: unsupported by NIS, falls back to FSR
    public void Nis_PreservesStepEdge_AndFallsBackBeyond2x(int srcW, int srcH, int outW, int outH)
    {
        using var gpu = GpuContext.Create(useWarp: true);
        using var scaler = new Scaler(gpu);

        using var src = CreateTextureWithPixels(gpu, srcW, srcH, (x, _) =>
            x < srcW / 2 ? ((byte)40, (byte)40, (byte)40, (byte)255) : ((byte)220, (byte)220, (byte)220, (byte)255));
        using var dst = new RenderTexture(gpu.Device, outW, outH, Format.B8G8R8A8_UNorm);

        scaler.Render(src.Srv, srcW, srcH, dst.Rtv, new PixelRect(0, 0, outW, outH),
            new RenderSettings { ScalingType = ScalingType.Nis, Sharpness = 0.5 });

        byte[] px = ReadbackBgra(gpu, dst.Texture, outW, outH);
        int row = outH / 2;
        int left = px[(row * outW + 2) * 4], right = px[(row * outW + outW - 3) * 4];
        Assert.InRange(left, 30, 50);
        Assert.InRange(right, 210, 230);
    }

    [Theory]
    [InlineData(1280, 720, 1920, 1080, true)]
    [InlineData(960, 540, 1920, 1080, true)]
    [InlineData(800, 450, 1920, 1080, false)]
    [InlineData(1920, 1080, 1280, 720, false)]
    public void Nis_ScaleRangeCheck(int sw, int sh, int dw, int dh, bool supported)
        => Assert.Equal(supported, NisResources.IsScaleSupported(sw, sh, dw, dh));

    [Fact]
    public void FrameInterpolator_TracksHorizontalMotionToMidpoint()
    {
        using var gpu = GpuContext.Create(useWarp: true);
        using var interp = new FrameInterpolator(gpu);

        const int w = 96, h = 64;
        // Bright vertical bar moves from x=[28..35] in frame 0 to x=[44..51] in frame 1 (+16 px shift).
        // Expected midpoint bar at t=0.5 is x=[36..43] (center x=39..40).
        using var f0 = CreateTextureWithPixels(gpu, w, h, (x, y) =>
            (x >= 28 && x <= 35 && y >= 12 && y <= 51) ? ((byte)245, (byte)245, (byte)245, (byte)255) : ((byte)15, (byte)15, (byte)15, (byte)255));
        using var f1 = CreateTextureWithPixels(gpu, w, h, (x, y) =>
            (x >= 44 && x <= 51 && y >= 12 && y <= 51) ? ((byte)245, (byte)245, (byte)245, (byte)255) : ((byte)15, (byte)15, (byte)15, (byte)255));
        using var mid = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);

        interp.PushFrame(f0.Srv, w, h);
        Assert.False(interp.CanInterpolate);

        interp.PushFrame(f1.Srv, w, h);
        Assert.True(interp.CanInterpolate);

        interp.Interpolate(f0.Srv, f1.Srv, mid, 0.5f);

        byte[] px = ReadbackBgra(gpu, mid.Texture, w, h);

        // Measure average brightness along row y=32 at midpoint x=39 vs background x=10.
        int midLuma = px[(32 * w + 39) * 4];
        int bgLuma = px[(32 * w + 10) * 4];

        // A naive 50/50 blend at x=39 has NO overlap between [28..35] and [44..51], so it would be dark (~15)!
        // Optical flow warps both bars onto the midpoint [36..43], producing bright luma (>150).
        Assert.True(midLuma > 150, $"Expected motion-compensated bright bar at midpoint x=39, got luma={midLuma}.");
        Assert.True(bgLuma < 40, $"Expected dark background at x=10, got luma={bgLuma}.");
    }

    [Fact]
    public void FrameInterpolator_SceneCut_SnapsToNearestRealFrameWithoutGhosting()
    {
        using var gpu = GpuContext.Create(useWarp: true);
        using var interp = new FrameInterpolator(gpu);

        const int w = 64, h = 64;
        using var bright = CreateTextureWithPixels(gpu, w, h, (_, _) => (240, 240, 240, 255));
        using var dark = CreateTextureWithPixels(gpu, w, h, (_, _) => (15, 15, 15, 255));
        using var out1 = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);
        using var out2 = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);

        interp.PushFrame(bright.Srv, w, h);
        interp.PushFrame(dark.Srv, w, h);

        // t < 0.5 snaps to frame 0 (bright); t >= 0.5 snaps to frame 1 (dark) instead of ghosting grey (~128).
        interp.Interpolate(bright.Srv, dark.Srv, out1, 1f / 3f);
        interp.Interpolate(bright.Srv, dark.Srv, out2, 2f / 3f);

        byte[] px1 = ReadbackBgra(gpu, out1.Texture, w, h);
        byte[] px2 = ReadbackBgra(gpu, out2.Texture, w, h);
        int center = (32 * w + 32) * 4;

        Assert.True(px1[center] > 220, $"Expected snap to bright frame at t=1/3 on scene cut, got {px1[center]}.");
        Assert.True(px2[center] < 30, $"Expected snap to dark frame at t=2/3 on scene cut, got {px2[center]}.");
    }

    [Fact]
    public void FrameInterpolator_X3Mode_GeneratesDistinctOneThirdAndTwoThirdsFrames()
    {
        using var gpu = GpuContext.Create(useWarp: true);
        using var interp = new FrameInterpolator(gpu);

        const int w = 96, h = 64;
        // Bar moves +18px: x=[24..33] -> x=[42..51].
        // At t=1/3: expected around x=[30..39] (center ~34). At t=2/3: expected around x=[36..45] (center ~40).
        using var f0 = CreateTextureWithPixels(gpu, w, h, (x, y) =>
            (x >= 24 && x <= 33 && y >= 12 && y <= 51) ? ((byte)245, (byte)245, (byte)245, (byte)255) : ((byte)15, (byte)15, (byte)15, (byte)255));
        using var f1 = CreateTextureWithPixels(gpu, w, h, (x, y) =>
            (x >= 42 && x <= 51 && y >= 12 && y <= 51) ? ((byte)245, (byte)245, (byte)245, (byte)255) : ((byte)15, (byte)15, (byte)15, (byte)255));
        using var mid1 = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);
        using var mid2 = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);

        interp.PushFrame(f0.Srv, w, h);
        interp.PushFrame(f1.Srv, w, h);

        // Both calls share the cached smoothed flow field.
        interp.Interpolate(f0.Srv, f1.Srv, mid1, 1f / 3f);
        interp.Interpolate(f0.Srv, f1.Srv, mid2, 2f / 3f);

        byte[] p1 = ReadbackBgra(gpu, mid1.Texture, w, h);
        byte[] p2 = ReadbackBgra(gpu, mid2.Texture, w, h);

        Assert.True(p1[(32 * w + 34) * 4] > 150, $"Expected bright bar at t=1/3 (x=34), got {p1[(32 * w + 34) * 4]}.");
        Assert.True(p2[(32 * w + 41) * 4] > 150, $"Expected bright bar at t=2/3 (x=41), got {p2[(32 * w + 41) * 4]}.");
    }

    [Fact]
    public void FrameInterpolator_X5Mode_GeneratesFourIntermediateFrames()
    {
        using var gpu = GpuContext.Create(useWarp: true);
        using var interp = new FrameInterpolator(gpu);

        const int w = 128, h = 64;
        // 16px bar moves +16px: x=[24..39] -> x=[40..55].
        using var f0 = CreateTextureWithPixels(gpu, w, h, (x, y) =>
            (x >= 24 && x <= 39 && y >= 12 && y <= 51) ? ((byte)245, (byte)245, (byte)245, (byte)255) : ((byte)15, (byte)15, (byte)15, (byte)255));
        using var f1 = CreateTextureWithPixels(gpu, w, h, (x, y) =>
            (x >= 40 && x <= 55 && y >= 12 && y <= 51) ? ((byte)245, (byte)245, (byte)245, (byte)255) : ((byte)15, (byte)15, (byte)15, (byte)255));
        using var outTex = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);

        interp.PushFrame(f0.Srv, w, h);
        interp.PushFrame(f1.Srv, w, h);

        // Verify all 4 intermediate timestamps (t = 0.2, 0.4, 0.6, 0.8) advance monotonically.
        for (int k = 1; k <= 4; k++)
        {
            float t = k / 5f;
            interp.Interpolate(f0.Srv, f1.Srv, outTex, t);
            byte[] px = ReadbackBgra(gpu, outTex.Texture, w, h);
            int expectedCenter = (int)Math.Round(31.5 + 16.0 * t);
            Assert.True(px[(32 * w + expectedCenter) * 4] > 140,
                $"Expected bright bar at t={t:0.0} (x={expectedCenter}), got {px[(32 * w + expectedCenter) * 4]}.");
        }

        Assert.Equal(4, FrameGenMode.X4.Multiplier());
        Assert.Equal(5, FrameGenMode.X5.Multiplier());
    }

    [Theory]
    [InlineData(FrameGenEngine.Auto, FrameGenEngine.HlslQuality, "HLSL-Q")]
    [InlineData(FrameGenEngine.NvidiaOfa, FrameGenEngine.HlslQuality, "HLSL-Q")] // WARP falls back cleanly to HLSL Quality
    [InlineData(FrameGenEngine.HlslQuality, FrameGenEngine.HlslQuality, "HLSL-Q")]
    [InlineData(FrameGenEngine.HlslFast, FrameGenEngine.HlslFast, "HLSL-F")]
    public void FrameInterpolator_EngineSelection_ResolvesCleanlyOnWarp(
        FrameGenEngine requested, FrameGenEngine expectedActive, string expectedLabel)
    {
        using var gpu = GpuContext.Create(useWarp: true);
        using var interp = new FrameInterpolator(gpu, requested);

        Assert.False(interp.IsNvidiaOfaAvailable);
        Assert.Equal(expectedActive, interp.ActiveEngine);
        Assert.Equal(expectedLabel, interp.ActiveEngineShortLabel);
    }

    [Fact]
    public void FrameInterpolator_NvidiaOfaHardware_TracksMotionOnRtxGpu()
    {
        using var gpu = GpuContext.Create(useWarp: false);
        using var interp = new FrameInterpolator(gpu, FrameGenEngine.NvidiaOfa);
        if (!interp.IsNvidiaOfaAvailable)
            return; // Non-RTX machine (e.g. CI runner) — skip hardware check gracefully.

        Assert.Equal(FrameGenEngine.NvidiaOfa, interp.ActiveEngine);
        Assert.Equal("OFA", interp.ActiveEngineShortLabel);

        const int w = 256, h = 128;
        // 24px bright bar moves +16px: x=[64..87] -> x=[80..103], expected midpoint at x=[72..95] (center x=83).
        using var f0 = CreateTextureWithPixels(gpu, w, h, (x, y) =>
            (x >= 64 && x <= 87 && y >= 24 && y <= 103) ? ((byte)245, (byte)245, (byte)245, (byte)255) : ((byte)20, (byte)20, (byte)20, (byte)255));
        using var f1 = CreateTextureWithPixels(gpu, w, h, (x, y) =>
            (x >= 80 && x <= 103 && y >= 24 && y <= 103) ? ((byte)245, (byte)245, (byte)245, (byte)255) : ((byte)20, (byte)20, (byte)20, (byte)255));
        using var mid = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);

        interp.PushFrame(f0.Srv, w, h);
        interp.PushFrame(f1.Srv, w, h);
        interp.Interpolate(f0.Srv, f1.Srv, mid, 0.5f);

        byte[] px = ReadbackBgra(gpu, mid.Texture, w, h);
        int midLuma = px[(64 * w + 83) * 4];
        int bgLuma = px[(64 * w + 16) * 4];

        Assert.True(midLuma > 150, $"Expected NVIDIA OFA hardware-interpolated bar at x=83, got luma={midLuma}.");
        Assert.True(bgLuma < 45, $"Expected dark background at x=16, got luma={bgLuma}.");
    }

    [Fact]
    public void FrameInterpolator_AdaptiveFractionalTimes_ProduceValidMotionOnWarpAndOfa()
    {
        float[] adaptiveTimes = [0.19f, 0.59f, 0.83f];

        // 1. Test HLSL Quality (AMD/Intel/universal path) on WARP
        using (var warpGpu = GpuContext.Create(useWarp: true))
        using (var interp = new FrameInterpolator(warpGpu, FrameGenEngine.HlslQuality))
        {
            const int w = 128, h = 64;
            // 24px bar moves +16px: x=[24..47] -> x=[40..63].
            using var f0 = CreateTextureWithPixels(warpGpu, w, h, (x, y) =>
                (x >= 24 && x <= 47 && y >= 12 && y <= 51) ? ((byte)245, (byte)245, (byte)245, (byte)255) : ((byte)15, (byte)15, (byte)15, (byte)255));
            using var f1 = CreateTextureWithPixels(warpGpu, w, h, (x, y) =>
                (x >= 40 && x <= 63 && y >= 12 && y <= 51) ? ((byte)245, (byte)245, (byte)245, (byte)255) : ((byte)15, (byte)15, (byte)15, (byte)255));
            using var outTex = new RenderTexture(warpGpu.Device, w, h, Format.B8G8R8A8_UNorm);

            interp.PushFrame(f0.Srv, w, h);
            interp.PushFrame(f1.Srv, w, h);

            foreach (float t in adaptiveTimes)
            {
                interp.Interpolate(f0.Srv, f1.Srv, outTex, t);
                byte[] px = ReadbackBgra(warpGpu, outTex.Texture, w, h);
                int expectedCenter = (int)Math.Round(35.5 + 16.0 * t);
                Assert.True(px[(32 * w + expectedCenter) * 4] > 140,
                    $"WARP adaptive t={t:0.00} expected bright bar at x={expectedCenter}, got {px[(32 * w + expectedCenter) * 4]}.");
            }
        }

        // 2. Test real RTX OFA hardware when available
        using var hwGpu = GpuContext.Create(useWarp: false);
        using var hwInterp = new FrameInterpolator(hwGpu, FrameGenEngine.NvidiaOfa);
        if (!hwInterp.IsNvidiaOfaAvailable)
            return;

        {
            const int w = 256, h = 128;
            using var f0 = CreateTextureWithPixels(hwGpu, w, h, (x, y) =>
                (x >= 64 && x <= 87 && y >= 24 && y <= 103) ? ((byte)245, (byte)245, (byte)245, (byte)255) : ((byte)20, (byte)20, (byte)20, (byte)255));
            using var f1 = CreateTextureWithPixels(hwGpu, w, h, (x, y) =>
                (x >= 84 && x <= 107 && y >= 24 && y <= 103) ? ((byte)245, (byte)245, (byte)245, (byte)255) : ((byte)20, (byte)20, (byte)20, (byte)255));
            using var outTex = new RenderTexture(hwGpu.Device, w, h, Format.B8G8R8A8_UNorm);

            hwInterp.PushFrame(f0.Srv, w, h);
            hwInterp.PushFrame(f1.Srv, w, h);

            foreach (float t in adaptiveTimes)
            {
                hwInterp.Interpolate(f0.Srv, f1.Srv, outTex, t);
                byte[] px = ReadbackBgra(hwGpu, outTex.Texture, w, h);
                int expectedCenter = (int)Math.Round(75.5 + 20.0 * t);
                Assert.True(px[(64 * w + expectedCenter) * 4] > 140,
                    $"RTX OFA adaptive t={t:0.00} expected bright bar at x={expectedCenter}, got {px[(64 * w + expectedCenter) * 4]}.");
            }
        }
    }

    /// <summary>Random large and small blocks (no repetition, so the motion is unambiguous); each seed is another scene.</summary>
    private static byte Blocks(int x, int y, int seed)
    {
        static int Layer(int x, int y, int size, int seed)
        {
            uint h = (uint)((x + 4096) / size * 73856093 ^ (y + 4096) / size * 19349663 ^ seed * 83492791);
            h = (h ^ (h >> 13)) * 1274126177u;
            return (int)((h >> 16) % 90);
        }
        return (byte)(40 + Layer(x, y, 53, seed) + Layer(x, y, 11, seed + 100));
    }

    [Theory]
    [InlineData(FrameGenEngine.HlslQuality)]
    [InlineData(FrameGenEngine.HlslFast)]
    public void FrameInterpolator_CameraPan_MovesTheSceneAndKeepsTheHudStill(FrameGenEngine engine)
    {
        using var gpu = GpuContext.Create(useWarp: true);
        using var interp = new FrameInterpolator(gpu, engine);
        const int w = 640, h = 360;
        static bool Hud(int x, int y) => x is >= 40 and < 120 && y is >= 300 and < 330;
        static (byte, byte, byte, byte) Pixel(int x, int y, int pan)
        {
            byte v = Hud(x, y) ? (byte)((x / 4 + y / 4) % 2 == 0 ? 250 : 5) : Blocks(x + pan, y, 1);
            return (v, v, v, 255);
        }

        using var f0 = CreateTextureWithPixels(gpu, w, h, (x, y) => Pixel(x, y, 0));
        using var f1 = CreateTextureWithPixels(gpu, w, h, (x, y) => Pixel(x, y, 24));
        using var output = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);
        interp.PushFrame(f0.Srv, w, h);
        interp.PushFrame(f1.Srv, w, h);
        interp.Interpolate(f0.Srv, f1.Srv, output, 0.5f);
        byte[] px = ReadbackBgra(gpu, output.Texture, w, h);

        double sceneError = 0, hudError = 0;
        int scene = 0, hud = 0;
        for (int y = 40; y < h - 20; y++)
        for (int x = 40; x < w - 40; x++)
        {
            double error = Math.Abs(px[(y * w + x) * 4] - Pixel(x, y, 12).Item1);
            if (Hud(x, y)) { hudError += error; hud++; }
            else { sceneError += error; scene++; }
        }
        Assert.True(sceneError / scene < 4, $"Scene error {sceneError / scene:0.0}");
        Assert.True(hudError / hud < 4, $"HUD error {hudError / hud:0.0}");
    }

    [Fact]
    public void RepeatedFrameFilter_IgnoresOnlyTheAreaOfTheCursor()
    {
        using var gpu = GpuContext.Create(useWarp: true);
        using var filter = new RepeatedFrameFilter(gpu);
        const int w = 320, h = 180;
        RenderTexture Frame(int dotX, int dotY) => CreateTextureWithPixels(gpu, w, h, (x, y) =>
            x == dotX && y == dotY ? ((byte)255, (byte)255, (byte)255, (byte)255) : (Blocks(x, y, 1), Blocks(x, y, 2), Blocks(x, y, 3), (byte)255));
        using var f0 = Frame(20, 20);
        using var same = Frame(20, 20);
        using var moved = Frame(40, 30);
        var cursorArea = new System.Numerics.Vector4(0f, 0f, 0.25f, 0.25f);

        Assert.Equal(0L, filter.CountChangedBlocks(f0, same, default, 5000));
        Assert.True(filter.CountChangedBlocks(f0, moved, default, 5000) > 0); // a single pixel is enough
        Assert.Equal(0L, filter.CountChangedBlocks(f0, moved, cursorArea, 5000));
        using var content = Frame(200, 100);
        Assert.True(filter.CountChangedBlocks(f0, content, cursorArea, 5000) > 0);
    }

    [Fact]
    public void NvidiaOfa_KeepsWorking_AfterTheSourceIsResized()
    {
        using var gpu = GpuContext.Create();
        using var interp = new FrameInterpolator(gpu, FrameGenEngine.NvidiaOfa);
        if (!interp.IsNvidiaOfaAvailable) return; // only on PCs with an RTX card

        foreach (var (w, h) in new[] { (640, 360), (512, 300), (800, 450) })
        {
            using var frame = CreateTextureWithPixels(gpu, w, h, (x, y) => (Blocks(x, y, 1), Blocks(x, y, 2), Blocks(x, y, 3), (byte)255));
            using var output = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);
            interp.PushFrame(frame.Srv, w, h);
            interp.PushFrame(frame.Srv, w, h);
            interp.Interpolate(frame.Srv, frame.Srv, output);
            Assert.Equal(FrameGenEngine.NvidiaOfa, interp.ActiveEngine);
        }
    }

    [Theory]
    [InlineData(FrameGenEngine.HlslQuality)]
    [InlineData(FrameGenEngine.HlslFast)]
    public void FrameInterpolator_SceneCut_ShowsARealFrameInsteadOfAMix(FrameGenEngine engine)
    {
        using var gpu = GpuContext.Create(useWarp: true);
        using var interp = new FrameInterpolator(gpu, engine);
        const int w = 640, h = 360;
        using var f0 = CreateTextureWithPixels(gpu, w, h, (x, y) => (Blocks(x, y, 1), Blocks(x, y, 2), Blocks(x, y, 3), (byte)255));
        using var f1 = CreateTextureWithPixels(gpu, w, h, (x, y) => (Blocks(x, y, 7), Blocks(x, y, 8), Blocks(x, y, 9), (byte)255));
        using var output = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);
        interp.PushFrame(f0.Srv, w, h);
        interp.PushFrame(f1.Srv, w, h);

        interp.Interpolate(f0.Srv, f1.Srv, output, 0.25f);
        Assert.Equal(ReadbackBgra(gpu, f0.Texture, w, h), ReadbackBgra(gpu, output.Texture, w, h));
        interp.Interpolate(f0.Srv, f1.Srv, output, 0.75f);
        Assert.Equal(ReadbackBgra(gpu, f1.Texture, w, h), ReadbackBgra(gpu, output.Texture, w, h));
    }

    /// <summary>A video playing inside a page that does not move: its cuts and edges must not be affected by the page.</summary>
    [Theory]
    [InlineData(FrameGenEngine.HlslQuality)]
    [InlineData(FrameGenEngine.HlslFast)]
    public void FrameInterpolator_VideoInsideAStillPage_DetectsCutsAndKeepsThePage(FrameGenEngine engine)
    {
        using var gpu = GpuContext.Create(useWarp: true);
        const int w = 640, h = 360;
        static bool InVideo(int x, int y) => x is >= 80 and < 560 && y is >= 40 and < 310;
        RenderTexture Page(int seed, int shift) => CreateTextureWithPixels(gpu, w, h, (x, y) => InVideo(x, y)
            ? (Blocks(x + shift, y, seed), Blocks(x + shift, y, seed + 1), Blocks(x + shift, y, seed + 2), (byte)255)
            : (Blocks(x, y, 50), Blocks(x, y, 50), Blocks(x, y, 50), (byte)255));
        using var first = Page(1, 0);
        using var moved = Page(1, 12);
        using var cut = Page(7, 0);
        using var output = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);

        using (var interp = new FrameInterpolator(gpu, engine))
        {
            interp.PushFrame(first.Srv, w, h);
            interp.PushFrame(cut.Srv, w, h);
            interp.Interpolate(first.Srv, cut.Srv, output, 0.25f);
            Assert.Equal(ReadbackBgra(gpu, first.Texture, w, h), ReadbackBgra(gpu, output.Texture, w, h));
        }

        using (var interp = new FrameInterpolator(gpu, engine))
        {
            interp.PushFrame(first.Srv, w, h);
            interp.PushFrame(moved.Srv, w, h);
            interp.Interpolate(first.Srv, moved.Srv, output, 0.5f);
            byte[] page = ReadbackBgra(gpu, first.Texture, w, h), result = ReadbackBgra(gpu, output.Texture, w, h);
            int damaged = 0;
            for (int i = 0; i < w * h; i++)
                if (!InVideo(i % w, i / w) && Math.Abs(page[i * 4] - result[i * 4]) > 12) damaged++;
            Assert.InRange(damaged, 0, w * h / 1000);
        }
    }

    private static unsafe RenderTexture CreateTextureWithPixels(
        GpuContext gpu, int w, int h, Func<int, int, (byte B, byte G, byte R, byte A)> gen)
    {
        byte[] data = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var (b, g, r, a) = gen(x, y);
                int i = (y * w + x) * 4;
                data[i] = b;
                data[i + 1] = g;
                data[i + 2] = r;
                data[i + 3] = a;
            }
        }

        var rt = new RenderTexture(gpu.Device, w, h, Format.B8G8R8A8_UNorm);
        fixed (byte* ptr = data)
        {
            gpu.Context.UpdateSubresource(rt.Texture, 0, null, (IntPtr)ptr, (uint)(w * 4), 0);
        }
        return rt;
    }

    private static unsafe byte[] ReadbackBgra(GpuContext gpu, ID3D11Texture2D texture, int w, int h)
    {
        using var staging = gpu.Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
        });

        gpu.Context.CopyResource(staging, texture);
        var map = gpu.Context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte[] result = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                IntPtr rowPtr = IntPtr.Add(map.DataPointer, (int)(y * map.RowPitch));
                Marshal.Copy(rowPtr, result, y * w * 4, w * 4);
            }
            return result;
        }
        finally
        {
            gpu.Context.Unmap(staging, 0);
        }
    }
}
