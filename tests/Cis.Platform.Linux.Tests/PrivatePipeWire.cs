using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// A PipeWire of the test's own: the daemon and WirePlumber on a private socket, and the video sources the test shares
/// on it, their runtime, configuration and state in the directory given: nothing of the user's is read or written.
/// </summary>
internal sealed class PrivatePipeWire(string directory, PrivateBus bus) : IDisposable
{
    private const string Remote = "cis-screencast";

    private readonly List<KeptProcess> _processes = [];
    private readonly Dictionary<string, KeptProcess> _sources = [];

    /// <summary>The daemon's socket.</summary>
    public string Socket => Path.Combine(directory, "pipewire", Remote);

    /// <summary>What it needs that isn't installed; null when all is.</summary>
    public static string? Missing() =>
        Array.Find(["pipewire", "wireplumber", "pw-dump", "gst-launch-1.0"], program => LinuxPrograms.Find(program) is null) is { } program ? program + " isn't installed"
        : !GStreamer.TryInitialize(out var why) ? why
        : !Gst.HasElement("pipewiresrc") || !Gst.HasElement("pipewiresink") ? "GStreamer's PipeWire elements (pipewiresrc, pipewiresink) aren't installed"
        : null;

    public async Task StartAsync()
    {
        foreach (var name in (ReadOnlySpan<string>)["runtime", "pipewire", "state", "config"]) Directory.CreateDirectory(Path.Combine(directory, name));
        File.SetUnixFileMode(Path.Combine(directory, "runtime"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _processes.Add(KeptProcess.Start("pipewire", [], Variables()));
        await Until(() => File.Exists(Socket), "PipeWire's socket");
        _processes.Add(KeptProcess.Start("wireplumber", [], Variables()));
    }

    /// <summary>Stops the daemon and all on it: every connection to it ends.</summary>
    public void Stop()
    {
        foreach (var source in _sources.Values) source.Dispose();
        _sources.Clear();
        for (var i = _processes.Count - 1; i >= 0; i--) _processes[i].Dispose();
        _processes.Clear();
        File.Delete(Socket);
    }

    /// <summary>Shares a source of one color (<paramref name="argb"/>), 320 × 200 at 30 pictures a second, as a node named <paramref name="name"/>.</summary>
    public void StartSource(string name, uint argb) => _sources.Add(name, KeptProcess.Start("gst-launch-1.0",
    [
        "-q", "videotestsrc", "is-live=true", "pattern=solid-color", string.Create(CultureInfo.InvariantCulture, $"foreground-color=0x{argb:x8}"), "!",
        "video/x-raw,format=BGRx,width=320,height=200,framerate=30/1", "!",
        "pipewiresink", "mode=provide", $"stream-properties=p,media.class=Video/Source,node.name={name}",
    ], Variables()));

    /// <summary>Stops a source: its node goes away.</summary>
    public void StopSource(string name)
    {
        if (_sources.Remove(name, out var source)) source.Dispose();
    }

    public Dictionary<string, string> Variables() => new()
    {
        ["DBUS_SESSION_BUS_ADDRESS"] = bus.Address,
        ["XDG_RUNTIME_DIR"] = Path.Combine(directory, "runtime"),
        ["XDG_CONFIG_HOME"] = Path.Combine(directory, "config"),
        ["XDG_STATE_HOME"] = Path.Combine(directory, "state"),
        ["PIPEWIRE_RUNTIME_DIR"] = Path.Combine(directory, "pipewire"),
        ["PIPEWIRE_REMOTE"] = Remote,
        ["PIPEWIRE_CORE"] = Remote,
    };

    /// <summary>The id of the node named <paramref name="name"/>, once PipeWire lists it (<c>pw-dump</c>).</summary>
    public async Task<uint> FindNodeAsync(string name)
    {
        uint? found = null;
        await Until(() =>
        {
            var start = new ProcessStartInfo("pw-dump") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var (key, value) in Variables()) start.Environment[key] = value;
            using var dump = Process.Start(start)!;
            var json = dump.StandardOutput.ReadToEnd();
            dump.WaitForExit();
            if (dump.ExitCode != 0 || json.Length == 0) return false;
            using var objects = JsonDocument.Parse(json);
            foreach (var item in objects.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("type", out var type) && type.GetString() == "PipeWire:Interface:Node"
                    && item.TryGetProperty("info", out var info) && info.TryGetProperty("props", out var props)
                    && props.TryGetProperty("node.name", out var nodeName) && nodeName.GetString() == name)
                {
                    found = item.GetProperty("id").GetUInt32();
                    return true;
                }
            }
            return false;
        }, $"PipeWire's node {name}");
        return found!.Value;
    }

    public static async Task Until(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + Waits.Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail($"Waited {Waits.Timeout.TotalSeconds:0} seconds for {what}.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    public void Dispose() => Stop();
}

/// <summary>
/// A program run under a shell that holds it: the shell's standard input is a pipe from the test process, and when
/// that closes (disposed, or the process dying) the shell stops the program by its process ID and waits for it.
/// </summary>
internal sealed class KeptProcess : IDisposable
{
    private const string Keeper = """
        "$0" "$@" >/dev/null 2>&1 &
        program=$!
        read -r _
        kill "$program" 2>/dev/null
        wait "$program"
        """;

    private readonly Process _keeper;

    private KeptProcess(Process keeper) => _keeper = keeper;

    public static KeptProcess Start(string program, string[] arguments, Dictionary<string, string> environment)
    {
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, UseShellExecute = false };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(Keeper);
        start.ArgumentList.Add(LinuxPrograms.Find(program) ?? program);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var (key, value) in environment) start.Environment[key] = value;
        return new KeptProcess(Process.Start(start) ?? throw new InvalidOperationException($"The shell to run {program} in didn't start."));
    }

    public void Dispose()
    {
        if (!_keeper.HasExited)
        {
            _keeper.StandardInput.Close();
            if (!_keeper.WaitForExit(TimeSpan.FromSeconds(10)))
            {
                // Only the shell and the program it started: the process tree of the one this started.
                _keeper.Kill(entireProcessTree: true);
                _keeper.WaitForExit();
            }
        }
        _keeper.Dispose();
    }
}
