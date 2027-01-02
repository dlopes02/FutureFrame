namespace FutureFrame.Core;

/// <summary>
/// Tells the frames of a video or game from the extra captures Windows delivers in between, when only the cursor, a
/// progress bar or an animation of the page changed. Interpolating those would break the cadence of the real frames.
/// </summary>
public sealed class RepeatedFrameDetector
{
    private double _typicalChange;
    private double _contentAt = double.NegativeInfinity;
    private double _interval;
    private double _extraAt = double.NegativeInfinity;
    private double _majorAt = double.NegativeInfinity;
    private bool _longGap;
    private bool _still;

    /// <summary>
    /// <paramref name="changedBlocks"/> is how many blocks differ from the last accepted frame, leaving out the cursor.
    /// Returns true when the frame should be skipped.
    /// </summary>
    public bool ShouldSkip(long changedBlocks, double timeMs)
    {
        double elapsed = timeMs - _contentAt;
        bool minor = changedBlocks == 0 || changedBlocks < _typicalChange * 0.1;
        if (minor && !_still)
        {
            // An exact repetition can wait. A small change can also be a quiet moment of the video, which still
            // arrives on time: only when early ones show that something else is being drawn does it wait longer.
            if (changedBlocks > 0 && elapsed < _interval * 0.85) _extraAt = timeMs;
            double limit = changedBlocks == 0 ? Math.Max(50, _interval * 2.2)
                : _interval * (timeMs - _extraAt < 500 ? 1.35 : 0.85);
            if (elapsed < limit) return true;
        }

        // Nothing new for a while (menu, paused video): keep every capture, otherwise the cursor itself would stutter.
        _still = changedBlocks == 0;
        if (_still) return false;

        // The cadence comes from the real frames alone.
        if (!minor)
        {
            double gap = timeMs - _majorAt;
            _majorAt = timeMs;
            if (gap is > 2 and < 200)
            {
                // A single long gap is a lost frame or a quiet moment, not a slower video.
                bool longer = _interval > 0 && gap > _interval * 1.6;
                if (!longer || _longGap)
                    _interval = _interval == 0 || longer || gap < _interval * 0.6 ? gap : _interval + 0.2 * (gap - _interval);
                _longGap = longer;
            }
        }
        _contentAt = timeMs;
        _typicalChange = Math.Max(changedBlocks, _typicalChange * 0.9);
        return false;
    }
}
