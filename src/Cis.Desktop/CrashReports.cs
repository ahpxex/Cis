using Cis.Platform;
using Cis.UI;

namespace Cis.Desktop;

/// <summary>
/// How a desktop app keeps crash reports (<see cref="DesktopOptions.CrashReports"/>): a report of each run that ends
/// badly, handed to the next run (<see cref="Application.CrashReports"/>).
/// </summary>
public sealed class CrashReportOptions
{
    /// <summary>
    /// The folder the reports go in: null (the default) for the app's logs folder, on macOS
    /// <c>~/Library/Logs/&lt;app name&gt;</c> (inside the container for a sandboxed app). Give one for a run that must
    /// leave the user's alone (a test's, an agent's), as with the data it runs on.
    /// </summary>
    public string? Folder { get; init; }

    /// <summary>How many reports are kept, the newest: 10 unless set.</summary>
    public int Keep { get; init; } = 10;
}

/// <summary>
/// The app, with its crash reporter running beside it: each run leaves a marker that it takes away as it exits, a failure
/// the platform tells is reported before the app hears of it, and the app (one built on Cis.UI's
/// <see cref="Application"/>) is handed the reports of earlier runs.
/// </summary>
internal sealed class CrashReportingApplication(IApplication app, CrashReporter reporter) : IApplication, IDisposable
{
    /// <summary>What the report says of where a failure the platform tells happened.</summary>
    public const string PlatformFailure = "the UI thread: the app threw into the platform (a handler, a posted callback or timer, or a render thread), which stopped it";

    public CrashReporter Reporter => reporter;

    /// <summary>
    /// Starts a reporter into <paramref name="folder"/>, keeping <paramref name="options"/>' number of reports, for
    /// <paramref name="identity"/>, and hands it to the app
    /// (<paramref name="inner"/>, if built on <see cref="Application"/>); <paramref name="application"/> is what the
    /// platform runs, the app with what wraps it.
    /// </summary>
    /// <exception cref="ArgumentException">The app has a crash reporter of its own.</exception>
    public static CrashReportingApplication Start(IApplication application, IApplication inner, CrashReportOptions options, string folder, AppIdentity identity,
        Func<string, DateTimeOffset, string?>? findSystemCrashLog)
    {
        var built = inner as Application;
        if (built?.CrashReporter is not null)
        {
            throw new ArgumentException(
                $"The app has a crash reporter of its own: {nameof(DesktopApp)}.{nameof(DesktopApp.Run)} makes the one {nameof(DesktopOptions)}.{nameof(DesktopOptions.CrashReports)} asks for.",
                nameof(inner));
        }
        var reporter = new CrashReporter(folder, identity.Name)
        {
            Version = identity.Version,
            Identifier = identity.Identifier,
            Keep = options.Keep,
            FindSystemCrashLog = findSystemCrashLog,
        };
        built?.CrashReporter = reporter;
        reporter.Start();
        return new CrashReportingApplication(application, reporter);
    }

    public void OnLaunched(IPlatform platform) => app.OnLaunched(platform);

    public void OnSuspended() => app.OnSuspended();

    public void OnResumed() => app.OnResumed();

    public void OnLowMemory() => app.OnLowMemory();

    /// <summary>
    /// Tells the app, then takes the run's marker away: the run exited as it should. If the app throws, it failed, and
    /// the platform tells that instead.
    /// </summary>
    public void OnExiting()
    {
        app.OnExiting();
        reporter.Exited();
    }

    /// <summary>Reports the failure first: what the app does with it may throw, or end the process.</summary>
    public void OnUnhandledException(Exception exception)
    {
        reporter.Report(exception, PlatformFailure);
        app.OnUnhandledException(exception);
    }

    public void OnNotificationResponse(NotificationResponse response) => app.OnNotificationResponse(response);

    public void OnNotificationDismissed(string notificationId) => app.OnNotificationDismissed(notificationId);

    public void OnOpenFiles(IReadOnlyList<PickedFile> files) => app.OnOpenFiles(files);

    public void OnOpenUrls(IReadOnlyList<Uri> urls) => app.OnOpenUrls(urls);

    public void OnSecondInstance(SecondInstance instance) => app.OnSecondInstance(instance);

    public void OnSystemEvent(SystemEvent e) => app.OnSystemEvent(e);

    public void Dispose() => reporter.Dispose();
}
