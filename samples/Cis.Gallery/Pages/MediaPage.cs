using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// Video: the gallery's clip played in the window with its controls and the system's, the same player shown at each
/// stretch, what a player says when it can't play, the camera's preview, the microphone recorded and played back, and
/// the clip recorded into a video.
/// </summary>
public static class MediaPage
{
    /// <summary>The name of the clip's view, which the scripted runs find it by.</summary>
    public const string VideoName = "Sample clip";

    /// <summary>The name of the button that plays and pauses the clip, which the scripted runs find it by.</summary>
    public const string PlayName = "Play or pause";

    /// <summary>The name of the slider that shows where the clip is and seeks it, which the scripted runs find it by.</summary>
    public const string PositionName = "Position";

    /// <summary>The name of the camera's preview.</summary>
    public const string CameraName = "Camera preview";

    /// <summary>The name of the microphone's level meter.</summary>
    public const string LevelName = "Microphone level";

    private static readonly VectorIcon s_play = new(IconPart.Fill("M5 3 L13 8 L5 13 Z"));
    private static readonly VectorIcon s_pause = new(IconPart.Fill("M4 3 H7 V13 H4 Z M9 3 H12 V13 H9 Z"));

    /// <summary>
    /// The clip: three seconds of 320 × 180 H.264 without sound, drawn with Cis (Cis.Generators sample-video), copied
    /// beside the app's executable.
    /// </summary>
    public static Uri Clip { get; } = new(Path.Combine(AppContext.BaseDirectory, "sample.mp4"));

    /// <summary>The name of the switch that shows the clip in the system's media controls.</summary>
    public const string SystemControlsName = "Show in the system's media controls";

    public static void Build() =>
        Page(GalleryPage.Media, () =>
        {
            // One player for the page: it opens the clip when the window does (it already has), and goes with the page.
            var player = UseMediaPlayer(Clip, loop: true);
            ThumbnailControls(player);
            Example("Playing", () =>
            {
                Note("A VideoView draws the player's pictures into the window, frame by frame while it plays; paused, it asks for no frames.");
                // As wide as the clip, narrower in a narrow window, the picture fitted to the box.
                StackPanel(spacing: 10, maxWidth: 320, horizontalAlignment: Alignment.Start, content: () =>
                {
                    Box(height: 180, cornerRadius: 8, clipToBounds: true, background: Themed(t => t.ControlFill), content: () =>
                        VideoView(player: player, accessibilityLabel: VideoName));
                    Flex(spacing: 12, alignItems: Alignment.Center, content: () =>
                    {
                        Button(() => player.IsPlaying ? "Pause" : "Play", onClick: () =>
                        {
                            if (player.IsPlaying) player.Pause();
                            else player.Play();
                        }, enabled: Bind(() => player.State.Value is not (MediaState.Loading or MediaState.Failed or MediaState.Idle)),
                            width: 72, accessibilityLabel: PlayName);
                        Slider(new Binding<double>(() => player.Position.Value.TotalSeconds, seconds => player.Seek(TimeSpan.FromSeconds(seconds))),
                            maximum: Bind(() => player.Duration.Value?.TotalSeconds ?? 1), valueText: seconds => Time(TimeSpan.FromSeconds(seconds)),
                            enabled: Bind(() => player.Duration.Value is not null), grow: 1, accessibilityLabel: PositionName);
                        Label((TextBuilder text) => Time(text, player.Position.Value), style: LabelStyle.Secondary);
                    });
                    Note(() => player.State.Value switch
                    {
                        MediaState.Loading => "Loading…",
                        MediaState.Failed => player.Error.Value ?? "It can't play.",
                        _ when player.VideoSize.Value is var (width, height) && player.Duration.Value is { } duration =>
                            $"{width} × {height} pixels, {Time(duration)}, {Describe(player.State.Value)}.",
                        var state => $"{Describe(state)}.",
                    });
                });
            });
            Example("With the system", () => WithTheSystem(player));
            Example("Stretching", () =>
            {
                Note("The same player in square boxes, which a wide picture has to be fitted to: each view brings in the pictures it shows.");
                Variants(() =>
                {
                    foreach (var (stretch, caption) in new[]
                    {
                        (Stretch.Uniform, "Uniform: all of it, as large as fits"),
                        (Stretch.UniformToFill, "Uniform to fill: the box covered, cut"),
                        (Stretch.Fill, "Fill: the box's shape, distorted"),
                        (Stretch.None, "None: its own size, cut"),
                    })
                    {
                        Variant(caption, () =>
                            Box(width: 100, height: 100, cornerRadius: 6, clipToBounds: true, background: Themed(t => t.ControlFill), content: () =>
                                VideoView(player: player, stretch: stretch, accessibilityLabel: $"{VideoName}, {caption}")));
                    }
                });
            });
            Example("Can't play", () =>
            {
                // A file that isn't there: the player fails, saying why.
                var missing = UseMediaPlayer(new Uri(Path.Combine(AppContext.BaseDirectory, "missing.mp4")));
                StackPanel(spacing: 8, horizontalAlignment: Alignment.Start, content: () =>
                {
                    Box(width: 160, height: 90, cornerRadius: 6, clipToBounds: true, horizontalAlignment: Alignment.Start, background: Themed(t => t.ControlFill), content: () =>
                        VideoView(player: missing, accessibilityLabel: "A missing clip"));
                    Note(() => missing.State.Value == MediaState.Failed ? $"Failed: {missing.Error.Value}" : "Loading…");
                });
            });
            Example("Camera", Camera);
            Example("Recording", Recording);
            Example("Recording a video", () => VideoRecording(player));
            Keyboard(
                ("Tab", "Passes the video by, to its play button and position."),
                ("Space, Enter", "Play or pause, on the button."),
                ("Arrow keys", "Move the position, on the slider."));
            ScreenReader("A video reads as an image of its name, a camera's preview too; the button beside the clip reads as " +
                "Play or Pause, and the slider as the position, its value the time; the microphone's meter reads as a progress bar.");
        });

    /// <summary>
    /// Play or Pause under the preview Windows shows of the window from the taskbar, following the clip; nothing where
    /// windows have no such buttons. Taken away as the page goes.
    /// </summary>
    private static void ThumbnailControls(MediaPlayer player)
    {
        var window = UseWindow();
        Reactive.Reactive.Follow(() => player.IsPlaying, playing => window.ThumbnailButtons =
            [playing ? new ThumbnailButton(s_pause, "Pause", player.Pause) : new ThumbnailButton(s_play, "Play", player.Play)]);
        OnCleanup(() => window.ThumbnailButtons = []);
    }

    /// <summary>
    /// What the system does with a player: its media controls and the keyboard's media keys play, pause and seek it while the
    /// switch is on (off at first, so the gallery doesn't take the keys from the user's music), and its sound goes to the
    /// device chosen.
    /// </summary>
    private static void WithTheSystem(MediaPlayer player)
    {
        var window = UseWindow();
        var shown = new Signal<bool>(false);
        IDisposable? following = null;
        OnCleanup(() => following?.Dispose());
        var device = new Signal<AudioOutputDevice?>(null);
        Note("The clip in Control Center, the media overlay or the desktop's player, where the user plays, pauses and seeks it, as with the keyboard's media keys.");
        CheckBox(shown, text: SystemControlsName, style: CheckBoxStyle.Switch, horizontalAlignment: Alignment.Start,
            enabled: Bind(() => window.Application is { NowPlaying.IsSupported: true }));
        Reactive.Reactive.Follow(() => shown.Value, on =>
        {
            following?.Dispose();
            following = on ? window.Application!.NowPlaying.Follow(player, static () => new NowPlayingInfo { Title = VideoName, Artist = "Cis Gallery" }) : null;
        });
        SoundPage.Outputs(window, device, () => player.AudioOutput = device.Peek());
    }

    /// <summary>
    /// The clip as it plays written into a file of its own, and that file played: the same recorder takes a camera's pictures
    /// or a display's. Only while the user asks.
    /// </summary>
    private static void VideoRecording(MediaPlayer player)
    {
        var window = UseWindow();
        var recorder = UseVideoRecorder();
        var playback = UseMediaPlayer(loop: true);
        // The video's, removed with the page once it is no longer written.
        var folder = new RunFolder();
        var problem = new Signal<string?>(null);
        var gone = false;
        OnCleanup(() =>
        {
            gone = true;
            window.Dispatcher.Observe(RemoveAsync());
        });
        StackPanel(spacing: 10, maxWidth: 320, horizontalAlignment: Alignment.Start, content: () =>
        {
            Note("A VideoRecorder writes a player's, a camera's or a display's pictures into an .mp4 file, with the microphone's sound if asked; here the clip above, playing, without sound.");
            Flex(spacing: 12, alignItems: Alignment.Center, content: () =>
            {
                Button(() => recorder.State.Value is VideoRecorderState.Stopped or VideoRecorderState.Finishing ? "Record the Clip" : "Finish", onClick: () =>
                {
                    if (recorder.State.Peek() == VideoRecorderState.Stopped)
                    {
                        playback.Close();
                        if (!TryFile(folder, "clip.mp4", problem, out var file)) return;
                        recorder.Start(file, player.Video);
                        player.Play();
                        return;
                    }
                    player.Pause();
                    window.Dispatcher.Observe(FinishAsync());
                }, enabled: Bind(() => recorder.State.Value != VideoRecorderState.Finishing && player.VideoSize.Value is not null));
                Label((TextBuilder text) => Time(text, recorder.Duration.Value), style: LabelStyle.Secondary);
            });
            Note(() => problem.Value ?? recorder.Error.Value ?? recorder.State.Value switch
            {
                VideoRecorderState.Starting => "Waiting for a picture…",
                VideoRecorderState.Recording => "Recording the clip…",
                VideoRecorderState.Finishing => "Finishing the file…",
                _ when playback.State.Value == MediaState.Failed => $"It can't play: {playback.Error.Value}",
                _ when recorder.Path.Value is not null => $"Recorded {Time(recorder.Duration.Value)} of the clip.",
                _ => "No video recorded yet.",
            });
            Show(() => playback.VideoSize.Value is not null, () =>
                Box(height: 180, cornerRadius: 8, clipToBounds: true, background: Themed(t => t.ControlFill), content: () =>
                    VideoView(player: playback, accessibilityLabel: "Recorded clip")));
        });

        async Task FinishAsync()
        {
            await recorder.StopAsync();
            if (gone || recorder.Error.Peek() is not null || recorder.Path.Peek() is not { } file) return;
            playback.Open(new Uri(file));
            playback.Play();
        }

        async Task RemoveAsync()
        {
            await recorder.StopAsync();
            folder.Delete();
        }
    }

    /// <summary>The path to record into, in <paramref name="folder"/>; false, <paramref name="problem"/> saying why, where there can't be one.</summary>
    private static bool TryFile(RunFolder folder, string name, Signal<string?> problem, out string file)
    {
        problem.Value = null;
        file = "";
        try
        {
            file = folder.File(name);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem.Value = $"There is nowhere to record into: {e.Message}";
            return false;
        }
    }

    /// <summary>
    /// The camera's preview, only while the user asks for it, so the camera never comes on by itself (the scripted runs
    /// never turn it on); a camera the user hasn't allowed doesn't start, and a button asks them (or, refused, opens
    /// System Settings, where only they can allow it).
    /// </summary>
    private static void Camera()
    {
        var window = UseWindow();
        var showing = new Signal<bool>(false);
        StackPanel(spacing: 10, maxWidth: 320, horizontalAlignment: Alignment.Start, content: () =>
        {
            Note("A CameraFeed writes the camera's pictures from the system's capture thread; a VideoView shows them as they come.");
            ToggleButton(showing, text: Bind(() => showing.Value ? "Hide the Camera" : "Show the Camera"), horizontalAlignment: Alignment.Start);
            Show(() => showing.Value, () =>
            {
                var camera = UseCamera(start: true);
                // Why asking failed, where it can't ask (the gallery isn't run as its app, which says why it uses the camera).
                var problem = new Signal<string?>(null);
                Box(height: 180, cornerRadius: 8, clipToBounds: true, background: Themed(t => t.ControlFill), content: () =>
                    VideoView(source: camera.Video, accessibilityLabel: CameraName));
                Note(() => problem.Value ?? (camera.Camera.Value is { } device ? $"From the {device.Name}." : camera.Error.Value ?? "Starting…"));
                Show(() => !camera.IsRunning.Value && window.Application is not null, () =>
                {
                    var permissions = window.Application!.Permissions;
                    Button(Bind(() => permissions.Status(PermissionKind.Camera) == PermissionStatus.Denied ? "Open System Settings…" : "Allow the Camera…"),
                        horizontalAlignment: Alignment.Start,
                        visible: Bind(() => permissions.Status(PermissionKind.Camera) is PermissionStatus.NotDetermined or PermissionStatus.Denied),
                        onClick: () => window.Dispatcher.Observe(AllowAsync(permissions, PermissionKind.Camera, "the camera", () => camera.Start(), problem)));
                });
            });
        });
    }

    /// <summary>
    /// The microphone recorded into a file only while the user asks (the scripted runs never record), its level on a
    /// meter, then played back: a recording is sound alone, which the same player plays without a picture. A
    /// microphone the user hasn't allowed doesn't record, and a button asks them, as the camera's does.
    /// </summary>
    private static void Recording()
    {
        var window = UseWindow();
        var recorder = UseAudioRecorder();
        var playback = UseMediaPlayer();
        // The recording's, removed with the page.
        var folder = new RunFolder();
        OnCleanup(folder.Delete);
        var problem = new Signal<string?>(null);
        StackPanel(spacing: 10, maxWidth: 320, horizontalAlignment: Alignment.Start, content: () =>
        {
            Note("An AudioRecorder records the microphone into an .m4a file, its level and length as signals; a MediaPlayer plays it back, sound alone.");
            Flex(spacing: 8, alignItems: Alignment.Center, wrap: true, content: () =>
            {
                Button(() => recorder.State.Value == RecorderState.Stopped ? "Record" : "Stop", onClick: () =>
                {
                    if (recorder.State.Peek() != RecorderState.Stopped)
                    {
                        recorder.Stop();
                        return;
                    }
                    playback.Close();
                    Record();
                });
                Button(() => recorder.State.Value == RecorderState.Paused ? "Resume" : "Pause", onClick: () =>
                {
                    if (recorder.State.Peek() == RecorderState.Paused) recorder.Resume();
                    else recorder.Pause();
                }, enabled: Bind(() => recorder.State.Value != RecorderState.Stopped));
                Button(() => playback.IsPlaying ? "Stop Playing" : "Play the Recording", onClick: () =>
                {
                    if (playback.IsPlaying)
                    {
                        playback.Pause();
                        playback.Seek(TimeSpan.Zero);
                        return;
                    }
                    if (playback.Source.Peek() is null && recorder.Path.Peek() is { } file) playback.Open(new Uri(file));
                    playback.Play();
                }, enabled: Bind(() => recorder.State.Value == RecorderState.Stopped && recorder.Path.Value is not null && recorder.Error.Value is null));
            });
            Flex(spacing: 12, alignItems: Alignment.Center, content: () =>
            {
                // The average level from -60 dB (silence, as a meter shows it) to 0 (the loudest).
                ProgressBar(Bind(() => Math.Clamp((recorder.Level.Value.Average + 60) / 60.0, 0, 1)), grow: 1, accessibilityLabel: LevelName);
                Label((TextBuilder text) => Time(text, recorder.Duration.Value), style: LabelStyle.Secondary);
            });
            Note(() => problem.Value ?? recorder.Error.Value ?? recorder.State.Value switch
            {
                RecorderState.Recording => "Recording…",
                RecorderState.Paused => "Paused.",
                _ when playback.State.Value == MediaState.Failed => $"It can't play: {playback.Error.Value}",
                _ when recorder.Path.Value is not null => $"Recorded {Time(recorder.Duration.Value)}.",
                _ => "Nothing recorded yet.",
            });
            Show(() => recorder.Error.Value is not null && window.Application is not null, () =>
            {
                var permissions = window.Application!.Permissions;
                Button(Bind(() => permissions.Status(PermissionKind.Microphone) == PermissionStatus.Denied ? "Open System Settings…" : "Allow the Microphone…"),
                    horizontalAlignment: Alignment.Start,
                    visible: Bind(() => permissions.Status(PermissionKind.Microphone) is PermissionStatus.NotDetermined or PermissionStatus.Denied),
                    onClick: () => window.Dispatcher.Observe(AllowAsync(permissions, PermissionKind.Microphone, "the microphone", Record, problem)));
            });
        });

        void Record()
        {
            if (TryFile(folder, "sound.m4a", problem, out var file)) recorder.Start(file);
        }
    }

    /// <summary>A time as minutes and seconds: 0:03.</summary>
    private static string Time(TimeSpan time) => $"{(int)time.TotalMinutes}:{time.Seconds:00}";

    /// <summary>A time as minutes and seconds written into a label's text, which a position or length changing many times a second does without allocating.</summary>
    private static void Time(TextBuilder text, TimeSpan time) => text.Append($"{(int)time.TotalMinutes}:{time.Seconds:00}");

    private static string Describe(MediaState state) => state switch
    {
        MediaState.Playing => "playing",
        MediaState.Paused => "paused",
        MediaState.Ended => "ended",
        MediaState.Ready => "ready",
        MediaState.Loading => "loading",
        MediaState.Failed => "failed",
        _ => "nothing open",
    };
}
