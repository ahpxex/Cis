using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// Video: the gallery's clip played in the window with its controls, the same player shown at each stretch, and what
/// a player says when it can't play.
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

    /// <summary>
    /// The clip: three seconds of 320 × 180 H.264 without sound, drawn with Cis (Cis.Generators sample-video), copied
    /// beside the app's executable.
    /// </summary>
    public static Uri Clip { get; } = new(Path.Combine(AppContext.BaseDirectory, "sample.mp4"));

    public static void Build() =>
        Page(GalleryPage.Media, () =>
        {
            // One player for the page: it opens the clip when the window does (it already has), and goes with the page.
            var player = UseMediaPlayer(Clip, loop: true);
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
                        Label(() => Time(player.Position.Value), style: LabelStyle.Secondary);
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
            Keyboard(
                ("Tab", "Passes the video by, to its play button and position."),
                ("Space, Enter", "Play or pause, on the button."),
                ("Arrow keys", "Move the position, on the slider."));
            ScreenReader("A video reads as an image of its name, a camera's preview too; the button beside the clip reads as " +
                "Play or Pause, and the slider as the position, its value the time.");
        });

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
                        onClick: () => window.Dispatcher.Observe(AllowAsync(permissions, camera, problem)));
                });
            });
        });
    }

    /// <summary>
    /// Asks for the camera and starts it once allowed; refused before, opens System Settings. The system asks only an app
    /// run as its bundle, which says why it uses the camera: run otherwise, the page says so.
    /// </summary>
    private static async Task AllowAsync(PermissionCenter permissions, CameraFeed camera, Signal<string?> problem)
    {
        if (permissions.Status(PermissionKind.Camera) == PermissionStatus.Denied)
        {
            permissions.OpenSettings(PermissionKind.Camera);
            return;
        }
        try
        {
            if (await permissions.RequestAsync(PermissionKind.Camera) == PermissionStatus.Granted) camera.Start();
        }
        catch (InvalidOperationException e)
        {
            problem.Value = $"Couldn't ask for the camera. {e.Message}";
        }
    }

    /// <summary>A time as minutes and seconds: 0:03.</summary>
    private static string Time(TimeSpan time) => $"{(int)time.TotalMinutes}:{time.Seconds:00}";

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
