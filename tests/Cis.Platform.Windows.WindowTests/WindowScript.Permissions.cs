using Cis.Interop.Windows;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Permissions and Windows Hello through the platform: each permission reads as the consent store says, never
/// undetermined, and a request answers at once with it, asking nothing; screen recording and accessibility are granted.
/// Windows Hello can ask as its verifier says; biometry only is unavailable at once, as its prompt offers the PIN
/// regardless; where it isn't set up (the VM has no PIN) asking is unavailable at once, with no prompt. Where it is set up
/// the prompt isn't shown: it waits for the user.
/// </summary>
internal sealed partial class WindowScript
{
    private void PermissionsAndHello()
    {
        Step("permissions and Windows Hello");
        if (_platform!.Permissions is not { } permissions)
        {
            Check(false, "Windows has permissions");
            return;
        }
        foreach (var kind in Enum.GetValues<PermissionKind>())
        {
            var status = permissions.Status(kind);
            Check(status == WinPermissions.Read(kind) && status != PermissionStatus.NotDetermined, $"{kind} reads as the consent store says, never undetermined: {status}");
            var request = permissions.RequestAsync(kind);
            Check(request.IsCompletedSuccessfully && request.Result == status, $"and a request answers at once with it: {request.Status}");
        }
        Check(permissions.Status(PermissionKind.ScreenRecording) == PermissionStatus.Granted && permissions.Status(PermissionKind.Accessibility) == PermissionStatus.Granted, "screen recording and accessibility are every desktop app's");
        if (_platform.UserAuthentication is not { } hello)
        {
            Check(false, "Windows has Windows Hello");
            return;
        }
        var availability = WinUserAuthentication.ReadAvailability();
        Check(availability is not null && hello.CanAuthenticate == (availability == UserConsent.Available), $"it can ask as its verifier says: {availability}");
        var biometryOnly = hello.AuthenticateAsync("check the window tests", biometricsOnly: true);
        Check(biometryOnly.IsCompletedSuccessfully && biometryOnly.Result == AuthenticationResult.Unavailable, $"biometry only is unavailable at once, as the prompt offers the PIN regardless: {biometryOnly.Status}");
        if (hello.CanAuthenticate)
        {
            NotChecked("Windows Hello's prompt: it is set up here, and its prompt waits for the user");
            return;
        }
        Check(hello.Biometry == Biometry.None, $"not set up, there is no biometry to offer: {hello.Biometry}");
        var asked = hello.AuthenticateAsync("check the window tests");
        Check(asked.IsCompletedSuccessfully && asked.Result == AuthenticationResult.Unavailable, $"and asking is unavailable at once, with no prompt: {asked.Status}");
    }
}
