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
    /// <summary>One interpolated frame between every pair of real frames (doubles the frame rate).</summary>
    X2,
    /// <summary>Two interpolated frames (t=1/3, t=2/3) between every pair of real frames (triples the frame rate).</summary>
    X3,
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
    public ScalingType ScalingType { get; init; } = ScalingType.Fsr;
    public ScaleMode ScaleMode { get; init; } = ScaleMode.Fit;
    public double CustomFactor { get; init; } = 2.0;
    /// <summary>0 = no sharpening, 1 = maximum (RCAS / NIS).</summary>
    public double Sharpness { get; init; } = 0.5;
    public FrameGenMode FrameGen { get; init; } = FrameGenMode.Off;
    public bool VSync { get; init; } = true;
    public bool ShowFps { get; init; } = true;
    public bool ShowFrametime { get; init; } = true;
    public HudPosition HudPosition { get; init; } = HudPosition.TopLeft;
    public bool CaptureCursor { get; init; } = true;
    public bool ClipCursor { get; init; } = false;
    public bool HideSystemCursor { get; init; } = false;
}
