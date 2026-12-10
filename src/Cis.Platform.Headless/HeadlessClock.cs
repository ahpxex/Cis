namespace Cis.Platform.Headless;

/// <summary>
/// The headless platform's clock: it stands still until <see cref="HeadlessPlatform.AdvanceTime"/> moves it, and its
/// timers fire only then, each at the time it is due, in the order they are due (those due together in the order they
/// were set).
/// </summary>
/// <remarks>
/// Used from the thread that plays the UI thread, as everything headless is. Moving the clock allocates nothing when
/// no timer is due.
/// </remarks>
/// <param name="start">The wall-clock time it starts at.</param>
internal sealed class HeadlessClock(DateTimeOffset start) : TimeProvider
{
    private readonly List<Timer> _timers = [];
    private long _nextOrder;

    /// <summary>How long the clock has run.</summary>
    public TimeSpan Now { get; private set; }

    public override DateTimeOffset GetUtcNow() => start.ToUniversalTime() + Now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Now.Ticks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new Timer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>
    /// Moves the clock to <paramref name="target"/>, stopping at each timer due on the way to call it, then
    /// <paramref name="afterEach"/>; a timer set or changed by a callback fires on the way too if it is due by then.
    /// </summary>
    public void AdvanceTo(TimeSpan target, Action afterEach)
    {
        while (Next(target) is { } timer)
        {
            Now = timer.Due;
            timer.Fire();
            afterEach();
        }
        Now = target;
    }

    /// <summary>When the next timer is due, on this clock; null when none is set.</summary>
    public TimeSpan? NextDue
    {
        get
        {
            TimeSpan? next = null;
            foreach (var timer in _timers)
            {
                if (next is null || timer.Due < next) next = timer.Due;
            }
            return next;
        }
    }

    private Timer? Next(TimeSpan target)
    {
        Timer? next = null;
        foreach (var timer in _timers)
        {
            if (timer.Due > target) continue;
            if (next is null || timer.Due < next.Due || (timer.Due == next.Due && timer.Order < next.Order)) next = timer;
        }
        return next;
    }

    private sealed class Timer(HeadlessClock clock, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period = Timeout.InfiniteTimeSpan;
        private bool _disposed;

        /// <summary>When it fires next; scheduled only while it is in the clock's list.</summary>
        public TimeSpan Due { get; private set; }

        /// <summary>When it was last set, to order timers due at the same time.</summary>
        public long Order { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (_disposed) return false;
            if (dueTime < TimeSpan.Zero && dueTime != Timeout.InfiniteTimeSpan) throw new ArgumentOutOfRangeException(nameof(dueTime));
            if (period < TimeSpan.Zero && period != Timeout.InfiniteTimeSpan) throw new ArgumentOutOfRangeException(nameof(period));
            _ = clock._timers.Remove(this);
            // As System.Threading.Timer: a period of zero or infinity fires once.
            _period = period > TimeSpan.Zero ? period : Timeout.InfiniteTimeSpan;
            if (dueTime == Timeout.InfiniteTimeSpan) return true;
            Due = clock.Now + dueTime;
            Order = clock._nextOrder++;
            clock._timers.Add(this);
            return true;
        }

        public void Fire()
        {
            _ = clock._timers.Remove(this);
            if (_period != Timeout.InfiniteTimeSpan)
            {
                Due += _period;
                Order = clock._nextOrder++;
                clock._timers.Add(this);
            }
            callback(state);
        }

        public void Dispose()
        {
            _disposed = true;
            _ = clock._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
