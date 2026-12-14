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
        var development = DevelopmentApplication.For(application, options, Environment.GetEnvironmentVariable, AppContext.GetData, ActivateProcess);
        if (development is not null) application = development;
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
            development?.Dispose();
        }
    }

    /// <summary>
    /// The fonts installed on this machine, as the backend <see cref="Run"/> picks lists them, readable from any thread
    /// without running an app: for a test that runs an app on the headless platform with the machine's fonts.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">No backend exists yet for this operating system.</exception>
    public static ISystemFonts InstalledFonts => OperatingSystem.IsMacOS()
        ? MacPlatform.InstalledFonts
        : throw new PlatformNotSupportedException($"Cis has no backend for {Environment.OSVersion} yet.");

    /// <summary>Brings another process's app to the front, as the active app may for the user (see <see cref="DevToolsLauncher"/>).</summary>
    private static bool ActivateProcess(int processId) => !OperatingSystem.IsMacOS() || MacPlatform.ActivateProcess(processId);
}

/// <summary>
/// The app, with what development adds once it has launched: the automation server, at the socket
/// <see cref="DesktopApp.AutomationVariable"/> names or else at a private one (<see cref="DevelopmentServer"/>), and
/// DevTools on the developer tools' shortcut when the build or the environment names a DevTools.
/// </summary>
/// <param name="temporaryFolder">Where a private socket's folder goes (<see cref="DevelopmentServer"/>): the system's temporary folder unless given.</param>
internal sealed class DevelopmentApplication(Application app, string? socket, DevToolsCommand? devTools, Func<int, bool> activate, string? temporaryFolder = null) : IApplication, IDisposable
{
    /// <summary>
    /// The app as <see cref="DesktopApp.Run"/> runs it under <paramref name="options"/>: with what development adds when
    /// automation is allowed and either a socket is named (<see cref="DesktopApp.AutomationVariable"/>) or a DevTools is
    /// (<see cref="DevToolsCommand.Find(Func{string, string?}, Func{string, object?})"/>); null to run it as it is.
    /// </summary>
    /// <exception cref="ArgumentException">A socket is named for an app that isn't built on Cis.UI's <see cref="Application"/>.</exception>
    public static DevelopmentApplication? For(IApplication application, DesktopOptions? options, Func<string, string?> environment,
        Func<string, object?> runtimeOption, Func<int, bool> activate, string? temporaryFolder = null)
    {
        if (options?.AllowAutomation != true) return null;
        var socket = environment(DesktopApp.AutomationVariable);
        var devTools = options.AllowDeveloperTools ? DevToolsCommand.Find(environment, runtimeOption) : null;
        if (!string.IsNullOrEmpty(socket))
        {
            if (application is not Application app)
                throw new ArgumentException($"Automation drives apps built on Cis.UI's {nameof(Application)}.", nameof(application));
            return new DevelopmentApplication(app, socket, devTools, activate, temporaryFolder);
        }
        // DevTools inspects apps built on Cis.UI: another app simply runs without it.
        return devTools is not null && application is Application inspected
            ? new DevelopmentApplication(inspected, socket: null, devTools, activate, temporaryFolder)
            : null;
    }

    private AutomationServer? _server;
    private DevToolsLauncher? _launcher;

    /// <summary>The automation server, once the app launched (null if a private one couldn't start).</summary>
    public AutomationServer? Server => _server;

    /// <summary>What opens DevTools, once the app launched with a DevTools named and a server to point it at.</summary>
    public DevToolsLauncher? Launcher => _launcher;

    public void OnLaunched(IPlatform platform)
    {
        app.OnLaunched(platform);
        // A socket named outright fails loudly, as the one asked for can't be served; a private one is a development
        // aid, and the app runs on without it.
        _server = socket is not null
            ? AutomationServer.Start(app, socket)
            : DevelopmentServer.Start(app, AppDomain.CurrentDomain.FriendlyName, Environment.ProcessId, temporaryFolder ?? Path.GetTempPath(), Environment.UserName);
        if (_server is null) return;
        Console.Error.WriteLine($"cis: automation served at {_server.SocketPath}");
        if (devTools is null) return;
        _launcher = new DevToolsLauncher(devTools, _server.SocketPath, platform.Dispatcher, activate);
        app.DeveloperTools = _launcher;
        Console.Error.WriteLine($"cis: {DeveloperToolsShortcut.Describe(platform.KeyBindings)} opens DevTools");
    }

    public void OnSuspended() => app.OnSuspended();

    public void OnResumed() => app.OnResumed();

    public void OnLowMemory() => app.OnLowMemory();

    /// <summary>
    /// Tells the app, then stops serving (<see cref="Dispose"/>, telling DevTools the app quit): when macOS ends the app,
    /// the process exits without returning to <see cref="DesktopApp.Run"/>, which would otherwise. If the app throws, it
    /// failed, and the server stays to report that until <see cref="DesktopApp.Run"/> ends.
    /// </summary>
    public void OnExiting()
    {
        ((IApplication)app).OnExiting();
        Dispose();
    }

    public void OnNotificationResponse(NotificationResponse response) => ((IApplication)app).OnNotificationResponse(response);

    public void OnOpenFiles(IReadOnlyList<PickedFile> files) => ((IApplication)app).OnOpenFiles(files);

    public void OnOpenUrls(IReadOnlyList<Uri> urls) => ((IApplication)app).OnOpenUrls(urls);

    public void OnSystemEvent(SystemEvent e) => ((IApplication)app).OnSystemEvent(e);

    // Through the interface, so that the automation server hears of it as well as the app.
    public void OnUnhandledException(Exception exception) => ((IApplication)app).OnUnhandledException(exception);

    /// <summary>
    /// Stops serving, telling DevTools whether the app quit or failed (it closes or stays), and lets go of its process.
    /// </summary>
    public void Dispose()
    {
        if (ReferenceEquals(app.DeveloperTools, _launcher)) app.DeveloperTools = null;
        _launcher?.Dispose();
        _server?.Dispose();
    }
}

/// <summary>How <see cref="DesktopApp.Run"/> runs an app.</summary>
public sealed class DesktopOptions
{
    /// <summary>
    /// Lets development tools see and drive the app's windows, through an automation server
    /// (<see cref="AutomationServer"/>). For development builds, tests and agents checking the app: a shipped app
    /// leaves it off, and an app that doesn't allow it serves nothing whatever the environment says.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The app serves when the environment variable <see cref="DesktopApp.AutomationVariable"/> names the socket to
    /// serve on, a path in a folder only the user can open; or, without it, in a development build: one that names the
    /// DevTools to open (<c>CisDevTools</c> or <c>CisDevToolsProject</c> in the project, written into the build's
    /// runtimeconfig.json by the Cis package's <c>build/Cis.targets</c>; a publish names none), or run with
    /// <c>CIS_DEVTOOLS</c> naming one. That one serves at a socket of the user's alone in the temporary folder, named
    /// after the app.
    /// </para>
    /// <para>
    /// With a DevTools named, the developer tools' shortcut (<see cref="DeveloperToolsShortcut"/>: Option-Command-I on
    /// the Mac) in any of the app's windows opens it, in a process of its own connected to the app; again, it brings
    /// that one to the front. It closes when the app quits, and stays when the app fails, to show what it wrote last.
    /// </para>
    /// </remarks>
    public bool AllowAutomation { get; init; }

    /// <summary>
    /// Whether a development build of an app that allows automation serves at its private socket from launch and opens
    /// DevTools with the shortcut (see <see cref="AllowAutomation"/>); true by default. A run that measures the app (a
    /// smoke run, a soak) turns it off so that nothing it didn't ask for attaches to it: a DevTools left open waits on
    /// the app's private socket for the app to come back, and would connect to the next run. A socket named by
    /// <see cref="DesktopApp.AutomationVariable"/> is served either way.
    /// </summary>
    public bool AllowDeveloperTools { get; init; } = true;
}
