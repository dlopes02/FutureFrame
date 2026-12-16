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
    [InlineData("FrameGen.hlsl", "PSLumaDown4", "ps_5_0")]
    [InlineData("FrameGen.hlsl", "PSDown4", "ps_5_0")]
    [InlineData("FrameGen.hlsl", "PSFlowCoarse", "ps_5_0")]
    [InlineData("FrameGen.hlsl", "PSFlowRefine", "ps_5_0")]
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
