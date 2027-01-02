namespace FutureFrame.Core;

/// <summary>
/// Phase-continuous output frame scheduler for Adaptive Frame Generation (Target FPS).
/// Generates presentation timestamps at a steady 1 / targetFps cadence across fluctuating capture intervals.
/// </summary>
public sealed class AdaptiveFramePacer
{
    private const int MaxStepsPerFrame = 128; // 5 FPS source at the highest target
    private long _nextSlotTicks;

    public void Reset() => _nextSlotTicks = 0;

    /// <summary>
    /// Computes the phase-locked presentation slots for the current capture interval.
    /// Returns false when the source frame rate already meets or exceeds <paramref name="targetFps"/>.
    /// </summary>
    public bool Schedule(
        long arrivalTicks,
        double intervalMs,
        int targetFps,
        long frequency,
        List<(long DueTicks, float Time)> output,
        out long stepTicks)
    {
        int clampedTarget = Math.Clamp(targetFps, RenderSettings.MinAdaptiveTargetFps, RenderSettings.MaxAdaptiveTargetFps);
        double stepMs = 1000.0 / clampedTarget;
        stepTicks = Math.Max(1L, (long)(stepMs * frequency / 1000.0));

        if (intervalMs <= stepMs * 1.02)
        {
            _nextSlotTicks = arrivalTicks + stepTicks;
            return false;
        }

        long spanTicks = Math.Max(stepTicks, (long)(Math.Clamp(intervalMs, stepMs, 200.0) * frequency / 1000.0));

        if (_nextSlotTicks == 0 || _nextSlotTicks < arrivalTicks - stepTicks || _nextSlotTicks > arrivalTicks + stepTicks)
            _nextSlotTicks = arrivalTicks;
        else if (_nextSlotTicks < arrivalTicks)
            _nextSlotTicks += stepTicks; // that slot already showed the previous real frame

        int count = 0;
        long endTicks = arrivalTicks + spanTicks;
        while (_nextSlotTicks < endTicks && count < MaxStepsPerFrame)
        {
            float t = (float)Math.Clamp((_nextSlotTicks - arrivalTicks) / (double)spanTicks, 0.0, 1.0);
            output.Add((_nextSlotTicks, t));
            _nextSlotTicks += stepTicks;
            count++;
        }

        // Settle on the real frame if the source pauses. It takes the next slot of the cadence, so when the following
        // frame does arrive in time it is replaced without an extra presentation in between.
        if (output.Count == 0 || output[^1].Time < 0.99f)
            output.Add((Math.Max(endTicks, _nextSlotTicks), 1.0f));

        return true;
    }
}
