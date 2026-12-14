using Cis.Graphics;

namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    private static HeadlessPlatform CapturingPlatform(PermissionStatus screenRecording = PermissionStatus.Granted)
    {
        var platform = new HeadlessPlatform(new HeadlessOptions
        {
            MainScreen = new Rect(0, 0, 40, 30),
            Scale = 2,
            PermissionStatuses = new Dictionary<PermissionKind, PermissionStatus> { [PermissionKind.ScreenRecording] = screenRecording },
        });
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        return platform;
    }

    private static Bitmap Gray(int width, int height, byte value) =>
        Bitmap.Create(width, height, value, static (pixels, value) =>
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = pixels[i + 1] = pixels[i + 2] = value;
                pixels[i + 3] = 255;
            }
        });

    private static T Answer<T>(HeadlessPlatform platform, Task<T> task)
    {
        Assert.False(task.IsCompleted);
        platform.RunPending();
        Assert.True(task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    [Fact]
    public void Without_screen_recording_allowed_nothing_is_captured_and_nothing_is_asked()
    {
        var platform = CapturingPlatform(PermissionStatus.NotDetermined);
        var capture = platform.ScreenCapture!;
        Assert.False(capture.IsAllowed);
        var display = new CaptureDisplay("main", new Rect(0, 0, 40, 30), 2, "main", IsMain: true);

        var listing = Assert.Throws<PermissionRequiredException>(() => Answer(platform, capture.GetSourcesAsync()));
        Assert.Equal(PermissionKind.ScreenRecording, listing.Permission);
        Assert.Throws<PermissionRequiredException>(() => Answer(platform, capture.CaptureAsync(display)));
        Assert.Throws<PermissionRequiredException>(() => Answer(platform, capture.StartRecordingAsync(display, null, _ => { })));
        Assert.Empty(capture.Recordings);
        // Refused without the system asking the user on the app's behalf.
        Assert.Empty(platform.Permissions!.Prompts);

        // Allowed in the settings, it captures.
        platform.Permissions.SetStatus(PermissionKind.ScreenRecording, PermissionStatus.Granted);
        Assert.True(capture.IsAllowed);
        Assert.Equal((80, 60), Answer(platform, capture.CaptureAsync(display)).Bitmap is var b ? (b.Width, b.Height) : default);
    }

    [Fact]
    public void Where_the_platform_asks_no_permissions_capturing_needs_none()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { HasPermissions = false });
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        Assert.True(platform.ScreenCapture!.IsAllowed);
        Assert.Null(new HeadlessPlatform(new HeadlessOptions { HasScreenCapture = false }).ScreenCapture);
    }

    [Fact]
    public void The_displays_main_first_and_the_windows_front_to_back_are_listed_the_apps_own_only_when_asked()
    {
        var platform = CapturingPlatform();
        var capture = platform.ScreenCapture!;
        var side = new CaptureDisplay("side", new Rect(40, 0, 20, 10), 1, "side", IsMain: false);
        var back = new CaptureWindow("11", new Rect(1, 1, 10, 5), 2, "Notes", "Notes", "com.example.notes", 501, IsOwn: false);
        var own = new CaptureWindow("12", new Rect(2, 2, 10, 5), 2, "Settings", "Cis Settings", "", 502, IsOwn: true);
        var front = new CaptureWindow("13", new Rect(3, 3, 10, 5), 2, "", "Terminal", "com.apple.Terminal", 503, IsOwn: false);
        capture.SetSource(side, Gray(20, 10, 1));
        capture.SetSource(back, Gray(20, 10, 2));
        capture.SetSource(own, Gray(20, 10, 3));
        capture.SetSource(front, Gray(20, 10, 4));
        Assert.Throws<ArgumentException>(() => capture.SetSource(back, Gray(10, 10, 2)));

        var sources = Answer(platform, capture.GetSourcesAsync());
        Assert.Equal(["main", "side"], sources.Displays.Select(d => d.Id));
        Assert.True(sources.Displays[0].IsMain);
        Assert.Equal(CaptureSourceKind.Display, sources.Displays[0].Kind);
        Assert.Equal([front, back], sources.Windows);
        Assert.Equal(CaptureSourceKind.Window, sources.Windows[0].Kind);

        var all = Answer(platform, capture.GetSourcesAsync(includeOwnWindows: true));
        Assert.Equal([front, own, back], all.Windows);
    }

    [Fact]
    public void An_image_is_the_source_at_its_pixels_or_shrunk_with_its_logical_size_and_scale()
    {
        var platform = CapturingPlatform();
        var capture = platform.ScreenCapture!;
        var window = new CaptureWindow("7", new Rect(5, 5, 10, 5), 2, "Doc", "App", "", 1, IsOwn: false);
        capture.SetSource(window, Gray(20, 10, 100));

        var full = Answer(platform, capture.CaptureAsync(window));
        Assert.Equal((20, 10), (full.Bitmap.Width, full.Bitmap.Height));
        Assert.Equal(new Size(10, 5), full.Size);
        Assert.Equal(2, full.Scale);
        Assert.Equal(100, full.Bitmap.Pixels[0]);

        var small = Answer(platform, capture.CaptureAsync(window, new CaptureOptions { MaxWidth = 8 }));
        Assert.Equal((8, 4), (small.Bitmap.Width, small.Bitmap.Height));
        Assert.Equal(new Size(10, 5), small.Size);
        Assert.Equal(0.8f, small.Scale);
        Assert.Equal(100, small.Bitmap.Pixels[0]);
        Assert.Equal(2, capture.Captures);

        // The window closed: a capture of it says so.
        Assert.True(capture.Remove(window));
        var gone = Assert.Throws<CaptureSourceGoneException>(() => Answer(platform, capture.CaptureAsync(window)));
        Assert.Same(window, gone.CaptureSource);
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureOptions { MaxHeight = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RecordingOptions { FramesPerSecond = 0 });
    }

    [Fact]
    public void A_recording_hands_over_the_latest_frame_dropping_those_the_ui_thread_did_not_take_in_time()
    {
        var platform = CapturingPlatform();
        var capture = platform.ScreenCapture!;
        var window = new CaptureWindow("9", new Rect(0, 0, 4, 2), 2, "Clip", "App", "", 1, IsOwn: false);
        capture.SetSource(window, Gray(8, 4, 10));
        var frames = new List<ScreenFrame>();
        var recording = (HeadlessScreenRecording)Answer(platform,
            capture.StartRecordingAsync(window, new RecordingOptions { FramesPerSecond = 60, MaxWidth = 4 }, frames.Add));
        Assert.True(recording.IsRecording);
        Assert.Equal((4, 2), (recording.FrameWidth, recording.FrameHeight));
        Assert.Equal(60, recording.Options.FramesPerSecond);
        Assert.True(recording.Options.ShowsCursor);
        Assert.Same(recording, Assert.Single(capture.Recordings));

        Assert.Equal(1, capture.TakeFrames());
        capture.SetSource(window, Gray(8, 4, 20));
        Assert.Equal(1, capture.TakeFrames());
        // Both were taken before the UI thread ran: only the second comes; the first was dropped.
        platform.RunPending();
        var frame = Assert.Single(frames);
        Assert.Equal(2, frame.Number);
        Assert.Equal(TimeSpan.Zero, frame.Time);
        Assert.Equal(new Size(4, 2), frame.Size);
        Assert.Equal(1, frame.Scale);
        Assert.Equal(20, frame.Bitmap.Pixels[0]);
        Assert.True(frame.Bitmap.IsPooled);
        Assert.Equal(1, recording.FramesDropped);
        Assert.Equal(1, recording.FramesDelivered);
        Assert.Equal(frame, recording.LatestFrame);

        // Times are from the start of the recording.
        platform.AdvanceTime(TimeSpan.FromMilliseconds(100));
        capture.TakeFrames();
        platform.RunPending();
        Assert.Equal((3, TimeSpan.FromMilliseconds(100)), (frames[^1].Number, frames[^1].Time));
    }

    [Fact]
    public void A_steady_recording_reuses_its_frame_buffers_and_a_frame_once_replaced_and_undrawn_is_no_longer_valid()
    {
        var platform = CapturingPlatform();
        var capture = platform.ScreenCapture!;
        var display = Answer(platform, capture.GetSourcesAsync()).Displays[0];
        var frames = new List<ScreenFrame>();
        var recording = Answer(platform, capture.StartRecordingAsync(display, null, frames.Add));
        for (var i = 0; i < 50; i++)
        {
            capture.TakeFrames();
            platform.RunPending();
        }
        Assert.Equal(50, frames.Count);
        Assert.InRange(recording.FrameBuffersCreated, 1, 2);
        // An earlier frame, replaced and drawn by nothing, has another frame's pixels now: reading it says so.
        Assert.Throws<InvalidOperationException>(() => frames[0].Bitmap.Pixels.Length);
        Assert.Equal(255, frames[^1].Bitmap.Pixels[0]);
    }

    [Fact]
    public void A_recording_ends_when_its_window_closes_and_its_last_frame_stays_the_apps()
    {
        var platform = CapturingPlatform();
        var capture = platform.ScreenCapture!;
        var window = new CaptureWindow("3", new Rect(0, 0, 4, 2), 1, "Clip", "App", "", 1, IsOwn: false);
        capture.SetSource(window, Gray(4, 2, 30));
        var ended = new List<ScreenRecording>();
        var recording = (HeadlessScreenRecording)Answer(platform, capture.StartRecordingAsync(window, null, _ => { }, ended.Add));
        capture.TakeFrames();
        platform.RunPending();
        var last = recording.LatestFrame!.Value;

        capture.Remove(window);
        // Ends on the UI thread.
        Assert.True(recording.IsRecording);
        platform.RunPending();
        Assert.False(recording.IsRecording);
        Assert.Equal(RecordingEndReason.SourceClosed, recording.EndReason);
        Assert.True(recording.CaptureStopped);
        Assert.Same(recording, Assert.Single(ended));
        Assert.Empty(capture.Recordings);
        Assert.Equal(0, capture.TakeFrames());
        Assert.Equal(30, last.Bitmap.Pixels[0]);

        // Disposing of an ended recording changes nothing.
        recording.Dispose();
        Assert.Equal(RecordingEndReason.SourceClosed, recording.EndReason);
        Assert.Single(ended);
    }

    [Fact]
    public void A_recording_ends_when_the_permission_is_taken_away_when_the_user_stops_it_and_when_the_app_does()
    {
        var platform = CapturingPlatform();
        var capture = platform.ScreenCapture!;
        var display = Answer(platform, capture.GetSourcesAsync()).Displays[0];
        var first = Answer(platform, capture.StartRecordingAsync(display, null, _ => { }));
        var second = (HeadlessScreenRecording)Answer(platform, capture.StartRecordingAsync(display, null, _ => { }));
        var third = Answer(platform, capture.StartRecordingAsync(display, null, _ => { }));

        second.StopFromSystem(RecordingEndReason.Failed, "The display went to sleep.");
        Assert.Throws<ArgumentOutOfRangeException>(() => second.StopFromSystem(RecordingEndReason.Stopped));
        third.Dispose();
        Assert.Equal(RecordingEndReason.Stopped, third.EndReason);
        platform.RunPending();
        Assert.Equal(RecordingEndReason.Failed, second.EndReason);
        Assert.Equal("The display went to sleep.", second.EndMessage);
        Assert.True(first.IsRecording);

        platform.Permissions!.SetStatus(PermissionKind.ScreenRecording, PermissionStatus.Denied);
        // A frame the system took as the permission went is dropped with the recording.
        capture.TakeFrames();
        platform.RunPending();
        Assert.Equal(RecordingEndReason.PermissionRevoked, first.EndReason);
        Assert.Null(first.LatestFrame);
        Assert.Empty(capture.Recordings);
    }

    [Fact]
    public void Recordings_going_on_or_starting_as_the_run_ends_stop_without_telling_the_app()
    {
        var platform = CapturingPlatform();
        var capture = platform.ScreenCapture!;
        var display = Answer(platform, capture.GetSourcesAsync()).Displays[0];
        var told = 0;
        var going = Answer(platform, capture.StartRecordingAsync(display, null, _ => { }, _ => told++));
        var starting = capture.StartRecordingAsync(display, null, _ => { }, _ => told++);
        var captures = capture.Recordings.ToArray();
        Assert.Equal(2, captures.Length);

        Assert.True(platform.Exit());
        Assert.Empty(capture.Recordings);
        Assert.All(captures, r => Assert.True(r.CaptureStopped));
        Assert.Equal(RecordingEndReason.Stopped, going.EndReason);
        Assert.Equal(0, told);
        // Nothing runs on the UI thread any more: the start never completes.
        platform.RunPending();
        Assert.False(starting.IsCompleted);
    }
}
