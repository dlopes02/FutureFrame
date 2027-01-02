namespace FutureFrame.Core;

/// <summary>
/// Output scheduler for the fixed multipliers (2x-5x). Real frames never arrive at perfectly even intervals, so the
/// generated ones are placed on a smoothed timeline that follows the source instead of restarting at each arrival.
/// </summary>
public sealed class FixedFramePacer
{
    /// <summary>How much of each arrival error moves the timeline.</summary>
    private const double Gain = 0.1;
    /// <summary>Head start kept for late frames, as a share of the output interval.</summary>
    private const double Slack = 0.25;

    private double _anchor;
    private double _realDue;

    public void Reset() => _anchor = _realDue = 0;

    /// <summary>
    /// Adds the presentation slots of the pair that has just been completed by a real frame. Time 0 is the previous
    /// real frame (only when it is still waiting to be shown) and time 1 the new one.
    /// </summary>
    public void Schedule(long arrivalTicks, double intervalMs, int multiplier, long frequency,
        List<(long DueTicks, float Time)> output, out long stepTicks)
    {
        double interval = Math.Max(intervalMs, 0.5) * frequency / 1000.0;
        double step = interval / multiplier;
        stepTicks = Math.Max(1L, (long)step);

        double target = arrivalTicks + Slack * step;
        double predicted = _anchor + interval;
        double anchor = _anchor == 0 || Math.Abs(arrivalTicks - predicted) > interval * 0.6
            ? target // first frame, pause or change of frame rate: start over
            : Math.Min(predicted + Gain * (target - predicted), arrivalTicks + step);

        if (_realDue > arrivalTicks && _realDue < anchor - 0.3 * step)
            output.Add(((long)_realDue, 0f));

        for (int k = 1; k <= multiplier; k++)
            output.Add(((long)(anchor + (k - 1) * step), k / (float)multiplier));

        _anchor = anchor;
        _realDue = anchor + (multiplier - 1) * step;
    }
}
