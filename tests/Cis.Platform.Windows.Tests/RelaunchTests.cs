using System.Diagnostics;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The helper that acts after the app ends, on a harmless program of the test's own: a script in a temporary folder that
/// writes down its current folder and environment. The test process can't end, so it closes the pipe as its end would.
/// </summary>
public sealed class RelaunchTests : IDisposable
{
    // Characters cmd would act on, were a path ever read as part of its command.
    private const string Awkward = "a & b %PATH% !x! ^c (d) ; e";

    private readonly string _root = Directory.CreateTempSubdirectory("cis-relaunch-").FullName;

    /// <remarks>
    /// The recorder is started without waiting and ends just after it writes its marker, so the test can get here while it
    /// still runs, its current folder in <see cref="_root"/> (which Windows won't remove then): the removal is tried again
    /// for up to 10 seconds.
    /// </remarks>
    public void Dispose()
    {
        foreach (var folder in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories))
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) Directory.Delete(folder);
        }
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                Directory.Delete(_root, recursive: true);
                return;
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>
    /// A script at a new path in <paramref name="folder"/> (whose path must be plain: <c>start</c> runs a script with
    /// <c>cmd /k</c>, which can't take one whose path has an <c>&amp;</c> or a parenthesis) that writes its current folder
    /// to <paramref name="marker"/> on the first line, then its environment, and ends.
    /// </summary>
    internal static string Recorder(string folder, string marker)
    {
        var script = System.IO.Path.Combine(folder, $"record-{Guid.NewGuid():N}.cmd");
        File.WriteAllText(script, $"@echo off\r\ncd > \"{marker}.part\"\r\nset >> \"{marker}.part\"\r\nmove /y \"{marker}.part\" \"{marker}\" > nul\r\nexit\r\n");
        return script;
    }

    /// <summary>The marker's lines once the program started without waiting has written it (up to 10 seconds).</summary>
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

    private string Marker => System.IO.Path.Combine(_root, "ran.txt");

    private string Folder => Directory.CreateDirectory(System.IO.Path.Combine(_root, Awkward)).FullName;

    [Fact]
    public void The_program_runs_in_its_folder_once_the_pipe_closes_and_no_path_is_read_as_a_command()
    {
        var folder = Folder;
        var relaunch = WinAfterExit.Relaunch(Recorder(_root, Marker), folder);

        Thread.Sleep(300);
        Assert.False(File.Exists(Marker));
        relaunch.CloseAsIfExited();
        Assert.Equal(0, relaunch.Wait());

        var lines = WaitForMarker(Marker);
        Assert.Equal(folder, lines[0]);
        // Nothing of the awkward name ran: the folder is empty, and beside it are the script and what it wrote.
        Assert.Empty(Directory.GetFileSystemEntries(folder));
        Assert.Equal(3, Directory.GetFileSystemEntries(_root).Length);
    }

    [Fact]
    public void The_program_gets_the_users_own_environment_and_nothing_of_the_apps()
    {
        const string Name = "CIS_RELAUNCH_TEST_SHOULD_NOT_PASS";
        Environment.SetEnvironmentVariable(Name, "leaked");
        try
        {
            var relaunch = WinAfterExit.Relaunch(Recorder(_root, Marker), Folder);
            relaunch.CloseAsIfExited();
            Assert.Equal(0, relaunch.Wait());
        }
        finally
        {
            Environment.SetEnvironmentVariable(Name, null);
        }

        var environment = WaitForMarker(Marker).Skip(1).ToList();
        Assert.Contains($"USERPROFILE={Environment.GetEnvironmentVariable("USERPROFILE")}", environment, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(environment, line => line.StartsWith(Name, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(environment, line => line.StartsWith("CIS_RUN_", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Cancelled_it_runs_nothing()
    {
        var relaunch = WinAfterExit.Relaunch(Recorder(_root, Marker), Folder);
        relaunch.Cancel();
        // Cancel waited for the helper to end.
        relaunch.Cancel();
        relaunch.CloseAsIfExited();
        Thread.Sleep(500);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public void A_process_started_afterwards_doesnt_hold_the_pipe_open()
    {
        var relaunch = WinAfterExit.Relaunch(Recorder(_root, Marker), Folder);
        // Started as .NET starts a process, inheriting what is inheritable.
        using var later = Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /q /k")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;
        try
        {
            relaunch.CloseAsIfExited();
            Assert.Equal(0, relaunch.Wait());
            Assert.Equal(Folder, WaitForMarker(Marker)[0]);
            Assert.False(later.HasExited);
        }
        finally
        {
            later.Kill();
            later.WaitForExit();
        }
    }

    [Fact]
    public void A_folder_is_removed_after_the_process_ends_and_no_junction_in_it_is_followed()
    {
        var folder = Folder;
        File.WriteAllText(System.IO.Path.Combine(folder, "app.exe"), "app");
        var outside = Directory.CreateDirectory(System.IO.Path.Combine(_root, "precious")).FullName;
        File.WriteAllText(System.IO.Path.Combine(outside, "keep.txt"), "keep");
        // Made where cmd can name it, then moved in (moving a junction moves the link).
        UpdateInstallerTests.Junction(System.IO.Path.Combine(_root, "link"), outside);
        Directory.Move(System.IO.Path.Combine(_root, "link"), System.IO.Path.Combine(folder, "link"));

        var removal = WinAfterExit.RemoveFolder(folder);
        Thread.Sleep(300);
        Assert.True(Directory.Exists(folder));
        removal.CloseAsIfExited();
        Assert.Equal(0, removal.Wait());

        Assert.False(Directory.Exists(folder));
        Assert.Equal("keep", File.ReadAllText(System.IO.Path.Combine(outside, "keep.txt")));
    }

    [Fact]
    public void A_folder_whose_program_is_still_held_as_the_process_ends_is_removed_once_it_is_let_go()
    {
        var folder = Folder;
        var program = System.IO.Path.Combine(folder, "app.exe");
        File.WriteAllText(program, "app");
        // As the system holds a program's file a moment after its process's handles close.
        var held = new FileStream(program, FileMode.Open, FileAccess.Read, FileShare.Read);
        var removal = WinAfterExit.RemoveFolder(folder);
        removal.CloseAsIfExited();
        Thread.Sleep(1500);
        Assert.True(File.Exists(program));
        held.Dispose();

        Assert.Equal(0, removal.Wait(30_000));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void Only_full_paths_are_acted_on()
    {
        Assert.Throws<ArgumentException>(() => WinAfterExit.Relaunch("Notes.exe", _root));
        Assert.Throws<ArgumentException>(() => WinAfterExit.Relaunch(System.IO.Path.Combine(_root, "Notes.exe"), "Apps"));
        Assert.Throws<ArgumentException>(() => WinAfterExit.RemoveFolder(@"Apps\Notes"));
    }
}
