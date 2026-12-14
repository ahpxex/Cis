namespace Cis.Platform;

/// <summary>What the system lets an app use only once the user allows it (<see cref="IPermissions"/>).</summary>
public enum PermissionKind
{
    /// <summary>The cameras. The app declares why it uses them (on macOS <c>NSCameraUsageDescription</c>, <c>CisUsageDescription</c>).</summary>
    Camera,

    /// <summary>The microphones. The app declares why it uses them (on macOS <c>NSMicrophoneUsageDescription</c>).</summary>
    Microphone,

    /// <summary>
    /// Recording what other apps show on the screens. On macOS the system doesn't say whether the user was asked: not
    /// granted reads <see cref="PermissionStatus.NotDetermined"/>, a request asks only the first time, and the user
    /// grants it in System Settings (<see cref="IPermissions.OpenSettings"/>), where it takes effect once the app runs
    /// again.
    /// </summary>
    ScreenRecording,

    /// <summary>
    /// Controlling the computer through the accessibility interfaces (reading and driving other apps' windows). As with
    /// <see cref="ScreenRecording"/>, not granted reads <see cref="PermissionStatus.NotDetermined"/>, and a request
    /// shows the system's prompt, which leads the user to System Settings to grant it.
    /// </summary>
    Accessibility,
}

/// <summary>Whether the app may use what a <see cref="PermissionKind"/> covers.</summary>
public enum PermissionStatus
{
    /// <summary>The user hasn't said (or the system can't tell, see <see cref="PermissionKind"/>): a request asks.</summary>
    NotDetermined,

    /// <summary>The user allowed it.</summary>
    Granted,

    /// <summary>The user refused; only the user, in the system's settings, can allow it now.</summary>
    Denied,

    /// <summary>Not the user's to allow: a policy on the device (management, parental controls) keeps the app from it.</summary>
    Restricted,
}

/// <summary>
/// The system's permissions for what the user must allow (<see cref="IPlatform.Permissions"/>): whether the app has
/// each, asking the user, and the system's settings where the user changes them.
/// </summary>
public interface IPermissions
{
    /// <summary>Whether the app may use what <paramref name="permission"/> covers, as the system says now. Asks nothing.</summary>
    PermissionStatus Status(PermissionKind permission);

    /// <summary>
    /// Asks the user for <paramref name="permission"/> when they haven't said, as the system's prompt; completes on the
    /// UI thread with the status then (at once, without asking, when they have said).
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The app doesn't declare why it uses the camera or microphone, which the system requires before it asks (macOS ends
    /// an app that asks without).
    /// </exception>
    Task<PermissionStatus> RequestAsync(PermissionKind permission);

    /// <summary>Opens the system's settings where the user allows or refuses <paramref name="permission"/> for the app.</summary>
    void OpenSettings(PermissionKind permission);
}

/// <summary>
/// The user hasn't allowed the app what a call needs (<see cref="Permission"/>): the app asks with
/// <see cref="IPermissions.RequestAsync"/>, or leads the user to the system's settings (<see cref="IPermissions.OpenSettings"/>).
/// </summary>
public sealed class PermissionRequiredException(PermissionKind permission, string message) : UnauthorizedAccessException(message)
{
    /// <summary>The permission the call needs.</summary>
    public PermissionKind Permission { get; } = permission;
}

/// <summary>The biometric sensor the user can authenticate with (<see cref="IUserAuthentication.Biometry"/>).</summary>
public enum Biometry
{
    /// <summary>None, or none the user has enrolled in: the device's password only.</summary>
    None,

    /// <summary>A fingerprint, with Touch ID.</summary>
    TouchId,

    /// <summary>A face, with Face ID.</summary>
    FaceId,

    /// <summary>An iris, with Optic ID.</summary>
    OpticId,
}

/// <summary>How asking the user to authenticate went (<see cref="IUserAuthentication.AuthenticateAsync"/>).</summary>
public enum AuthenticationResult
{
    /// <summary>The user is who the device's owner is.</summary>
    Succeeded,

    /// <summary>The user, the system or the app ended it before the user authenticated.</summary>
    Cancelled,

    /// <summary>The user didn't authenticate: the fingerprint or the password wasn't theirs.</summary>
    Failed,

    /// <summary>
    /// It can't be asked: no password is set, no biometry is enrolled (when only biometry would do), it's locked after
    /// too many failures, or nobody is there to answer.
    /// </summary>
    Unavailable,
}

/// <summary>
/// Asking the user to prove they are the device's owner before the app does something sensitive (<see cref="IPlatform.UserAuthentication"/>):
/// with the biometric sensor (Touch ID) or the device's password, in the system's own prompt, which names the reason.
/// </summary>
public interface IUserAuthentication
{
    /// <summary>The biometry the user can authenticate with now; <see cref="Biometry.None"/> for the password only.</summary>
    Biometry Biometry { get; }

    /// <summary>Whether the user can be asked at all: the device has a password (or biometry) set.</summary>
    bool CanAuthenticate { get; }

    /// <summary>
    /// Asks the user to authenticate, the prompt saying <paramref name="reason"/> (completing "… wants to"); completes on
    /// the UI thread.
    /// </summary>
    /// <param name="reason">Why, as the prompt shows it: "unlock your journal".</param>
    /// <param name="biometricsOnly">Whether only the biometric sensor will do (no password instead).</param>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty.</exception>
    Task<AuthenticationResult> AuthenticateAsync(string reason, bool biometricsOnly = false);
}
