using Microsoft.Win32;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The privacy permissions as Windows keeps them for desktop apps: the switches' values make the status, and the status
/// read agrees with the consent store as it is on this machine (the switches themselves are the user's, never changed
/// here).
/// </summary>
public sealed class PermissionTests
{
    [Fact]
    public void Any_switch_off_denies_and_unset_switches_allow()
    {
        Assert.Equal(PermissionStatus.Granted, WinPermissions.StatusOf(null, null, null));
        Assert.Equal(PermissionStatus.Granted, WinPermissions.StatusOf("Allow", "Allow", "Allow"));
        Assert.Equal(PermissionStatus.Denied, WinPermissions.StatusOf("Deny", "Allow", "Allow"));
        Assert.Equal(PermissionStatus.Denied, WinPermissions.StatusOf(null, "Deny", null));
        Assert.Equal(PermissionStatus.Denied, WinPermissions.StatusOf("Allow", null, "deny"));
        Assert.Equal(PermissionStatus.Granted, WinPermissions.StatusOf("Prompt", "", null));
    }

    [Fact]
    public void The_camera_and_microphone_read_the_consent_store_and_the_rest_are_every_desktop_apps()
    {
        foreach (var permission in new[] { PermissionKind.Camera, PermissionKind.Microphone })
        {
            var capability = WinPermissions.Capability(permission);
            var store = $@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{capability}";
            var expected = WinPermissions.StatusOf(Value(Registry.LocalMachine, store), Value(Registry.CurrentUser, store), Value(Registry.CurrentUser, store + @"\NonPackaged"));
            Assert.Equal(expected, WinPermissions.Read(permission));
            Assert.StartsWith("ms-settings:privacy-", WinPermissions.SettingsPage(permission).OriginalString, StringComparison.Ordinal);
        }
        Assert.Equal(PermissionStatus.Granted, WinPermissions.Read(PermissionKind.ScreenRecording));
        Assert.Equal(PermissionStatus.Granted, WinPermissions.Read(PermissionKind.Accessibility));
        Assert.Throws<ArgumentOutOfRangeException>(() => WinPermissions.SettingsPage(PermissionKind.Accessibility));
    }

    [Fact]
    public void Where_the_device_is_is_the_capability_managers_to_say_and_only_a_user_not_asked_can_be()
    {
        // AppCapabilityAccessStatus: denied by the system, not declared, denied by the user, to be asked, allowed.
        Assert.Equal(PermissionStatus.Denied, WinLocation.StatusOf(0));
        Assert.Equal(PermissionStatus.Denied, WinLocation.StatusOf(1));
        Assert.Equal(PermissionStatus.Denied, WinLocation.StatusOf(2));
        Assert.Equal(PermissionStatus.NotDetermined, WinLocation.StatusOf(3));
        Assert.Equal(PermissionStatus.Granted, WinLocation.StatusOf(4));
        Assert.Equal("ms-settings:privacy-location", WinPermissions.SettingsPage(PermissionKind.Location).OriginalString);

        // The machine's own, read and never asked for: the manager answers a desktop app as it does one in a package.
        var access = WinLocation.ReadAccess();
        Assert.NotNull(access);
        Assert.Equal(access, WinPermissions.Read(PermissionKind.Location));
        TestContext.Current.SendDiagnosticMessage($"The location reads {access}.");
    }

    [Fact]
    public void Only_a_geolocator_that_says_it_cant_tell_fails()
    {
        // PositionStatus: ready, initializing, no data, disabled, not initialized, not available.
        foreach (var going in new[] { 0, 1, 2, 4 }) Assert.Null(WinLocation.LastingFailure(going));
        Assert.Contains("doesn't let the app know", WinLocation.LastingFailure(3), StringComparison.Ordinal);
        Assert.Contains("no way to tell", WinLocation.LastingFailure(5), StringComparison.Ordinal);
    }

    private static string? Value(RegistryKey hive, string path)
    {
        using var key = hive.OpenSubKey(path);
        return key?.GetValue("Value") as string;
    }
}
