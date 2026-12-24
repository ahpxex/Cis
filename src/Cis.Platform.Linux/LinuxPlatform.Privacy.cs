using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>What the user allows the app (<see cref="LinuxPermissions"/>), and where the computer is (<see cref="LinuxLocation"/>).</summary>
public sealed partial class LinuxPlatform
{
    private LinuxPermissions? _permissions;
    private LinuxLocation? _location;
    private bool _hasGeoClue;

    /// <summary>The permissions, which the media and the screen capture read too.</summary>
    internal LinuxPermissions PermissionModel => _permissions ??= new LinuxPermissions(Desktop, LinuxSandbox.AppId, () => LocationModel);

    /// <inheritdoc/>
    /// <remarks>
    /// As Linux's desktops keep them (<see cref="LinuxPermissions"/>): outside a sandbox the user is asked only
    /// for the location, in one for the camera too, through the desktop portal. Null before the run.
    /// </remarks>
    public IPermissions? Permissions
    {
        get
        {
            if (_dispatcher is null) return null;
            _dispatcher.VerifyAccess();
            return PermissionModel;
        }
    }

    /// <summary>
    /// What tells where the computer is; null where nothing can: in a sandbox whose portal has no Location, elsewhere
    /// without GeoClue on the system bus (<see cref="FindGeoClueAsync"/>), and once the run ends.
    /// </summary>
    private LinuxLocation? LocationModel
    {
        get
        {
            var isThere = LinuxSandbox.IsSandboxed ? KnownServices.Location is not null : _hasGeoClue;
            return isThere && !_stopping ? _location ??= new LinuxLocation(Desktop, SystemBusAsync, LinuxSandbox.AppId, LinuxApp.Id) : null;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// From GeoClue, or a sandbox's portal, as found when the run started (<see cref="LinuxLocation"/>); null where the
    /// desktop has neither, and before the launch.
    /// </remarks>
    public ILocationService? Location
    {
        get
        {
            _dispatcher?.VerifyAccess();
            return LocationModel;
        }
    }

    /// <summary>Whether GeoClue is on the system bus, running or startable; read as the bus connects, outside a sandbox (in one the portal is asked).</summary>
    private async Task FindGeoClueAsync(DBusConnection bus)
    {
        if (LinuxSandbox.IsSandboxed) return;
        try
        {
            _hasGeoClue = Array.IndexOf(await FreedesktopNames.ListActivatableNamesAsync(bus).ConfigureAwait(true), GeoClue.Name) >= 0
                || await bus.NameHasOwnerAsync(GeoClue.Name).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            if (!_stopping) Log("The system bus's services can't be listed, so the location is unknown", e);
        }
    }
}
