namespace FutureFrame.Core;

/// <summary>Integer rectangle (x, y, width, height).</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>Pure geometry helpers for computing where the scaled frame is placed.</summary>
public static class ScalingMath
{
    public const double MinCustomFactor = 0.25;
    public const double MaxCustomFactor = 8.0;

    /// <summary>
    /// Computes the destination rectangle (inside an output of <paramref name="outW"/> x <paramref name="outH"/>)
    /// for a source frame of <paramref name="srcW"/> x <paramref name="srcH"/>.
    /// The result is always centred and never exceeds the output.
    /// </summary>
    public static PixelRect ComputeDestRect(int srcW, int srcH, int outW, int outH,
        ScalingType type, ScaleMode mode, double customFactor = 1.0)
    {
        if (srcW <= 0 || srcH <= 0 || outW <= 0 || outH <= 0)
            return new PixelRect(0, 0, 0, 0);

        int w, h;

        if (type == ScalingType.Off)
        {
            w = Math.Min(srcW, outW);
            h = Math.Min(srcH, outH);
            return Center(w, h, outW, outH);
        }

        if (type == ScalingType.Integer)
        {
            int factor = IntegerFactor(srcW, srcH, outW, outH, mode, customFactor);
            if (factor >= 1)
            {
                w = srcW * factor;
                h = srcH * factor;
                return Center(w, h, outW, outH);
            }
            // Source bigger than the output: fall back to an aspect-correct fit.
            mode = ScaleMode.Fit;
        }

        switch (mode)
        {
            case ScaleMode.Stretch:
                return new PixelRect(0, 0, outW, outH);

            case ScaleMode.Custom:
            {
                double f = Math.Clamp(customFactor, MinCustomFactor, MaxCustomFactor);
                double maxF = Math.Min((double)outW / srcW, (double)outH / srcH);
                f = Math.Min(f, maxF);
                w = Math.Max(1, (int)Math.Round(srcW * f));
                h = Math.Max(1, (int)Math.Round(srcH * f));
                return Center(Math.Min(w, outW), Math.Min(h, outH), outW, outH);
            }

            default: // Fit
            {
                double f = Math.Min((double)outW / srcW, (double)outH / srcH);
                w = Math.Clamp((int)Math.Round(srcW * f), 1, outW);
                h = Math.Clamp((int)Math.Round(srcH * f), 1, outH);
                return Center(w, h, outW, outH);
            }
        }
    }

    /// <summary>
    /// Largest whole factor such that the scaled source still fits in the output.
    /// In Custom mode the user factor is truncated and used as an upper bound. Returns 0 if even 1x does not fit.
    /// </summary>
    public static int IntegerFactor(int srcW, int srcH, int outW, int outH, ScaleMode mode, double customFactor)
    {
        if (srcW <= 0 || srcH <= 0) return 0;
        int max = Math.Min(outW / srcW, outH / srcH);
        if (mode == ScaleMode.Custom)
            max = Math.Min(max, Math.Max(1, (int)Math.Floor(customFactor)));
        return max;
    }

    /// <summary>Effective scale factor (average of both axes) for display purposes.</summary>
    public static double EffectiveFactor(int srcW, int srcH, PixelRect dest)
    {
        if (srcW <= 0 || srcH <= 0 || dest.IsEmpty) return 0;
        return ((double)dest.Width / srcW + (double)dest.Height / srcH) / 2.0;
    }

    private static PixelRect Center(int w, int h, int outW, int outH)
        => new((outW - w) / 2, (outH - h) / 2, w, h);
}
