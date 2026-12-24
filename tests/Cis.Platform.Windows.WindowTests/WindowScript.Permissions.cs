using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Permissions and Windows Hello through the platform: each permission reads as the consent store says, never
/// undetermined, and a request answers at once with it, asking nothing; screen recording and accessibility are granted.
/// The location is the one Windows does ask about, for a desktop app too, so it is read here and never requested.
/// Windows Hello was read off the UI thread as the platform started (the launch doesn't wait for it), and once read it
/// can ask as its verifier says; a group policy broadcast reads it again; biometry only is unavailable at
/// once, as its prompt offers the PIN regardless; where it isn't set up (the VM has no PIN) asking reads again and answers
/// unavailable, with no prompt. Where it is set up the prompt isn't shown: it waits for the user.
/// </summary>
internal sealed partial class WindowScript
{
    /// <summary>How long the first read of Windows Hello may take: its service starts on demand, slowly on a cold machine.</summary>
    private static readonly TimeSpan s_helloPatience = TimeSpan.FromSeconds(60);

    private async Task PermissionsAndHello()
    {
        Step("permissions and Windows Hello");
        if (_platform!.Permissions is not { } permissions)
        {
            Check(false, "Windows has permissions");
            return;
        }
        foreach (var kind in Enum.GetValues<PermissionKind>().Where(k => k != PermissionKind.Location))
        {
            var status = permissions.Status(kind);
            Check(status == WinPermissions.Read(kind) && status != PermissionStatus.NotDetermined, $"{kind} reads as the consent store says, never undetermined: {status}");
            var request = permissions.RequestAsync(kind);
            Check(request.IsCompletedSuccessfully && request.Result == status, $"and a request answers at once with it: {request.Status}");
        }
        // Read only: a request would show Windows' prompt over the desktop, and its answer is the whole computer's.
        Check(permissions.Status(PermissionKind.Location) == WinPermissions.Read(PermissionKind.Location), $"the location reads as Windows says, asking nothing: {permissions.Status(PermissionKind.Location)}");
        Check(permissions.Status(PermissionKind.ScreenRecording) == PermissionStatus.Granted && permissions.Status(PermissionKind.Accessibility) == PermissionStatus.Granted, "screen recording and accessibility are every desktop app's");
        if (_platform.UserAuthentication is not WinUserAuthentication hello)
        {
            Check(false, "Windows has Windows Hello");
            return;
        }
        // Read off the UI thread as the run started, which the launch didn't wait for; the read waits for Windows Hello's
        // service however long it takes to start (seconds on a cold CI machine).
        await Until(() => hello.Started.IsCompleted, s_helloPatience);
        Check(hello.Started.IsCompletedSuccessfully, $"Windows Hello was read as the run started: {hello.Started.Status}");
        var availability = await WinUserAuthentication.ReadAvailabilityAsync().WaitAsync(s_helloPatience);
        Check(availability is not null && hello.CanAuthenticate == (availability == UserConsent.Available), $"it can ask as its verifier says: {availability}");

        var reads = hello.Reads;
        SettingChanged("Policy");
        await Until(() => hello.Reads > reads);
        Check(hello.Reads > reads, $"a group policy broadcast reads it again: {hello.Reads} reads, {reads} before");

        var biometryOnly = hello.AuthenticateAsync("check the window tests", biometricsOnly: true);
        Check(biometryOnly.IsCompletedSuccessfully && biometryOnly.Result == AuthenticationResult.Unavailable, $"biometry only is unavailable at once, as the prompt offers the PIN regardless: {biometryOnly.Status}");
        if (hello.CanAuthenticate)
        {
            NotChecked("Windows Hello's prompt: it is set up here, and its prompt waits for the user");
            return;
        }
        Check(hello.Biometry == Biometry.None, $"not set up, there is no biometry to offer: {hello.Biometry}");
        reads = hello.Reads;
        var asked = hello.AuthenticateAsync("check the window tests");
        await Until(() => asked.IsCompleted, WinUserAuthentication.AskPatience + s_patience);
        Check(asked.IsCompletedSuccessfully && asked.Result == AuthenticationResult.Unavailable, $"and asking answers unavailable, with no prompt: {asked.Status}");
        Check(hello.Reads > reads, $"after reading again first: {hello.Reads} reads, {reads} before");
    }

    /// <summary>Sends the hidden window the broadcast Windows sends when the setting named <paramref name="area"/> changed.</summary>
    private unsafe void SettingChanged(string area)
    {
        fixed (char* name = area)
        {
            _ = SendMessageW(((WinPlatform)_platform!).HiddenWindow, WM_SETTINGCHANGE, 0, (nint)name);
        }
    }
}
