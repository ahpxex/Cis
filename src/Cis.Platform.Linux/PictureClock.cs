using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// When a stream's pictures were taken, on the computer's clock: a picture's stamp counts from wherever its source
/// began (or is missing), so it is placed by the first one's arrival, and the pictures after it as far from it as their
/// stamps say.
/// </summary>
/// <remarks>
/// A stamp and an arrival are never compared as they are: a picture without a stamp among others with one would be
/// as far from them as the time since the computer started, and a recording that paces itself by the times would
/// take none of them. Stamps that part from the arrivals by more than <see cref="s_farthest"/> (a source that began
/// again, or whose first picture says 0) are placed anew. The times never go back.
/// </remarks>
internal struct PictureClock
{
    // Well over what a picture is on its way, on a busy computer too.
    private static readonly long s_farthest = TimeSpan.FromSeconds(1).Ticks;

    private long? _offset;
    private long _last;

    /// <summary>When the picture stamped <paramref name="stamp"/> (nanoseconds, or <see cref="GStreamer.ClockTimeNone"/>) that arrived at <paramref name="arrival"/> was taken, both the result and the arrival in 100-nanosecond units.</summary>
    public long TimeOf(ulong stamp, long arrival)
    {
        var time = arrival;
        if (stamp != GStreamer.ClockTimeNone)
        {
            var ticks = (long)(stamp / 100);
            if (_offset is not { } offset || Math.Abs(ticks + offset - arrival) > s_farthest) _offset = offset = arrival - ticks;
            time = ticks + offset;
        }
        return _last = Math.Max(_last, time);
    }
}
