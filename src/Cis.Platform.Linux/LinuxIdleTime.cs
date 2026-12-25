using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// How long the user has used no input device (<see cref="IPlatform.IdleTime"/>). No desktop on Wayland lets an app read
/// that at once: the compositor tells when the user has been idle for a time given (<see cref="Threshold"/>) and when
/// they are back, from which the time follows. The watching starts with the first reading, so an app that never asks is
/// never woken for it.
/// </summary>
/// <remarks>
/// <c>ext_idle_notifier_v1</c> where the compositor has it (KDE, sway and the other wlroots ones), with the input-only
/// notification of its version 2, which a video's keeping the screen on doesn't hold back; on GNOME, whose compositor
/// hasn't it, Mutter's own idle monitor on the session bus, which also says how long the user has been idle by the first
/// reading. A sandbox reaches the bus name only if the app's manifest allows it. Elsewhere, unknown.
/// </remarks>
internal sealed class LinuxIdleTime : IDisposable
{
    /// <summary>How long without input counts as idle: shorter than that, the user is taken to be at it.</summary>
    internal static readonly TimeSpan Threshold = TimeSpan.FromSeconds(1);

    private const string MutterName = "org.gnome.Mutter.IdleMonitor";
    private const string MutterPath = "/org/gnome/Mutter/IdleMonitor/Core";

    private readonly TimeProvider _time;
    private readonly Action<string, Exception> _log;
    private readonly List<Seat> _seats = [];
    private DBusConnection? _bus;
    private IDisposable? _match;
    private uint _idleWatch;
    private uint _activeWatch;
    // The watches that fired while one was being asked for: its answer names it, and may be read after its first signal.
    private readonly HashSet<uint> _firedMeanwhile = [];
    private bool _asking;
    private bool _mutterIdle;
    private long _mutterSince;
    private bool _mutterKnown;
    private bool _disposed;

    /// <param name="time">The clock the idle time is counted on.</param>
    /// <param name="log">Told of a failure that isn't the service's absence.</param>
    public LinuxIdleTime(TimeProvider time, Action<string, Exception> log)
    {
        _time = time;
        _log = log;
    }

    /// <summary>The time now; null while nothing has told it.</summary>
    public TimeSpan? Current
    {
        get
        {
            if (_mutterKnown) return _mutterIdle ? _time.GetElapsedTime(_mutterSince) : TimeSpan.Zero;
            // The seat used last speaks for the user.
            TimeSpan? least = null;
            foreach (var seat in _seats)
            {
                var idle = seat.IsIdle ? _time.GetElapsedTime(seat.Since) : TimeSpan.Zero;
                if (least is null || idle < least) least = idle;
            }
            return least;
        }
    }

    /// <summary>Follows each of <paramref name="seats"/> with the compositor's <paramref name="notifier"/> (of <paramref name="version"/>).</summary>
    public void Watch(nint notifier, uint version, IEnumerable<nint> seats)
    {
        foreach (var seat in seats)
        {
            var timeout = (uint)Threshold.TotalMilliseconds;
            var proxy = version >= ExtIdleNotifierV1.GetInputIdleNotificationSince
                ? ExtIdleNotifierV1.GetInputIdleNotification(notifier, timeout, seat)
                : ExtIdleNotifierV1.GetIdleNotification(notifier, timeout, seat);
            if (proxy == 0) continue;
            var watched = new Seat(proxy, _time);
            ExtIdleNotificationV1.Listen(proxy, watched);
            _seats.Add(watched);
        }
    }

    /// <summary>Follows Mutter's idle monitor on <paramref name="bus"/>; without one, the time stays unknown. Runs on the UI thread.</summary>
    public async Task WatchMutterAsync(DBusConnection bus)
    {
        _bus = bus;
        try
        {
            var rule = new DBusMatchRule { Sender = MutterName, Path = MutterPath, Interface = MutterName, Member = "WatchFired" };
            var match = await bus.AddMatchAsync(rule, OnWatchFired).ConfigureAwait(true);
            if (_disposed)
            {
                match.Dispose();
                return;
            }
            _match = match;
            var add = DBusMessageWriter.MethodCall(MutterName, MutterPath, MutterName, "AddIdleWatch", "t");
            add.WriteUInt64((ulong)Threshold.TotalMilliseconds);
            _asking = true;
            var idleWatch = await bus.CallAsync(add, ReadUInt32).ConfigureAwait(true);
            // How long the user has been idle by now: from a time below the threshold, the watch tells it.
            var idle = await bus.CallAsync(DBusMessageWriter.MethodCall(MutterName, MutterPath, MutterName, "GetIdletime"), static reply =>
            {
                reply.ExpectSignature("t");
                var reader = reply.GetReader();
                return reader.ReadUInt64();
            }).ConfigureAwait(true);
            if (_disposed) return;
            _idleWatch = idleWatch;
            _mutterKnown = true;
            var fired = Answered(idleWatch);
            if (idle >= (ulong)Threshold.TotalMilliseconds) await BecomeIdleAsync(TimeSpan.FromMilliseconds(Math.Min(idle, 1UL << 40))).ConfigureAwait(true);
            else if (fired) await BecomeIdleAsync(Threshold).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            if (!_disposed && !e.IsAbsence) _log("The idle monitor can't be followed", e);
        }
    }

    private static uint ReadUInt32(DBusMessage reply)
    {
        reply.ExpectSignature("u");
        var reader = reply.GetReader();
        return reader.ReadUInt32();
    }

    private void OnWatchFired(DBusMessage signal)
    {
        if (_disposed || !signal.HasSignature("u")) return;
        var reader = signal.GetReader();
        var id = reader.ReadUInt32();
        if (id == 0) return;
        if (id == _idleWatch)
        {
            _ = BecomeIdleAsync(Threshold);
        }
        else if (id == _activeWatch)
        {
            BecomeActive();
        }
        else if (_asking)
        {
            _firedMeanwhile.Add(id);
        }
    }

    /// <summary>The watch asked for (one at a time) has its id: whether it fired already.</summary>
    private bool Answered(uint watch)
    {
        var fired = _firedMeanwhile.Contains(watch);
        _asking = false;
        _firedMeanwhile.Clear();
        return fired;
    }

    private void BecomeActive()
    {
        _activeWatch = 0;
        _mutterIdle = false;
    }

    /// <summary>The user has been idle for <paramref name="already"/>: noted, and their return watched for (each such watch tells once).</summary>
    private async Task BecomeIdleAsync(TimeSpan already)
    {
        if (_mutterIdle) return;
        _mutterIdle = true;
        _mutterSince = _time.GetTimestamp() - (long)(already.TotalSeconds * _time.TimestampFrequency);
        try
        {
            _asking = true;
            _activeWatch = await _bus!.CallAsync(DBusMessageWriter.MethodCall(MutterName, MutterPath, MutterName, "AddUserActiveWatch"), ReadUInt32).ConfigureAwait(true);
            // The user was back before this went on: left idle, they would be for good.
            if (Answered(_activeWatch)) BecomeActive();
        }
        catch (DBusException e)
        {
            // Without word of the user's return, nothing is known any longer.
            _mutterKnown = false;
            if (!_disposed && !e.IsAbsence) _log("The idle monitor can't be followed", e);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _mutterKnown = false;
        _match?.Dispose();
        // Mutter drops a client's watches with its connection, which ends with the run.
        foreach (var seat in _seats) ExtIdleNotificationV1.Destroy(seat.Proxy);
        _seats.Clear();
    }

    /// <summary>One seat's idle notification.</summary>
    private sealed class Seat(nint proxy, TimeProvider time) : ExtIdleNotificationV1.IEvents
    {
        public nint Proxy { get; } = proxy;

        public bool IsIdle { get; private set; }

        public long Since { get; private set; }

        void ExtIdleNotificationV1.IEvents.Idled(nint proxy)
        {
            IsIdle = true;
            Since = time.GetTimestamp() - (long)(Threshold.TotalSeconds * time.TimestampFrequency);
        }

        void ExtIdleNotificationV1.IEvents.Resumed(nint proxy) => IsIdle = false;
    }
}
