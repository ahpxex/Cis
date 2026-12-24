using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// Where the device is (<see cref="ILocationService"/>), from the Windows Runtime's geolocator
/// (<c>Windows.Devices.Geolocation.Geolocator</c>): one for each of the app's starts, whose handlers hear on threads of the
/// system's and post to the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// Whether the app may know is the capability access manager's to say (<c>AppCapability.CheckAccess</c>, Windows 10 1903
/// on; before, the switches of Settings, as for the camera, <see cref="WinPermissions"/>). It says when the user is yet to
/// be asked, which only <see cref="RequestAccessAsync"/> does.
/// </para>
/// <para>
/// A geolocator that has no position yet goes on trying, and the app is told nothing of it. It is told where the
/// geolocator says that it can't: the user turned the location off, for the app or for all, or the device has no way to
/// tell.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinLocation(Dispatcher dispatcher) : ILocationService
{
    /// <summary>
    /// The app's permission as the capability access manager says; null where this Windows can't (before Windows 10 1903).
    /// Asks nothing, on any thread.
    /// </summary>
    internal static PermissionStatus? ReadAccess()
    {
        IAppCapabilityStatics* statics;
        try
        {
            statics = Toasts.Factory<IAppCapabilityStatics>(Geolocation.AppCapabilityClass, IAppCapabilityStatics.IID);
        }
        catch (WindowsException)
        {
            return null;
        }
        IAppCapability* capability = null;
        try
        {
            using var name = new HString(Geolocation.LocationCapability);
            int status;
            return statics->Create(name.Handle, &capability) >= 0 && capability is not null && capability->CheckAccess(&status) >= 0 ? StatusOf(status) : null;
        }
        finally
        {
            Com.Release(ref capability);
            Com.Release(ref statics);
        }
    }

    /// <summary>The permission an <c>AppCapabilityAccessStatus</c> says. What an administrator turned off reads denied, as the camera's does.</summary>
    internal static PermissionStatus StatusOf(int access) => access switch
    {
        Geolocation.CapabilityAllowed => PermissionStatus.Granted,
        Geolocation.CapabilityUserPromptRequired => PermissionStatus.NotDetermined,
        _ => PermissionStatus.Denied,
    };

    /// <summary>
    /// Has Windows ask the user whether the app may know, on the UI thread: completes there with the permission then.
    /// Where the user was asked before, it answers at once.
    /// </summary>
    internal static Task<PermissionStatus> RequestAccessAsync(Dispatcher dispatcher)
    {
        var answer = new TaskCompletionSource<PermissionStatus>();
        IGeolocatorStatics* statics;
        try
        {
            statics = Toasts.Factory<IGeolocatorStatics>(Geolocation.GeolocatorClass, IGeolocatorStatics.IID);
        }
        catch (WindowsException)
        {
            return Task.FromResult(PermissionStatus.Denied);
        }
        IAsyncOperationOfInt* operation = null;
        try
        {
            if (statics->RequestAccessAsync(&operation) < 0 || operation is null) return Task.FromResult(WinPermissions.Read(PermissionKind.Location));
            var handler = ComObjects.InterfaceOf<IGeolocationAccessCompletedHandler>(new AccessCompletedHandler(status => dispatcher.Post(() => answer.TrySetResult(status))));
            try
            {
                if (operation->PutCompleted(handler) < 0) return Task.FromResult(WinPermissions.Read(PermissionKind.Location));
            }
            finally
            {
                _ = ((IUnknown*)handler)->Release();
            }
        }
        finally
        {
            Com.Release(ref operation);
            Com.Release(ref statics);
        }
        return answer.Task;
    }

    /// <inheritdoc/>
    public IDisposable Start(LocationAccuracy accuracy, Action<Location> moved, Action<string> failed)
    {
        ArgumentNullException.ThrowIfNull(moved);
        ArgumentNullException.ThrowIfNull(failed);
        dispatcher.VerifyAccess();
        if (WinPermissions.Read(PermissionKind.Location) != PermissionStatus.Granted)
            throw new PermissionRequiredException(PermissionKind.Location, "The user hasn't let the app know where the computer is (Settings > Privacy & security > Location).");
        var updates = new Updates(dispatcher, moved, failed);
        updates.Start(accuracy);
        return updates;
    }

    /// <summary>What a <c>PositionStatus</c> that lasts says, as the user reads it; null for one after which a position may come.</summary>
    internal static string? LastingFailure(int status) => status switch
    {
        Geolocation.StatusDisabled => "The user doesn't let the app know where the computer is any more.",
        Geolocation.StatusNotAvailable => "This computer has no way to tell where it is.",
        _ => null,
    };

    /// <summary>The place a coordinate says; null where it says none.</summary>
    internal static Location? Read(IGeocoordinate* coordinate)
    {
        double latitude, longitude, accuracy;
        long time;
        if (coordinate->GetLatitude(&latitude) < 0 || coordinate->GetLongitude(&longitude) < 0 || coordinate->GetAccuracy(&accuracy) < 0 || coordinate->GetTimestamp(&time) < 0) return null;
        double? altitude = null;
        IReferenceOfDouble* boxed = null;
        if (coordinate->GetAltitude(&boxed) >= 0 && boxed is not null)
        {
            double meters;
            if (boxed->GetValue(&meters) >= 0 && double.IsFinite(meters)) altitude = meters;
            Com.Release(ref boxed);
        }
        var location = new Location(latitude, longitude, accuracy, altitude, time > 0 ? new DateTimeOffset(DateTime.FromFileTimeUtc(time)) : DateTimeOffset.UtcNow);
        return location.IsOnEarth ? location : null;
    }

    /// <summary>A geolocator telling the app, until disposed or it fails.</summary>
    private sealed class Updates(Dispatcher dispatcher, Action<Location> moved, Action<string> failed) : IDisposable
    {
        private IGeolocator* _geolocator;
        private long _positions;
        private long _statuses;
        private bool _ended;

        public void Start(LocationAccuracy accuracy)
        {
            _geolocator = (IGeolocator*)Combase.Activate(Geolocation.GeolocatorClass, IGeolocator.IID);
            if (_geolocator is null)
            {
                Fail("This Windows has no location service.");
                return;
            }
            var hr = _geolocator->PutDesiredAccuracy(accuracy == LocationAccuracy.Best ? Geolocation.AccuracyHigh : Geolocation.AccuracyDefault);
            // A geolocator tells of positions only with a threshold or an interval: a meter for every one of them.
            if (hr >= 0) hr = _geolocator->PutMovementThreshold(Math.Max(1, ILocationService.DistanceFor(accuracy)));
            var statuses = ComObjects.InterfaceOf<IGeolocatorStatusHandler>(new StatusHandler(this));
            var positions = ComObjects.InterfaceOf<IGeolocatorPositionHandler>(new PositionHandler(this));
            try
            {
                long token = 0;
                if (hr >= 0) hr = _geolocator->AddStatusChanged(statuses, &token);
                if (hr >= 0)
                {
                    _statuses = token;
                    hr = _geolocator->AddPositionChanged(positions, &token);
                }
                if (hr >= 0) _positions = token;
            }
            finally
            {
                _ = ((IUnknown*)statuses)->Release();
                _ = ((IUnknown*)positions)->Release();
            }
            if (hr < 0) Fail($"The location service failed: {Marshal.GetPInvokeErrorMessage(hr)}");
        }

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
            if (_geolocator is null) return;
            if (_positions != 0) _ = _geolocator->RemovePositionChanged(_positions);
            if (_statuses != 0) _ = _geolocator->RemoveStatusChanged(_statuses);
            Com.Release(ref _geolocator);
        }
    }

    // The handlers are called on the system's threads, any time until removed and a moment after.

    [GeneratedComClass]
    private sealed partial class PositionHandler(Updates updates) : IGeolocatorPositionHandler, IAgileObject
    {
        public int Invoke(void* sender, IPositionChangedEventArgs* args)
        {
            IGeoposition* position = null;
            IGeocoordinate* coordinate = null;
            if (args->GetPosition(&position) >= 0 && position is not null && position->GetCoordinate(&coordinate) >= 0 && coordinate is not null && Read(coordinate) is { } location) updates.Move(location);
            Com.Release(ref coordinate);
            Com.Release(ref position);
            return Ole32.NOERROR;
        }
    }

    [GeneratedComClass]
    private sealed partial class StatusHandler(Updates updates) : IGeolocatorStatusHandler, IAgileObject
    {
        public int Invoke(void* sender, IStatusChangedEventArgs* args)
        {
            int status;
            if (args->GetStatus(&status) >= 0 && LastingFailure(status) is { } reason) updates.Fail(reason);
            return Ole32.NOERROR;
        }
    }

    [GeneratedComClass]
    private sealed partial class AccessCompletedHandler(Action<PermissionStatus> answered) : IGeolocationAccessCompletedHandler, IAgileObject
    {
        public int Invoke(IAsyncOperationOfInt* operation, int status)
        {
            var access = Geolocation.AccessUnspecified;
            answered(operation->GetResults(&access) < 0 || access == Geolocation.AccessUnspecified ? WinPermissions.Read(PermissionKind.Location)
                : access == Geolocation.AccessAllowed ? PermissionStatus.Granted
                : PermissionStatus.Denied);
            return Ole32.NOERROR;
        }
    }
}

/// <summary>A geolocator has a new position (<c>TypedEventHandler&lt;Geolocator, PositionChangedEventArgs&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("df3c6164-4e7b-5e8e-9a7e-13da059dec1e")]
internal unsafe partial interface IGeolocatorPositionHandler
{
    [PreserveSig]
    int Invoke(void* sender, IPositionChangedEventArgs* args);
}

/// <summary>Whether a geolocator can tell changed (<c>TypedEventHandler&lt;Geolocator, StatusChangedEventArgs&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("97fcf582-de6b-5cd3-9690-e2ecbb66da4d")]
internal unsafe partial interface IGeolocatorStatusHandler
{
    [PreserveSig]
    int Invoke(void* sender, IStatusChangedEventArgs* args);
}

/// <summary>The user said whether the app may know where the device is (<c>AsyncOperationCompletedHandler&lt;GeolocationAccessStatus&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("f3524c93-e5c7-5b88-bedb-d3e637cff271")]
internal unsafe partial interface IGeolocationAccessCompletedHandler
{
    [PreserveSig]
    int Invoke(IAsyncOperationOfInt* operation, int status);
}
