using Cis.Platform;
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
    /// last view closes. With <see cref="DesktopOptions.SingleInstance"/>, while another run of the app holds the same
    /// id, hands this run's arguments over to it, brings it to the front, and returns at once instead.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">No backend exists yet for this operating system.</exception>
    /// <exception cref="Exception">
    /// The first exception the application threw into the platform, after the views closed (see
    /// <see cref="IApplication.OnUnhandledException"/>).
    /// </exception>
    public static void Run(IApplication application, DesktopOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(application);
        var backend = Backend.Required;
        // A command on the app's taskbar button, which the system started this run for, is the running app's to choose;
        // the app's uninstall is the platform's to do, without the app.
        if (backend.HandleSystemRun()) return;
        var app = application;
        var development = DevelopmentApplication.For(application, options, Environment.GetEnvironmentVariable, AppContext.GetData, backend.ActivateProcess);
        if (development is not null) application = development;
        (app as Application)?.WindowPlacements.KeepIn(Path.Combine(backend.FoldersOf(backend.Identity.Name).State, "window-placements.json"));
        SingleInstanceApplication? single = null;
        CrashReportingApplication? crashes = null;
        try
        {
            if (options?.SingleInstance is { } id)
            {
                if (!ClaimInstance(backend, id, out var held)) return;
                if (held is not null) application = single = new SingleInstanceApplication(application, held, backend.OpenedBySystem);
            }
            // Outermost, once this is the run: it hears of a failure before anything else does.
            if (options?.CrashReports is { } crashReports)
            {
                var identity = backend.Identity;
                application = crashes = CrashReportingApplication.Start(application, app, crashReports,
                    crashReports.Folder ?? backend.LogsFolder(identity.Name), identity, backend.FindCrashLog);
            }
            backend.Run(application);
        }
        catch (Exception e) when (crashes is not null)
        {
            // What the platform didn't tell (it is reported once: the failure it told is rethrown here as it was).
            crashes.Reporter.Report(e, CrashReportingApplication.PlatformFailure);
            throw;
        }
        finally
        {
            crashes?.Dispose();
            single?.Dispose();
            development?.Dispose();
        }
    }

    /// <summary>
    /// The program's arguments (<paramref name="args"/>, <c>Main</c>'s) that are the app's to read: none when the system
    /// started the run to open a link of the app's scheme or a document of its type (or for a command on its taskbar
    /// button that no running app took), else all of them. On Windows, the
    /// system starts a run of the app for each, putting the link in the command line as text, so a link can hold what
    /// reads as options (<c>x://a" --data "\\host\share</c> splits into <c>x://a</c>, <c>--data</c>,
    /// <c>\\host\share</c>); the link itself comes to <see cref="IApplication.OnOpenUrls"/>, whole, and a document to
    /// <see cref="IApplication.OnOpenFiles"/>. An app that reads its arguments reads these.
    /// </summary>
    public static string[] AppArguments(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return Backend.Current?.SystemRunArguments is not null ? [] : args;
    }

    /// <summary>How long a run waits for one holding its id to answer, or to let go of it as it quits.</summary>
    internal static readonly TimeSpan InstanceWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Makes this run the one for <paramref name="id"/> (<paramref name="held"/>), or hands it over to the run that is
    /// and brings that one forward (false: don't run). Where there is no private folder for it, or no room in its path
    /// for a socket (a sandboxed app's temporary folder is deep in its container, and the app's id long), says so and
    /// runs: macOS itself keeps one run of a bundle the user opens from the Finder or the Dock. Where the backend has a
    /// way of its own (the session bus on Linux), that decides instead.
    /// </summary>
    private static bool ClaimInstance(Backend backend, string id, out IInstanceHold? held)
    {
        held = null;
        // A run the system started to open something hands over what it opens as the system gave it, not the arguments it split it into.
        var arguments = backend.SystemRunArguments is { } system ? system.ToArray() : Environment.GetCommandLineArgs()[1..];
        try
        {
            // The system's own way first (the session bus on Linux): a run that hands over there is done.
            if (backend.TryClaimInstance(id, arguments, Environment.CurrentDirectory, InstanceWait, out held)) return held is not null;
        }
        catch (InvalidOperationException e)
        {
            Console.Error.WriteLine($"cis: not running: {e.Message}");
            return false;
        }
        var folder = DevelopmentServer.Folder(Path.GetTempPath(), Environment.UserName);
        if (!PrivateFolder.TryCreate(folder, out var problem))
        {
            Console.Error.WriteLine($"cis: running as another instance: {problem}.");
            return true;
        }
        if (!SingleInstance.Fits(id, folder, out var socketPath))
        {
            Console.Error.WriteLine($"cis: running as another instance: the temporary folder's path is too long for a socket in it ({socketPath}).");
            return true;
        }
        try
        {
            held = SingleInstance.Claim(id, folder, arguments, Environment.CurrentDirectory, InstanceWait, out var other);
            if (held is not null) return true;
            // This run, if it is the active app (the user opened it), hands activation on to the one it handed over to,
            // once that one has finished launching (it answers from the start).
            if (other != 0)
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                while (!backend.ActivateProcess(other) && System.Diagnostics.Stopwatch.GetElapsedTime(started) < InstanceWait) Thread.Sleep(50);
            }
            return false;
        }
        catch (InvalidOperationException e)
        {
            // Another run holds the id but doesn't answer: running beside it is what the app said not to do.
            Console.Error.WriteLine($"cis: not running: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// The fonts installed on this machine, as the backend <see cref="Run"/> picks lists them, readable from any thread
    /// without running an app: for a test that runs an app on the headless platform with the machine's fonts.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">No backend exists yet for this operating system.</exception>
    public static ISystemFonts InstalledFonts => Backend.Required.InstalledFonts;

    /// <summary>
    /// Where the app keeps its files for the user, by the system's conventions, before it runs too: for the state an app
    /// loads before its first window. Once it runs, <see cref="Application.Folders"/> gives those of its own name.
    /// </summary>
    /// <param name="appName">
    /// The name the folders go by; unless given, the app's own as the system knows it (its bundle's, its executable's).
    /// </param>
    /// <exception cref="PlatformNotSupportedException">No backend exists yet for this operating system.</exception>
    public static AppFolders FoldersOf(string? appName = null)
    {
        var backend = Backend.Required;
        return backend.FoldersOf(appName ?? backend.Identity.Name);
    }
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

    public void OnNotificationDismissed(string notificationId) => ((IApplication)app).OnNotificationDismissed(notificationId);

    public void OnOpenFiles(IReadOnlyList<PickedFile> files) => ((IApplication)app).OnOpenFiles(files);

    public void OnOpenUrls(IReadOnlyList<Uri> urls) => ((IApplication)app).OnOpenUrls(urls);

    public void OnSecondInstance(SecondInstance instance) => ((IApplication)app).OnSecondInstance(instance);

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

    /// <summary>
    /// Runs the app as a single instance under this id: while a run holds it, a run started with the same id hands its
    /// command-line arguments and working directory over to that one (<see cref="IApplication.OnSecondInstance"/>,
    /// <c>Application.SecondInstanceStarted</c>), gives it the chance to come to the front, and quits without opening
    /// anything. Null (the default): every run runs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Make the id the app's (its bundle identifier) and the data it works on: runs on other data (a library or a data
    /// folder given on the command line) then run side by side, and a run on data of its own alone (sample data in
    /// memory, a test's temporary folder) gives none, so that it never hands itself to the user's.
    /// </para>
    /// <para>
    /// On macOS, opening the app's <c>.app</c> again already comes to the running one (with the files and links it
    /// is asked to open, <see cref="IApplication.OnOpenFiles"/>); this covers the rest: the executable run from a shell
    /// or script, <c>open -n</c>, <c>dotnet run</c>. A run that hands over brings the other forward only if it is the
    /// active app itself (from macOS 14 an app hands activation on only then); started from a terminal, the other one
    /// stays where it is unless it asks itself.
    /// </para>
    /// <para>
    /// On Linux the runs meet on the session bus, as the desktop's own apps do: the first owns a bus name made from the
    /// id (<c>LinuxInstance</c>), and a later one hands over to it with the token its launcher gave it, so the first one's
    /// window comes forward. Without a session bus, the lock file and socket every system has decide.
    /// </para>
    /// </remarks>
    public string? SingleInstance { get; init; }

    /// <summary>
    /// Keeps a report of each run of the app that ends badly and hands the reports to the next run
    /// (<c>Application.CrashReports</c>), for the app to show, send or leave; null (the default) keeps none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A report is written when the app fails (an exception thrown into the platform, or one nothing caught on any
    /// thread), with the exception and its stack, the app's name, version and identifier, the system, the runtime and
    /// the last lines the app wrote to its console; and for a run that ended without exiting (killed, force-quit, or
    /// crashed outside managed code), found as the next run starts, with the path of the system's own crash log of it
    /// where there is one. See <c>CrashReporter</c>.
    /// </para>
    /// <para>
    /// The reports go in the app's logs folder (on macOS <c>~/Library/Logs/&lt;app name&gt;</c>, on
    /// Windows <c>%LOCALAPPDATA%\&lt;app name&gt;\Logs</c>), or the folder given:
    /// a run on data of its own (a test's, an agent's, sample data) gives a folder of its own too, or keeps none, so
    /// that it neither leaves reports for the user's runs nor shows them theirs. The app's
    /// <c>Application.CrashReporter</c> is set to the one made (an app that set one of its own can't run with this).
    /// </para>
    /// </remarks>
    public CrashReportOptions? CrashReports { get; init; }
}
