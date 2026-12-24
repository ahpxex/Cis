using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Where the computer is (<see cref="ILocationService"/>), from GeoClue on the system bus (<see cref="GeoClue"/>), or in a
/// sandbox from the desktop portal's Location (<see cref="LocationPortal"/>), which asks GeoClue: a client, or a session,
/// for each of the app's starts. On the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// Either asks the user the first time the app starts it, and keeps the answer; so the permission is asked for by
/// starting one and ending it. In a sandbox the answer is read from the portal's store
/// (<see cref="StoredPermission"/>). Outside one, no app is told what the user answered before: the status is not
/// determined until the app asks in the run, at which GeoClue answers at once if the user had.
/// </para>
/// <para>
/// GeoClue knows an app by its desktop file (<see cref="LinuxApp.Id"/>): the desktop's agent refuses one that has none
/// installed.
/// </para>
/// </remarks>
internal sealed class LinuxLocation : ILocationService, IDisposable
{
    private const string TakenBack = "The user doesn't let the app know where the computer is any more.";

    private readonly DesktopHost _host;
    private readonly Func<Task<DBusConnection?>> _systemBus;
    private readonly string _desktopId;
    private readonly StoredPermission _stored;
    private readonly List<Source> _sources = [];
    private PermissionStatus _answered = PermissionStatus.NotDetermined;
    private Task<PermissionStatus>? _asking;
    private bool _disposed;

    /// <param name="host">The desktop's services as the platform has them.</param>
    /// <param name="systemBus">The system bus, delivering on the UI thread; null without one.</param>
    /// <param name="sandboxAppId">The id the portal knows the sandboxed app by; null outside a sandbox.</param>
    /// <param name="desktopId">The name of the app's desktop file, without its extension.</param>
    public LinuxLocation(DesktopHost host, Func<Task<DBusConnection?>> systemBus, string? sandboxAppId, string desktopId)
    {
        _host = host;
        _systemBus = systemBus;
        _desktopId = desktopId;
        _stored = new StoredPermission(host, sandboxAppId, PermissionStore.LocationTable, PermissionStore.LocationEntry,
            static services => services.LocationPermission, DesktopServices.LocationStatusOf);
    }

    /// <summary>Whether the user lets the app know, as known now (see the remarks); asks nothing.</summary>
    public PermissionStatus Status => _host.IsSandboxed ? _stored.Read() : _answered;

    /// <summary>How many starts are going on, for the tests.</summary>
    internal int SourceCount => _sources.Count;

    /// <summary>
    /// Asks for the location by starting it, as exactly as it can be known, and ending it: the user is asked unless they
    /// answered before. Asked while it is being asked, it is the same question.
    /// </summary>
    public Task<PermissionStatus> RequestAsync()
    {
        if (Status == PermissionStatus.Granted) return Task.FromResult(PermissionStatus.Granted);
        return _asking is { IsCompleted: false } asking ? asking : _asking = AskAsync();
    }

    /// <inheritdoc/>
    public IDisposable Start(LocationAccuracy accuracy, Action<Location> moved, Action<string> failed)
    {
        ArgumentNullException.ThrowIfNull(moved);
        ArgumentNullException.ThrowIfNull(failed);
        _host.Dispatcher.VerifyAccess();
        if (Status != PermissionStatus.Granted) throw new PermissionRequiredException(PermissionKind.Location, "The user hasn't let the app know where the computer is.");
        var source = NewSource(accuracy, moved, failed);
        _host.Dispatcher.Observe(RunAsync(source));
        return source;
    }

    /// <summary>Ends what is going on, as the run ends.</summary>
    public void Dispose()
    {
        _disposed = true;
        foreach (var source in _sources.ToArray()) source.Dispose();
        _stored.Dispose();
    }

    private async Task<PermissionStatus> AskAsync()
    {
        using var source = NewSource(LocationAccuracy.Best, static _ => { }, static _ => { });
        try
        {
            if (await source.StartAsync().ConfigureAwait(true) is { } answer) Answered(answer);
        }
        catch (DBusException e)
        {
            if (!_disposed) _host.Log("The app can't ask where the computer is", e);
        }
        return Status;
    }

    private async Task RunAsync(Source source)
    {
        try
        {
            if (await source.StartAsync().ConfigureAwait(true) is not { } answer)
            {
                source.Fail("The computer's location service ended.");
                return;
            }
            Answered(answer);
            if (answer != PermissionStatus.Granted) source.Fail(TakenBack);
        }
        catch (DBusException e)
        {
            source.Fail($"The computer's location service failed: {e.ErrorMessage}");
        }
    }

    private void Answered(PermissionStatus status)
    {
        _answered = status;
        _stored.Answered(status);
    }

    private Source NewSource(LocationAccuracy accuracy, Action<Location> moved, Action<string> failed)
    {
        Source source = _host.IsSandboxed ? new PortalSource(this, accuracy, moved, failed) : new GeoClueSource(this, accuracy, moved, failed);
        _sources.Add(source);
        return source;
    }

    /// <summary>The place <paramref name="position"/> tells, found out <paramref name="now"/> where it says no time; null where it is none on earth.</summary>
    internal static Location? Read(GeoPosition position, DateTimeOffset now)
    {
        var location = new Location(position.Latitude, position.Longitude, position.Accuracy, position.Altitude, position.Time ?? now);
        return location.IsOnEarth ? location : null;
    }

    /// <summary>One start of the app's, or the asking for the permission: what it subscribed to is let go when it ends.</summary>
    private abstract class Source(LinuxLocation service, LocationAccuracy accuracy, Action<Location> moved, Action<string> failed) : IDisposable
    {
        private readonly List<IDisposable> _matches = [];

        protected LinuxLocation Service => service;

        protected LocationAccuracy Accuracy => accuracy;

        protected bool IsEnded { get; private set; }

        /// <summary>
        /// Starts it, at which the user is asked if they weren't before: whether they allow it, or null when the service
        /// ended without an answer (or this did).
        /// </summary>
        /// <exception cref="DBusException">The service can't be asked.</exception>
        public abstract Task<PermissionStatus?> StartAsync();

        /// <summary>No location will come, for <paramref name="reason"/>.</summary>
        public void Fail(string reason)
        {
            if (IsEnded) return;
            Dispose();
            failed(reason);
        }

        public void Dispose()
        {
            if (IsEnded) return;
            IsEnded = true;
            _ = service._sources.Remove(this);
            foreach (var match in _matches) match.Dispose();
            End();
        }

        /// <summary>Tells the service it is over, once.</summary>
        protected abstract void End();

        protected void Tell(GeoPosition? position)
        {
            if (!IsEnded && position is { } known && Read(known, service._host.Dispatcher.Time.GetUtcNow()) is { } location) moved(location);
        }

        /// <summary>Subscribes to <paramref name="rule"/>'s signals until it ends; false once it did.</summary>
        protected async Task<bool> FollowAsync(DBusConnection bus, DBusMatchRule rule, DBusSignalHandler handler)
        {
            var match = await bus.AddMatchAsync(rule, signal =>
            {
                if (!IsEnded) handler(signal);
            }).ConfigureAwait(true);
            if (IsEnded)
            {
                match.Dispose();
                return false;
            }
            _matches.Add(match);
            return true;
        }

        /// <summary>Follows the service at <paramref name="name"/> leaving the bus, after which it tells nothing more; false once this ended.</summary>
        protected Task<bool> FollowServiceAsync(DBusConnection bus, string name)
        {
            var rule = new DBusMatchRule { Sender = DBusConnection.BusName, Path = DBusConnection.BusPath, Interface = DBusConnection.BusInterface, Member = "NameOwnerChanged" };
            rule.Args[0] = name;
            return FollowAsync(bus, rule, signal =>
            {
                if (!signal.HasSignature("sss")) return;
                var reader = signal.GetReader();
                _ = reader.ReadString();
                _ = reader.ReadString();
                if (reader.ReadString().Length == 0) Fail("The computer's location service stopped.");
            });
        }
    }

    private sealed class GeoClueSource(LinuxLocation service, LocationAccuracy accuracy, Action<Location> moved, Action<string> failed)
        : Source(service, accuracy, moved, failed)
    {
        private DBusConnection? _bus;
        private string? _client;
        private bool _started;

        public override async Task<PermissionStatus?> StartAsync()
        {
            var bus = await Service._systemBus().ConfigureAwait(true)
                ?? throw new DBusException(DBusErrors.NoServer, "There is no system bus.");
            if (IsEnded) return null;
            _bus = bus;
            var client = await GeoClue.CreateClientAsync(bus).ConfigureAwait(true);
            _client = client;
            if (IsEnded)
            {
                GeoClue.Delete(bus, client);
                return null;
            }
            var updated = new DBusMatchRule { Sender = GeoClue.Name, Path = client, Interface = GeoClue.ClientInterface, Member = "LocationUpdated" };
            if (!await FollowAsync(bus, updated, signal => OnUpdated(bus, signal)).ConfigureAwait(true)) return null;
            var changed = new DBusMatchRule { Sender = GeoClue.Name, Path = client, Interface = DBusConnection.PropertiesInterface, Member = "PropertiesChanged" };
            changed.Args[0] = GeoClue.ClientInterface;
            if (!await FollowAsync(bus, changed, OnChanged).ConfigureAwait(true)) return null;
            if (!await FollowServiceAsync(bus, GeoClue.Name).ConfigureAwait(true)) return null;
            await GeoClue.ConfigureAsync(bus, client, Service._desktopId, LevelOf(Accuracy), (uint)ILocationService.DistanceFor(Accuracy)).ConfigureAwait(true);
            if (IsEnded) return null;
            try
            {
                await GeoClue.StartAsync(bus, client).ConfigureAwait(true);
            }
            catch (DBusException e) when (e.ErrorName == DBusErrors.AccessDenied)
            {
                return PermissionStatus.Denied;
            }
            _started = true;
            return IsEnded ? null : PermissionStatus.Granted;
        }

        protected override void End()
        {
            if (_bus is { } bus && _client is { } client) GeoClue.Delete(bus, client);
        }

        private void OnUpdated(DBusConnection bus, DBusMessage signal)
        {
            if (!signal.HasSignature("oo")) return;
            var reader = signal.GetReader();
            _ = reader.ReadObjectPath();
            Service._host.Dispatcher.Observe(TellAsync(bus, reader.ReadObjectPath()));
        }

        private async Task TellAsync(DBusConnection bus, string path)
        {
            try
            {
                Tell(await GeoClue.ReadLocationAsync(bus, path).ConfigureAwait(true));
            }
            catch (DBusException)
            {
                // The next location took this one's place before it was read; the next is told.
            }
        }

        // GeoClue stops a started client when the user turns the location off or takes the app's permission back.
        private void OnChanged(DBusMessage signal)
        {
            if (!_started || !signal.HasSignature("sa{sv}as")) return;
            var reader = signal.GetReader();
            _ = reader.ReadString();
            if (reader.ReadValue("a{sv}").TryGetValue("Active", out var active) && active.WithoutVariants() is { Type: DBusType.Boolean } isActive && !isActive.AsBoolean()) Fail(TakenBack);
        }

        private static uint LevelOf(LocationAccuracy accuracy) => accuracy switch
        {
            LocationAccuracy.City => GeoClue.CityLevel,
            LocationAccuracy.Street => GeoClue.StreetLevel,
            _ => GeoClue.ExactLevel,
        };
    }

    private sealed class PortalSource(LinuxLocation service, LocationAccuracy accuracy, Action<Location> moved, Action<string> failed)
        : Source(service, accuracy, moved, failed)
    {
        private readonly CancellationTokenSource _ended = new();
        private DBusConnection? _bus;
        private string? _session;
        private bool _started;
        private bool _closed;

        public override async Task<PermissionStatus?> StartAsync()
        {
            var bus = Service._host.Bus ?? throw new DBusException(DBusErrors.NoServer, "There is no session bus.");
            _bus = bus;
            // Followed before the session starts: its first location can come before the answer to starting it.
            var updated = new DBusMatchRule { Sender = PortalRequest.PortalName, Path = PortalRequest.PortalPath, Interface = PortalInterfaces.Location, Member = "LocationUpdated" };
            if (!await FollowAsync(bus, updated, OnUpdated).ConfigureAwait(true)) return null;
            if (!await FollowServiceAsync(bus, PortalRequest.PortalName).ConfigureAwait(true)) return null;
            try
            {
                var session = await LocationPortal.CreateSessionAsync(bus, LevelOf(Accuracy), (uint)ILocationService.DistanceFor(Accuracy)).ConfigureAwait(true);
                _session = session;
                if (IsEnded)
                {
                    LocationPortal.CloseSession(bus, session);
                    return null;
                }
                var closed = new DBusMatchRule { Sender = PortalRequest.PortalName, Path = session, Interface = GlobalShortcutsPortal.SessionInterface, Member = "Closed" };
                if (!await FollowAsync(bus, closed, _ => OnClosed()).ConfigureAwait(true)) return null;
                var window = await Service._host.ActiveParentWindow().ConfigureAwait(true);
                if (IsEnded) return null;
                return await LocationPortal.StartAsync(bus, session, window, _ended.Token).ConfigureAwait(true) switch
                {
                    PortalResponseCode.Success => Started() ? PermissionStatus.Granted : null,
                    PortalResponseCode.Cancelled => PermissionStatus.Denied,
                    _ => null,
                };
            }
            catch (DBusException e) when (e.ErrorName is LocationPortal.NotAllowedError or DBusErrors.AccessDenied)
            {
                return PermissionStatus.Denied;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        protected override void End()
        {
            _ended.Cancel();
            if (_bus is { } bus && _session is { } session) LocationPortal.CloseSession(bus, session);
        }

        private bool Started()
        {
            _started = true;
            return !IsEnded && !_closed;
        }

        // The portal closes a session it doesn't start, too, whose answer says why: that is waited for.
        private void OnClosed()
        {
            _closed = true;
            if (_started) Fail("The desktop stopped telling the app where the computer is.");
        }

        private void OnUpdated(DBusMessage signal)
        {
            if (LocationPortal.ReadUpdate(signal) is { } update && update.Session == _session) Tell(update.Position);
        }

        private static uint LevelOf(LocationAccuracy accuracy) => accuracy switch
        {
            LocationAccuracy.City => LocationPortal.CityLevel,
            LocationAccuracy.Street => LocationPortal.StreetLevel,
            _ => LocationPortal.ExactLevel,
        };
    }
}
