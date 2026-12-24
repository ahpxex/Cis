using Microsoft.Win32;

namespace Cis.Platform.Windows;

/// <summary>
/// The privacy permissions (<see cref="IPermissions"/>), as Windows keeps them for desktop apps: the camera and
/// microphone switches of Settings' Privacy &amp; security, read from the capability access manager's consent store; the
/// location's, which the manager itself says (<see cref="WinLocation"/>); screen recording and accessibility, which
/// Windows lets every desktop app use.
/// </summary>
/// <remarks>
/// <para>
/// Windows asks a desktop app's user nothing but where the device is (see below): a desktop app (one not in a package)
/// may use the camera unless one of three switches is off, the device's (Camera access, which an administrator turns off for every user), the user's (Let apps
/// access your camera) and the one for desktop apps (Let desktop apps access your camera). Each is a <c>Value</c> of
/// <c>Allow</c> or <c>Deny</c> under <c>CapabilityAccessManager\ConsentStore\webcam</c> (the device's in the machine's
/// hive, the others in the user's, the desktop apps' in its <c>NonPackaged</c> key); one missing allows, as Settings shows
/// it. Any off reads <see cref="PermissionStatus.Denied"/>: the user (an administrator, for the device's) turns it on
/// again in Settings. A status is never <see cref="PermissionStatus.NotDetermined"/>, and a request answers it at once,
/// asking nothing.
/// </para>
/// <para>
/// The location has the same switches and, from Windows 11 24H2 on, one for each desktop app, which the user is asked
/// about the first time the app requests it: not determined until then.
/// </para>
/// <para>
/// Capturing the screen (Windows.Graphics.Capture, which draws a border around what is captured) and the accessibility
/// interfaces (UI Automation) are a desktop app's without asking: both read <see cref="PermissionStatus.Granted"/>, and
/// there is no setting for <see cref="OpenSettings"/> to open.
/// </para>
/// </remarks>
internal sealed class WinPermissions(WinPlatform platform) : IPermissions
{
    private const string ConsentStore = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";

    /// <inheritdoc/>
    public PermissionStatus Status(PermissionKind permission) => Read(permission);

    /// <summary>The status of <paramref name="permission"/> as the consent store says now; asks nothing, on any thread.</summary>
    internal static PermissionStatus Read(PermissionKind permission)
    {
        if (permission is PermissionKind.ScreenRecording or PermissionKind.Accessibility) return PermissionStatus.Granted;
        if (permission == PermissionKind.Location && WinLocation.ReadAccess() is { } access) return access;
        var capability = Capability(permission);
        return StatusOf(
            ValueOf(Registry.LocalMachine, $@"{ConsentStore}\{capability}"),
            ValueOf(Registry.CurrentUser, $@"{ConsentStore}\{capability}"),
            ValueOf(Registry.CurrentUser, $@"{ConsentStore}\{capability}\NonPackaged"));
    }

    /// <summary>
    /// The status the device's, the user's and the desktop apps' switches (each <c>Allow</c>, <c>Deny</c>, or null where
    /// unset) make: denied where any is <c>Deny</c>.
    /// </summary>
    internal static PermissionStatus StatusOf(string? device, string? user, string? desktopApps) =>
        IsDenied(device) || IsDenied(user) || IsDenied(desktopApps) ? PermissionStatus.Denied : PermissionStatus.Granted;

    /// <inheritdoc/>
    /// <remarks>
    /// Windows asks a desktop app's user for the location only, and only where it says they weren't asked; for the rest it
    /// is the status as it is.
    /// </remarks>
    public Task<PermissionStatus> RequestAsync(PermissionKind permission)
    {
        platform.Dispatcher.VerifyAccess();
        var status = Read(permission);
        return permission == PermissionKind.Location && status == PermissionStatus.NotDetermined ? WinLocation.RequestAccessAsync(platform.Dispatcher) : Task.FromResult(status);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Settings' Privacy &amp; security page for the camera, the microphone or the location
    /// (<c>ms-settings:privacy-webcam</c>, <c>ms-settings:privacy-microphone</c>, <c>ms-settings:privacy-location</c>);
    /// nothing for screen recording and accessibility, which have none.
    /// </remarks>
    public void OpenSettings(PermissionKind permission)
    {
        platform.Dispatcher.VerifyAccess();
        if (permission is PermissionKind.ScreenRecording or PermissionKind.Accessibility) return;
        _ = WinShell.OpenUrl(SettingsPage(permission));
    }

    /// <summary>The Settings page for the camera, the microphone or the location.</summary>
    internal static Uri SettingsPage(PermissionKind permission) => permission switch
    {
        PermissionKind.Camera => new Uri("ms-settings:privacy-webcam"),
        PermissionKind.Microphone => new Uri("ms-settings:privacy-microphone"),
        PermissionKind.Location => new Uri("ms-settings:privacy-location"),
        _ => throw new ArgumentOutOfRangeException(nameof(permission), permission, "Windows has no setting for it."),
    };

    /// <summary>The consent store's name for the camera, the microphone or the location.</summary>
    internal static string Capability(PermissionKind permission) => permission switch
    {
        PermissionKind.Camera => "webcam",
        PermissionKind.Microphone => "microphone",
        PermissionKind.Location => "location",
        _ => throw new ArgumentOutOfRangeException(nameof(permission), permission, "Not a permission Windows keeps."),
    };

    private static bool IsDenied(string? value) => string.Equals(value, "Deny", StringComparison.OrdinalIgnoreCase);

    // The key's Value, null where the key or value is missing, isn't a string, or can't be read (a missing switch allows).
    private static string? ValueOf(RegistryKey hive, string path)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            return key?.GetValue("Value") as string;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
