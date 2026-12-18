using System.Diagnostics;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// A thread that sleeps a few milliseconds at a time and notes how late it wakes: on a machine whose cores are busy
/// with other processes, it wakes late as the UI thread runs late, and a long wait of the UI thread with a probe that
/// woke on time was a wait of the backend's own.
/// </summary>
internal sealed class WakeProbe : IDisposable
{
    private static readonly TimeSpan s_nap = TimeSpan.FromMilliseconds(5);

    private readonly Thread _thread;
    private volatile bool _stop;
    private long _latest;
    private long _latestAt;

    public WakeProbe()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "wake probe" };
        _thread.Start();
    }

    /// <summary>How late the probe woke at the most, and when (a <see cref="WinClock"/> time).</summary>
    public (TimeSpan Late, TimeSpan At) Latest => (TimeSpan.FromTicks(Interlocked.Read(ref _latest)), TimeSpan.FromTicks(Interlocked.Read(ref _latestAt)));

    private void Run()
    {
        while (!_stop)
        {
            var before = Stopwatch.GetTimestamp();
            Thread.Sleep(s_nap);
            var late = Stopwatch.GetElapsedTime(before) - s_nap;
            if (late.Ticks > Interlocked.Read(ref _latest))
            {
                Interlocked.Exchange(ref _latest, late.Ticks);
                Interlocked.Exchange(ref _latestAt, WinClock.Now.Ticks);
            }
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join();
    }
}
