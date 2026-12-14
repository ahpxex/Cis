using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// The tests that follow what the app writes to its console (<see cref="Automation.ConsoleCapture"/>), whose writers are
/// the process's: one test putting its own writer in while another listens would see the other's.
/// </summary>
[CollectionDefinition(nameof(ConsoleTests))]
public sealed class ConsoleTests;

/// <summary>
/// Crash reports (<see cref="CrashReporter"/>): what a report of a failure holds, a run's marker and what the next run
/// makes of it, how many are kept, and the reports of earlier runs handed to the app (<see cref="Application.CrashReports"/>).
/// Each test's runs share a temporary folder; a run is a reporter, as each process has one.
/// </summary>
[Collection(nameof(ConsoleTests))]
public sealed class CrashReporterTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cis-crash-").FullName;
    private readonly SteppedTime _time = new(new DateTimeOffset(2026, 12, 15, 3, 4, 5, TimeSpan.Zero));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>A clock that moves a second on each time it is read, so reports written one after the other are ordered.</summary>
    private sealed class SteppedTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow()
        {
            var now = _now;
            _now = _now.AddSeconds(1);
            return now;
        }
    }

    private CrashReporter Run(string version = "1.2 (3)", int keep = 10, Func<string, DateTimeOffset, string?>? findSystemCrashLog = null) =>
        new(_folder, "Test App")
        {
            Version = version,
            Identifier = "com.example.test",
            Keep = keep,
            Time = _time,
            FindSystemCrashLog = findSystemCrashLog,
        };

    private string[] Reports() => Directory.GetFiles(_folder, "crash-*.txt");

    private string[] Markers() => Directory.GetFiles(_folder, ".run-*");

    private static Exception Thrown()
    {
        try
        {
            OpenList();
        }
        catch (Exception e)
        {
            return e;
        }
        throw new InvalidOperationException("Not thrown.");
    }

    private static void OpenList()
    {
        try
        {
            FindList();
        }
        catch (ArgumentException e)
        {
            throw new InvalidOperationException("The list is gone.\nIt was removed meanwhile.", e);
        }
    }

    private static void FindList() => throw new ArgumentException("No such list.");

    [Fact]
    public void A_failure_is_reported_with_the_exception_its_stack_the_run_and_the_console()
    {
        using (var run = Run())
        {
            run.Start();
            Assert.Single(Markers());
            var marker = $"a line written before the failure {Guid.NewGuid()}";
            Console.Out.WriteLine(marker);
            var report = run.Report(Thrown());

            Assert.NotNull(report);
            Assert.Equal(CrashReportKind.Failed, report.Kind);
            Assert.Equal("System.InvalidOperationException: The list is gone.", report.Summary);
            Assert.Equal(report.Text, File.ReadAllText(report.Path));
            var text = report.Text;
            Assert.StartsWith("Kind: failed\nTime: 2026-12-15T03:04:06.0000000Z\nSummary: System.InvalidOperationException: The list is gone.\n", text);
            Assert.Contains("App: Test App\n", text);
            Assert.Contains("Version: 1.2 (3)\n", text);
            Assert.Contains("Identifier: com.example.test\n", text);
            Assert.Contains($"Process: {Environment.ProcessId}\n", text);
            Assert.Contains("Run started: 2026-12-15T03:04:05.0000000Z\n", text);
            Assert.Contains($"Architecture: {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}\n", text);
            Assert.Contains(", JIT\n", text);
            Assert.Matches(@"\nUptime: \d+\.\d\d:\d\d:\d\d\.\d\d\d\n", text);
            Assert.Contains("\nWhere: reported by the app\n", text);
            Assert.Contains($"\nSystem: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}\n", text);
            if (OperatingSystem.IsMacOS()) Assert.Matches(@"\nSystem: macOS \d+\.\d+", text);
            // The exception as .NET writes it: the message whole, the inner exception, the stack with method names.
            Assert.Contains("\n\nException:\nSystem.InvalidOperationException: The list is gone.\nIt was removed meanwhile.\n ---> System.ArgumentException: No such list.", text);
            Assert.Contains("at Cis.UI.Tests.CrashReporterTests.FindList()", text);
            Assert.Contains("at Cis.UI.Tests.CrashReporterTests.OpenList()", text);
            Assert.Contains($"\nConsole (the last ", text);
            Assert.Matches($@"\n\d\d:\d\d:\d\d\.\d\d\d out {marker}\n", text);
            // Its end is told: no marker is left for the next run, and nothing beside the report (AtomicFile's temporary file).
            Assert.Empty(Markers());
            Assert.Null(run.MarkerPath);
            Assert.Equal([report.Path], Directory.GetFiles(_folder));
            Assert.Empty(run.Pending);
        }

        using var next = Run(version: "1.3");
        next.Start();
        var pending = Assert.Single(next.Pending);
        Assert.Equal(CrashReportKind.Failed, pending.Kind);
        Assert.Equal("System.InvalidOperationException: The list is gone.", pending.Summary);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 3, 4, 6, TimeSpan.Zero), pending.Time);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 3, 4, 5, TimeSpan.Zero), pending.RunStarted);
        Assert.Equal("1.2 (3)", pending.AppVersion);
        Assert.Null(pending.SystemCrashLog);
        Assert.Equal(File.ReadAllText(pending.Path), pending.Text);
        next.Exited();
    }

    [Fact]
    public void An_aggregate_reports_each_exception_it_holds()
    {
        using var run = Run();
        run.Start();
        var report = run.Report(new AggregateException("Several went wrong.", new InvalidOperationException("The first."), new TimeoutException("The second.")));
        Assert.NotNull(report);
        Assert.Contains("System.AggregateException: Several went wrong. (The first.) (The second.)\n ---> System.InvalidOperationException: The first.", report.Text);
        Assert.Contains("(Inner Exception #1) System.TimeoutException: The second.", report.Text);
    }

    [Fact]
    public void The_same_exception_is_reported_once_as_the_platform_rethrows_it()
    {
        using var run = Run();
        run.Start();
        var failure = Thrown();
        Assert.NotNull(run.Report(failure, "the UI thread"));
        Assert.Null(run.Report(failure, "Main"));
        Assert.NotNull(run.Report(new TimeoutException("Another.")));
        Assert.Equal(2, Reports().Length);
    }

    [Fact]
    public void A_long_exception_is_cut_and_says_so()
    {
        using var run = Run();
        run.Start();
        var message = new string('x', CrashReporter.MaxExceptionText + 1000);
        var report = run.Report(new InvalidOperationException(message));
        Assert.NotNull(report);
        Assert.Contains($"[… cut at {CrashReporter.MaxExceptionText} of ", report.Text);
        Assert.True(report.Text.Length < CrashReporter.MaxExceptionText + 4096);
        // The summary is one line of a bounded length.
        Assert.True(report.Summary.Length <= 301);
    }

    [Fact]
    public void A_run_that_exits_leaves_nothing_for_the_next_to_report()
    {
        using (var run = Run())
        {
            run.Start();
            run.Exited();
            run.Exited();
        }
        Assert.Empty(Markers());
        using var next = Run();
        next.Start();
        Assert.Empty(next.Pending);
        Assert.Empty(Reports());
        next.Exited();
    }

    [Fact]
    public void A_run_the_process_exits_from_through_the_runtime_exited()
    {
        // SIGTERM, Environment.Exit and Main returning all raise ProcessExit: the run was asked to end.
        using (var run = Run())
        {
            run.Start();
            Assert.NotNull(run.MarkerPath);
            run.OnProcessExit(null, EventArgs.Empty);
            Assert.Null(run.MarkerPath);
        }
        Assert.Empty(Markers());
        using var next = Run();
        next.Start();
        Assert.Empty(next.Pending);
        next.Exited();
    }

    [Fact]
    public void A_run_that_ended_without_exiting_is_reported_by_the_next_with_the_systems_crash_log()
    {
        DateTimeOffset started;
        using (var run = Run(version: "1.0"))
        {
            run.Start();
            started = new DateTimeOffset(2026, 12, 15, 3, 4, 5, TimeSpan.Zero);
            // Ended without exiting: the process let go of its marker, which is left.
        }
        Assert.Single(Markers());

        var asked = new List<(string, DateTimeOffset)>();
        using var next = Run(version: "2.0", findSystemCrashLog: (executable, since) =>
        {
            asked.Add((executable, since));
            return "/Users/someone/Library/Logs/DiagnosticReports/testhost-2026-12-15-031000.ips";
        });
        next.Start();
        var report = Assert.Single(next.Pending);
        Assert.Equal(CrashReportKind.EndedWithoutExiting, report.Kind);
        Assert.Equal("Test App ended without exiting.", report.Summary);
        Assert.Equal(started, report.RunStarted);
        // The run's own version, not the next one's.
        Assert.Equal("1.0", report.AppVersion);
        Assert.Equal("/Users/someone/Library/Logs/DiagnosticReports/testhost-2026-12-15-031000.ips", report.SystemCrashLog);
        Assert.Equal([(Path.GetFileName(Environment.ProcessPath!), started)], asked);
        Assert.Contains("Kind: ended without exiting\n", report.Text);
        Assert.Contains("killed, force-quit", report.Text);
        // The ended run's marker is gone; the next run's own is there.
        Assert.Equal([next.MarkerPath], Markers());
        next.Exited();
        Assert.Empty(Markers());
    }

    [Fact]
    public void A_run_going_on_beside_is_left_alone()
    {
        using var first = Run();
        first.Start();
        using var second = Run();
        second.Start();
        Assert.Empty(second.Pending);
        Assert.Empty(Reports());
        Assert.Equal(2, Markers().Length);
        first.Exited();
        second.Exited();
        Assert.Empty(Markers());
    }

    [Fact]
    public void Only_the_newest_reports_are_kept()
    {
        var reported = new List<string>();
        using (var run = Run(keep: 3))
        {
            run.Start();
            for (var i = 0; i < 5; i++) reported.Add(run.Report(new InvalidOperationException($"Failure {i}."))!.Path);
        }
        Assert.Equal(reported[2..], Reports().Order(StringComparer.Ordinal));

        using var next = Run(keep: 2);
        next.Start();
        Assert.Equal(["System.InvalidOperationException: Failure 3.", "System.InvalidOperationException: Failure 4."], next.Pending.Select(r => r.Summary));
        Assert.Equal(2, Reports().Length);
        next.Exited();
    }

    [Fact]
    public void Another_thread_whose_exception_nothing_caught_is_reported_with_its_name()
    {
        using var run = Run();
        run.Start();
        var thread = new Thread(() => run.OnUnhandledException(null, new UnhandledExceptionEventArgs(new InvalidOperationException("On the worker."), true)))
        {
            Name = "Worker",
        };
        thread.Start();
        thread.Join();
        var text = File.ReadAllText(Assert.Single(Reports()));
        Assert.Matches(@"\nWhere: thread ""Worker"" \(\d+\): nothing caught it, and the process ended\n", text);
        Assert.Contains("System.InvalidOperationException: On the worker.", text);
    }

    [Fact]
    public void Reporting_never_throws_where_nothing_can_be_written()
    {
        // A file where the folder would be: nothing can be made or written in it.
        var blocked = Path.Combine(_folder, "blocked");
        File.WriteAllText(blocked, "");
        using var run = new CrashReporter(blocked, "Test App");
        run.Start();
        Assert.Empty(run.Pending);
        Assert.Null(run.MarkerPath);
        Assert.Null(run.Report(Thrown()));
        run.Exited();
    }

    [Fact]
    public void What_else_is_in_the_folder_never_stops_a_run_starting()
    {
        // A marker of a run that wrote nothing in it, one of another kind of file, a report that isn't one, a folder named as a report.
        File.WriteAllText(Path.Combine(_folder, ".run-1-empty"), "");
        File.WriteAllText(Path.Combine(_folder, ".run-2-junk"), "Executable: \nRun started: 2026-12-15T00:00:00Z\n\u0000\u0001");
        File.WriteAllBytes(Path.Combine(_folder, "crash-junk.txt"), [0xFF, 0xFE, 0x00, 0x41]);
        Directory.CreateDirectory(Path.Combine(_folder, "crash-folder.txt"));
        // As MacPlatform.FindCrashLog throws for an empty name.
        using var run = Run(findSystemCrashLog: (executable, since) => throw new ArgumentException("No executable named."));
        run.Start();
        Assert.NotNull(run.MarkerPath);
        // The two markers are reported (without what they don't say), the junk report read as best it can be.
        Assert.Equal(3, run.Pending.Count);
        Assert.Equal(2, run.Pending.Count(r => r.Kind == CrashReportKind.EndedWithoutExiting));
        Assert.All(run.Pending, r => Assert.Null(r.SystemCrashLog));
        run.Exited();
    }

    [Fact]
    public void Start_runs_once_and_the_settings_are_checked()
    {
        using var run = Run();
        run.Start();
        Assert.Throws<InvalidOperationException>(run.Start);
        Assert.Throws<ArgumentOutOfRangeException>(() => new CrashReporter(_folder, "Test App") { Keep = 0 });
        Assert.Throws<ArgumentException>(() => new CrashReporter(_folder, ""));
        run.Exited();
    }

    [Fact]
    public void The_app_is_handed_the_reports_of_earlier_runs_and_marks_them_handled()
    {
        using (var crashed = Run())
        {
            crashed.Start();
            crashed.Report(new InvalidOperationException("The first run failed."));
        }
        using (var killed = Run())
        {
            killed.Start();
        }

        using var reporter = Run();
        var app = new Application(() => Window("App", size: new Size(300, 200), content: () => Label("Hello")));
        Assert.Empty(app.CrashReports);
        app.CrashReporter = reporter;
        reporter.Start();
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        platform.Launch(app);
        Assert.Throws<InvalidOperationException>(() => app.CrashReporter = null);

        var count = -1;
        using var follow = new Effect(() => count = app.CrashReports.Count);
        Assert.Equal(2, count);
        Assert.Equal([CrashReportKind.Failed, CrashReportKind.EndedWithoutExiting], app.CrashReports.Select(r => r.Kind));
        Assert.Equal("System.InvalidOperationException: The first run failed.", app.CrashReports[0].Summary);

        var first = app.CrashReports[0];
        first.MarkHandled();
        Assert.Equal(1, count);
        Assert.False(File.Exists(first.Path));
        // A report whose file went meanwhile still leaves the list.
        var second = app.CrashReports[0];
        File.Delete(second.Path);
        second.MarkHandled();
        Assert.Equal(0, count);
        Assert.Empty(Reports());

        platform.Exit();
        reporter.Exited();
    }
}
