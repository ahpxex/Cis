using System.Diagnostics;
using System.Text;

namespace Cis.Rendering.OpenGL.Tests;

/// <summary>
/// The Wayland compositor the presenting tests draw into: the session's (<c>WAYLAND_DISPLAY</c>) where there is one,
/// otherwise a headless sway the test process starts for itself, in a runtime directory of its own, and stops when it
/// exits.
/// </summary>
/// <remarks>
/// The headless sway has no outputs that show anything and renders with pixman (<c>WLR_RENDERER</c>), so it needs no
/// GPU, no seat and no display of its own; the windows the tests make have no role and are never mapped, which is all
/// the renderer needs: EGL attaches each swapped buffer to the surface and commits it, and the compositor releases the
/// last one.
/// </remarks>
internal static class WaylandCompositor
{
    private static readonly Lazy<(string? Socket, string Unavailable)> s_compositor = new(Find);

    /// <summary>The compositor's socket, a full path, or null when there is none (<see cref="Unavailable"/> says why).</summary>
    public static string? Socket => s_compositor.Value.Socket;

    /// <summary>Why there is no compositor, when there isn't.</summary>
    public static string Unavailable => s_compositor.Value.Unavailable;

    private static (string?, string) Find()
    {
        var display = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        if (!string.IsNullOrEmpty(display))
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "";
            var path = System.IO.Path.IsPathRooted(display) ? display : System.IO.Path.Combine(runtime, display);
            if (File.Exists(path)) return (path, "");
        }
        var sway = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => System.IO.Path.Combine(directory, "sway"))
            .FirstOrDefault(File.Exists);
        if (sway is null) return (null, "There is no Wayland compositor: WAYLAND_DISPLAY names none, and sway isn't installed to start a headless one.");
        return Start(sway);
    }

    private static (string?, string) Start(string sway)
    {
        var directory = Directory.CreateTempSubdirectory("cis-gl-wayland-");
        // Wayland clients and compositors insist the runtime directory is the user's alone.
        directory.UnixFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var config = System.IO.Path.Combine(directory.FullName, "sway.config");
        File.WriteAllText(config, "");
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

        var log = new StringBuilder();
        var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => Keep(log, e.Data);
        process.ErrorDataReceived += (_, e) => Keep(log, e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop(process, directory);

        var scale = double.TryParse(Environment.GetEnvironmentVariable("CIS_WAIT_SCALE"), out var s) && s > 0 ? s : 1;
        var deadline = Stopwatch.GetTimestamp() + (long)(10 * scale * Stopwatch.Frequency);
        while (Stopwatch.GetTimestamp() < deadline)
        {
            var socket = directory.EnumerateFiles("wayland-*").FirstOrDefault(f => f.Extension != ".lock");
            if (socket is not null) return (socket.FullName, "");
            if (process.HasExited)
            {
                lock (log) return (null, $"The headless sway the tests started exited ({process.ExitCode}) before it listened:\n{log}");
            }
            Thread.Sleep(20);
        }
        Stop(process, directory);
        lock (log) return (null, $"The headless sway the tests started didn't listen within {10 * scale:F0} s:\n{log}");
    }

    private static void Keep(StringBuilder log, string? line)
    {
        if (line is null) return;
        lock (log)
        {
            // The last lines are what tells why it failed.
            if (log.Length > 16 * 1024) log.Remove(0, log.Length - (8 * 1024));
            log.AppendLine(line);
        }
    }

    /// <summary>Stops the sway this process started (that process, by its handle) and removes its runtime directory.</summary>
    private static void Stop(Process process, DirectoryInfo directory)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException)
        {
            // It had already exited.
        }
        try
        {
            directory.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Left for the system's temporary files to clear.
        }
    }
}
