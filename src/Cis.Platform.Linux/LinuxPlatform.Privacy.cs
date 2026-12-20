namespace Cis.Platform.Linux;

/// <summary>What the user allows the app (<see cref="LinuxPermissions"/>).</summary>
public sealed partial class LinuxPlatform
{
    private LinuxPermissions? _permissions;

    /// <summary>The permissions, which the media and the screen capture read too.</summary>
    internal LinuxPermissions PermissionModel => _permissions ??= new LinuxPermissions(Desktop, LinuxSandbox.AppId);

    /// <inheritdoc/>
    /// <remarks>
    /// As Linux's desktops keep them (<see cref="LinuxPermissions"/>): nothing is asked of an app outside a sandbox, and
    /// in one only the camera, through the desktop portal.
    /// </remarks>
    public IPermissions? Permissions
    {
        get
        {
            Dispatcher.VerifyAccess();
            return PermissionModel;
        }
    }
}
