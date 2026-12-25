using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// A recorder of video (<see cref="VideoRecorder"/>): the file starts with the first picture, the sound keeps up with the
/// clock, pauses are left out, a display that goes ends it, and a block or an app that goes leaves a whole file.
/// </summary>
public sealed class VideoRecorderTests : IDisposable
{
    private readonly string _file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-video-{Guid.NewGuid():N}.mp4");

    public void Dispose() => File.Delete(_file);

    private static HeadlessOptions Allowed() => new()
    {
        MainScreen = new Rect(0, 0, 40, 30),
        Scale = 2,
        PermissionStatuses = new Dictionary<PermissionKind, PermissionStatus>
        {
            [PermissionKind.Microphone] = PermissionStatus.Granted,
            [PermissionKind.ScreenRecording] = PermissionStatus.Granted,
        },
    };

    private static AppSession Launch(Action content, HeadlessOptions? options = null) =>
        AppSession.Launch(new Application(() => Window("Recorder", size: new Size(200, 120), content: () => content())),
            new AppSessionOptions { Platform = TestSystemFonts.With(options ?? Allowed()) });

    private static void Picture(AppSession ui, VideoSurface surface, byte blue, int width = 40, int height = 30)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 3]) = (blue, 255);
        // Written on a thread of its own, as a camera's are.
        ui.Platform.RunUntil(Task.Run(() => surface.Write(width, height, pixels, width * 4)));
        ui.Frames();
    }

    [Fact]
    public void A_recording_starts_with_the_first_picture_and_leaves_pauses_out()
    {
        VideoRecorder? recorder = null;
        var surface = new VideoSurface();
        using var ui = Launch(() => recorder = UseVideoRecorder());
        recorder!.Start(_file, surface);
        Assert.Equal(VideoRecorderState.Starting, recorder.State.Peek());
        Assert.Empty(ui.Platform.Media!.VideoWriters);
        ui.AdvanceTime(TimeSpan.FromSeconds(3));

        Picture(ui, surface, 10);
        Assert.True(recorder.IsRecording);
        var writer = Assert.Single(ui.Platform.Media.VideoWriters);
        Assert.Equal((40, 30), (writer.Width, writer.Height));
        ui.AdvanceTime(TimeSpan.FromSeconds(1));
        Picture(ui, surface, 20);
        Assert.Equal(1, recorder.Duration.Peek().TotalSeconds, 0.05);

        recorder.Pause();
        ui.AdvanceTime(TimeSpan.FromSeconds(5));
        Picture(ui, surface, 30);
        Assert.Equal(VideoRecorderState.Paused, recorder.State.Peek());
        recorder.Resume();
        ui.AdvanceTime(TimeSpan.FromSeconds(1));
        Picture(ui, surface, 40);
        Assert.Equal([(0, 10), (1, 20), (2, 40)], writer.Pictures.Select(picture => ((int)Math.Round(picture.Time.TotalSeconds), (int)picture.B)));

        ui.WaitFor(recorder.StopAsync());
        Assert.Equal(VideoRecorderState.Stopped, recorder.State.Peek());
        Assert.Null(recorder.Error.Peek());
        Assert.Equal(2, writer.Length!.Value.TotalSeconds, 0.05);
        Assert.True(File.Exists(_file));
        Picture(ui, surface, 50);
        Assert.Equal(3, writer.Pictures.Count);
        ui.WaitFor(recorder.StopAsync());
        Assert.Null(ui.Platform.NextTimerDue);
    }

    [Fact]
    public void The_microphone_starts_with_the_pictures_and_silence_fills_what_it_missed()
    {
        VideoRecorder? recorder = null;
        var surface = new VideoSurface();
        using var ui = Launch(() => recorder = UseVideoRecorder());
        recorder!.Start(_file, surface, microphone: true);
        var microphone = Assert.Single(ui.Platform.Media!.Microphones);
        _ = microphone.Hear(new float[4800]);
        Picture(ui, surface, 1);
        var writer = Assert.Single(ui.Platform.Media.VideoWriters);
        Assert.Equal(new AudioFormat(48000, 1), writer.Options.Audio);
        Assert.Equal(0, writer.SoundFrames);
        ui.AdvanceTime(TimeSpan.FromMilliseconds(100));
        _ = microphone.Hear(new float[4800]);
        var sound = writer.SoundFrames;
        Assert.InRange(sound, 4800, 4800 + 4800);
        // Half a second of nothing, then a tenth: the gap is silence, so the sound is as long as the pictures.
        ui.AdvanceTime(TimeSpan.FromMilliseconds(600));
        _ = microphone.Hear(new float[4800]);
        Assert.Equal(sound + 28800, writer.SoundFrames, 4000d);
        ui.WaitFor(recorder.StopAsync());
        Assert.Empty(ui.Platform.Media.Microphones);
    }

    [Fact]
    public void What_cant_be_recorded_is_an_error_and_leaves_no_file()
    {
        VideoRecorder? recorder = null;
        var surface = new VideoSurface();
        using var ui = Launch(() => recorder = UseVideoRecorder(), new HeadlessOptions());
        recorder!.Start(_file, surface, microphone: true);
        Assert.Equal(VideoRecorderState.Stopped, recorder.State.Peek());
        Assert.Contains("microphone", recorder.Error.Peek(), StringComparison.Ordinal);
        Assert.Empty(ui.Platform.Permissions!.Asking);

        // Stopped before a picture came: nothing to keep, and no error either.
        recorder.Start(_file, surface);
        ui.WaitFor(recorder.StopAsync());
        Assert.Null(recorder.Error.Peek());
        Assert.False(File.Exists(_file));

        recorder.Start(_file, surface);
        Picture(ui, surface, 1);
        ui.Platform.Media!.VideoWriters[^1].Fail("The disk is full.");
        ui.WaitFor(recorder.StopAsync());
        Assert.Equal("The disk is full.", recorder.Error.Peek());
        Assert.False(File.Exists(_file));

        recorder.Start(_file, surface);
        ui.Frames();
        Picture(ui, surface, 2, width: 60);
        Assert.Contains("changed size", recorder.Error.Peek(), StringComparison.Ordinal);
        Assert.False(File.Exists(_file));
        Assert.Throws<ArgumentException>(() => recorder.Start("clip.mp4", surface));
    }

    [Fact]
    public void A_display_is_recorded_until_it_goes_with_its_red_and_blue_the_right_way_around()
    {
        VideoRecorder? recorder = null;
        using var ui = Launch(() => recorder = UseVideoRecorder());
        var display = new CaptureDisplay("main", ui.Platform.Options.MainScreen, 2, "main", IsMain: true);
        ui.Platform.ScreenCapture!.SetSource(display, Bitmap.Create(80, 60, 0, static (pixels, _) =>
        {
            for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (200, 100, 50, 255);
        }));
        ui.Platform.RunAsApp(() => recorder!.Start(_file, display));
        ui.Platform.RunUntil(() => ui.Platform.ScreenCapture.Recordings.Count == 1);
        _ = ui.Platform.ScreenCapture.TakeFrames();
        ui.Frames();
        Assert.True(recorder!.IsRecording);
        var writer = Assert.Single(ui.Platform.Media!.VideoWriters);
        // Turned around and written on the thread pool, which posts nothing.
        Assert.True(SpinWait.SpinUntil(() => writer.FramesWritten == 1, TimeSpan.FromSeconds(30)));
        Assert.Equal((50, 100, 200), (writer.Pictures[0].B, writer.Pictures[0].G, writer.Pictures[0].R));

        ui.Platform.ScreenCapture.Recordings[0].StopFromSystem(RecordingEndReason.SourceClosed);
        ui.Platform.RunUntil(() => recorder.State.Peek() == VideoRecorderState.Stopped);
        Assert.Null(recorder.Error.Peek());
        Assert.True(File.Exists(_file));
    }

    [Fact]
    public void A_block_that_goes_or_an_app_that_ends_leaves_a_whole_file()
    {
        VideoRecorder? recorder = null;
        var surface = new VideoSurface();
        var shown = new Signal<bool>(true);
        var ui = Launch(() => Show(() => shown.Value, () => recorder = UseVideoRecorder()));
        recorder!.Start(_file, surface);
        Picture(ui, surface, 1);
        shown.Value = false;
        ui.Frames();
        Assert.NotNull(ui.Platform.Media!.VideoWriters[0].Length);

        shown.Value = true;
        ui.Frames();
        recorder!.Start(_file, surface);
        ui.Frames();
        var writer = ui.Platform.Media.VideoWriters[1];
        Assert.Null(writer.Length);
        ui.Dispose();
        Assert.NotNull(writer.Length);
        Assert.True(File.Exists(_file));
    }

    [Fact]
    public void Red_and_blue_change_places_whatever_the_length()
    {
        var pixels = Enumerable.Range(0, 37 * 4).Select(i => (byte)i).ToArray();
        var swapped = (byte[])pixels.Clone();
        VideoRecorder.SwapRedAndBlue(swapped);
        for (var i = 0; i < pixels.Length; i += 4)
            Assert.Equal((pixels[i + 2], pixels[i + 1], pixels[i], pixels[i + 3]), (swapped[i], swapped[i + 1], swapped[i + 2], swapped[i + 3]));
    }
}
