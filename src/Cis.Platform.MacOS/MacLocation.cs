using System.Runtime.InteropServices;
using Cis.Interop.ObjC;
using Cis.Threading;

namespace Cis.Platform.MacOS;

/// <summary>
/// Where the Mac is (<see cref="ILocationService"/>), from Core Location: a <c>CLLocationManager</c> for each of the app's
/// starts, whose delegate hears of the locations on the main run loop, and one more that says and asks for the permission.
/// </summary>
/// <remarks>
/// <para>
/// A manager says at once whether the app is allowed (<c>authorizationStatus</c>) and shows nothing; only
/// <see cref="RequestAsync"/> has the system ask. The answer comes as the manager's delegate hears of the change, however
/// long the user takes. The status reads denied where the user turned Location Services off for the whole Mac.
/// </para>
/// <para>
/// A manager that can't tell the location yet, or has no network to find it out by, says so and goes on trying, so the app
/// is told nothing of it; it is told of a failure that lasts: the user took the permission back, or turned Location
/// Services off.
/// </para>
/// </remarks>
internal sealed unsafe class MacLocation(Dispatcher dispatcher) : ILocationService
{
    // CLError.h.
    private const nint LocationUnknown = 0;
    private const nint Denied = 1;
    private const nint Network = 2;

    // CLLocation.h, CLLocationManager.h: kCLLocationAccuracyBest, ...HundredMeters, ...ThreeKilometers, kCLDistanceFilterNone.
    private const double AccuracyBest = -1;
    private const double AccuracyHundredMeters = 100;
    private const double AccuracyThreeKilometers = 3000;
    private const double NoDistanceFilter = -1;

    private static readonly Lazy<ObjCClass> s_delegateClass = new(RegisterDelegate);

    private Manager? _permission;
    private TaskCompletionSource<PermissionStatus>? _asking;

    /// <summary>Whether the app is allowed, as the system says now. On the UI thread; asks nothing.</summary>
    public PermissionStatus Status
    {
        get
        {
            dispatcher.VerifyAccess();
            return Permission.Status;
        }
    }

    // Kept: the system asks for as long as the manager that asked is there.
    private Manager Permission => _permission ??= new Manager(OnPermissionChanged, null, null);

    /// <summary>
    /// Has the system ask the user, once, whether the app may know: the task completes on the UI thread with the answer.
    /// Only for a status not determined, in an app that declares why.
    /// </summary>
    public Task<PermissionStatus> RequestAsync()
    {
        dispatcher.VerifyAccess();
        if (_asking is { } asking) return asking.Task;
        _asking = new TaskCompletionSource<PermissionStatus>();
        var answer = _asking.Task;
        Permission.Ask();
        return answer;
    }

    private void OnPermissionChanged(PermissionStatus status)
    {
        // A manager's delegate hears of the status as the manager is made, too: not an answer while it isn't one.
        if (status == PermissionStatus.NotDetermined || _asking is not { } asking) return;
        _asking = null;
        dispatcher.Post(() => asking.TrySetResult(status));
    }

    /// <inheritdoc/>
    public IDisposable Start(LocationAccuracy accuracy, Action<Location> moved, Action<string> failed)
    {
        ArgumentNullException.ThrowIfNull(moved);
        ArgumentNullException.ThrowIfNull(failed);
        if (Status != PermissionStatus.Granted) throw new PermissionRequiredException(PermissionKind.Location, "The user hasn't let the app know where the Mac is (System Settings > Privacy & Security > Location Services).");
        // The delegate is called in the run loop as the app's own code would be; what the app does there runs as posted work.
        var updates = new Updates(dispatcher, moved, failed);
        updates.Manager = new Manager(
            status =>
            {
                if (status != PermissionStatus.Granted) updates.Fail("The user doesn't let the app know where the Mac is any more.");
            },
            updates.Move, updates.Fail);
        updates.Manager.Start(accuracy);
        return updates;
    }

    /// <summary>The reason a failure lasts, as the user reads it; null for one the system goes on trying after.</summary>
    internal static string? LastingFailure(nint code, string description) => code switch
    {
        LocationUnknown or Network => null,
        Denied => "The user doesn't let the app know where the Mac is any more.",
        _ => description,
    };

    /// <summary>What the system is asked for: how exact (<c>desiredAccuracy</c>) and how far to move first (<c>distanceFilter</c>).</summary>
    internal static (double Accuracy, double Distance) Asked(LocationAccuracy accuracy) => accuracy switch
    {
        LocationAccuracy.City => (AccuracyThreeKilometers, ILocationService.DistanceFor(accuracy)),
        LocationAccuracy.Street => (AccuracyHundredMeters, ILocationService.DistanceFor(accuracy)),
        _ => (AccuracyBest, NoDistanceFilter),
    };

    /// <summary>What a <c>CLLocation</c> says; its altitude counts only where its accuracy isn't negative.</summary>
    internal static Location Read(nint location)
    {
        // CLLocationCoordinate2D is two doubles, latitude first, returned as a CGPoint is.
        var coordinate = Msg.SendPoint(location, Sel.Get("coordinate"));
        var hasAltitude = Msg.SendDouble(location, Sel.Get("verticalAccuracy")) > 0;
        var seconds = Msg.SendDouble(Msg.Send(location, Sel.Get("timestamp")), Sel.Get("timeIntervalSince1970"));
        return new Location(coordinate.X, coordinate.Y, Msg.SendDouble(location, Sel.Get("horizontalAccuracy")),
            hasAltitude ? Msg.SendDouble(location, Sel.Get("altitude")) : null, DateTimeOffset.UnixEpoch.AddSeconds(seconds));
    }

    private sealed class Updates(Dispatcher dispatcher, Action<Location> moved, Action<string> failed) : IDisposable
    {
        private bool _ended;

        public Manager? Manager { get; set; }

        public void Move(Location location) => dispatcher.Post(() =>
        {
            if (!_ended) moved(location);
        });

        public void Fail(string reason) => dispatcher.Post(() =>
        {
            if (_ended) return;
            Dispose();
            failed(reason);
        });

        public void Dispose()
        {
            dispatcher.VerifyAccess();
            if (_ended) return;
            _ended = true;
            Manager?.Dispose();
        }
    }

    /// <summary>A <c>CLLocationManager</c> with its delegate, on the UI thread.</summary>
    private sealed class Manager : IDisposable
    {
        private readonly Action<PermissionStatus> _permissionChanged;
        private readonly Action<Location>? _moved;
        private readonly Action<string>? _failed;
        private readonly nint _manager;
        private readonly nint _delegate;

        public Manager(Action<PermissionStatus> permissionChanged, Action<Location>? moved, Action<string>? failed)
        {
            Frameworks.EnsureCoreLocationLoaded();
            _permissionChanged = permissionChanged;
            _moved = moved;
            _failed = failed;
            _delegate = s_delegateClass.Value.CreateInstance(this);
            _manager = Msg.Send(Msg.Send(ObjCRuntime.GetClass("CLLocationManager"), Sel.Get("alloc")), Sel.Get("init"));
            Msg.SendVoid(_manager, Sel.Get("setDelegate:"), _delegate);
        }

        // CLAuthorizationStatus is a C int: the low half of the register is all it fills.
        public PermissionStatus Status => MacPermissions.StatusOf((int)Msg.Send(_manager, Sel.Get("authorizationStatus")));

        public void Ask() => Msg.SendVoid(_manager, Sel.Get("requestWhenInUseAuthorization"));

        public void Start(LocationAccuracy accuracy)
        {
            var (desired, distance) = Asked(accuracy);
            Msg.SendVoid(_manager, Sel.Get("setDesiredAccuracy:"), desired);
            Msg.SendVoid(_manager, Sel.Get("setDistanceFilter:"), distance);
            Msg.SendVoid(_manager, Sel.Get("startUpdatingLocation"));
        }

        public void OnPermissionChanged() => _permissionChanged(Status);

        public void OnMoved(Location location)
        {
            if (location.IsOnEarth) _moved?.Invoke(location);
        }

        public void OnFailed(nint code, string description)
        {
            if (LastingFailure(code, description) is { } reason) _failed?.Invoke(reason);
        }

        public void Dispose()
        {
            Msg.SendVoid(_manager, Sel.Get("stopUpdatingLocation"));
            Msg.SendVoid(_manager, Sel.Get("setDelegate:"), 0);
            s_delegateClass.Value.ClearPeer(_delegate);
            // A callback of the delegate's may be what ends it: both go once the run loop's pool does.
            _ = Msg.Send(_delegate, Sel.Get("autorelease"));
            _ = Msg.Send(_manager, Sel.Get("autorelease"));
        }
    }

    private static ObjCClass RegisterDelegate()
    {
        Frameworks.EnsureCoreLocationLoaded();
        return new ObjCClassBuilder("CisLocationDelegate", "NSObject")
            .AddProtocol("CLLocationManagerDelegate")
            .AddMethod("locationManager:didUpdateLocations:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&DidUpdate, "v@:@@")
            .AddMethod("locationManager:didFailWithError:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&DidFail, "v@:@@")
            .AddMethod("locationManagerDidChangeAuthorization:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DidChangeAuthorization, "v@:@")
            .Register();
    }

    [UnmanagedCallersOnly]
    private static void DidUpdate(nint self, nint cmd, nint manager, nint locations)
    {
        try
        {
            // The newest is last; there is always one.
            var newest = Msg.Send(locations, Sel.Get("lastObject"));
            if (newest != 0) s_delegateClass.Value.GetPeer<Manager>(self)?.OnMoved(Read(newest));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void DidFail(nint self, nint cmd, nint manager, nint error)
    {
        try
        {
            s_delegateClass.Value.GetPeer<Manager>(self)?.OnFailed(Msg.Send(error, Sel.Get("code")), NSString.ToManaged(Msg.Send(error, Sel.Get("localizedDescription"))));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void DidChangeAuthorization(nint self, nint cmd, nint manager)
    {
        try
        {
            s_delegateClass.Value.GetPeer<Manager>(self)?.OnPermissionChanged();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
