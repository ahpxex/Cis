using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The screen capture end to end through the real desktop portal and PipeWire, of the test's own: a private session
/// bus, a PipeWire daemon and WirePlumber on a private socket, <c>xdg-desktop-portal</c> itself, and, as the desktop's
/// ScreenCast backend, one of the test's (in place of GNOME's or wlroots' with their chooser) that shares a PipeWire
/// video source of one color. What the app does is what it does on a desktop: the portal's requests, the session's
/// PipeWire connection, <c>pipewiresrc</c> reading the node through it.
/// </summary>
/// <remarks>
/// <para>
/// A real compositor's backend can't be used here: <c>xdg-desktop-portal-wlr</c> 0.7 asks wlroots for DMA-BUF
/// screencopy, which a headless sway without a GPU (the CI's and the test machine's) can't give, and GNOME's and KDE's
/// need their whole desktop. Their choosers, and their pictures, are for a person to check on a desktop.
/// </para>
/// <para>
/// It needs <c>xdg-desktop-portal</c>, <c>pipewire</c>, <c>wireplumber</c>, <c>pw-dump</c>, <c>gst-launch-1.0</c> and
/// GStreamer's PipeWire elements: where one is missing the test is skipped, saying which, unless
/// <c>CIS_REQUIRE_SCREENCAST=1</c> makes it fail.
/// </para>
/// </remarks>
public sealed class ScreenCastDesktopTests
{
    [Fact]
    public async Task The_portal_casts_what_the_user_chose_and_the_app_captures_records_and_hears_it_end()
    {
        using var desktop = await CastingDesktop.StartAsync();
        await using var session = await ShellSession.StartAsync(desktop.Bus);
        var capture = await session.Ui.Run(() => session.Platform.ScreenCapture);
        Assert.NotNull(capture);

        var sources = await session.Ui.Run(() => capture.GetSourcesAsync());
        var display = Assert.Single(sources.Displays);
        Assert.Empty(sources.Windows);
        Assert.Equal(desktop.Node.ToString(CultureInfo.InvariantCulture), display.Id);
        Assert.Equal(new Rect(0, 0, 320, 200), display.Bounds);
        // What the app asked for reached the desktop's backend through the portal.
        var select = desktop.Backend.Calls.First(c => c.Member == "SelectSources");
        Assert.Equal(3u, select.Options["types"].AsUInt32());
        Assert.True(select.Options["multiple"].AsBoolean());
        Assert.Equal(2u, select.Options["cursor_mode"].AsUInt32());

        var image = await session.Ui.Run(() => capture.CaptureAsync(display));
        Assert.Equal((320, 200), (image.Bitmap.Width, image.Bitmap.Height));
        Assert.Equal([0x33, 0x66, 0xCC, 0xFF], image.Bitmap.Pixels[..4].ToArray());
        Assert.Equal([0x33, 0x66, 0xCC, 0xFF], image.Bitmap.Pixels[^4..].ToArray());

        // The user stops sharing: the portal closes the session, and the recording ends as the user stopping it.
        var frames = new ConcurrentQueue<(int Width, byte Red, byte Blue)>();
        var ended = new TaskCompletionSource<RecordingEndReason?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recording = await session.Ui.Run(() => capture.StartRecordingAsync(display, new RecordingOptions { FramesPerSecond = 10, MaxWidth = 160 },
            frame => frames.Enqueue((frame.Bitmap.Width, frame.Bitmap.Pixels[0], frame.Bitmap.Pixels[2])), r => ended.TrySetResult(r.EndReason)));
        await BusChecks.Until(() => frames.Count >= 3, "three frames of the recording");
        // The test's source, GStreamer's pipewiresink (1.0.5), hands a consumer that links within about a second of
        // the last one leaving (the image's) a first buffer it never filled: zeros, stamped neither with a time nor a
        // sequence number. pipewiresrc passes it on as any other, and so does the recording; the frames after it are
        // the source's. (Linking again seconds later, or from another process, it doesn't happen.)
        var first = frames.First();
        Assert.True(first is (160, 0x33, 0xCC) or (160, 0, 0), $"The recording's first frame is {first}.");
        Assert.All(frames.Skip(1), frame => Assert.Equal((160, (byte)0x33, (byte)0xCC), frame));
        desktop.Backend.CloseSessions();
        Assert.Equal(RecordingEndReason.StoppedByUser, await ended.Task.Within());
        Assert.False(await session.Ui.Run(() => recording.IsRecording));
        await Assert.ThrowsAsync<CaptureSourceGoneException>(() => session.Ui.Run(() => capture.CaptureAsync(display)));

        // Shared again; then the source goes away (PipeWire's node is gone), the session living on.
        var again = Assert.Single((await session.Ui.Run(() => capture.GetSourcesAsync())).Displays);
        var sourceEnded = new TaskCompletionSource<RecordingEndReason?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        _ = await session.Ui.Run(() => capture.StartRecordingAsync(again, null, _ => started++, r => sourceEnded.TrySetResult(r.EndReason)));
        await BusChecks.Until(() => session.Ui.Run(() => started > 0), "a frame of the second recording");
        desktop.StopSource();
        Assert.Equal(RecordingEndReason.SourceClosed, await sourceEnded.Task.Within());
    }

    /// <summary>
    /// The desktop of the test: its bus, PipeWire and WirePlumber, the portal, the backend and the shared source, each
    /// process held by a shell that stops it once the test lets go of it (or its process ends), in a temporary
    /// directory of their own (their runtime, configuration and state: nothing of the user's is read or written).
    /// </summary>
    private sealed class CastingDesktop : IDisposable
    {
        private const string BackendName = "org.freedesktop.impl.portal.desktop.cistest";
        private const string PipeWireRemote = "cis-screencast";

        private static readonly string[] s_portalPaths = ["/usr/libexec/xdg-desktop-portal", "/usr/lib/xdg-desktop-portal", "/usr/lib/xdg-desktop-portal/xdg-desktop-portal"];

        private readonly string _directory;
        private readonly List<KeptProcess> _processes = [];
        private KeptProcess? _source;

        private CastingDesktop(string directory, PrivateBus bus)
        {
            _directory = directory;
            Bus = bus;
        }

        public PrivateBus Bus { get; }

        public FakeScreenCastBackend Backend { get; private set; } = null!;

        /// <summary>The PipeWire node of the shared source.</summary>
        public uint Node { get; private set; }

        public static async Task<CastingDesktop> StartAsync()
        {
            var portal = Array.Find(s_portalPaths, File.Exists);
            var missing = portal is null ? "xdg-desktop-portal isn't installed (looked in " + string.Join(", ", s_portalPaths) + ")"
                : Array.Find(["pipewire", "wireplumber", "pw-dump", "gst-launch-1.0"], program => LinuxPrograms.Find(program) is null) is { } program ? program + " isn't installed"
                : !GStreamer.TryInitialize(out var why) ? why
                : !Gst.HasElement("pipewiresrc") || !Gst.HasElement("pipewiresink") ? "GStreamer's PipeWire elements (pipewiresrc, pipewiresink) aren't installed"
                : null;
            if (missing is not null)
            {
                if (Environment.GetEnvironmentVariable("CIS_REQUIRE_SCREENCAST") == "1") Assert.Fail($"{missing}, and CIS_REQUIRE_SCREENCAST is set.");
                Assert.Skip($"{missing}: the portal's screen cast can't be run here.");
            }
            var bus = new PrivateBus();
            bus.Require();
            var desktop = new CastingDesktop(Directory.CreateTempSubdirectory("cis-screencast-").FullName, bus);
            try
            {
                await desktop.StartAsync(portal!);
            }
            catch
            {
                desktop.Dispose();
                throw;
            }
            return desktop;
        }

        private async Task StartAsync(string portal)
        {
            foreach (var name in (ReadOnlySpan<string>)["runtime", "pipewire", "state", "portals", "config/xdg-desktop-portal"])
                Directory.CreateDirectory(Path.Combine(_directory, name));
            File.SetUnixFileMode(Path.Combine(_directory, "runtime"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await File.WriteAllTextAsync(Path.Combine(_directory, "portals", "cistest.portal"), $"""
                [portal]
                DBusName={BackendName}
                Interfaces=org.freedesktop.impl.portal.ScreenCast;
                UseIn=cistest;
                """, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(_directory, "config", "xdg-desktop-portal", "portals.conf"), """
                [preferred]
                default=none
                org.freedesktop.impl.portal.ScreenCast=cistest
                """, TestContext.Current.CancellationToken);

            _processes.Add(KeptProcess.Start("pipewire", [], Variables()));
            await Until(() => File.Exists(Path.Combine(_directory, "pipewire", PipeWireRemote)), "PipeWire's socket");
            _processes.Add(KeptProcess.Start("wireplumber", [], Variables()));
            StartSource();
            Node = await FindNodeAsync("cis-test-screen");
            Backend = await FakeScreenCastBackend.StartAsync(Bus, BackendName, Node);
            _processes.Add(KeptProcess.Start(portal, [], Variables()));
            await Until(() => NameHasOwner(PortalRequest.PortalName), "the portal to own its name");
        }

        /// <summary>Shares a source of one color (R 0x33, G 0x66, B 0xCC), 320 × 200 at 30 pictures a second, as a node named <c>cis-test-screen</c>.</summary>
        private void StartSource()
        {
            _source = KeptProcess.Start("gst-launch-1.0",
            [
                "-q", "videotestsrc", "is-live=true", "pattern=solid-color", "foreground-color=0xff3366cc", "!",
                "video/x-raw,format=BGRx,width=320,height=200,framerate=30/1", "!",
                "pipewiresink", "mode=provide", "stream-properties=p,media.class=Video/Source,node.name=cis-test-screen",
            ], Variables());
        }

        /// <summary>Stops the shared source: its node goes away.</summary>
        public void StopSource()
        {
            _source?.Dispose();
            _source = null;
        }

        private Dictionary<string, string> Variables() => new()
        {
            ["DBUS_SESSION_BUS_ADDRESS"] = Bus.Address,
            ["XDG_RUNTIME_DIR"] = Path.Combine(_directory, "runtime"),
            ["XDG_CONFIG_HOME"] = Path.Combine(_directory, "config"),
            ["XDG_STATE_HOME"] = Path.Combine(_directory, "state"),
            ["XDG_DESKTOP_PORTAL_DIR"] = Path.Combine(_directory, "portals"),
            ["XDG_CURRENT_DESKTOP"] = "cistest",
            ["PIPEWIRE_RUNTIME_DIR"] = Path.Combine(_directory, "pipewire"),
            ["PIPEWIRE_REMOTE"] = PipeWireRemote,
            ["PIPEWIRE_CORE"] = PipeWireRemote,
        };

        /// <summary>The id of the node named <paramref name="name"/>, once PipeWire lists it (<c>pw-dump</c>).</summary>
        private async Task<uint> FindNodeAsync(string name)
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

        private bool NameHasOwner(string name)
        {
            using var connection = Bus.ConnectAsync().GetAwaiter().GetResult();
            var call = DBusMessageWriter.MethodCall(DBusConnection.BusName, DBusConnection.BusPath, DBusConnection.BusInterface, "NameHasOwner", "s");
            call.WriteString(name);
            return connection.CallAsync(call, static reply => reply.GetReader().ReadBoolean()).GetAwaiter().GetResult();
        }

        private static async Task Until(Func<bool> condition, string what)
        {
            var deadline = DateTime.UtcNow + Waits.Timeout;
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) Assert.Fail($"Waited {Waits.Timeout.TotalSeconds:0} seconds for {what}.");
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }
        }

        public void Dispose()
        {
            StopSource();
            // The portal first, then what it talks to.
            for (var i = _processes.Count - 1; i >= 0; i--) _processes[i].Dispose();
            Backend?.Dispose();
            Bus.Dispose();
            Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>
    /// A program run under a shell that holds it: the shell's standard input is a pipe from the test process, and when
    /// that closes (disposed, or the process dying) the shell stops the program by its process ID and waits for it.
    /// </summary>
    private sealed class KeptProcess : IDisposable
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

    /// <summary>
    /// The desktop's ScreenCast backend (<c>org.freedesktop.impl.portal.ScreenCast</c>), as the portal calls it: the
    /// user "chooses" the one source each time, a monitor at the origin; its sessions can be closed as the user
    /// stopping them in the desktop's own controls.
    /// </summary>
    private sealed class FakeScreenCastBackend : IDisposable
    {
        private const string Interface = "org.freedesktop.impl.portal.ScreenCast";
        private const string SessionInterface = "org.freedesktop.impl.portal.Session";

        private readonly DBusConnection _connection;
        private readonly uint _node;
        private readonly List<IDisposable> _registrations = [];
        private readonly List<string> _sessions = [];

        private FakeScreenCastBackend(DBusConnection connection, uint node)
        {
            _connection = connection;
            _node = node;
        }

        /// <summary>The calls the portal made: their member and options.</summary>
        public ConcurrentQueue<(string Member, Dictionary<string, DBusValue> Options)> Calls { get; } = [];

        public static async Task<FakeScreenCastBackend> StartAsync(PrivateBus bus, string name, uint node)
        {
            var backend = new FakeScreenCastBackend(await bus.ConnectAsync().Within(), node);
            var info = new DBusInterfaceInfo(Interface,
            [
                new DBusMethodInfo("CreateSession", [new("handle", "o"), new("session_handle", "o"), new("app_id", "s"), new("options", "a{sv}")], [new("response", "u"), new("results", "a{sv}")]),
                new DBusMethodInfo("SelectSources", [new("handle", "o"), new("session_handle", "o"), new("app_id", "s"), new("options", "a{sv}")], [new("response", "u"), new("results", "a{sv}")]),
                new DBusMethodInfo("Start", [new("handle", "o"), new("session_handle", "o"), new("app_id", "s"), new("parent_window", "s"), new("options", "a{sv}")], [new("response", "u"), new("results", "a{sv}")]),
            ], [], [new DBusPropertyInfo("AvailableSourceTypes", "u"), new DBusPropertyInfo("AvailableCursorModes", "u"), new DBusPropertyInfo("version", "u")]);
            var implementation = new TestInterface(info, backend.Handle);
            implementation.Properties["AvailableSourceTypes"] = DBusValue.UInt32(3);
            implementation.Properties["AvailableCursorModes"] = DBusValue.UInt32(3);
            implementation.Properties["version"] = DBusValue.UInt32(5);
            backend._registrations.Add(backend._connection.RegisterObject("/org/freedesktop/portal/desktop", DBusObject.Of(implementation)));
            Assert.Equal(DBusRequestNameReply.PrimaryOwner, await backend._connection.RequestNameAsync(name, cancellationToken: TestContext.Current.CancellationToken).Within());
            return backend;
        }

        /// <summary>Closes every session the portal made, as the user stopping to share does.</summary>
        public void CloseSessions()
        {
            string[] sessions;
            lock (_sessions) sessions = [.. _sessions];
            foreach (var session in sessions) _connection.Send(DBusMessageWriter.Signal(session, SessionInterface, "Closed"));
        }

        public void Dispose()
        {
            foreach (var registration in _registrations) registration.Dispose();
            _connection.Dispose();
        }

        private bool Handle(DBusMethodCall call)
        {
            var reader = call.GetReader();
            _ = reader.ReadObjectPath();
            var session = reader.ReadObjectPath();
            _ = reader.ReadString();
            if (call.Member == "Start") _ = reader.ReadString();
            var options = new Dictionary<string, DBusValue>(StringComparer.Ordinal);
            var read = reader.ReadValue("a{sv}");
            for (var i = 0; i < read.Count; i++) options[read[i][0].AsString()] = read[i][1].AsVariant();
            Calls.Enqueue((call.Member, options));
            var reply = call.CreateReply("ua{sv}");
            reply.WriteUInt32(0);
            switch (call.Member)
            {
                case "CreateSession":
                    lock (_sessions) _sessions.Add(session);
                    lock (_registrations)
                    {
                        _registrations.Add(_connection.RegisterObject(session, DBusObject.Of(new TestInterface(
                            new DBusInterfaceInfo(SessionInterface, [new DBusMethodInfo("Close")]), close =>
                            {
                                close.ReplyEmpty();
                                return true;
                            }))));
                    }
                    reply.WriteValue(DBusValue.Dictionary(KeyValuePair.Create("session_id", DBusValue.String("cis"))));
                    break;
                case "Start":
                    reply.WriteValue(DBusValue.Dictionary(KeyValuePair.Create("streams", DBusValue.Array("(ua{sv})",
                        DBusValue.Struct(DBusValue.UInt32(_node), DBusValue.Dictionary(
                            KeyValuePair.Create("source_type", DBusValue.UInt32(1)),
                            KeyValuePair.Create("position", DBusValue.Struct(DBusValue.Int32(0), DBusValue.Int32(0))),
                            KeyValuePair.Create("size", DBusValue.Struct(DBusValue.Int32(320), DBusValue.Int32(200)))))))));
                    break;
                default:
                    reply.WriteValue(DBusValue.Dictionary());
                    break;
            }
            call.Reply(reply);
            return true;
        }
    }
}
