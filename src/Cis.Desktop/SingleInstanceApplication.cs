using Cis.Platform;

namespace Cis.Desktop;

/// <summary>
/// The app as the one run for its id (<see cref="SingleInstance"/>): told of each later run on the UI thread once it
/// has launched, and letting go of the id as it exits.
/// </summary>
internal sealed class SingleInstanceApplication(IApplication app, SingleInstance held) : IApplication, IDisposable
{
    public void OnLaunched(IPlatform platform)
    {
        app.OnLaunched(platform);
        var dispatcher = platform.Dispatcher;
        held.Deliver(instance => dispatcher.Post(() => app.OnSecondInstance(instance)));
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

    public void OnOpenFiles(IReadOnlyList<PickedFile> files) => app.OnOpenFiles(files);

    public void OnOpenUrls(IReadOnlyList<Uri> urls) => app.OnOpenUrls(urls);

    public void OnSecondInstance(SecondInstance instance) => app.OnSecondInstance(instance);

    public void OnSystemEvent(SystemEvent e) => app.OnSystemEvent(e);

    public void Dispose() => held.Dispose();
}
