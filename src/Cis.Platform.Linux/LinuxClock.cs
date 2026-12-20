using System.Diagnostics;

namespace Cis.Platform.Linux;

/// <summary>The times of input events, on the monotonic clock all of a view's events share.</summary>
internal static class LinuxClock
{
    /// <summary>Now, on <see cref="Stopwatch"/>'s clock (<c>CLOCK_MONOTONIC</c> on Linux).</summary>
    public static TimeSpan Now => Stopwatch.GetElapsedTime(0);

    /// <summary>
    /// The time of an event the compositor stamped in milliseconds. Compositors stamp with <c>CLOCK_MONOTONIC</c>, the
    /// stopwatch's clock, wrapping at 32 bits: the stamp's age is the difference, modulo the wrap. A stamp on another
    /// clock (more than a minute old or in the future by that difference) is taken as now.
    /// </summary>
    public static TimeSpan FromEventTime(uint milliseconds)
    {
        var now = Now;
        var age = unchecked((uint)(long)now.TotalMilliseconds - milliseconds);
        return age < 60_000 ? now - TimeSpan.FromMilliseconds(age) : now;
    }
}
