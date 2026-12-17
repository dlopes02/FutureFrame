namespace FutureFrame.Core;

/// <summary>Algorithm used to resize the captured frame.</summary>
public enum ScalingType
{
    /// <summary>No resizing: the frame is shown 1:1, centred (useful with frame generation only).</summary>
    Off,
    /// <summary>Nearest neighbour with any (fractional) factor.</summary>
    Nearest,
    /// <summary>Nearest neighbour restricted to the largest whole-number factor (pixel-perfect).</summary>
    Integer,
    /// <summary>Bilinear filtering.</summary>
    Bilinear,
    /// <summary>Catmull-Rom bicubic filtering.</summary>
    Bicubic,
    /// <summary>AMD FidelityFX Super Resolution 1.0 (EASU) - edge-adaptive spatial upscaler.</summary>
    Fsr,
    /// <summary>NVIDIA Image Scaling 1.0.3 (directional 6-tap scaler + adaptive sharpening). Supports up to 2x; larger factors fall back to FSR.</summary>
    Nis,
}

/// <summary>How the output rectangle is sized on the screen.</summary>
public enum ScaleMode
{
    /// <summary>Largest size that fits the screen while keeping the aspect ratio.</summary>
    Fit,
    /// <summary>Fill the whole screen, ignoring the aspect ratio.</summary>
    Stretch,
    /// <summary>Fixed factor chosen by the user (clamped to the screen).</summary>
    Custom,
}

public enum FrameGenMode
{
    Off,
    /// <summary>1 interpolated frame per real pair (2x FPS).</summary>
    X2,
    /// <summary>2 interpolated frames per real pair (3x FPS).</summary>
    X3,
    /// <summary>3 interpolated frames per real pair (4x FPS).</summary>
    X4,
    /// <summary>4 interpolated frames per real pair (5x FPS).</summary>
    X5,
    /// <summary>Dynamically generates frames to maintain a steady target FPS.</summary>
    Adaptive,
}

/// <summary>Motion-estimation backend used by Frame Generation.</summary>
public enum FrameGenEngine
{
    /// <summary>Uses NVIDIA OFA hardware when available on RTX GPUs, otherwise HLSL Quality.</summary>
    Auto,
    /// <summary>NVIDIA Optical Flow Accelerator (dedicated RTX 20/30/40/50 hardware chip, 4x4 grid, 1/32-px precision).</summary>
    NvidiaOfa,
    /// <summary>Universal HLSL Optical Flow with finer 1/4 pyramid and static HUD/UI protection.</summary>
    HlslQuality,
    /// <summary>Ultra-lightweight HLSL Optical Flow (1/8 + 1/32 pyramid) for maximum FPS on weaker GPUs.</summary>
    HlslFast,
}

public static class FrameGenExtensions
{
    public static int Multiplier(this FrameGenMode mode) => mode switch
    {
        FrameGenMode.X2 => 2,
        FrameGenMode.X3 => 3,
        FrameGenMode.X4 => 4,
        FrameGenMode.X5 => 5,
        _ => 1,
    };

    public static bool IsEnabled(this FrameGenMode mode) => mode != FrameGenMode.Off;
}

/// <summary>Screen corner where the in-game Direct2D FPS/frametime HUD is drawn.</summary>
public enum HudPosition
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

/// <summary>Immutable snapshot of everything the render thread needs. Swapped atomically at runtime.</summary>
public sealed record RenderSettings
{
    public const int MinAdaptiveTargetFps = 30;
    public const int MaxAdaptiveTargetFps = 360;

    public ScalingType ScalingType { get; init; } = ScalingType.Fsr;
    public ScaleMode ScaleMode { get; init; } = ScaleMode.Fit;
    public double CustomFactor { get; init; } = 2.0;
    /// <summary>0 = no sharpening, 1 = maximum (RCAS / NIS).</summary>
    public double Sharpness { get; init; } = 0.5;
    public FrameGenMode FrameGen { get; init; } = FrameGenMode.Off;
    public int AdaptiveTargetFps { get; init; } = 120;
    public FrameGenEngine FrameGenEngine { get; init; } = FrameGenEngine.Auto;
    public bool VSync { get; init; } = false;
    public bool ShowFps { get; init; } = true;
    public bool ShowFrametime { get; init; } = true;
    public HudPosition HudPosition { get; init; } = HudPosition.TopLeft;
    public bool CaptureCursor { get; init; } = true;
    public bool ClipCursor { get; init; } = false;
    public bool HideSystemCursor { get; init; } = false;
}
