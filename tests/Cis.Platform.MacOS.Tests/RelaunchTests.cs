using System.Diagnostics;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The relaunch helper on a harmless program of the test's own: a script in a temporary folder that writes down its
/// arguments and environment. The test process can't end, so it closes the pipe as its end would.
/// </summary>
public sealed class RelaunchTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cis-relaunch-").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>
    /// A script at a new path in <paramref name="folder"/> that writes its arguments to <paramref name="marker"/> on one
    /// line, each followed by <c>|</c>, and then its environment.
    /// </summary>
    internal static string Recorder(string folder, string marker)
    {
        Assert.DoesNotContain('\'', marker);
        var script = System.IO.Path.Combine(folder, $"record-{Guid.NewGuid():N}.sh");
        File.WriteAllText(script, $"#!/bin/sh\n{{ printf '%s|' \"$@\"; printf '\\n'; env; }} > '{marker}.part'\nmv '{marker}.part' '{marker}'\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return script;
    }

    private string Marker => System.IO.Path.Combine(_root, "ran.txt");

    [Fact]
    public void The_program_runs_once_the_pipe_closes_with_its_arguments_as_they_are()
    {
        // Arguments the shell would act on, were they ever read as script.
        string[] arguments = ["-n", "/Applications/My Notes.app", "$(touch pwned)", "a\"b'c", "; exit 1", ""];
        var relaunch = MacRelaunch.Start(Recorder(_root, Marker), arguments);

        Thread.Sleep(300);
        Assert.False(File.Exists(Marker));
        relaunch.CloseAsIfExited();
        Assert.Equal(0, relaunch.Wait());

        var lines = File.ReadAllLines(Marker);
        Assert.Equal(string.Join("", arguments.Select(a => a + "|")), lines[0]);
        Assert.False(File.Exists(System.IO.Path.Combine(_root, "pwned")));
        Assert.False(File.Exists("pwned"));
    }

    [Fact]
    public void The_program_gets_a_fixed_environment_and_nothing_else_of_the_apps()
    {
        const string Name = "CIS_RELAUNCH_TEST_SHOULD_NOT_PASS";
        Environment.SetEnvironmentVariable(Name, "leaked");
        try
        {
            var relaunch = MacRelaunch.Start(Recorder(_root, Marker), []);
            relaunch.CloseAsIfExited();
            Assert.Equal(0, relaunch.Wait());
        }
        finally
        {
            Environment.SetEnvironmentVariable(Name, null);
        }

        var environment = File.ReadAllLines(Marker).Skip(1).ToList();
        Assert.Contains("PATH=/usr/bin:/bin:/usr/sbin:/sbin", environment);
        Assert.DoesNotContain(environment, line => line.StartsWith(Name, StringComparison.Ordinal));
        Assert.DoesNotContain(environment, line => line.StartsWith("DYLD_", StringComparison.Ordinal) || line.StartsWith("DOTNET_", StringComparison.Ordinal));
        Assert.Contains($"HOME={Environment.GetEnvironmentVariable("HOME")}", environment);
    }

    [Fact]
    public void Cancelled_it_runs_nothing()
    {
        var relaunch = MacRelaunch.Start(Recorder(_root, Marker), ["x"]);
        relaunch.Cancel();
        // Cancel waited for the helper to end.
        Assert.False(File.Exists(Marker));
        relaunch.Cancel();
        relaunch.CloseAsIfExited();
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public void A_process_started_afterwards_doesnt_hold_the_pipe_open()
    {
        var relaunch = MacRelaunch.Start(Recorder(_root, Marker), ["after"]);
        using var later = Process.Start(new ProcessStartInfo("/bin/sleep", "30") { UseShellExecute = false })!;
        try
        {
            relaunch.CloseAsIfExited();
            Assert.Equal(0, relaunch.Wait());
            Assert.StartsWith("after|", File.ReadAllLines(Marker)[0], StringComparison.Ordinal);
            Assert.False(later.HasExited);
        }
        finally
        {
            later.Kill();
            later.WaitForExit();
        }
    }

    [Fact]
    public void Only_a_full_path_is_run()
    {
        Assert.Throws<ArgumentException>(() => MacRelaunch.Start("open", ["-n"]));
        Assert.Throws<ArgumentException>(() => MacRelaunch.Start("bin/open", ["-n"]));
    }
}
