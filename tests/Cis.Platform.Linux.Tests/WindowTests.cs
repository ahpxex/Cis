using System.Diagnostics;
using System.Text;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The backend end to end, in a real compositor: <c>Cis.Platform.Linux.WindowTests</c> runs <see cref="LinuxPlatform"/>
/// in a process of its own, in a headless sway this test starts for it, and checks frames and pixels, the keyboard and
/// the pointer through sway's virtual input devices, the clipboard with another client, sizes, full screen, the output's
/// scale changing and the compositor closing the window; it exits with 0 when everything it checked held, its output
/// saying what failed otherwise.
/// </summary>
/// <remarks>
/// The sway is always one of the test's own, never the session's: the tests change the output's scale and close windows
/// by their title. It renders with pixman and has no input devices or display of its own, so it needs no GPU and no
/// seat. Without sway installed there is nothing to run the window in, and the test is skipped saying so, unless
/// <c>CIS_REQUIRE_SWAY=1</c> (CI sets it) makes that a failure.
/// </remarks>
public class WindowTests
{
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(120 * WaitScale);

    private static double WaitScale =>
        double.TryParse(Environment.GetEnvironmentVariable("CIS_WAIT_SCALE"), out var scale) && scale > 0 ? scale : 1;

    /// <param name="renderer">
    /// <c>OpenGL</c>, the default, which falls back on the CPU renderer where no OpenGL 4.5 context can be made (so the
    /// run checks OpenGL only with <c>CIS_REQUIRE_OPENGL=1</c>); or <c>Software</c>, as <c>CIS_RENDERER=software</c> asks.
    /// </param>
    [Theory]
    [InlineData("OpenGL")]
    [InlineData("Software")]
    public async Task A_real_window_draws_takes_input_resizes_and_closes(string renderer)
    {
        // The host is built next to this assembly: artifacts/bin/<project>/<configuration>/.
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Name;
        var host = System.IO.Path.GetFullPath(System.IO.Path.Combine(
            AppContext.BaseDirectory, "..", "..", "Cis.Platform.Linux.WindowTests", configuration, "Cis.Platform.Linux.WindowTests.dll"));
        Assert.True(File.Exists(host), $"The window test host was not built: {host}");

        if (FindOnPath("sway") is not { } sway)
        {
            const string Missing = "sway isn't installed: there is no compositor to run the window tests in.";
            if (Environment.GetEnvironmentVariable("CIS_REQUIRE_SWAY") == "1") Assert.Fail(Missing);
            Assert.Skip(Missing);
            return;
        }
        using var compositor = HeadlessSway.Start(sway);

        var start = new ProcessStartInfo(DotnetHost(), [host])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        compositor.SetEnvironment(start);
        if (renderer == "Software") start.Environment["CIS_RENDERER"] = "software";
        else start.Environment.Remove("CIS_RENDERER");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(s_patience);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"The window test host did not exit within {s_patience.TotalSeconds} s.\n{await output}\n{await errors}\n{compositor.Log}");
        }
        Assert.True(process.ExitCode == 0, $"The window test host exited with {process.ExitCode}.\n{await output}\n{await errors}\n{compositor.Log}");
        var drew = (await output).Split('\n').FirstOrDefault(line => line.StartsWith("renderer: ", StringComparison.Ordinal))?["renderer: ".Length..].Trim();
        if (renderer == "Software" || Environment.GetEnvironmentVariable("CIS_REQUIRE_OPENGL") == "1")
        {
            Assert.True(drew == renderer, $"The window drew with {drew ?? "no renderer said"}, not {renderer}.\n{await output}");
        }
        else if (drew != renderer)
        {
            Assert.Skip($"Every check passed, but with the {drew} renderer: no OpenGL 4.5 context could be made here.");
        }
        var notChecked = (await output).Split('\n').Where(line => line.StartsWith("NOT CHECKED: ", StringComparison.Ordinal)).ToList();
        if (notChecked.Count > 0) Assert.Skip($"Every other check passed, but some could not be made here:\n{string.Join('\n', notChecked)}");
    }

    private static string? FindOnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => System.IO.Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);

    /// <summary>
    /// The <c>dotnet</c> that runs this test: <c>DOTNET_HOST_PATH</c> when the SDK set it, else the one whose shared
    /// runtime is loaded (dotnet/shared/Microsoft.NETCore.App/&lt;version&gt;/). Not whatever is first on the path.
    /// </summary>
    private static string DotnetHost()
    {
        var fromSdk = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(fromSdk) && File.Exists(fromSdk)) return fromSdk;
        var runtime = System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        return System.IO.Path.GetFullPath(System.IO.Path.Combine(runtime, "..", "..", "..", "dotnet"));
    }

    /// <summary>
    /// A headless sway in a runtime directory of its own, with one 1280×800 output and the tests' window floating (so
    /// it keeps the sizes it gives itself), and the drag tests' other window floating apart from it without taking the
    /// keyboard as it opens; stopped by its own process handle, its directory removed, when disposed.
    /// </summary>
    private sealed class HeadlessSway : IDisposable
    {
        private readonly Process _process;
        private readonly DirectoryInfo _directory;
        private readonly StringBuilder _log = new();

        private HeadlessSway(Process process, DirectoryInfo directory)
        {
            _process = process;
            _directory = directory;
        }

        /// <summary>The wayland socket's name in <see cref="RuntimeDirectory"/>.</summary>
        public string Display { get; private set; } = "";

        /// <summary>sway's IPC socket, for <c>swaymsg</c>.</summary>
        public string IpcSocket { get; private set; } = "";

        public string RuntimeDirectory => _directory.FullName;

        /// <summary>The last of what sway wrote, which tells why something failed.</summary>
        public string Log
        {
            get
            {
                lock (_log) return $"sway's log:\n{_log}";
            }
        }

        public static HeadlessSway Start(string sway)
        {
            var directory = Directory.CreateTempSubdirectory("cis-window-tests-");
            // Wayland clients and compositors insist the runtime directory is the user's alone.
            directory.UnixFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            var config = System.IO.Path.Combine(directory.FullName, "sway.config");
            // Sway marks a window urgent for an activation request rather than focusing it, by default: told to focus,
            // the window tests see the app's requests (IPlatformView.TryActivate) reach the compositor.
            // Without a line for its seat, sway holds no pointer for a window (IPlatformView.TrySetPointerLock).
            File.WriteAllText(config, """
                output HEADLESS-1 resolution 1280x800
                for_window [title="Cis window tests"] floating enable
                for_window [title="Cis drag helper"] floating enable, border none, move position 900 60
                no_focus [title="Cis drag helper"]
                focus_on_window_activation focus
                seat * pointer_constraint enable
                """);
            var start = new ProcessStartInfo(sway)
            {
                ArgumentList = { "-c", config },
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.Environment["XDG_RUNTIME_DIR"] = directory.FullName;
            start.Environment["WLR_BACKENDS"] = "headless";
            start.Environment["WLR_RENDERER"] = "pixman";
            start.Environment["WLR_LIBINPUT_NO_DEVICES"] = "1";
            // Not nested inside whatever session the tests run in.
            start.Environment.Remove("WAYLAND_DISPLAY");
            start.Environment.Remove("DISPLAY");
            start.Environment.Remove("SWAYSOCK");

            var compositor = new HeadlessSway(new Process { StartInfo = start }, directory);
            compositor.Run();
            return compositor;
        }

        private void Run()
        {
            _process.OutputDataReceived += (_, e) => Keep(e.Data);
            _process.ErrorDataReceived += (_, e) => Keep(e.Data);
            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();

            var deadline = Stopwatch.GetTimestamp() + (long)(10 * WaitScale * Stopwatch.Frequency);
            while (Stopwatch.GetTimestamp() < deadline)
            {
                var socket = _directory.EnumerateFiles("wayland-*").FirstOrDefault(f => f.Extension != ".lock");
                var ipc = _directory.EnumerateFiles("sway-ipc.*.sock").FirstOrDefault();
                if (socket is not null && ipc is not null)
                {
                    (Display, IpcSocket) = (socket.Name, ipc.FullName);
                    return;
                }
                if (_process.HasExited)
                {
                    var code = _process.ExitCode;
                    Dispose();
                    Assert.Fail($"The headless sway exited ({code}) before it listened.\n{Log}");
                }
                Thread.Sleep(20);
            }
            Dispose();
            Assert.Fail($"The headless sway didn't listen within {10 * WaitScale:F0} s.\n{Log}");
        }

        /// <summary>Points a process at this sway: its runtime directory, display and IPC socket, and nothing of the session's.</summary>
        public void SetEnvironment(ProcessStartInfo start)
        {
            start.Environment["XDG_RUNTIME_DIR"] = RuntimeDirectory;
            start.Environment["WAYLAND_DISPLAY"] = Display;
            start.Environment["SWAYSOCK"] = IpcSocket;
            start.Environment.Remove("DISPLAY");
        }

        private void Keep(string? line)
        {
            if (line is null) return;
            lock (_log)
            {
                // The last lines are what tells why it failed.
                if (_log.Length > 16 * 1024) _log.Remove(0, _log.Length - (8 * 1024));
                _log.AppendLine(line);
            }
        }

        public void Dispose()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill();
                    _process.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException)
            {
                // It had already exited.
            }
            _process.Dispose();
            try
            {
                _directory.Delete(recursive: true);
            }
            catch (IOException)
            {
                // Left for the system's temporary files to clear.
            }
        }
    }
}
