namespace Cis.Platform;

/// <summary>
/// Which of the frames a system sends a recording takes, at no more than a rate: the first frame at or after each due
/// time (less two milliseconds, for the display's own jitter), the due times an interval apart, so a 60 Hz display
/// recorded at 30 frames a second gives every other frame. As frames come at the display's refreshes, one may come late
/// for its due time and the next on time for its own: the rate holds over a span, not between two frames (frames k
/// apart span more than k - 1 intervals, less the jitter). After a pause (a still screen sends nothing) the next frame is
/// taken at once, and the due times start again from it.
/// </summary>
internal struct FramePacer(double framesPerSecond)
{
    private static readonly long s_jitter = TimeSpan.FromMilliseconds(2).Ticks;

    private readonly long _interval = (long)Math.Round(TimeSpan.TicksPerSecond / framesPerSecond);
    private long _due = long.MinValue;

    /// <summary>Whether the frame taken at <paramref name="time"/> (in 100-nanosecond units) is taken; if so, when the next is due.</summary>
    public bool Take(long time)
    {
        if (_due != long.MinValue && time + s_jitter < _due) return false;
        _due = _due == long.MinValue || time - _due >= _interval ? time + _interval : _due + _interval;
        return true;
    }
}
