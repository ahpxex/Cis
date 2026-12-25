using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

// The permissions the user grants the app (IPlatform.Permissions), capturing the screen they allow
// (IPlatform.ScreenCapture) and asking the user to authenticate (IPlatform.UserAuthentication).
public partial class Application
{
    private readonly Signal<Biometry> _biometry = new(Biometry.None);
    private readonly Signal<bool> _canAuthenticateUser = new(false);

    /// <summary>The permissions the user grants the app: the camera, microphone, screen recording, accessibility, the location.</summary>
    public PermissionCenter Permissions { get; }

    /// <summary>
    /// Captures what the screen shows: images of displays and windows, and recordings whose latest frame a window shows.
    /// Needs <see cref="PermissionKind.ScreenRecording"/>, which it never asks for itself.
    /// </summary>
    public ScreenCaptureCenter ScreenCapture { get; }

    /// <summary>
    /// The human interface devices the app can speak to itself: macro pads, foot switches, scales, lamps. Not keyboards,
    /// pointers and security keys, which no app opens.
    /// </summary>
    public HidCenter Hid { get; }

    /// <summary>
    /// The biometric sensor the user can authenticate with (<see cref="AuthenticateUserAsync"/>): Touch ID on a Mac
    /// that has it and a finger enrolled, a face or fingerprint the user set up Windows Hello with on Windows, a
    /// fingerprint enrolled with fprintd that polkit's PAM stack verifies on Linux; <see cref="Platform.Biometry.None"/>
    /// before launch, where only the device's password (Windows Hello PIN) will do, where the platform can't ask, and
    /// until the platform read it (which it may do after the launch). Tracked: it changes as the user sets biometry up
    /// or removes it (<see cref="SystemEvent.UserAuthenticationChanged"/>).
    /// </summary>
    public Biometry Biometry => _biometry.Value;

    /// <summary>
    /// Whether the user can be asked to authenticate here: the device has a password or biometry; false before launch
    /// and until the platform read it (which it may do after the launch). Tracked, as <see cref="Biometry"/> is.
    /// </summary>
    public bool CanAuthenticateUser => _canAuthenticateUser.Value;

    /// <summary>
    /// Asks the user to prove they are the device's owner, in the system's prompt saying <paramref name="reason"/>
    /// (completing "… wants to": "reset all settings"), with Touch ID or the device's password (Windows Hello and its
    /// PIN on Windows; on Linux polkit's dialog and the user's password, the reason declared with the app as a
    /// <c>CisAuthenticationReason</c>, which its package installs), or the biometry only (<paramref name="biometricsOnly"/>;
    /// unavailable on Windows and Linux, whose prompts offer the PIN or password regardless). Completes on the UI
    /// thread; unavailable where the user can't be asked.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty.</exception>
    public Task<AuthenticationResult> AuthenticateUserAsync(string reason, bool biometricsOnly = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        return _platform?.UserAuthentication is { } authentication
            ? authentication.AuthenticateAsync(reason, biometricsOnly)
            : Task.FromResult(AuthenticationResult.Unavailable);
    }

    /// <summary>Reads what the platform says of authenticating the user, as it launches and as it says that changed.</summary>
    private void ReadUserAuthentication(IPlatform platform)
    {
        var authentication = platform.UserAuthentication;
        _canAuthenticateUser.Value = authentication?.CanAuthenticate ?? false;
        _biometry.Value = authentication?.Biometry ?? Biometry.None;
    }
}
