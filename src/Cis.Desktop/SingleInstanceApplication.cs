using Cis.Platform;

namespace Cis.Desktop;

/// <summary>
/// The app as the one run for its id (<see cref="IInstanceHold"/>): told of each later run on the UI thread once it
/// has launched, and letting go of the id as it exits. A run the system started to open a document or a link (on
/// Windows, one for each) is the system's, not another of the app's: what it opens comes to
/// <see cref="IApplication.OnOpenFiles"/> or <see cref="IApplication.OnOpenUrls"/>, and what the app doesn't open to
/// nothing.
/// </summary>
/// <param name="openedBySystem">What the arguments of a run ask the app to open as the system's; false for a run of the app's own (<see cref="Backend.OpenedBySystem"/>).</param>
internal sealed class SingleInstanceApplication(IApplication app, IInstanceHold held, SingleInstanceApplication.SystemOpens openedBySystem) : IApplication, IDisposable
{
    /// <summary>What <paramref name="arguments"/> of a run ask the app to open as the system's (<see cref="Backend.OpenedBySystem"/>).</summary>
    public delegate bool SystemOpens(IReadOnlyList<string> arguments, out IReadOnlyList<PickedFile> files, out IReadOnlyList<Uri> links);

    public void OnLaunched(IPlatform platform)
    {
        app.OnLaunched(platform);
        var dispatcher = platform.Dispatcher;
        held.Deliver(instance => dispatcher.Post(() => Tell(instance)));
    }

    private void Tell(SecondInstance instance)
    {
        if (!openedBySystem(instance.Arguments, out var files, out var links))
        {
            app.OnSecondInstance(instance);
            return;
        }
        if (files.Count > 0) app.OnOpenFiles(files);
        if (links.Count > 0) app.OnOpenUrls(links);
    }

    public void OnSuspended() => app.OnSuspended();

    public void OnResumed() => app.OnResumed();

    public void OnLowMemory() => app.OnLowMemory();

    /// <summary>
    /// Tells the app, then lets go of the id (<see cref="Dispose"/>): when macOS ends the app, the process exits without
    /// returning to <see cref="DesktopApp.Run"/>. A run started meanwhile waits for it, then is the first.
    /// </summary>
    public void OnExiting()
    {
        try
        {
            app.OnExiting();
        }
        finally
        {
            Dispose();
        }
    }

    public void OnUnhandledException(Exception exception) => app.OnUnhandledException(exception);

    public void OnNotificationResponse(NotificationResponse response) => app.OnNotificationResponse(response);

    public void OnNotificationDismissed(string notificationId) => app.OnNotificationDismissed(notificationId);

    public void OnOpenFiles(IReadOnlyList<PickedFile> files) => app.OnOpenFiles(files);

    public void OnOpenUrls(IReadOnlyList<Uri> urls) => app.OnOpenUrls(urls);

    public void OnSecondInstance(SecondInstance instance) => app.OnSecondInstance(instance);

    public void OnSystemEvent(SystemEvent e) => app.OnSystemEvent(e);

    public void Dispose() => held.Dispose();
}
