using System.Collections;
using System.Diagnostics;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The helper that runs a program after the app ends (<see cref="LinuxRelaunch"/>), on a harmless program of the test's
/// own: a script in a temporary folder that writes down where it runs, its arguments, its environment, its session,
/// signals and open files. The test process can't end, so it closes the pipe as its end would.
/// </summary>
public sealed class RelaunchTests : IDisposable
{
    // Characters a shell would act on, were a path or an argument ever read as part of a command.
    private const string Awkward = "a b \"c\" 'd' $HOME `id` ; e & f | g * \\h";

    private readonly string _root = Directory.CreateTempSubdirectory("cis-relaunch-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>
    /// A script at a new path in <paramref name="folder"/> that writes to <paramref name="marker"/>: its current folder,
    /// its arguments (one a line, between <c>[</c> and <c>]</c>), whether its session is its own, its ignored and blocked
    /// signals, what its descriptors are, and its environment; written whole, then moved into place.
    /// </summary>
    internal static string Recorder(string folder, string marker)
    {
        var script = Path.Combine(folder, $"record-{Guid.NewGuid():N}.sh");
        File.WriteAllText(script, $$"""
            #!/bin/sh
            out='{{marker.Replace("'", "'\\''", StringComparison.Ordinal)}}'
            # First, before the shell opens anything of its own; find writes the file itself, so the shell redirects nothing.
            find /proc/$$/fd -mindepth 1 -fprintf "$out.fds" 'fd %f %l\n'
            sid=$(cut -d' ' -f6 /proc/$$/stat)
            {
              pwd
              for a in "$@"; do printf '[%s]\n' "$a"; done
              [ "$sid" = "$$" ] && echo own-session || echo shared-session
              # Read by the shell itself: a child reading /proc/$$/status would race the shell, which blocks every
              # signal while it waits for a child (dash does), and could see that mask instead of the one it was given.
              while IFS= read -r line; do
                case "$line" in SigIgn:*|SigBlk:*) printf '%s\n' "$line" ;; esac
              done < /proc/$$/status
              cat "$out.fds"
              env
            } > "$out.part"
            rm "$out.fds"
            mv "$out.part" "$out"

            """);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return script;
    }

    /// <summary>The marker's lines once the program started has written it (up to 10 seconds).</summary>
    internal static string[] WaitForMarker(string marker)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!File.Exists(marker))
        {
            Assert.True(DateTime.UtcNow < deadline, "The program didn't run.");
            Thread.Sleep(50);
        }
        return File.ReadAllLines(marker);
    }

    private string Marker => Path.Combine(_root, "ran.txt");

    [Fact]
    public void The_program_runs_in_the_home_folder_once_the_pipe_closes_as_a_launcher_starts_one()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, Awkward)).FullName;
        var variable = $"CIS_RELAUNCH_TEST_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(variable, "passed on");
        var script = Recorder(folder, Marker);
        LinuxRelaunch relaunch;
        try
        {
            relaunch = LinuxRelaunch.Start(script, ["one", Awkward, ""]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }

        Thread.Sleep(300);
        Assert.False(File.Exists(Marker));
        relaunch.CloseAsIfExited();
        Assert.Equal(0, relaunch.Wait());
        var lines = WaitForMarker(Marker);

        Assert.Equal(Environment.GetEnvironmentVariable("HOME"), lines[0]);
        // Each argument as it was given, none read by a shell.
        Assert.Equal(["[one]", $"[{Awkward}]", "[]"], lines[1..4]);
        Assert.Contains("own-session", lines);
        // Every signal at its default action and none blocked, whatever this process ignores (SIGPIPE, as .NET does).
        Assert.Contains("SigIgn:\t0000000000000000", lines);
        Assert.Contains("SigBlk:\t0000000000000000", lines);
        // Nothing of this process open: its input /dev/null rather than the pipe, its outputs /dev/null; the script's
        // own file, which the shell running it opens, aside.
        var descriptors = lines.Where(line => line.StartsWith("fd ", StringComparison.Ordinal)).ToArray();
        Assert.Contains("fd 0 /dev/null", descriptors);
        Assert.Contains("fd 1 /dev/null", descriptors);
        Assert.Contains("fd 2 /dev/null", descriptors);
        Assert.All(descriptors.Where(line => !line.StartsWith("fd 0 ", StringComparison.Ordinal) && !line.StartsWith("fd 1 ", StringComparison.Ordinal) && !line.StartsWith("fd 2 ", StringComparison.Ordinal)),
            line => Assert.EndsWith(" " + script, line, StringComparison.Ordinal));
        // This process's environment.
        Assert.Contains($"{variable}=passed on", lines);
    }

    [Fact]
    public void The_launchs_own_tokens_arent_passed_on()
    {
        var variables = new Hashtable
        {
            ["PATH"] = "/usr/bin:/bin",
            ["XDG_ACTIVATION_TOKEN"] = "spent",
            ["DESKTOP_STARTUP_ID"] = "spent too",
            ["WAYLAND_DISPLAY"] = "wayland-1",
        };
        Assert.Equal(["PATH=/usr/bin:/bin", "WAYLAND_DISPLAY=wayland-1"], LinuxRelaunch.ProgramEnvironment(variables).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Cancelled_the_program_never_runs()
    {
        var relaunch = LinuxRelaunch.Start(Recorder(_root, Marker), []);
        relaunch.Cancel();
        relaunch.Cancel();
        Thread.Sleep(300);
        Assert.False(File.Exists(Marker));
        // Closing the pipe afterwards changes nothing: the helper is gone.
        relaunch.CloseAsIfExited();
        Thread.Sleep(300);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public void A_process_started_afterwards_doesnt_hold_the_pipe_open()
    {
        var relaunch = LinuxRelaunch.Start(Recorder(_root, Marker), []);
        // A program the app starts later (still running when the app ends) inherits nothing of the pipe.
        using var later = Process.Start(new ProcessStartInfo("sleep", "30") { UseShellExecute = false })!;
        try
        {
            relaunch.CloseAsIfExited();
            Assert.Equal(0, relaunch.Wait());
            WaitForMarker(Marker);
            Assert.False(later.HasExited);
        }
        finally
        {
            later.Kill();
            later.WaitForExit();
        }
    }

    [Fact]
    public void A_program_is_named_by_its_full_path()
    {
        Assert.Throws<ArgumentException>(() => LinuxRelaunch.Start("notes", []));
    }
}
