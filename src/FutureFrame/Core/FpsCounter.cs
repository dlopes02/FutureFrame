namespace FutureFrame.Core;

/// <summary>Frames-per-second over a sliding time window. Not thread-safe.</summary>
public sealed class FpsCounter
{
    private readonly Queue<long> _stamps = new();
    private readonly long _window;
    private readonly long _frequency;

    public FpsCounter(double windowSeconds = 1.0, long frequency = 0)
    {
        _frequency = frequency > 0 ? frequency : System.Diagnostics.Stopwatch.Frequency;
        _window = (long)(windowSeconds * _frequency);
    }

    public void Tick(long timestamp)
    {
        _stamps.Enqueue(timestamp);
        Trim(timestamp);
    }

    public double GetFps(long now)
    {
        Trim(now);
        if (_stamps.Count < 2) return _stamps.Count;
        long span = _stamps.Last() - _stamps.Peek();
        return span <= 0 ? 0 : (_stamps.Count - 1) * (double)_frequency / span;
    }

    private void Trim(long now)
    {
        while (_stamps.Count > 0 && now - _stamps.Peek() > _window)
            _stamps.Dequeue();
    }
}

/// <summary>
/// Exponential moving average of the interval between real frames, ignoring pauses
/// (e.g. when the game shows a static image and no new frames are captured).
/// </summary>
public sealed class FrameIntervalEstimator
{
    public const double MinIntervalMs = 2.0;
    public const double MaxIntervalMs = 100.0;
    private readonly double _alpha;
    private TimeSpan? _last;

    public double IntervalMs { get; private set; } = 16.667;
    public bool HasEstimate { get; private set; }

    public FrameIntervalEstimator(double alpha = 0.15) => _alpha = alpha;

    public void AddFrame(TimeSpan timestamp)
    {
        if (_last is { } last)
        {
            double delta = (timestamp - last).TotalMilliseconds;
            if (delta is >= MinIntervalMs and <= MaxIntervalMs)
            {
                IntervalMs = HasEstimate ? IntervalMs + (_alpha * (delta - IntervalMs)) : delta;
                HasEstimate = true;
            }
        }
        _last = timestamp;
    }

    public void Reset()
    {
        _last = null;
        HasEstimate = false;
        IntervalMs = 16.667;
    }
}
