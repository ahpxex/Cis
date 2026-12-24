using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// The permissions the user grants the app (<see cref="IPlatform.Permissions"/>): the camera, the microphone, screen
/// recording, the accessibility interfaces and where the device is. <see cref="Status"/> is tracked, and read again as
/// the app comes forward (the user may have changed it in the system's settings meanwhile) and after each request, so a
/// view showing it follows. Where the platform asks no permissions (<see cref="AsksPermissions"/> false) the app has them all: each
/// reads granted. Used on the UI thread.
/// </summary>
public sealed class PermissionCenter
{
    private readonly Application _app;
    // Bumped each time the statuses are read again: what reads Status reruns then.
    private readonly Signal<int> _reads = new(0);

    internal PermissionCenter(Application app) => _app = app;

    private IPermissions? Platform => _app.LaunchedPlatform?.Permissions;

    /// <summary>Whether the platform asks the user for permissions; false before the app launched.</summary>
    public bool AsksPermissions => Platform is not null;

    /// <summary>
    /// Whether the app may use what <paramref name="permission"/> covers: not determined before launch, granted where
    /// the platform asks none. Tracked. On macOS, screen recording and accessibility read not determined until granted
    /// (<see cref="PermissionKind.ScreenRecording"/>).
    /// </summary>
    public PermissionStatus Status(PermissionKind permission)
    {
        _ = _reads.Value;
        if (_app.LaunchedPlatform is not { } platform) return PermissionStatus.NotDetermined;
        return platform.Permissions?.Status(permission) ?? PermissionStatus.Granted;
    }

    /// <summary>
    /// Asks the user for <paramref name="permission"/>, if they haven't said, in the system's prompt, and gives the
    /// status then, on the UI thread: best asked as the user starts what needs it (records a memo), not at launch.
    /// Granted at once where the platform asks none.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The app hasn't launched, or doesn't declare why it uses the camera, microphone or location
    /// (<c>CisUsageDescription</c>).
    /// </exception>
    public Task<PermissionStatus> RequestAsync(PermissionKind permission)
    {
        if (_app.LaunchedPlatform is not { } platform) throw new InvalidOperationException("The app hasn't launched yet.");
        if (platform.Permissions is not { } permissions) return Task.FromResult(PermissionStatus.Granted);
        return platform.Dispatcher.Complete(permissions.RequestAsync(permission), status =>
        {
            ReadAgain();
            return status;
        });
    }

    /// <summary>Opens the system's settings where the user allows <paramref name="permission"/> for the app; nothing where it asks none.</summary>
    public void OpenSettings(PermissionKind permission) => Platform?.OpenSettings(permission);

    /// <summary>Has what reads <see cref="Status"/> read it again.</summary>
    internal void ReadAgain() => _reads.Value++;
}
