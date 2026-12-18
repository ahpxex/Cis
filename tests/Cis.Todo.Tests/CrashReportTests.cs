using Cis.Platform;
using Cis.UI;
using Cis.UI.Testing;
using static Cis.UI.Testing.Expectations;

namespace Cis.Todo.Tests;

/// <summary>
/// The window after a run that ended badly (<see cref="CrashReportDialogs"/>): it says the app quit unexpectedly, shows
/// the report and copies it, or is dismissed; either way the reports are handled, and the reminders are as they were.
/// Earlier runs are reporters on a folder of the test's, as each run of the app has one.
/// </summary>
public sealed class CrashReportTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cis-todo-crash-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string[] Reports() => Directory.GetFiles(_folder, "crash-*.txt");

    /// <summary>The reporter of the run under test, started: it finds what the earlier runs left.</summary>
    private CrashReporter Reporter()
    {
        var reporter = new CrashReporter(_folder, "Cis Todo") { Version = "1.0 (1)" };
        reporter.Start();
        return reporter;
    }

    /// <summary>A run that failed with <paramref name="exception"/>.</summary>
    private void Failed(Exception exception)
    {
        using var run = Reporter();
        Assert.NotNull(run.Report(exception, "the UI thread"));
    }

    private static Locator Question(AppSession ui) => ui.GetByRole(AccessibilityRole.Dialog, CrashReportDialogs.Title);

    private static Locator ReportDialog(AppSession ui) => ui.GetByRole(AccessibilityRole.Dialog, CrashReportDialogs.ReportTitle);

    [Fact]
    public void After_a_run_that_failed_the_window_says_so_and_shows_the_report_to_copy()
    {
        Failed(new InvalidOperationException("The list is gone."));
        using var reporter = Reporter();
        using var harness = new TodoHarness(crashReporter: reporter);
        var ui = harness.Ui;
        var reminders = harness.Store.Reminders.Peek().Count;

        Expect(Question(ui)).ToBeVisible();
        Expect(ui.GetByText("It stopped on an error: System.InvalidOperationException: The list is gone.", LabelMatch.Prefix)).ToBeVisible();
        ui.GetByRole(AccessibilityRole.Button, "Show Report").Click();

        Expect(Question(ui)).Not.ToBeVisible();
        Expect(ReportDialog(ui)).ToBeVisible();
        var report = harness.App.CrashReports[0];
        var text = ui.GetByRole(AccessibilityRole.TextArea, "Report");
        Expect(text).ToHaveValue("Kind: failed\n", LabelMatch.Prefix);
        Expect(text).ToHaveValue("System.InvalidOperationException: The list is gone.", LabelMatch.Contains);

        ui.GetByRole(AccessibilityRole.Button, "Copy").Click();
        Assert.Equal(report.Text.TrimEnd(), harness.Platform.Clipboard.Content?.Text);
        Expect(ui.GetByRole(AccessibilityRole.Button, "Copied")).ToBeVisible();

        ui.GetByRole(AccessibilityRole.Button, "Done").Click();
        Expect(ReportDialog(ui)).Not.ToBeVisible();
        Assert.Empty(harness.App.CrashReports);
        Assert.Empty(Reports());
        Assert.Equal(reminders, harness.Store.Reminders.Peek().Count);
        reporter.Exited();
    }

    [Fact]
    public void After_a_run_that_was_ended_from_outside_dismissing_handles_its_report()
    {
        // A run that left its marker: killed, it never exited.
        using (var killed = Reporter())
        {
        }
        Failed(new TimeoutException("Earlier still."));
        using var reporter = Reporter();
        Assert.Equal(2, reporter.Pending.Count);
        using var harness = new TodoHarness(crashReporter: reporter);
        var ui = harness.Ui;

        // The newest is the one told of; the other counted.
        Expect(Question(ui)).ToBeVisible();
        Expect(ui.GetByText("It was ended from outside", LabelMatch.Prefix)).Not.ToBeVisible();
        Expect(ui.GetByText("It stopped on an error: System.TimeoutException: Earlier still. It had quit unexpectedly once before too.", LabelMatch.Prefix)).ToBeVisible();
        ui.GetByRole(AccessibilityRole.Button, "Dismiss").Click();

        Expect(Question(ui)).Not.ToBeVisible();
        Expect(ReportDialog(ui)).Not.ToBeVisible();
        Assert.Empty(harness.App.CrashReports);
        Assert.Empty(Reports());
        reporter.Exited();
    }

    [Fact]
    public void A_run_ended_from_outside_is_told_as_such_and_Escape_dismisses_it()
    {
        using (var killed = Reporter())
        {
        }
        using var reporter = Reporter();
        using var harness = new TodoHarness(crashReporter: reporter);
        var ui = harness.Ui;

        Expect(ui.GetByText("It was ended from outside (by the user, another app or the system), or crashed outside its own code. The report stays on this PC.")).ToBeVisible();
        ui.Press(Key.Escape);
        Expect(Question(ui)).Not.ToBeVisible();
        Assert.Empty(harness.App.CrashReports);
        reporter.Exited();
    }

    [Fact]
    public void Without_reports_the_window_asks_nothing()
    {
        using var reporter = Reporter();
        using var harness = new TodoHarness(crashReporter: reporter);
        Expect(Question(harness.Ui)).Not.ToBeVisible();
        Expect(harness.Ui.GetByRole(AccessibilityRole.Button, "Show Report")).Not.ToBeVisible();
        reporter.Exited();
    }

    [Fact]
    public void The_question_and_the_report_look_as_they_should()
    {
        // A report as a run writes it, with nothing that differs from run to run.
        File.WriteAllText(Path.Combine(_folder, "crash-20261209T110000.000Z-4242.txt"), """
            Kind: failed
            Time: 2026-12-09T11:00:00.0000000Z
            Summary: System.InvalidOperationException: The list is gone.
            App: Cis Todo
            Version: 1.0 (1)
            Identifier: io.github.ahpxex.cis.todo
            Executable: Cis Todo
            Process: 4242
            Run started: 2026-12-09T10:00:00.0000000Z
            System: macOS 26.6.0
            Architecture: Arm64
            Runtime: .NET 10.0.0, NativeAOT
            Uptime: 0.01:00:00.000
            Where: the UI thread

            Exception:
            System.InvalidOperationException: The list is gone.
               at Cis.Todo.ViewState.Show(ReminderList list)
               at Cis.Todo.Sidebar.<>c__DisplayClass4_0.<Build>b__2()

            """);
        using var reporter = Reporter();
        using var harness = new TodoHarness(crashReporter: reporter);
        var ui = harness.Ui;
        Expect(Question(ui)).ToMatchScreenshot("crash-question");
        ui.GetByRole(AccessibilityRole.Button, "Show Report").Click();
        Expect(ReportDialog(ui)).ToMatchScreenshot("crash-report");
        Expect(ui).ToHaveNoLayoutProblems();
        reporter.Exited();
    }
}
