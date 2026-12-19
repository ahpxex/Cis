using System.Diagnostics;

namespace Cis.Platform.Windows;

/// <summary>
/// The one clock of the backend's events and frames: <c>QueryPerformanceCounter</c>, which <see cref="Stopwatch"/>
/// reads, the DWM times its compositions by and pointer messages carry. Key and mouse messages are stamped in
/// milliseconds of <c>GetTickCount</c> instead, brought onto it here.
/// </summary>
internal static class WinClock
{
    /// <summary>Now, as a time on the clock.</summary>
    public static TimeSpan Now => Stopwatch.GetElapsedTime(0);

    /// <summary>A <c>QueryPerformanceCounter</c> value as a time on the clock.</summary>
    public static TimeSpan FromCounter(long counter) => Stopwatch.GetElapsedTime(0, counter);

    /// <summary>A length of time in counter units, as a span.</summary>
    public static TimeSpan FromCounterSpan(ulong counts) => TimeSpan.FromTicks((long)(counts * (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));

    /// <summary>
    /// A message's time (<c>GetMessageTime</c>: the 32-bit tick count when it was posted, which wraps every 49.7 days),
    /// as a time on the clock: as long before now as the tick count says, never after now.
    /// </summary>
    public static TimeSpan FromMessageTime(int messageTime)
    {
        var now = Stopwatch.GetTimestamp();
        // Both counts wrap the same way: their difference is the age, as long as it is under 24.8 days.
        var age = Math.Max(0, unchecked(Environment.TickCount - messageTime));
        return Stopwatch.GetElapsedTime(0, now) - TimeSpan.FromMilliseconds(age);
    }
}
