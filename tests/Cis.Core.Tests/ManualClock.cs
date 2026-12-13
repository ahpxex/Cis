namespace Cis.Core.Tests;

/// <summary>A clock that moves only when told, its timers firing as it passes their time.</summary>
internal sealed class ManualClock : TimeProvider
{
    private readonly List<ManualTimer> _timers = new(4);

    public TimeSpan Now { get; private set; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Now.Ticks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        _ = timer.Change(dueTime, period);
        _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        Now += by;
        for (var i = 0; i < _timers.Count; i++)
        {
            if (_timers[i].Due is { } due && due <= Now) _timers[i].Fire();
        }
    }

    /// <summary>Fires every set timer now, before its time, as a coarse system timer may.</summary>
    public void FireEarly()
    {
        for (var i = 0; i < _timers.Count; i++)
        {
            if (_timers[i].Due is not null) _timers[i].Fire();
        }
    }

    private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        public TimeSpan? Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            // One-shot timers only (an assertion here would allocate inside what is measured).
            if (period != Timeout.InfiniteTimeSpan) throw new NotSupportedException();
            Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.Now + dueTime;
            return true;
        }

        public void Fire()
        {
            Due = null;
            callback(state);
        }

        public void Dispose()
        {
            Due = null;
            _ = clock._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
