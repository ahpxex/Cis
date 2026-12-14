using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Capturing the screen through the app (<see cref="Application.ScreenCapture"/>): refused without the permission and
/// never asking for it, images of a display, and recordings whose latest frame an <see cref="Image"/> shows, with a
/// few pixel buffers however long they run; played by the headless platform.
/// </summary>
public class ScreenCaptureTests
{
    // The main display: 40 × 30 points at 2×, so its frames are 80 × 60 pixels.
    private static HeadlessOptions Options(PermissionStatus screenRecording = PermissionStatus.Granted) => TestSystemFonts.With(new HeadlessOptions
    {
        MainScreen = new Rect(0, 0, 40, 30),
        Scale = 2,
        PermissionStatuses = new Dictionary<PermissionKind, PermissionStatus> { [PermissionKind.ScreenRecording] = screenRecording },
    });

    private static Bitmap Gray(byte value, int width = 80, int height = 60) =>
        Bitmap.Create(width, height, value, static (pixels, value) =>
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = pixels[i + 1] = pixels[i + 2] = value;
                pixels[i + 3] = 255;
            }
        });

    // The display the headless platform lists for its main screen.
    private static CaptureDisplay MainDisplay(HeadlessPlatform platform) =>
        new("main", platform.Options.MainScreen, platform.Options.Scale, "main", IsMain: true);

    // A window showing what the recorder in `recorder` records, in a box that can be hidden.
    private static AppSession Launch(Signal<ScreenRecorder?> recorder, Signal<bool>? shown = null, HeadlessOptions? options = null, bool checkFrames = true)
    {
        var app = new Application(() => Window("Recording", size: new Size(60, 40), content: () =>
            Show(shown is null ? () => true : () => shown.Value, () =>
                Image(source: Bind(() => recorder.Value?.Bitmap), density: Bind(() => recorder.Value?.Density ?? 1),
                    width: 40, height: 30, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start))));
        return AppSession.Launch(app, new AppSessionOptions { Platform = options ?? Options(), CheckFrames = checkFrames });
    }

    // The gray the window shows at the image's middle (20, 15): the same in BGRA as in RGBA.
    private static byte ShownGray(AppSession ui)
    {
        var scale = (int)ui.Window.Scale;
        var at = (((15 * scale) * ui.View.PixelWidth) + (20 * scale)) * 4;
        return ui.View.Pixels[at];
    }

    [Fact]
    public void Before_launch_or_where_the_platform_cant_capture_the_calls_say_so()
    {
        var before = new Application();
        Assert.False(before.ScreenCapture.IsAvailable);
        Assert.False(before.ScreenCapture.IsAllowed);
        Assert.Throws<InvalidOperationException>(() => { _ = before.ScreenCapture.GetSourcesAsync(); });
        Assert.Throws<InvalidOperationException>(() => { _ = before.ScreenCapture.CaptureMainDisplayAsync(); });

        var options = Options() with { HasScreenCapture = false };
        using var ui = AppSession.Launch(new Application(() => Window("None", size: new Size(60, 40), content: () => Label("None"))),
            new AppSessionOptions { Platform = options });
        var capture = ui.Application!.ScreenCapture;
        Assert.False(capture.IsAvailable);
        Assert.False(capture.IsAllowed);
        Assert.Throws<NotSupportedException>(() => { _ = capture.GetSourcesAsync(); });
        Assert.Throws<NotSupportedException>(() => { _ = capture.RecordAsync(MainDisplay(ui.Platform)); });
    }

    [Fact]
    public void Without_the_permission_nothing_is_captured_nothing_is_asked_and_allowing_it_is_followed()
    {
        var recorder = new Signal<ScreenRecorder?>(null);
        using var ui = Launch(recorder, options: Options(PermissionStatus.NotDetermined));
        var capture = ui.Application!.ScreenCapture;
        Assert.True(capture.IsAvailable);
        var allowed = new List<bool>();
        using var follow = new Effect(() => allowed.Add(capture.IsAllowed));
        Assert.Equal([false], allowed);

        var image = capture.CaptureMainDisplayAsync();
        var refused = Assert.Throws<PermissionRequiredException>(() => ui.WaitFor(image));
        Assert.Equal(PermissionKind.ScreenRecording, refused.Permission);
        Assert.Throws<PermissionRequiredException>(() => ui.WaitFor(capture.RecordAsync(MainDisplay(ui.Platform))));
        Assert.Empty(capture.Recordings);
        var platformCapture = ui.Platform.ScreenCapture!;
        Assert.Equal(0, platformCapture.Captures);
        Assert.Empty(platformCapture.Recordings);
        Assert.Empty(ui.Platform.Permissions!.Prompts);
        Assert.Empty(ui.Platform.Permissions.Asking);

        // Allowed in the system's settings, and read again as the app comes forward.
        ui.Platform.Permissions.SetStatus(PermissionKind.ScreenRecording, PermissionStatus.Granted);
        ui.Platform.SetActive(false);
        ui.Platform.SetActive(true);
        Assert.Equal([false, true], allowed);
    }

    [Fact]
    public void An_image_of_the_main_display_is_fitted_within_the_size_asked_and_is_the_apps()
    {
        var recorder = new Signal<ScreenRecorder?>(null);
        using var ui = Launch(recorder);
        var display = MainDisplay(ui.Platform);
        // Left half black, right half white: halved, still so.
        var content = Bitmap.Create(80, 60, 0, static (pixels, _) =>
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var x = i / 4 % 80;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)(x < 40 ? 0 : 255);
                pixels[i + 3] = 255;
            }
        });
        ui.Platform.ScreenCapture!.SetSource(display, content);
        var image = ui.WaitFor(ui.Application!.ScreenCapture.CaptureMainDisplayAsync(new CaptureOptions { MaxWidth = 40 }));
        Assert.Equal((40, 30), (image.Bitmap.Width, image.Bitmap.Height));
        Assert.Equal(new Size(40, 30), image.Size);
        Assert.Equal(1, image.Scale);
        Assert.Equal(Color.FromRgb(0, 0, 0), image.Bitmap.GetPixel(5, 15));
        Assert.Equal(Color.FromRgb(255, 255, 255), image.Bitmap.GetPixel(35, 15));
        Assert.False(image.Bitmap.IsPooled);
        Assert.Equal(1, ui.Platform.ScreenCapture.Captures);
    }

    [Fact]
    public void A_recording_shown_in_an_image_shows_each_latest_frame_with_a_few_buffers()
    {
        var recorder = new Signal<ScreenRecorder?>(null);
        using var ui = Launch(recorder);
        var platform = ui.Platform;
        var display = MainDisplay(platform);
        platform.ScreenCapture!.SetSource(display, Gray(10));
        var seen = new List<long>();
        recorder.Value = ui.WaitFor(ui.Application!.ScreenCapture.RecordAsync(display, new RecordingOptions { FramesPerSecond = 60 }, f => seen.Add(f.Number)));
        var recording = recorder.Value;
        Assert.True(recording.IsRecording);
        Assert.Equal((80, 60), recording.FrameSize);
        Assert.Same(recording, Assert.Single(ui.Application.ScreenCapture.Recordings));

        const int Frames = 120;
        for (var i = 0; i < Frames; i++)
        {
            var gray = (byte)(20 + i);
            platform.ScreenCapture.SetSource(display, Gray(gray));
            Assert.Equal(1, platform.ScreenCapture.TakeFrames());
            ui.Frames();
            Assert.Equal(gray, ShownGray(ui));
            Assert.Equal(2f, recording.Density);
        }
        Assert.Equal(Frames, recording.FramesDelivered);
        Assert.Equal(0, recording.FramesDropped);
        Assert.Equal(Frames, seen.Count);
        // The frame being written, the latest, and the ones the window's display list and two scenes may still draw.
        Assert.InRange(recording.FrameBuffersCreated, 1, 5);

        // Frames the UI thread had no time for are dropped: the latest is shown.
        platform.ScreenCapture.SetSource(display, Gray(1));
        platform.ScreenCapture.TakeFrames();
        platform.ScreenCapture.SetSource(display, Gray(2));
        platform.ScreenCapture.TakeFrames();
        ui.Frames();
        Assert.Equal(2, ShownGray(ui));
        Assert.Equal(1, recording.FramesDropped);
    }

    [Fact]
    public void An_image_hidden_while_the_recording_goes_on_shows_the_latest_frame_again()
    {
        var recorder = new Signal<ScreenRecorder?>(null);
        var shown = new Signal<bool>(true);
        using var ui = Launch(recorder, shown);
        var platform = ui.Platform;
        var display = MainDisplay(platform);
        platform.ScreenCapture!.SetSource(display, Gray(10));
        recorder.Value = ui.WaitFor(ui.Application!.ScreenCapture.RecordAsync(display));
        platform.ScreenCapture.TakeFrames();
        ui.Frames();
        Assert.Equal(10, ShownGray(ui));

        shown.Value = false;
        ui.Frames();
        for (var i = 0; i < 20; i++)
        {
            platform.ScreenCapture.SetSource(display, Gray((byte)(100 + i)));
            platform.ScreenCapture.TakeFrames();
            ui.Frames();
        }
        shown.Value = true;
        ui.Frames();
        Assert.Equal(119, ShownGray(ui));
        Assert.InRange(recorder.Value.FrameBuffersCreated, 1, 6);
    }

    [Fact]
    public void A_steady_recording_shown_each_frame_allocates_a_small_bitmap_per_frame_and_no_pixels()
    {
        var recorder = new Signal<ScreenRecorder?>(null);
        using var ui = Launch(recorder, checkFrames: false);
        var platform = ui.Platform;
        var display = MainDisplay(platform);
        platform.ScreenCapture!.SetSource(display, Gray(50));
        recorder.Value = ui.WaitFor(ui.Application!.ScreenCapture.RecordAsync(display));
        var recording = recorder.Value;
        void Frame()
        {
            platform.ScreenCapture.TakeFrames();
            ui.Frames();
        }
        for (var i = 0; i < 60; i++) Frame();
        var buffers = recording.FrameBuffersCreated;
        const int Frames = 200;
        // A frame's pixels are 80 × 60 × 4 = 19 200 bytes: none are allocated; the frame's Bitmap object is.
        var allocated = Allocations.Measure(() =>
        {
            for (var i = 0; i < Frames; i++) Frame();
        });
        Assert.True(allocated <= Frames * 160, $"{allocated} bytes for {Frames} frames");
        Assert.Equal(buffers, recording.FrameBuffersCreated);
    }

    [Fact]
    public void A_recording_ends_as_the_system_says_keeping_its_last_frame_and_the_permission_is_read_again()
    {
        var recorder = new Signal<ScreenRecorder?>(null);
        using var ui = Launch(recorder);
        var platform = ui.Platform;
        var app = ui.Application!;
        var display = MainDisplay(platform);
        platform.ScreenCapture!.SetSource(display, Gray(70));
        var recording = recorder.Value = ui.WaitFor(app.ScreenCapture.RecordAsync(display));
        platform.ScreenCapture.TakeFrames();
        ui.Frames();
        var states = new List<string>();
        using var follow = new Effect(() => states.Add($"{recording.IsRecording} {recording.EndReason}"));
        var reads = 0;
        using var permission = new Effect(() =>
        {
            _ = app.Permissions.Status(PermissionKind.ScreenRecording);
            reads++;
        });

        platform.Permissions!.SetStatus(PermissionKind.ScreenRecording, PermissionStatus.Denied);
        ui.Frames();
        Assert.Equal(["True ", "False PermissionRevoked"], states);
        Assert.Empty(app.ScreenCapture.Recordings);
        Assert.True(reads >= 2);
        Assert.False(app.ScreenCapture.IsAllowed);
        // The last frame stays the app's, and shown.
        Assert.Equal(70, ShownGray(ui));
        Assert.Equal(80, recording.Bitmap!.Pixels.Length / 60 / 4);
        recording.Dispose();
        Assert.Equal(RecordingEndReason.PermissionRevoked, recording.EndReason);
    }

    [Fact]
    public void Stopping_disposing_and_exiting_end_the_recordings()
    {
        var recorder = new Signal<ScreenRecorder?>(null);
        using var ui = Launch(recorder);
        var platform = ui.Platform;
        var app = ui.Application!;
        var display = MainDisplay(platform);
        var window = new CaptureWindow("7", new Rect(0, 0, 20, 10), 2, "Notes", "Notes", "com.example.notes", 70, IsOwn: false);
        platform.ScreenCapture!.SetSource(window, Gray(30, 40, 20));

        var stopped = ui.WaitFor(app.ScreenCapture.RecordAsync(display));
        var stoppedCapture = Assert.Single(platform.ScreenCapture.Recordings);
        stopped.Stop();
        Assert.False(stopped.IsRecording);
        Assert.Equal(RecordingEndReason.Stopped, stopped.EndReason);
        Assert.True(stoppedCapture.CaptureStopped);
        Assert.Empty(platform.ScreenCapture.Recordings);

        var closed = ui.WaitFor(app.ScreenCapture.RecordAsync(window));
        platform.ScreenCapture.Remove(window);
        ui.Frames();
        Assert.Equal(RecordingEndReason.SourceClosed, closed.EndReason);

        var byUser = ui.WaitFor(app.ScreenCapture.RecordAsync(display));
        platform.ScreenCapture.Recordings[^1].StopFromSystem(RecordingEndReason.StoppedByUser, "Stopped from the menu bar");
        ui.Frames();
        Assert.Equal(RecordingEndReason.StoppedByUser, byUser.EndReason);
        Assert.Equal("Stopped from the menu bar", byUser.EndMessage);

        // Exiting while one starts and one records: both stop, the one starting as it comes.
        var running = ui.WaitFor(app.ScreenCapture.RecordAsync(display));
        var starting = app.ScreenCapture.RecordAsync(display);
        Assert.Equal(2, app.ScreenCapture.Recordings.Count);
        var captures = platform.ScreenCapture.Recordings.ToArray();
        Assert.Equal(2, captures.Length);
        app.ScreenCapture.StopAll();
        Assert.Equal(RecordingEndReason.Stopped, running.EndReason);
        var late = ui.WaitFor(starting);
        Assert.False(late.IsRecording);
        Assert.Equal(RecordingEndReason.Stopped, late.EndReason);
        Assert.Empty(app.ScreenCapture.Recordings);
        Assert.Empty(platform.ScreenCapture.Recordings);
        Assert.All(captures, r => Assert.True(r.CaptureStopped));
    }

    [Fact]
    public void Exiting_the_app_stops_its_recordings()
    {
        var recorder = new Signal<ScreenRecorder?>(null);
        using var ui = Launch(recorder);
        var recording = ui.WaitFor(ui.Application!.ScreenCapture.RecordAsync(MainDisplay(ui.Platform)));
        var capture = Assert.Single(ui.Platform.ScreenCapture!.Recordings);
        // One still starting as the app exits stops too, though its start never completes.
        var starting = ui.Application.ScreenCapture.RecordAsync(MainDisplay(ui.Platform));
        Assert.Equal(2, ui.Platform.ScreenCapture.Recordings.Count);
        ui.Platform.Exit();
        Assert.Equal(RecordingEndReason.Stopped, recording.EndReason);
        Assert.True(capture.CaptureStopped);
        Assert.Empty(ui.Platform.ScreenCapture.Recordings);
        Assert.Empty(ui.Application.ScreenCapture.Recordings);
        Assert.False(starting.IsCompleted);
    }
}
