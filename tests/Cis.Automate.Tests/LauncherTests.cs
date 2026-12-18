using System.Diagnostics;
using System.Globalization;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Automation;

namespace Cis.Automate.Tests;

/// <summary>
/// The launcher, starting real processes: shell scripts (cmd and PowerShell on Windows) stand in for apps, and the
/// automation server an app would serve is served by this test on the headless platform, at the socket the launcher
/// named in <c>CIS_AUTOMATION</c>.
/// </summary>
public sealed class LauncherTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cis-launch-").FullName;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private readonly Launcher _launcher;

    public LauncherTests()
    {
        _launcher = new Launcher(_root, _output, _error);
    }

    public void Dispose()
    {
        // Whatever a failed test left running.
        foreach (var folder in Directory.Exists(_root) ? Directory.GetDirectories(_root) : [])
        {
            if (Pid(Path.GetFileName(folder)) is { } pid && Alive(pid)) _launcher.StopAsync(Path.GetFileName(folder)).GetAwaiter().GetResult();
        }
        Directory.Delete(_root, recursive: true);
        _output.Dispose();
        _error.Dispose();
    }

    [Theory]
    [InlineData("Cis.Gallery", "dotnet", "artifacts/bin/Cis.Gallery/release/Cis.Gallery.dll")]
    [InlineData("Cis.Todo", "dotnet", "watch", "run", "--project", "samples/Cis.Todo", "--non-interactive", "--", "--sample")]
    [InlineData("Cis.Todo", "dotnet", "run", "--project", "samples/Cis.Todo/Cis.Todo.csproj")]
    [InlineData("Cis.Gallery", "artifacts/publish/Cis.Gallery/release_osx-arm64/Cis.Gallery")]
    [InlineData("my-app", "./my app")]
    public void An_app_is_named_after_its_project_or_assembly(string name, params string[] command) =>
        Assert.Equal(name, Launcher.NameFor(command));

    [Fact]
    public async Task An_app_that_exits_before_it_serves_says_so_with_the_end_of_its_log()
    {
        string[] command = OperatingSystem.IsWindows()
            ? ["cmd", "/c", "echo cannot open the library 1>&2 & exit 3"]
            : ["/bin/sh", "-c", "echo 'cannot open the library' >&2; exit 3"];
        var code = await _launcher.LaunchAsync("early", HeadlessPlatform.ScaledWait(TimeSpan.FromSeconds(20)), command);
        Assert.Equal(1, code);
        Assert.Contains("early (pid ", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("exited before it served automation", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("    cannot open the library", _error.ToString(), StringComparison.Ordinal);

        // Its folder is the user's alone.
        var folder = Path.Combine(_root, "early");
        Assert.Null(PrivateFolder.Problem(folder));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, new DirectoryInfo(folder).UnixFileMode);
    }

    [Fact]
    public async Task An_app_that_never_serves_is_left_running_and_stop_kills_it_and_launching_again_restarts_it()
    {
        // On Windows the shell stays as the app's process and waits for what it runs; stopping kills both.
        string[] command = OperatingSystem.IsWindows()
            ? ["cmd", "/c", "echo started & ping -n 61 127.0.0.1 > nul"]
            : ["/bin/sh", "-c", "echo started; exec sleep 60"];
        Assert.Equal(1, await _launcher.LaunchAsync("quiet", TimeSpan.FromSeconds(1), command));
        Assert.Contains("runs, but after 1 s it serves no window", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("    started", _error.ToString(), StringComparison.Ordinal);
        var first = Pid("quiet")!.Value;
        Assert.True(Alive(first));

        // Launching it again stops the one running first.
        Assert.Equal(1, await _launcher.LaunchAsync("quiet", TimeSpan.FromSeconds(1), command));
        Assert.Contains($"quiet runs already (pid {first}): stopping it first.", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("it didn't answer to close its windows, so it was killed", _output.ToString(), StringComparison.Ordinal);
        Assert.False(Alive(first));
        var second = Pid("quiet")!.Value;
        Assert.NotEqual(first, second);

        Assert.Equal(0, await _launcher.StopAsync("quiet"));
        Assert.False(Alive(second));
        Assert.Equal(0, await _launcher.StopAsync("quiet"));
        Assert.Contains($"quiet isn't running (pid {second} exited).", _output.ToString(), StringComparison.Ordinal);

        Assert.Equal(2, await _launcher.StopAsync("nothing"));
        Assert.Contains("nothing was launched as \"nothing\". Launched: quiet.", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_app_serving_a_window_is_launched_and_stop_closes_its_windows()
    {
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        var window = new Window { Title = "Main", InitialSize = new Size(200, 100), Content = new Label("Hello") };
        var app = new Application(() => window);
        platform.Launch(app);
        platform.RenderFrames();
        var socket = Path.Combine(_root, "served", "s");
        AutomationServer? server = null;
        window.Closed += () =>
        {
            // As an app's server ends with its last window.
            server?.Dispose();
            server = null;
        };

        // The app: says it started (a file beside the channel), waits for the channel CIS_AUTOMATION names to be served,
        // and exits once it no longer is (on Windows the path holds the file naming the pipe, there while it is
        // served), saying each in a file too (PowerShell's output to a file is written as it exits). The app here
        // serves only once it started, as a real one does: PowerShell can take seconds to start on a busy machine,
        // and would otherwise miss the whole time it was served, and wait for it forever.
        var started = Path.Combine(_root, "served", "started");
        string[] command = OperatingSystem.IsWindows()
            ? ["powershell", "-NoProfile", "-NonInteractive", "-Command",
                "$here = Split-Path $env:CIS_AUTOMATION; New-Item -ItemType File -Path (Join-Path $here 'started') | Out-Null; " +
                "while (-not (Test-Path -LiteralPath $env:CIS_AUTOMATION)) { Start-Sleep -Milliseconds 50 }; New-Item -ItemType File -Path (Join-Path $here 'saw-served') | Out-Null; " +
                "while (Test-Path -LiteralPath $env:CIS_AUTOMATION) { Start-Sleep -Milliseconds 50 }; New-Item -ItemType File -Path (Join-Path $here 'saw-ended') | Out-Null"]
            : ["/bin/sh", "-c", "here=$(dirname \"$CIS_AUTOMATION\"); touch \"$here/started\"; while [ ! -S \"$CIS_AUTOMATION\" ]; do sleep 0.05; done; touch \"$here/saw-served\"; " +
                "while [ -S \"$CIS_AUTOMATION\" ]; do sleep 0.05; done; touch \"$here/saw-ended\""];
        var launch = Task.Run(() => _launcher.LaunchAsync("served", HeadlessPlatform.ScaledWait(TimeSpan.FromSeconds(20)), command), TestContext.Current.CancellationToken);
        Wait(platform, () => File.Exists(started) || launch.IsCompleted);
        server = AutomationServer.Start(app, socket);
        Wait(platform, () => launch.IsCompleted);
        // Done by now: awaiting it doesn't wait.
        var launched = await launch;
        Assert.True(launched == 0, _error.ToString());
        Assert.Contains("Launched served (pid ", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("0: \"Main\" 200×100", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(socket, _launcher.SocketOf("served"));
        var pid = Pid("served")!.Value;
        // Stopped only once the app saw it served, so it is waiting for the end of it, as an app serving is.
        var sawServed = Path.Combine(_root, "served", "saw-served");
        Wait(platform, () => File.Exists(sawServed));

        var stop = Task.Run(() => _launcher.StopAsync("served"), TestContext.Current.CancellationToken);
        DateTime? unserved = null;
        Wait(platform, () =>
        {
            if (unserved is null && server is null) unserved = DateTime.Now;
            return stop.IsCompleted;
        });
        Assert.Equal(0, await stop);
        Assert.False(window.IsOpen);
        // Said in full when it fails: killed, the stand-in either never saw the channel end (still serving) or was slow
        // to exit; when each happened, the stand-in's files say.
        var stopped = $"Stopped served (pid {pid}): its windows closed and it exited.";
        string[] marks = ["started", "saw-served", "saw-ended"];
        Assert.True(_output.ToString().Contains(stopped, StringComparison.Ordinal),
            $"Expected \"{stopped}\" (at {DateTime.Now:o}, the channel no longer served at {unserved:o}). Output:\n{_output}\nErrors:\n{_error}\n" +
            $"The stand-in: {string.Join(", ", marks.Select(f => Path.Combine(_root, "served", f)).Select(f => File.Exists(f) ? $"{Path.GetFileName(f)} at {File.GetCreationTime(f):o}" : $"no {Path.GetFileName(f)}"))}");
        Assert.False(Alive(pid));
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void A_socket_in_a_folder_others_can_enter_is_not_used()
    {
        var folder = Path.Combine(_root, "open");
        Directory.CreateDirectory(folder);
        if (OperatingSystem.IsWindows())
        {
            var info = new DirectoryInfo(folder);
            var security = info.GetAccessControl();
            var everyone = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null);
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(everyone,
                System.Security.AccessControl.FileSystemRights.Traverse, System.Security.AccessControl.AccessControlType.Allow));
            info.SetAccessControl(security);
            var refused = Assert.Throws<IOException>(() => _launcher.SocketOf("open"));
            Assert.Contains($"is open to {everyone.Value} as well", refused.Message, StringComparison.Ordinal);
        }
        else
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherExecute);
            var refused = Assert.Throws<IOException>(() => _launcher.SocketOf("open"));
            Assert.Contains("is open to other users (mode 701)", refused.Message, StringComparison.Ordinal);
        }

        var link = Path.Combine(_root, "link");
        Directory.CreateSymbolicLink(link, Directory.CreateTempSubdirectory("cis-elsewhere-").FullName);
        Assert.Contains("is a link", Assert.Throws<IOException>(() => _launcher.SocketOf("link")).Message, StringComparison.Ordinal);

        Assert.True(PrivateFolder.TryCreate(Path.Combine(_root, "own"), out var problem), problem);
        Assert.Equal(Path.Combine(_root, "own", "s"), _launcher.SocketOf("own"));
    }

    /// <summary>
    /// Runs the app's UI thread until <paramref name="condition"/> holds. What it waits for is done by the launcher on
    /// other threads and by the process it launched, which post nothing to wake the headless loop, so a timer does,
    /// for the condition to be checked again.
    /// </summary>
    private static void Wait(HeadlessPlatform platform, Func<bool> condition)
    {
        using var ticker = new Timer(_ => platform.Dispatcher.Post(() => { }), null, 0, 50);
        platform.RunUntil(condition, TimeSpan.FromSeconds(20));
    }

    private int? Pid(string name)
    {
        var path = Path.Combine(_root, name, "pid");
        return File.Exists(path) ? int.Parse(File.ReadAllText(path).Split(' ')[0], CultureInfo.InvariantCulture) : null;
    }

    private static bool Alive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
