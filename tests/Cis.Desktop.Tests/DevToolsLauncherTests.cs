using Cis.Platform.Headless;
using Cis.UI;

namespace Cis.Desktop.Tests;

/// <summary>
/// Opening DevTools with the shortcut, with a stand-in for DevTools (tests/Cis.Desktop.DevToolsStandIn), run from where
/// it was built: it writes down in the test's folder (a file of its own in the folder its STAND_IN_RUNS variable names)
/// how it was started (its arguments, the variables it was given) and waits to be stopped. It is an assembly, so the launcher runs it on the dotnet host, as it runs DevTools in a
/// development build. The tests in this class set the process's own environment, so they run one at a time.
/// </summary>
[Collection(nameof(DevToolsLauncherTests))]
[CollectionDefinition(nameof(DevToolsLauncherTests), DisableParallelization = true)]
public sealed class DevToolsLauncherTests : IDisposable
{
    private const string StandIn = "Cis.Desktop.DevToolsStandIn";
    private readonly ShortFolder _folder = new();
    private readonly HeadlessPlatform _platform = new(new HeadlessOptions());
    private readonly List<int> _activated = new();
    // ERROR_SHARING_VIOLATION as an HRESULT: another process has the file open in a way that shuts this one out.
    private const int SharingViolation = unchecked((int)0x80070020);

    private readonly List<DevToolsLauncher> _launchers = new();
    private bool _finishedLaunching = true;

    public DevToolsLauncherTests()
    {
        // It is built next to this assembly: artifacts/bin/<project>/<configuration>/. It records only the variables
        // the launcher withholds and the test's own, not every CIS_ one: the test run's own (CIS_REQUIRE_METAL,
        // CIS_WAIT_SCALE) pass to DevTools as they should.
        var built = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", StandIn, new DirectoryInfo(AppContext.BaseDirectory).Name));
        StandInAssembly = Path.Combine(built, StandIn + ".dll");
        Directory.CreateDirectory(Runs);
        System.Environment.SetEnvironmentVariable("STAND_IN_RUNS", Runs);
    }

    private string StandInAssembly { get; }

    private string Runs => Path.Combine(_folder.Path, "runs");

    public void Dispose()
    {
        foreach (var launcher in _launchers)
        {
            // The process killed is the one waited for: Running is null once it has exited, which may be before the
            // wait, and its files can't be deleted on Windows until it has.
            if (launcher.Running is { } running)
            {
                running.Kill();
                running.WaitForExit();
            }
            launcher.Dispose();
        }
        System.Environment.SetEnvironmentVariable("STAND_IN_RUNS", null);
        _folder.Dispose();
    }

    private DevToolsLauncher Launcher(string? path = null)
    {
        var launcher = new DevToolsLauncher(new DevToolsCommand(path ?? StandInAssembly), "/tmp/s/app.sock", _platform.Dispatcher, id =>
        {
            _activated.Add(id);
            return _finishedLaunching;
        });
        _launchers.Add(launcher);
        return launcher;
    }

    /// <summary>
    /// The runs the stand-in wrote down, in the order they started, each a list of its lines without the closing "end",
    /// once <paramref name="count"/> have.
    /// </summary>
    private List<List<string>> WaitForRuns(int count)
    {
        var limit = DateTime.UtcNow + HeadlessPlatform.DefaultWait;
        while (true)
        {
            var runs = ReadRuns();
            if (runs is not null && runs.Count >= count)
            {
                foreach (var run in runs) Assert.Equal("end", run[^1]);
                return runs.Select(run => run[..^1].ToList()).ToList();
            }
            Assert.True(DateTime.UtcNow < limit, $"DevTools didn't start {count} times; it wrote: {(runs is null ? "a run still held by another process" : string.Join(" | ", runs.Select(run => string.Join(" ", run))))}");
            Thread.Sleep(20);
        }
    }

    /// <summary>
    /// The runs written so far; null while one can't be read yet. A run is renamed into place once whole, yet on Windows
    /// another process may still hold it a moment (the system's scanning of new files, as seen on CI), shutting a reader
    /// out: it is read on the next try.
    /// </summary>
    private List<string[]>? ReadRuns()
    {
        var runs = new List<string[]>();
        foreach (var file in Directory.GetFiles(Runs, "*.run").Order(StringComparer.Ordinal))
        {
            try
            {
                runs.Add(File.ReadAllLines(file));
            }
            catch (IOException e) when (e.HResult == SharingViolation)
            {
                return null;
            }
        }
        return runs;
    }

    [Fact]
    public void It_starts_DevTools_on_the_apps_socket_and_brings_it_to_the_front()
    {
        var launcher = Launcher();

        launcher.Open(new Window());

        var run = Assert.Single(WaitForRuns(1));
        Assert.Equal("args:--target /tmp/s/app.sock --close-with-target", run[0]);
        Assert.Equal(1, launcher.Started);
        Assert.Equal([launcher.Running!.Id], _activated);
    }

    [Fact]
    public void Pressed_again_while_DevTools_runs_it_brings_that_one_to_the_front_and_after_it_quit_starts_another()
    {
        var launcher = Launcher();
        launcher.Open(new Window());
        var first = launcher.Running!;
        var firstId = first.Id;
        _ = WaitForRuns(1);

        launcher.Open(new Window());
        Assert.Equal(1, launcher.Started);
        Assert.Equal([firstId, firstId], _activated);

        first.Kill();
        first.WaitForExit();
        launcher.Open(new Window());
        Assert.Equal(2, launcher.Started);
        Assert.NotEqual(firstId, launcher.Running!.Id);
        Assert.Equal(2, WaitForRuns(2).Count);
    }

    [Fact]
    public void It_asks_DevTools_to_the_front_until_it_has_finished_launching()
    {
        var launcher = Launcher();
        _finishedLaunching = false;
        launcher.Open(new Window());
        Assert.Single(_activated);

        _platform.AdvanceTime(DevToolsLauncher.ActivationInterval * 3);
        Assert.Equal(4, _activated.Count);

        _finishedLaunching = true;
        _platform.AdvanceTime(DevToolsLauncher.ActivationInterval);
        _platform.AdvanceTime(DevToolsLauncher.ActivationInterval * 5);
        Assert.Equal(5, _activated.Count);
    }

    [Fact]
    public void It_stops_asking_once_DevTools_has_taken_too_long_to_launch()
    {
        var launcher = Launcher();
        _finishedLaunching = false;
        launcher.Open(new Window());

        _platform.AdvanceTime(DevToolsLauncher.ActivationLimit);
        var asked = _activated.Count;
        Assert.Equal(1 + (int)(DevToolsLauncher.ActivationLimit / DevToolsLauncher.ActivationInterval), asked);
        _platform.AdvanceTime(DevToolsLauncher.ActivationInterval * 10);
        Assert.Equal(asked, _activated.Count);
    }

    [Fact]
    public void DevTools_gets_neither_the_apps_socket_nor_its_DevTools_nor_what_dotnet_watch_set_for_the_app()
    {
        string[] withheld = ["CIS_AUTOMATION", "CIS_DEVTOOLS", "DOTNET_WATCH", "DOTNET_WATCH_ITERATION", "DOTNET_WATCH_HOTRELOAD_NAMEDPIPE_NAME",
            "DOTNET_STARTUP_HOOKS", "DOTNET_MODIFIABLE_ASSEMBLIES", "DOTNET_HOTRELOAD_NAMEDPIPE_NAME"];
        try
        {
            foreach (var name in withheld) System.Environment.SetEnvironmentVariable(name, "set");
            System.Environment.SetEnvironmentVariable("CISTEST_KEPT", "kept");
            var launcher = Launcher();

            launcher.Open(new Window());

            var run = Assert.Single(WaitForRuns(1));
            Assert.Equal(["env:CISTEST_KEPT=kept"], run.Where(l => l.StartsWith("env:", StringComparison.Ordinal)));
        }
        finally
        {
            foreach (var name in withheld) System.Environment.SetEnvironmentVariable(name, null);
            System.Environment.SetEnvironmentVariable("CISTEST_KEPT", null);
        }
    }

    [Fact]
    public void A_DevTools_that_isnt_there_starts_nothing()
    {
        var launcher = Launcher(Path.Combine(_folder.Path, "missing"));

        launcher.Open(new Window());

        Assert.Equal(0, launcher.Started);
        Assert.Null(launcher.Running);
        Assert.Empty(_activated);
    }
}
