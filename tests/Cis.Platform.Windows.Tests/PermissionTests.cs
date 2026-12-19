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

    private static string? Value(RegistryKey hive, string path)
    {
        using var key = hive.OpenSubKey(path);
        return key?.GetValue("Value") as string;
    }
}
