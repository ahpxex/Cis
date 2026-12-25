using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// A PipeWire of the test's own: the daemon, WirePlumber and its PulseAudio server on private sockets, and the video sources the test shares
/// on it, their runtime, configuration and state in the directory given: nothing of the user's is read or written, and
/// none of the computer's sound cards, cameras or headsets is opened, which the user's own PipeWire has.
/// </summary>
internal sealed class PrivatePipeWire(string directory, PrivateBus bus) : IDisposable
{
    private const string Remote = "cis-screencast";

    private readonly List<KeptProcess> _processes = [];
    private readonly Dictionary<string, KeptProcess> _sources = [];
    private KeptProcess? _pulse;

    /// <summary>The daemon's socket.</summary>
    public string Socket => Path.Combine(directory, "pipewire", Remote);

    private string PulseSocket => Path.Combine(directory, "pipewire", "pulse");

    /// <summary>What it needs that isn't installed; null when all is.</summary>
    public static string? Missing() =>
        Array.Find(["pipewire", "wireplumber", "pw-dump", "pw-cli", "gst-launch-1.0"], program => LinuxPrograms.Find(program) is null) is { } program ? program + " isn't installed"
        : !GStreamer.TryInitialize(out var why) ? why
        : !Gst.HasElement("pipewiresrc") || !Gst.HasElement("pipewiresink") ? "GStreamer's PipeWire elements (pipewiresrc, pipewiresink) aren't installed"
        : null;

    public async Task StartAsync()
    {
        foreach (var name in (ReadOnlySpan<string>)["runtime", "pipewire", "state", "config"]) Directory.CreateDirectory(Path.Combine(directory, name));
        File.SetUnixFileMode(Path.Combine(directory, "runtime"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        // WirePlumber opens the hardware: 0.4 is told not to in Lua, 0.5 in its profile. Two daemons on one card leave
        // the user's with failed nodes, and what plays there waiting.
        Configure("main.lua.d/51-no-hardware.lua", "alsa_monitor.enabled = false\nv4l2_monitor.enabled = false\nlibcamera_monitor.enabled = false\n");
        Configure("bluetooth.lua.d/51-no-hardware.lua", "bluez_monitor.enabled = false\n");
        Configure("wireplumber.conf.d/51-no-hardware.conf",
            "wireplumber.profiles = {\n  main = {\n    hardware.audio = disabled\n    hardware.bluetooth = disabled\n    hardware.video-capture = disabled\n  }\n}\n");
        _processes.Add(KeptProcess.Start("pipewire", [], Variables()));
        await Until(() => File.Exists(Socket), "PipeWire's socket");
        _processes.Add(KeptProcess.Start("wireplumber", [], Variables()));
        // What pipewire-pulse is: PipeWire's program with this configuration.
        var pulse = Path.Combine(directory, "config", "pulse.conf");
        File.WriteAllText(pulse, $$"""
            context.spa-libs = { audio.convert.* = audioconvert/libspa-audioconvert support.* = support/libspa-support }
            context.modules = [
              { name = libpipewire-module-protocol-native }
              { name = libpipewire-module-client-node }
              { name = libpipewire-module-adapter }
              { name = libpipewire-module-metadata }
              { name = libpipewire-module-protocol-pulse }
            ]
            pulse.properties = { server.address = [ "unix:{{PulseSocket}}" ] }
            """);
        _pulse = KeptProcess.Start("pipewire", ["-c", pulse], Variables());
        await Until(() => File.Exists(PulseSocket), "PipeWire's PulseAudio socket");
    }

    private void Configure(string name, string text)
    {
        var path = Path.Combine(directory, "config", "wireplumber", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>Stops the daemon and all on it: every connection to it ends.</summary>
    public void Stop()
    {
        foreach (var source in _sources.Values) source.Dispose();
        _sources.Clear();
        StopPulse();
        if (_processes.Count == 0) return;
        for (var i = _processes.Count - 1; i >= 0; i--) _processes[i].Dispose();
        _processes.Clear();
        File.Delete(Socket);
    }

    /// <summary>Stops its PulseAudio server only, as where <c>pipewire-pulse</c> isn't installed.</summary>
    public void StopPulse()
    {
        if (_pulse is null) return;
        _pulse.Dispose();
        _pulse = null;
        File.Delete(PulseSocket);
    }

    /// <summary>Shares a source of one color (<paramref name="argb"/>), 320 × 200 at 30 pictures a second, as a node named <paramref name="name"/>, a camera's or, like a shared screen's, without a role.</summary>
    public void StartSource(string name, uint argb, bool isCamera = false) => _sources.Add(name, KeptProcess.Start("gst-launch-1.0",
    [
        "-q", "videotestsrc", "is-live=true", "pattern=solid-color", string.Create(CultureInfo.InvariantCulture, $"foreground-color=0x{argb:x8}"), "!",
        "video/x-raw,format=BGRx,width=320,height=200,framerate=30/1", "!",
        "pipewiresink", "mode=provide", $"stream-properties=p,media.class=Video/Source,node.name={name}{(isCamera ? ",media.role=Camera" : "")}",
    ], Variables()));

    /// <summary>Has a device to play on, which plays nothing: a sink named <paramref name="name"/>, there while its program runs (<see cref="StopSource"/>).</summary>
    public void StartSink(string name) => _sources.Add(name, KeptProcess.Start("pw-cli",
        // It keeps what it made while it monitors.
        ["-m", "create-node", "adapter", $"{{ factory.name=support.null-audio-sink node.name={name} node.description=\"Cis Null\" media.class=Audio/Sink audio.position=[ FL FR ] }}"],
        Variables()));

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
        ["PULSE_SERVER"] = $"unix:{PulseSocket}",
    };

    /// <summary>The id of the node named <paramref name="name"/>, once PipeWire lists it (<c>pw-dump</c>).</summary>
    public Task<uint> FindNodeAsync(string name) => FindAsync("PipeWire:Interface:Node",
        props => props.TryGetProperty("node.name", out var nodeName) && nodeName.GetString() == name, $"PipeWire's node {name}");

    /// <summary>The id of the test process's own client, once PipeWire lists it: it must have one connection.</summary>
    public Task<uint> FindOwnClientAsync() => FindAsync("PipeWire:Interface:Client",
        props => props.TryGetProperty("pipewire.sec.pid", out var pid) && pid.ToString() == Environment.ProcessId.ToString(CultureInfo.InvariantCulture), "PipeWire's client of the test");

    /// <summary>Lets a client see an object or not, as the session manager does for a sandboxed app (<c>pw-cli permissions</c>).</summary>
    public async Task SetPermissionAsync(uint client, uint node, bool visible)
    {
        // All of read, write, execute and link, or nothing.
        var (exitCode, output) = await RunAsync("pw-cli", "permissions", $"{client}", $"{node}", visible ? "456" : "0");
        Assert.True(exitCode == 0, output);
    }

    /// <summary>The nodes and links there are, with their states (<c>pw-dump</c>), for a failure's message.</summary>
    public async Task<string> DescribeAsync()
    {
        var (_, json) = await RunAsync("pw-dump");
        var described = new List<string>();
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), new JsonReaderOptions { AllowMultipleValues = true });
        while (reader.Read())
        {
            using var objects = JsonDocument.ParseValue(ref reader);
            foreach (var item in objects.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object || !info.TryGetProperty("state", out var state)) continue;
                var name = info.TryGetProperty("props", out var props) && props.TryGetProperty("node.name", out var nodeName) ? nodeName.GetString()
                    : info.TryGetProperty("output-node-id", out var from) && info.TryGetProperty("input-node-id", out var to) ? $"link {from}->{to}" : "?";
                described.Add($"{item.GetProperty("id")} {name} {state}");
            }
        }
        return string.Join(", ", described);
    }

    private async Task<uint> FindAsync(string objectType, Func<JsonElement, bool> matches, string what)
    {
        uint? found = null;
        await Until(async () =>
        {
            var (exitCode, json) = await RunAsync("pw-dump");
            if (exitCode != 0 || json.Length == 0) return false;
            // An array of the objects, and one more of those that changed for each time some did before it was done.
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), new JsonReaderOptions { AllowMultipleValues = true });
            while (reader.Read())
            {
                using var objects = JsonDocument.ParseValue(ref reader);
                foreach (var item in objects.RootElement.EnumerateArray())
                {
                    if (item.TryGetProperty("type", out var type) && type.GetString() == objectType
                        && item.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object
                        && info.TryGetProperty("props", out var props) && matches(props))
                    {
                        found = item.GetProperty("id").GetUInt32();
                        return true;
                    }
                }
            }
            return false;
        }, what);
        return found!.Value;
    }

    private async Task<(int ExitCode, string Output)> RunAsync(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var (key, value) in Variables()) start.Environment[key] = value;
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        _ = await errors;
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, output);
    }

    public static Task Until(Func<bool> condition, string what) => Until(() => Task.FromResult(condition()), what);

    private static async Task Until(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow + Waits.Timeout;
        while (!await condition())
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
