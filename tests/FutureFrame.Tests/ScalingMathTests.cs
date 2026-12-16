using FutureFrame.Core;
using Xunit;

namespace FutureFrame.Tests;

public class ScalingMathTests
{
    [Fact]
    public void Fit_PreservesAspectRatio_Letterboxed()
    {
        // 16:9 (1280x720) inside 16:10 (1920x1200) -> 1920x1080 centered vertically (Y=60)
        var rect = ScalingMath.ComputeDestRect(1280, 720, 1920, 1200, ScalingType.Fsr, ScaleMode.Fit);
        Assert.Equal(new PixelRect(0, 60, 1920, 1080), rect);
        Assert.Equal(1.5, ScalingMath.EffectiveFactor(1280, 720, rect), 3);
    }

    [Fact]
    public void Fit_PreservesAspectRatio_Pillarboxed()
    {
        // 4:3 (800x600) inside 16:9 (1920x1080) -> 1440x1080 centered horizontally (X=240)
        var rect = ScalingMath.ComputeDestRect(800, 600, 1920, 1080, ScalingType.Bilinear, ScaleMode.Fit);
        Assert.Equal(new PixelRect(240, 0, 1440, 1080), rect);
    }

    [Fact]
    public void Stretch_FillsEntireOutput()
    {
        var rect = ScalingMath.ComputeDestRect(800, 600, 1920, 1080, ScalingType.Bicubic, ScaleMode.Stretch);
        Assert.Equal(new PixelRect(0, 0, 1920, 1080), rect);
    }

    [Fact]
    public void Integer_UsesLargestWholeMultiple_Centered()
    {
        // 1280x720 into 2560x1440 -> exact 2x
        var exact = ScalingMath.ComputeDestRect(1280, 720, 2560, 1440, ScalingType.Integer, ScaleMode.Fit);
        Assert.Equal(new PixelRect(0, 0, 2560, 1440), exact);

        // 1280x720 into 1920x1080 -> 1x centered (320, 180)
        var oneX = ScalingMath.ComputeDestRect(1280, 720, 1920, 1080, ScalingType.Integer, ScaleMode.Fit);
        Assert.Equal(new PixelRect(320, 180, 1280, 720), oneX);
    }

    [Fact]
    public void Custom_ClampsToOutputBounds()
    {
        var rect = ScalingMath.ComputeDestRect(640, 360, 1920, 1080, ScalingType.Nearest, ScaleMode.Custom, 2.0);
        Assert.Equal(new PixelRect(320, 180, 1280, 720), rect);

        // Factor 5x would exceed 1920x1080, so clamped to 3x (1920x1080)
        var clamped = ScalingMath.ComputeDestRect(640, 360, 1920, 1080, ScalingType.Nearest, ScaleMode.Custom, 5.0);
        Assert.Equal(new PixelRect(0, 0, 1920, 1080), clamped);
    }

    [Fact]
    public void Off_CentersSourceWithoutUpscaling()
    {
        var rect = ScalingMath.ComputeDestRect(1280, 720, 1920, 1080, ScalingType.Off, ScaleMode.Fit);
        Assert.Equal(new PixelRect(320, 180, 1280, 720), rect);
    }

    [Theory]
    [InlineData(0, 720, 1920, 1080)]
    [InlineData(1280, -5, 1920, 1080)]
    [InlineData(1280, 720, 0, 1080)]
    public void InvalidDimensions_ReturnEmptyRect(int sw, int sh, int ow, int oh)
    {
        var rect = ScalingMath.ComputeDestRect(sw, sh, ow, oh, ScalingType.Fsr, ScaleMode.Fit);
        Assert.True(rect.IsEmpty);
    }
}
