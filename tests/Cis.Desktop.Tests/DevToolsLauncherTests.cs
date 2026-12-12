using Cis.Platform.Headless;
using Cis.UI;

namespace Cis.Desktop.Tests;

/// <summary>
/// Opening DevTools with the shortcut, with a stand-in for DevTools: a script that writes down how it was started (its
/// arguments, the variables it was given) and waits to be stopped. The tests in this class set the process's own
/// environment, so they run one at a time.
/// </summary>
[Collection(nameof(DevToolsLauncherTests))]
[CollectionDefinition(nameof(DevToolsLauncherTests), DisableParallelization = true)]
public sealed class DevToolsLauncherTests : IDisposable
{
    private readonly ShortFolder _folder = new();
    private readonly HeadlessPlatform _platform = new(new HeadlessOptions());
    private readonly List<int> _activated = new();
    private readonly List<DevToolsLauncher> _launchers = new();
    private bool _finishedLaunching = true;

    public DevToolsLauncherTests()
    {
        Script = Path.Combine(_folder.Path, "devtools");
        // It records only the variables the launcher withholds and the test's own, not every CIS_ one: the test run's
        // own (CIS_REQUIRE_METAL, CIS_WAIT_SCALE) pass to DevTools as they should.
        File.WriteAllText(Script, """
            #!/bin/sh
            out="$(dirname "$0")/runs.txt"
            {
              echo "args:$*"
              env | grep -E '^(CIS_AUTOMATION|CIS_DEVTOOLS|DOTNET_WATCH[A-Z_]*|DOTNET_STARTUP_HOOKS|DOTNET_MODIFIABLE_ASSEMBLIES|DOTNET_HOTRELOAD[A-Z_]*|CISTEST_[A-Z_]*)=' | sort | sed 's/^/env:/'
              echo "end"
            } >> "$out"
            exec sleep 60
            """);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private string Script { get; }

    private string Runs => Path.Combine(_folder.Path, "runs.txt");

    public void Dispose()
    {
        foreach (var launcher in _launchers)
        {
            launcher.Running?.Kill();
            launcher.Running?.WaitForExit();
            launcher.Dispose();
        }
        _folder.Dispose();
    }

    private DevToolsLauncher Launcher(string? path = null)
    {
        var launcher = new DevToolsLauncher(new DevToolsCommand(path ?? Script), "/tmp/s/app.sock", _platform.Dispatcher, id =>
        {
            _activated.Add(id);
            return _finishedLaunching;
        });
        _launchers.Add(launcher);
        return launcher;
    }

    /// <summary>The runs the stand-in wrote down, each a list of its lines, once <paramref name="count"/> have finished writing.</summary>
    private List<List<string>> WaitForRuns(int count)
    {
        var limit = DateTime.UtcNow + HeadlessPlatform.DefaultWait;
        while (true)
        {
            var lines = File.Exists(Runs) ? File.ReadAllLines(Runs) : [];
            if (lines.Count(l => l == "end") >= count)
            {
                var runs = new List<List<string>> { new() };
                foreach (var line in lines)
                {
                    if (line == "end") runs.Add(new());
                    else runs[^1].Add(line);
                }
                runs.RemoveAt(runs.Count - 1);
                return runs;
            }
            Assert.True(DateTime.UtcNow < limit, $"DevTools didn't start {count} times; it wrote: {string.Join(" | ", lines)}");
            Thread.Sleep(20);
        }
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
