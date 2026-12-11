using Cis.Platform;
using Cis.Platform.MacOS;
using Cis.UI;
using Cis.UI.Automation;

namespace Cis.Desktop;

/// <summary>The entry point of a desktop app: runs it on the backend of the operating system it starts on.</summary>
public static class DesktopApp
{
    /// <summary>The environment variable that names the socket automation is served on (see <see cref="DesktopOptions.AllowAutomation"/>).</summary>
    public const string AutomationVariable = "CIS_AUTOMATION";

    /// <summary>
    /// Runs <paramref name="application"/> on the calling thread, which must be the process's main thread, until its
    /// last view closes.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">No backend exists yet for this operating system.</exception>
    /// <exception cref="Exception">
    /// The first exception the application threw into the platform, after the views closed (see
    /// <see cref="IApplication.OnUnhandledException"/>).
    /// </exception>
    public static void Run(IApplication application, DesktopOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(application);
        var socket = options?.AllowAutomation == true ? Environment.GetEnvironmentVariable(AutomationVariable) : null;
        AutomatedApplication? automated = null;
        if (!string.IsNullOrEmpty(socket))
        {
            if (application is not Application app)
                throw new ArgumentException($"Automation drives apps built on Cis.UI's {nameof(Application)}.", nameof(application));
            application = automated = new AutomatedApplication(app, socket);
        }
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                MacPlatform.Run(application);
                return;
            }
            throw new PlatformNotSupportedException($"Cis has no backend for {Environment.OSVersion} yet.");
        }
        finally
        {
            automated?.Dispose();
        }
    }

    /// <summary>The app, with the automation server started once it has launched.</summary>
    private sealed class AutomatedApplication(Application app, string socket) : IApplication, IDisposable
    {
        private AutomationServer? _server;

        public void OnLaunched(IPlatform platform)
        {
            app.OnLaunched(platform);
            _server = AutomationServer.Start(app, socket);
            Console.Error.WriteLine($"cis: automation served at {_server.SocketPath}");
        }

        public void OnSuspended() => app.OnSuspended();

        public void OnResumed() => app.OnResumed();

        public void OnLowMemory() => app.OnLowMemory();

        // Through the interface, so that the automation server hears of it as well as the app.
        public void OnUnhandledException(Exception exception) => ((IApplication)app).OnUnhandledException(exception);

        public void Dispose() => _server?.Dispose();
    }
}

/// <summary>How <see cref="DesktopApp.Run"/> runs an app.</summary>
public sealed class DesktopOptions
{
    /// <summary>
    /// Lets an automation client drive the app's windows (<see cref="AutomationServer"/>) when the environment
    /// variable <see cref="DesktopApp.AutomationVariable"/> names the socket to serve on, a path in a folder only the
    /// user can open. Without the variable the app serves nothing; an app that doesn't allow it serves nothing
    /// whatever the environment says. For development builds, tests and agents checking the app: a shipped app leaves
    /// it off.
    /// </summary>
    public bool AllowAutomation { get; init; }
}
