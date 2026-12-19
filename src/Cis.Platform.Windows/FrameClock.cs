using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>
/// The display's refresh as the UI thread hears it: a thread that waits for each composition of the Desktop Window
/// Manager (<c>DwmFlush</c>) while some view wants frames, and then posts a tick to the UI thread with the time of the
/// next refresh, which the frame produced on it is for.
/// </summary>
/// <remarks>
/// <para>
/// The tick is a message posted to a window, not to the thread, so it is delivered while a modal loop of
/// the system's runs (moving or resizing a window, a menu, a message box), as the macOS display link fires in the run
/// loop's common modes. Ticks coalesce: a new one is posted only once the last was taken, so a UI thread that falls
/// behind takes the next refresh rather than a queue of stale ones.
/// </para>
/// <para>
/// The DWM composes once per refresh of the main display; a window on another display with a different rate still
/// gets frames at the main one's (the per-display clock is a choice of 2.1, made on real hardware). When the DWM isn't
/// composing (<c>DwmFlush</c> fails or returns at once, as it does with no display attached) the thread waits a
/// refresh's length itself, so ticks never come faster than the rate the DWM last gave.
/// </para>
/// </remarks>
internal sealed unsafe class FrameClock
{
    private readonly Action _tick;
    private readonly Thread _thread;
    // A monitor: the clock's thread waits on it while no view wants frames.
    private readonly object _lock = new();
    private bool _wanted;
    private volatile bool _stopping;
    private int _tickPending;
    private long _target;
    private long _interval = TimeSpan.FromSeconds(1.0 / 60).Ticks;
    private long _longestFlush;
    // For the window tests: the ticks posted, when the last was, and the longest the UI thread took to take one.
    private long _ticksPosted;
    private long _postedAt;
    private long _longestDelivery;

    /// <param name="tick">Posts a tick to the UI thread; called on the clock's thread, at most once until <see cref="Taken"/>.</param>
    public FrameClock(Action tick)
    {
        _tick = tick;
        _thread = new Thread(Run) { IsBackground = true, Name = "Cis frame clock" };
        _thread.Start();
    }

    /// <summary>The time of the refresh the last tick was for.</summary>
    public TimeSpan Target => TimeSpan.FromTicks(Interlocked.Read(ref _target));

    /// <summary>The time between refreshes, as the DWM last said.</summary>
    public TimeSpan Interval => TimeSpan.FromTicks(Interlocked.Read(ref _interval));

    /// <summary>Whether ticks come: some view asked for a frame. Set and cleared on the UI thread.</summary>
    public bool Running
    {
        get
        {
            lock (_lock) return _wanted;
        }
        set
        {
            lock (_lock)
            {
                if (value == _wanted) return;
                _wanted = value;
                if (value) Monitor.PulseAll(_lock);
            }
        }
    }

    /// <summary>
    /// The longest the DWM took to compose (<c>DwmFlush</c> returning) since this was last asked, and starts over: no
    /// tick can come while it doesn't compose, so a long gap between frames with as long a wait here was the DWM's.
    /// </summary>
    public TimeSpan TakeLongestFlush() => TimeSpan.FromTicks(Interlocked.Exchange(ref _longestFlush, 0));

    /// <summary>
    /// The ticks posted since this was last asked and the longest the UI thread took to take one after it was posted,
    /// and starts over: a long gap between frames with no ticks was the clock's (no view asked), one with a tick taken
    /// as late was the UI thread's (busy, or blocked in a call), and one with ticks taken at once was the view's.
    /// </summary>
    public (long Posted, TimeSpan LongestDelivery) TakeTicks() =>
        (Interlocked.Exchange(ref _ticksPosted, 0), TimeSpan.FromTicks(Interlocked.Exchange(ref _longestDelivery, 0)));

    /// <summary>The UI thread took the last tick: the next refresh may post another.</summary>
    public void Taken()
    {
        var delivery = WinClock.Now.Ticks - Interlocked.Read(ref _postedAt);
        if (delivery > Interlocked.Read(ref _longestDelivery)) Interlocked.Exchange(ref _longestDelivery, delivery);
        Volatile.Write(ref _tickPending, 0);
    }

    private void Run()
    {
        var quickReturns = 0;
        while (!_stopping)
        {
            lock (_lock)
            {
                while (!_wanted && !_stopping) Monitor.Wait(_lock);
            }
            if (_stopping) break;
            var before = WinClock.Now;
            var composed = Dwm.DwmFlush() >= 0;
            var waited = WinClock.Now - before;
            var longest = Interlocked.Read(ref _longestFlush);
            while (waited.Ticks > longest)
            {
                var seen = Interlocked.CompareExchange(ref _longestFlush, waited.Ticks, longest);
                if (seen == longest) break;
                longest = seen;
            }
            ReadTiming();
            // A flush that didn't wait for a composition (no display, the DWM not composing): pace ourselves.
            if (!composed || waited < TimeSpan.FromMilliseconds(0.5)) quickReturns++;
            else quickReturns = 0;
            if (quickReturns > 1)
            {
                var interval = Interval;
                Thread.Sleep(interval > TimeSpan.Zero ? interval : TimeSpan.FromMilliseconds(16));
                Interlocked.Exchange(ref _target, (WinClock.Now + Interval).Ticks);
            }
            if (Interlocked.Exchange(ref _tickPending, 1) == 0)
            {
                Interlocked.Exchange(ref _postedAt, WinClock.Now.Ticks);
                Interlocked.Increment(ref _ticksPosted);
                _tick();
            }
        }
    }

    /// <summary>Reads the refresh period and the time of the next refresh from the DWM's timing.</summary>
    private void ReadTiming()
    {
        var now = WinClock.Now;
        var info = new Dwm.DWM_TIMING_INFO { cbSize = (uint)sizeof(Dwm.DWM_TIMING_INFO) };
        if (Dwm.DwmGetCompositionTimingInfo(0, &info) < 0 || info.qpcRefreshPeriod == 0)
        {
            Interlocked.Exchange(ref _target, (now + Interval).Ticks);
            return;
        }
        var interval = WinClock.FromCounterSpan(info.qpcRefreshPeriod);
        Interlocked.Exchange(ref _interval, interval.Ticks);
        // The vertical blank last passed, moved on to the first one still to come.
        var target = WinClock.FromCounter((long)info.qpcVBlank);
        if (target <= now) target += interval * (Math.Floor((now - target) / interval) + 1);
        Interlocked.Exchange(ref _target, target.Ticks);
    }

    /// <summary>Stops the clock's thread and waits for it.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            _stopping = true;
            Monitor.PulseAll(_lock);
        }
        _thread.Join();
    }
}
