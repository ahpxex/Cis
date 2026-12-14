namespace Cis.UI;

// The reports of earlier runs that ended badly (CrashReporter), handed to the app at launch.
public partial class Application
{
    private CrashReporter? _crashReporter;

    /// <summary>
    /// What reports the app's runs that end badly, and hands the reports of earlier ones to this one
    /// (<see cref="CrashReports"/>); null (the default) where the app keeps none. <c>DesktopApp.Run</c> sets it when the
    /// app asks for crash reports (<c>DesktopOptions.CrashReports</c>) and runs it with the app; a test sets one on a
    /// folder of its own, started (<see cref="CrashReporter.Start"/>), to show the app reports it put there.
    /// </summary>
    /// <exception cref="InvalidOperationException">Set once the app launched.</exception>
    public CrashReporter? CrashReporter
    {
        get => _crashReporter;
        set
        {
            if (_platform is not null) throw new InvalidOperationException("The crash reporter is set before the app launches.");
            _crashReporter = value;
        }
    }

    /// <summary>
    /// The reports of earlier runs of the app that ended badly (failed with an exception, or ended without exiting) and
    /// that it hasn't handled yet, oldest first: the app decides whether to show them, send them or leave them, and marks
    /// each it is done with handled (<see cref="CrashReport.MarkHandled"/>), which takes it out of this list. Read it
    /// once the app started (<see cref="OnStarted"/>, the main window): a report kept unhandled comes again the next
    /// run, up to the newest few (<see cref="CrashReporter.Keep"/>). Reading it in a computation follows it. Empty where
    /// the app keeps no crash reports (<see cref="CrashReporter"/> null).
    /// </summary>
    public IReadOnlyList<CrashReport> CrashReports => _crashReporter?.Pending ?? [];
}
