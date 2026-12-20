using System.Collections.Concurrent;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;
using Microsoft.Win32.SafeHandles;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Capturing the screens through the portal's ScreenCast (<see cref="LinuxScreenCapture"/>) against a portal of the
/// test's own: the chooser's options, the sources made of the streams the user chose, the session's lifetime, and images
/// and recordings of a test pattern in place of PipeWire's stream (<see cref="LinuxScreenCapture.StreamSource"/>), with
/// the session's PipeWire connection opened as for a real one.
/// </summary>
/// <remarks>
/// The captures need GStreamer's <c>videotestsrc</c>, <c>videoconvert</c> and <c>appsink</c>: where they aren't
/// installed the tests that capture are skipped, unless <c>CIS_REQUIRE_GSTREAMER=1</c> makes them fail. The platform's
/// own capture needs PipeWire's GStreamer source too, which only <c>CIS_REQUIRE_SCREENCAST=1</c> requires.
/// </remarks>
public sealed class ScreenCaptureTests : IDisposable
{
    /// <summary>A pattern of one color (R 0x33, G 0x66, B 0xCC), opaque, 320 × 200 at 30 pictures a second.</summary>
    private const string Pattern =
        "videotestsrc name=source is-live=true pattern=solid-color foreground-color=0xff3366cc ! video/x-raw,format=BGRx,width=320,height=200,framerate=30/1";

    private readonly PrivateBus _bus = new();
    private readonly SafeFileHandle _remote = File.OpenHandle("/dev/null");
    private uint _nextNode = 57;

    public void Dispose()
    {
        _remote.Dispose();
        _bus.Dispose();
    }

    [Fact]
    public async Task Listing_shows_the_chooser_over_the_app_and_lists_what_the_user_chose()
    {
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        using var portal = await StartPortalAsync();
        var capture = await session.Ui.Run(() => new LinuxScreenCapture(session.Platform));
        Assert.True(await session.Ui.Run(() => capture.IsAllowed));

        var sources = await session.Ui.Run(() => capture.GetSourcesAsync());
        var select = portal.Calls.Single(c => c.Method == "SelectSources");
        Assert.Equal(3u, select.Options["types"].AsUInt32());
        Assert.True(select.Options["multiple"].AsBoolean());
        Assert.Equal(2u, select.Options["cursor_mode"].AsUInt32());
        // No window of the app's is active: the chooser has no parent.
        Assert.Equal("", portal.Calls.Single(c => c.Method == "Start").Arguments[1].AsString());

        // No screens without a compositor: the portal's place for the display, at the scale of one.
        Assert.Equal([new CaptureDisplay("57", new Rect(1280, 0, 1920, 1080), 1, "", false)], sources.Displays);
        Assert.Equal([new CaptureWindow("58", new Rect(0, 0, 800, 600), 1, "", "", "", 0, false)], sources.Windows);
    }

    [Fact]
    public async Task A_chooser_the_user_cancels_lists_nothing_and_keeps_what_was_shared_before()
    {
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        using var portal = await StartPortalAsync();
        using var closes = SessionCloses.Start(portal);
        var capture = await session.Ui.Run(() => new LinuxScreenCapture(session.Platform));
        var first = await session.Ui.Run(() => capture.GetSourcesAsync());

        portal.AutoRespond = call => Answer(call, cancelled: "Start");
        var cancelled = await session.Ui.Run(() => capture.GetSourcesAsync());
        Assert.Empty(cancelled.Displays);
        Assert.Empty(cancelled.Windows);
        // The session the chooser made is closed; the one shared before isn't.
        var sessions = SessionHandles(portal);
        await BusChecks.Until(() => closes.Closed.Contains(sessions[1]), "the cancelled session to be closed");
        Assert.DoesNotContain(sessions[0], closes.Closed);
        Assert.NotEmpty(first.Displays);
    }

    [Fact]
    public async Task A_listing_the_user_goes_through_with_closes_the_session_before_and_its_sources_are_gone()
    {
        RequireGStreamer();
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        using var portal = await StartPortalAsync();
        using var closes = SessionCloses.Start(portal);
        var capture = await session.Ui.Run(() => new LinuxScreenCapture(session.Platform) { StreamSource = _ => Pattern });
        var first = await session.Ui.Run(() => capture.GetSourcesAsync());
        var second = await session.Ui.Run(() => capture.GetSourcesAsync());
        var sessions = SessionHandles(portal);
        await BusChecks.Until(() => closes.Closed.Contains(sessions[0]), "the first session to be closed");
        Assert.DoesNotContain(sessions[1], closes.Closed);

        var gone = await Assert.ThrowsAsync<CaptureSourceGoneException>(() => session.Ui.Run(() => capture.CaptureAsync(first.Windows[0])));
        Assert.Equal(first.Windows[0], gone.CaptureSource);
        Assert.NotEqual(first.Windows[0].Id, second.Windows[0].Id);
        var image = await session.Ui.Run(() => capture.CaptureAsync(second.Windows[0]));
        Assert.Equal((320, 200), (image.Bitmap.Width, image.Bitmap.Height));
    }

    [Fact]
    public async Task An_image_is_the_streams_first_picture_premultiplied_and_fitted_to_the_size_asked()
    {
        RequireGStreamer();
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        using var portal = await StartPortalAsync();
        var capture = await session.Ui.Run(() => new LinuxScreenCapture(session.Platform) { StreamSource = _ => Pattern });
        var window = (await session.Ui.Run(() => capture.GetSourcesAsync())).Windows[0];

        var image = await session.Ui.Run(() => capture.CaptureAsync(window));
        Assert.Equal((320, 200), (image.Bitmap.Width, image.Bitmap.Height));
        Assert.Equal(new Size(320, 200), image.Size);
        Assert.Equal(1, image.Scale);
        Assert.Equal([0x33, 0x66, 0xCC, 0xFF], image.Bitmap.Pixels[..4].ToArray());
        Assert.Equal([0x33, 0x66, 0xCC, 0xFF], image.Bitmap.Pixels[^4..].ToArray());
        // Each capture reads the stream on the session's PipeWire connection.
        Assert.Single(portal.Calls, c => c.Method == "OpenPipeWireRemote");

        var shrunk = await session.Ui.Run(() => capture.CaptureAsync(window, new CaptureOptions { MaxWidth = 160 }));
        Assert.Equal((160, 100), (shrunk.Bitmap.Width, shrunk.Bitmap.Height));
        Assert.Equal(new Size(320, 200), shrunk.Size);
        Assert.Equal(0.5f, shrunk.Scale);
        Assert.Equal([0x33, 0x66, 0xCC, 0xFF], shrunk.Bitmap.Pixels[..4].ToArray());
    }

    [Fact]
    public async Task A_recording_hands_frames_at_its_rate_until_the_app_stops_it()
    {
        RequireGStreamer();
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        using var portal = await StartPortalAsync();
        using var closes = SessionCloses.Start(portal);
        var capture = await session.Ui.Run(() => new LinuxScreenCapture(session.Platform) { StreamSource = _ => Pattern });
        var display = (await session.Ui.Run(() => capture.GetSourcesAsync())).Displays[0];

        var frames = new ConcurrentQueue<(long Number, TimeSpan Time, int Width, int Height, byte Red)>();
        var ended = new ConcurrentQueue<RecordingEndReason?>();
        var recording = await session.Ui.Run(() => capture.StartRecordingAsync(display, new RecordingOptions { FramesPerSecond = 10, MaxWidth = 64 },
            frame => frames.Enqueue((frame.Number, frame.Time, frame.Bitmap.Width, frame.Bitmap.Height, frame.Bitmap.Pixels[0])),
            r => ended.Enqueue(r.EndReason)));
        Assert.Equal((64, 40), (recording.FrameWidth, recording.FrameHeight));
        await BusChecks.Until(() => frames.Count >= 6, "six frames");
        await session.Ui.Run(recording.Dispose);

        var seen = frames.ToArray();
        Assert.All(seen, frame => Assert.Equal((64, 40, (byte)0x33), (frame.Width, frame.Height, frame.Red)));
        Assert.Equal(TimeSpan.Zero, seen[0].Time);
        // At 10 a second from a pattern at 30: every third picture, a tenth of a second apart (less the pacer's jitter).
        // A frame the UI thread didn't take in time leaves a gap in the numbers.
        for (var i = 1; i < seen.Length; i++)
            Assert.InRange((seen[i].Time - seen[i - 1].Time) / (seen[i].Number - seen[i - 1].Number), TimeSpan.FromMilliseconds(98), TimeSpan.FromMilliseconds(140));
        Assert.Equal([RecordingEndReason.Stopped], ended);
        Assert.Equal(RecordingEndReason.Stopped, await session.Ui.Run(() => recording.EndReason));
        // The session is the latest listing's: it stays, for the next capture.
        Assert.Empty(closes.Closed);
    }

    [Fact]
    public async Task The_portal_closing_the_session_ends_its_recordings_as_the_user_stopping_them_and_its_sources_are_gone()
    {
        RequireGStreamer();
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        using var portal = await StartPortalAsync();
        var capture = await session.Ui.Run(() => new LinuxScreenCapture(session.Platform) { StreamSource = _ => Pattern });
        var sources = await session.Ui.Run(() => capture.GetSourcesAsync());
        var ended = new TaskCompletionSource<RecordingEndReason?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recording = await session.Ui.Run(() => capture.StartRecordingAsync(sources.Windows[0], null, _ => { }, r => ended.TrySetResult(r.EndReason)));

        var closed = DBusMessageWriter.Signal(SessionHandles(portal)[0], ScreenCastPortal.SessionInterface, "Closed", "a{sv}");
        closed.BeginArray();
        closed.EndArray();
        portal.Connection.Send(closed);
        Assert.Equal(RecordingEndReason.StoppedByUser, await ended.Task.Within());
        Assert.False(await session.Ui.Run(() => recording.IsRecording));
        await Assert.ThrowsAsync<CaptureSourceGoneException>(() => session.Ui.Run(() => capture.CaptureAsync(sources.Displays[0])));
    }

    [Fact]
    public async Task A_stream_that_ends_while_the_session_lives_ends_the_recording_as_its_source_closing()
    {
        RequireGStreamer();
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        using var portal = await StartPortalAsync();
        // Thirty pictures, then the stream's end, as a window closed.
        var capture = await session.Ui.Run(() => new LinuxScreenCapture(session.Platform) { StreamSource = _ => Pattern.Replace("is-live=true", "is-live=true num-buffers=30", StringComparison.Ordinal) });
        var window = (await session.Ui.Run(() => capture.GetSourcesAsync())).Windows[0];
        var ended = new TaskCompletionSource<RecordingEndReason?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = await session.Ui.Run(() => capture.StartRecordingAsync(window, null, _ => { }, r => ended.TrySetResult(r.EndReason)));
        Assert.Equal(RecordingEndReason.SourceClosed, await ended.Task.Within());
    }

    [Fact]
    public async Task A_stream_that_fails_fails_the_recording_with_gstreamers_reason()
    {
        RequireGStreamer();
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        using var portal = await StartPortalAsync();
        // An element after the source fails after ten pictures: a failure, not the source going away.
        var capture = await session.Ui.Run(() => new LinuxScreenCapture(session.Platform) { StreamSource = _ => Pattern + " ! identity error-after=10" });
        var window = (await session.Ui.Run(() => capture.GetSourcesAsync())).Windows[0];
        var ended = new TaskCompletionSource<ScreenRecording>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = await session.Ui.Run(() => capture.StartRecordingAsync(window, null, _ => { }, r => ended.TrySetResult(r)));
        var recording = await ended.Task.Within();
        Assert.Equal(RecordingEndReason.Failed, await session.Ui.Run(() => recording.EndReason));
        Assert.False(string.IsNullOrWhiteSpace(await session.Ui.Run(() => recording.EndMessage)));
    }

    [Fact]
    public async Task A_stream_gstreamer_cant_read_fails_the_capture_saying_why()
    {
        RequireGStreamer();
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        using var portal = await StartPortalAsync();
        // Sound, which the conversion can't make RGBA of.
        var capture = await session.Ui.Run(() => new LinuxScreenCapture(session.Platform) { StreamSource = _ => "audiotestsrc name=source is-live=true" });
        var window = (await session.Ui.Run(() => capture.GetSourcesAsync())).Windows[0];
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Ui.Run(() => capture.CaptureAsync(window)));
        Assert.IsNotType<CaptureSourceGoneException>(failure);
        Assert.Contains("GStreamer", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_portals_screen_cast_nothing_can_be_listed()
    {
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        using var portal = await FakeDesktopPortal.StartAsync(_bus, new FakePortalInterface(PortalInterfaces.Camera, 1));
        var capture = await session.Ui.Run(() => new LinuxScreenCapture(session.Platform));
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Ui.Run(() => capture.GetSourcesAsync()));
        Assert.Contains("ScreenCast", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task As_the_run_ends_recordings_stop_untold_and_the_session_closes()
    {
        RequireGStreamer();
        RequireScreenCast();
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        using var portal = await StartPortalAsync();
        using var closes = SessionCloses.Start(portal);
        var capture = (LinuxScreenCapture)(await session.Ui.Run(() => session.Platform.ScreenCapture))!;
        await session.Ui.Run(() => capture.StreamSource = _ => Pattern);
        Assert.Same(capture, await session.Ui.Run(() => session.Platform.ScreenCapture));
        var window = (await session.Ui.Run(() => capture.GetSourcesAsync())).Windows[0];
        var told = 0;
        var recording = await session.Ui.Run(() => capture.StartRecordingAsync(window, null, _ => { }, _ => told++));

        await session.StopAsync();
        Assert.Equal(RecordingEndReason.Stopped, await session.Ui.Run(() => recording.EndReason));
        Assert.Equal(0, await session.Ui.Run(() => told));
        await BusChecks.Until(() => closes.Closed.Count == 1, "the session to be closed");
    }

    [Fact]
    public void A_display_knows_its_screen_by_where_it_is_and_the_main_one_comes_first()
    {
        Screen left = new("DP-1", "Left", new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1080), 1, 60, true);
        Screen right = new("HDMI-A-1", "Right", new Rect(1920, 0, 1280, 800), new Rect(1920, 0, 1280, 800), 2, 60, false);
        ScreenCastStream onRight = new(70, ScreenCastSources.Monitor, null, (1920, 0), (1280, 800), null);
        ScreenCastStream onLeft = new(71, ScreenCastSources.Monitor, null, (0, 0), (1920, 1080), null);
        ScreenCastStream window = new(72, ScreenCastSources.Window, null, null, (640, 480), null);
        var sources = LinuxScreenCapture.SourcesOf([window, onRight, onLeft], [left, right]).Select(s => s.Source).ToArray();
        Assert.Equal<CaptureSource>(
            [
                new CaptureDisplay("71", new Rect(0, 0, 1920, 1080), 1, "DP-1", true),
                new CaptureDisplay("70", new Rect(1920, 0, 1280, 800), 2, "HDMI-A-1", false),
                new CaptureWindow("72", new Rect(0, 0, 640, 480), 1, "", "", "", 0, false),
            ],
            sources);

        // Without its place (a portal before version 2 says nothing): the only screen of its size, or the only screen.
        ScreenCastStream sized = new(73, ScreenCastSources.None, null, null, (1280, 800), null);
        Assert.Equal(new CaptureDisplay("73", right.Bounds, 2, "HDMI-A-1", false), LinuxScreenCapture.SourcesOf([sized], [left, right])[0].Source);
        ScreenCastStream unknown = new(74, ScreenCastSources.Monitor, null, null, null, null);
        Assert.Equal(new CaptureDisplay("74", left.Bounds, 1, "DP-1", true), LinuxScreenCapture.SourcesOf([unknown], [left])[0].Source);
        Assert.Equal(new CaptureDisplay("74", default, 1, "", false), LinuxScreenCapture.SourcesOf([unknown], [left, right])[0].Source);
    }

    [Fact]
    public void The_chooser_offers_displays_and_windows_and_draws_the_pointer_where_the_portal_can()
    {
        Assert.Equal(ScreenCastSources.Monitor | ScreenCastSources.Window, LinuxScreenCapture.SourcesAsked(ScreenCastSources.Monitor | ScreenCastSources.Window | ScreenCastSources.Virtual));
        Assert.Equal(ScreenCastSources.Monitor, LinuxScreenCapture.SourcesAsked(ScreenCastSources.Monitor | ScreenCastSources.Virtual));
        Assert.Equal(ScreenCastSources.Monitor, LinuxScreenCapture.SourcesAsked(ScreenCastSources.None));
        Assert.Equal(ScreenCastCursorModes.Embedded, LinuxScreenCapture.CursorMode(ScreenCastCursorModes.Hidden | ScreenCastCursorModes.Embedded | ScreenCastCursorModes.Metadata));
        Assert.Equal(ScreenCastCursorModes.Hidden, LinuxScreenCapture.CursorMode(ScreenCastCursorModes.Hidden | ScreenCastCursorModes.Metadata));
        Assert.Equal(ScreenCastCursorModes.None, LinuxScreenCapture.CursorMode(ScreenCastCursorModes.None));
    }

    [Fact]
    public unsafe void A_picture_is_premultiplied_and_shrunk_or_centered_to_fit()
    {
        // 4 × 2 straight RGBA: the left half opaque red, the right half white at half alpha.
        byte[] rgba =
        [
            255, 0, 0, 255, 255, 0, 0, 255, 255, 255, 255, 128, 255, 255, 255, 128,
            255, 0, 0, 255, 255, 0, 0, 255, 255, 255, 255, 128, 255, 255, 255, 128,
        ];
        fixed (byte* pixels = rgba)
        {
            var picture = new ScreenCastPicture(new PictureScratch(), (nint)pixels, 4, 2, 0);

            var same = new byte[4 * 2 * 4];
            picture.WriteFitted(same, 4, 2);
            Assert.Equal([255, 0, 0, 255, 128, 128, 128, 128], same[4..12]);

            // Averaged premultiplied: a half-transparent white pixel adds no red that a straight average would.
            var shrunk = new byte[2 * 1 * 4];
            picture.WriteFitted(shrunk, 2, 1);
            Assert.Equal([255, 0, 0, 255, 128, 128, 128, 128], shrunk);

            // Smaller than the frame: in its middle, the rest cleared.
            var framed = new byte[6 * 4 * 4];
            framed.AsSpan().Fill(9);
            picture.WriteFitted(framed, 6, 4);
            Assert.Equal(new byte[4], framed[..4]);
            Assert.Equal([255, 0, 0, 255], framed[(((1 * 6) + 1) * 4)..(((1 * 6) + 2) * 4)]);
            Assert.Equal(new byte[4], framed[^4..]);
        }
    }

    private Task<FakeDesktopPortal> StartPortalAsync() => StartPortalAsync(_bus, _remote, () => _nextNode++);

    private static async Task<FakeDesktopPortal> StartPortalAsync(PrivateBus bus, SafeFileHandle remote, Func<uint> nextNode)
    {
        var portal = await FakeDesktopPortal.StartAsync(bus, new FakePortalInterface(PortalInterfaces.ScreenCast, 5,
            new FakePortalMethod("CreateSession", "a{sv}"),
            new FakePortalMethod("SelectSources", "oa{sv}"),
            new FakePortalMethod("Start", "osa{sv}"),
            new FakePortalMethod("OpenPipeWireRemote", "oa{sv}", MakesRequest: false, OutSignature: "h")
            {
                Answer = (_, call) =>
                {
                    var reply = call.CreateReply("h");
                    reply.WriteUnixFd(remote);
                    call.Reply(reply);
                },
            })
        {
            Properties = new Dictionary<string, DBusValue>
            {
                ["AvailableSourceTypes"] = DBusValue.UInt32(7),
                ["AvailableCursorModes"] = DBusValue.UInt32(3),
            },
        });
        portal.AutoRespond = call => Answer(call, nextNode: nextNode);
        return portal;
    }

    /// <summary>
    /// Answers a session's requests as the user choosing a monitor at (1280, 0) and a window does (the next nodes each
    /// time), or cancels <paramref name="cancelled"/>.
    /// </summary>
    private static (uint Code, KeyValuePair<string, DBusValue>[] Results)? Answer(PortalCall call, string? cancelled = null, Func<uint>? nextNode = null)
    {
        if (call.Method == cancelled) return (1u, []);
        return call.Method switch
        {
            "CreateSession" => (0u, [KeyValuePair.Create("session_handle", DBusValue.String(SessionHandle(call)))]),
            "Start" => (0u, [KeyValuePair.Create("streams", DBusValue.Array("(ua{sv})",
                DBusValue.Struct(DBusValue.UInt32(nextNode?.Invoke() ?? 57), DBusValue.Dictionary(
                    KeyValuePair.Create("source_type", DBusValue.UInt32(1)),
                    KeyValuePair.Create("position", DBusValue.Struct(DBusValue.Int32(1280), DBusValue.Int32(0))),
                    KeyValuePair.Create("size", DBusValue.Struct(DBusValue.Int32(1920), DBusValue.Int32(1080))))),
                DBusValue.Struct(DBusValue.UInt32(nextNode?.Invoke() ?? 58), DBusValue.Dictionary(
                    KeyValuePair.Create("source_type", DBusValue.UInt32(2)),
                    KeyValuePair.Create("size", DBusValue.Struct(DBusValue.Int32(800), DBusValue.Int32(600)))))))]),
            _ => (0u, []),
        };
    }

    private static string SessionHandle(PortalCall create) => PortalRequest.SessionPath(create.Sender, create.Options["session_handle_token"].AsString());

    /// <summary>The handles of the sessions made, in order.</summary>
    private static string[] SessionHandles(FakeDesktopPortal portal) => [.. portal.Calls.Where(c => c.Method == "CreateSession").Select(SessionHandle)];

    private static void RequireGStreamer()
    {
        if (!GStreamer.TryInitialize(out var why)) Missing(why!, "CIS_REQUIRE_GSTREAMER");
        foreach (var element in (ReadOnlySpan<string>)["videotestsrc", "audiotestsrc", "videoconvert", "appsink"])
        {
            if (!Gst.HasElement(element)) Missing($"GStreamer's {element} isn't installed", "CIS_REQUIRE_GSTREAMER");
        }
    }

    private static void RequireScreenCast()
    {
        if (!Gst.HasElement("pipewiresrc")) Missing("GStreamer's pipewiresrc (PipeWire's GStreamer plugin) isn't installed", "CIS_REQUIRE_SCREENCAST");
    }

    private static void Missing(string what, string requirement)
    {
        if (Environment.GetEnvironmentVariable(requirement) == "1") Assert.Fail($"{what}, and {requirement} is set.");
        Assert.Skip($"{what}.");
    }

    /// <summary>The sessions the app closed (<c>org.freedesktop.portal.Session.Close</c>), as the portal hears them.</summary>
    private sealed class SessionCloses : IDisposable
    {
        private readonly List<string> _closed = [];
        private IDisposable? _registration;

        public IReadOnlyList<string> Closed
        {
            get
            {
                lock (_closed) return [.. _closed];
            }
        }

        public static SessionCloses Start(FakeDesktopPortal portal)
        {
            var closes = new SessionCloses();
            closes._registration = portal.Connection.RegisterObjectTree(PortalRequest.SessionPathPrefix.TrimEnd('/'), DBusObject.Of(new TestInterface(
                new DBusInterfaceInfo(ScreenCastPortal.SessionInterface, [new DBusMethodInfo("Close")]), call =>
                {
                    lock (closes._closed) closes._closed.Add(call.Path);
                    call.ReplyEmpty();
                    return true;
                })));
            return closes;
        }

        public void Dispose() => _registration?.Dispose();
    }
}
