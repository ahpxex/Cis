namespace Cis.Platform.Windows;

public sealed partial class WinPlatform
{
    private WinNotifications? _notifications;
    private IDisposable? _activator;
    private readonly List<NotificationResponse> _launchResponses = [];

    /// <inheritdoc/>
    /// <remarks>
    /// Toasts under the app's user model id (<see cref="WinNotifications"/>); null where Windows couldn't show them as
    /// the app's or bring responses back: under the <c>dotnet</c> host (no user model id of the app's, as on macOS
    /// outside a bundle) and in a run that writes nothing to the user's shell
    /// (<see cref="WinSystemRun.NoRegistrationVariable"/>), as the keys toasts need (<see cref="WinNotificationRegistration"/>)
    /// aren't written then. Null while the platform isn't running.
    /// </remarks>
    public INotifications? Notifications => _notifications;

    /// <summary>The notifications (<see cref="WinNotifications"/>), for the window tests.</summary>
    internal WinNotifications? Toasts => _notifications;

    /// <summary>
    /// Writes the app's toast keys and serves its activator, so responses come to this run, among them the one COM
    /// started it for; after <see cref="StartTaskbar"/>, which gives the process its user model id.
    /// </summary>
    private void StartNotifications()
    {
        if (AppId is not { } appId || WinSystemRun.RegisteringExecutable() is not { } executable) return;
        var owner = Identity.Name;
        try
        {
            _ = WinNotificationRegistration.Register(appId, owner, executable);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Console.Error.WriteLine($"cis: the app's notifications weren't registered: {e.Message}");
        }
        _notifications = new WinNotifications(appId, _dispatcher!.Post, OnNotificationDismissed);
        _activator = WinNotificationActivator.Register(WinNotificationActivator.ClassIdOf(appId), OnNotificationResponse);
    }

    private void StopNotifications()
    {
        _activator?.Dispose();
        _activator = null;
        _notifications?.Stop();
        _notifications = null;
        _launchResponses.Clear();
    }

    /// <summary>
    /// The user responded to one of the app's toasts (the activator's call, on the UI thread): told to the app now, or
    /// once it has launched, after what the system started the run to open.
    /// </summary>
    internal void OnNotificationResponse(NotificationResponse response)
    {
        if (Failed || _exited) return;
        if (!_launched)
        {
            _launchResponses.Add(response);
            return;
        }
        // Not inside COM's call: the app's code runs as posted work, as the others the platform tells.
        _dispatcher!.Post(() =>
        {
            if (!Failed && !_exited) _application.OnNotificationResponse(response);
        });
    }

    /// <summary>The user closed one of the toasts this run showed (posted work on the UI thread): told to the app, which launched before it could post one.</summary>
    private void OnNotificationDismissed(string id)
    {
        if (!Failed && !_exited && _launched) _application.OnNotificationDismissed(id);
    }

    /// <summary>Tells the app the responses that came before it launched, in order.</summary>
    private void TellLaunchResponses()
    {
        foreach (var response in _launchResponses)
        {
            if (Failed) break;
            _application.OnNotificationResponse(response);
        }
        _launchResponses.Clear();
    }
}
