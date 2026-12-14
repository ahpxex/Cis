using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;

namespace Cis.Desktop.Tests;

/// <summary>
/// The crash reporter <see cref="DesktopApp.Run"/> runs beside an app that asks for crash reports
/// (<see cref="DesktopOptions.CrashReports"/>), the app launched here on the headless platform: the reports of earlier
/// runs handed to the app, a failure the platform tells reported before the app hears of it, the marker taken away as
/// the app exits.
/// </summary>
public sealed class CrashReportingTests : IDisposable
{
    private static readonly AppIdentity s_identity = new("Test App", "1.0 (7)", "com.example.test");
    private readonly string _folder = Directory.CreateTempSubdirectory("cis-desktop-crash-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string[] Reports() => Directory.GetFiles(_folder, "crash-*.txt");

    private string[] Markers() => Directory.GetFiles(_folder, ".run-*");

    /// <summary>An app that writes down what it is told, and whether the failure's report was written by then.</summary>
    private sealed class App(string folder) : Application(() => new Window { Title = "App" })
    {
        public List<string> Told { get; } = [];

        public bool ThrowsOnExiting { get; set; }

        public override void OnUnhandledException(Exception exception) =>
            Told.Add($"failed: {exception.Message}, reports {Directory.GetFiles(folder, "crash-*.txt").Length}");

        public override void OnExiting()
        {
            Told.Add("exiting");
            if (ThrowsOnExiting) throw new InvalidOperationException("Couldn't finish.");
        }
    }

    private CrashReportingApplication Start(App app, int keep = 10) =>
        CrashReportingApplication.Start(app, app, new CrashReportOptions { Keep = keep }, _folder, s_identity, findSystemCrashLog: null);

    [Fact]
    public void The_app_is_handed_a_started_reporter_with_the_reports_of_earlier_runs()
    {
        using (var earlier = new CrashReporter(_folder, "Test App"))
        {
            earlier.Start();
            earlier.Report(new InvalidOperationException("The earlier run failed."));
        }
        var app = new App(_folder);
        using var reporting = Start(app, keep: 4);

        Assert.Same(reporting.Reporter, app.CrashReporter);
        Assert.Equal(_folder, app.CrashReporter!.Folder);
        Assert.Equal("Test App", app.CrashReporter.AppName);
        Assert.Equal("1.0 (7)", app.CrashReporter.Version);
        Assert.Equal("com.example.test", app.CrashReporter.Identifier);
        Assert.Equal(4, app.CrashReporter.Keep);
        Assert.Equal("System.InvalidOperationException: The earlier run failed.", Assert.Single(app.CrashReports).Summary);
        Assert.Single(Markers());
        reporting.Reporter.Exited();
    }

    [Fact]
    public void A_failure_the_platform_tells_is_reported_before_the_app_hears_of_it()
    {
        var app = new App(_folder);
        using var reporting = Start(app);
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        platform.Launch(reporting);

        // The headless platform leaves a failure to its caller: told here as a desktop backend tells it.
        var failure = new InvalidOperationException("The list is gone.");
        ((IApplication)reporting).OnUnhandledException(failure);

        Assert.Equal(["failed: The list is gone., reports 1"], app.Told);
        var text = File.ReadAllText(Assert.Single(Reports()));
        Assert.Contains($"\nWhere: {CrashReportingApplication.PlatformFailure}\n", text);
        Assert.Contains("\nVersion: 1.0 (7)\n", text);
        Assert.Empty(Markers());
        // Rethrown by the backend's entry point, it isn't reported again.
        Assert.Null(reporting.Reporter.Report(failure, "Main"));
        Assert.Single(Reports());
    }

    [Fact]
    public void An_app_that_exits_takes_its_marker_away()
    {
        var app = new App(_folder);
        using (var reporting = Start(app))
        {
            var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
            platform.Launch(reporting);
            Assert.Single(Markers());
            Assert.True(platform.Exit());
        }
        Assert.Equal(["exiting"], app.Told);
        Assert.Empty(Markers());
        Assert.Empty(Reports());
    }

    [Fact]
    public void An_app_whose_exiting_throws_has_not_exited()
    {
        var app = new App(_folder) { ThrowsOnExiting = true };
        using (var reporting = Start(app))
        {
            var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
            platform.Launch(reporting);
            Assert.Throws<InvalidOperationException>(() => platform.Exit());
            // A desktop backend tells the failure next, which takes the marker away with its report; until then it stays.
            Assert.Single(Markers());
        }

        // Had it not been told, the next run finds the marker left.
        var next = new App(_folder);
        using var again = Start(next);
        Assert.Equal(CrashReportKind.EndedWithoutExiting, Assert.Single(next.CrashReports).Kind);
        again.Reporter.Exited();
    }

    [Fact]
    public void An_app_with_a_reporter_of_its_own_is_refused()
    {
        var app = new App(_folder);
        using var own = new CrashReporter(_folder, "Own");
        app.CrashReporter = own;
        Assert.Throws<ArgumentException>(() => Start(app));
        Assert.Empty(Markers());
    }
}
