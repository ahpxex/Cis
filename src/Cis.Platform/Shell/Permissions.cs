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

    /// <summary>
    /// Where the device is (<see cref="ILocationService"/>). The app declares why it uses it (on macOS
    /// <c>NSLocationWhenInUseUsageDescription</c>, <c>CisUsageDescription</c>'s <c>Location</c>). It reads denied too
    /// where the user turned the system's location service off for every app.
    /// </summary>
    Location,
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
/// <remarks>
/// Windows asks a desktop app's user nothing: the camera and microphone are granted unless the user (or an administrator,
/// for the whole device) turned them off in Settings, which reads denied, never undetermined, and a request answers at
/// once; screen recording and accessibility are every desktop app's, granted. Only for where the device is does it ask
/// (Windows 11 24H2 on), as the other systems do.
/// </remarks>
public interface IPermissions
{
    /// <summary>Whether the app may use what <paramref name="permission"/> covers, as the system says now. Asks nothing.</summary>
    PermissionStatus Status(PermissionKind permission);

    /// <summary>
    /// Asks the user for <paramref name="permission"/> when they haven't said, as the system's prompt; completes on the
    /// UI thread with the status then (at once, without asking, when they have said).
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The app doesn't declare why it uses the camera, the microphone or the location, which the system requires before it
    /// asks (macOS ends an app that asks for the first two without, and never shows the prompt for the third).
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

    /// <summary>A face, with Windows Hello (whose prompt offers the user's Windows Hello PIN beside it).</summary>
    WindowsHelloFace,

    /// <summary>A fingerprint, with Windows Hello (whose prompt offers the user's Windows Hello PIN beside it).</summary>
    WindowsHelloFingerprint,

    /// <summary>
    /// A fingerprint, with a reader of the system's that has no name of its own: on Linux fprintd's, which the
    /// authentication agent's dialog offers beside the user's password.
    /// </summary>
    Fingerprint,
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
/// with the biometric sensor (Touch ID; Windows Hello's face or fingerprint; a fingerprint reader on Linux) or the
/// device's password (the Windows Hello PIN; on Linux the user's own), in the system's own prompt, which names the reason.
/// </summary>
/// <remarks>
/// The properties answer at once on the UI thread with what the platform last read, which it reads off the UI thread
/// where the system can be slow to say (Windows Hello, polkit), and never makes the launch wait for: until the first
/// read answers the user can't be asked and there is no biometry. It reads them again when they may have changed (the
/// app becomes active, the system says its policy changed); each change is told to the application, on the UI
/// thread, once it is launched (<see cref="SystemEvent.UserAuthenticationChanged"/>).
/// </remarks>
public interface IUserAuthentication
{
    /// <summary>The biometry the user can authenticate with now; <see cref="Biometry.None"/> for the password only, and until read.</summary>
    Biometry Biometry { get; }

    /// <summary>Whether the user can be asked at all: the device has a password (or biometry) set; false until read.</summary>
    bool CanAuthenticate { get; }

    /// <summary>
    /// Asks the user to authenticate, the prompt saying <paramref name="reason"/> (completing "… wants to"); completes on
    /// the UI thread.
    /// </summary>
    /// <param name="reason">Why, as the prompt shows it: "unlock your journal".</param>
    /// <param name="biometricsOnly">
    /// Whether only the biometric sensor will do (no password instead): unavailable where none is enrolled, and on
    /// Windows and Linux, whose prompts offer the PIN or password beside the biometry and don't say which the user gave.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty.</exception>
    Task<AuthenticationResult> AuthenticateAsync(string reason, bool biometricsOnly = false);
}
