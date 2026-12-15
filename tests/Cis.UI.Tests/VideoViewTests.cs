using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// A player's state as signals, a video view drawing its pictures (frame by frame only while it plays) or those a
/// surface is written from another thread, how it sizes and reads, and that a stream of pictures allocates nothing.
/// The platform's player is Headless's, whose made-up media fill each picture with a color of its index.
/// </summary>
public class VideoViewTests
{
    private static readonly Uri s_clip = new("https://example.com/clip.mp4");

    private static HeadlessOptions Options(TimeSpan? duration = null) => new()
    {
        MediaSources = new Dictionary<Uri, HeadlessMediaSource> { [s_clip] = new(duration ?? TimeSpan.FromSeconds(4), 160, 90, FrameRate: 30) },
    };

    private static Color PictureColor(long index)
    {
        var (r, g, b) = HeadlessMediaPlayer.PictureColor(index);
        return Color.FromRgb(r, g, b);
    }

    // The color of the view's pixel at (x, y) in the window, which is drawn at a scale of 1.
    private static Color PixelAt(UIHarness ui, int x, int y)
    {
        var i = ((y * ui.View.PixelWidth) + x) * 4;
        var p = ui.View.Pixels;
        return Color.FromRgba(p[i + 2], p[i + 1], p[i], p[i + 3]);
    }

    [Fact]
    public void A_player_made_in_a_block_opens_when_the_window_does_and_its_signals_follow_it()
    {
        MediaPlayer? player = null;
        var states = new List<MediaState>();
        using var ui = new UIHarness(Window("Video", size: new Size(200, 120), content: () =>
        {
            player = UseMediaPlayer(s_clip);
            Cis.Reactive.Reactive.Follow(() => player.State.Value, states.Add);
            VideoView(player: player, accessibilityLabel: "Clip");
        }), Options());
        ui.Frames();
        Assert.Equal(MediaState.Ready, player!.State.Peek());
        Assert.Equal(TimeSpan.FromSeconds(4), player.Duration.Peek());
        Assert.Equal((160, 90), player.VideoSize.Peek());
        Assert.Equal(s_clip, player.Source.Peek());
        Assert.Equal([MediaState.Loading, MediaState.Ready], states);

        player.Play();
        Assert.True(player.IsPlaying);
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1));
        Assert.Equal(TimeSpan.FromSeconds(1), player.Position.Peek());
        player.Pause();
        player.Seek(TimeSpan.FromSeconds(3));
        Assert.Equal(TimeSpan.FromSeconds(3), player.Position.Peek());
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1));
        Assert.Equal(MediaState.Paused, player.State.Peek());

        player.Play();
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(2));
        Assert.Equal(MediaState.Ended, player.State.Peek());
        Assert.Equal(TimeSpan.FromSeconds(4), player.Position.Peek());
    }

    [Fact]
    public void The_view_shows_the_picture_where_the_player_stands_and_asks_for_frames_only_while_it_plays()
    {
        MediaPlayer? player = null;
        VideoView? view = null;
        using var ui = new UIHarness(Window("Video", size: new Size(200, 120), content: () =>
        {
            player = UseMediaPlayer(s_clip);
            view = VideoView(player: player, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start);
        }), Options());
        ui.Frames();
        // Ready, the first picture is there before it plays, at its own size.
        Assert.Equal(new Rect(0, 0, 160, 90), view!.BoundsInWindow);
        Assert.Equal(PictureColor(0), PixelAt(ui, 150, 80));
        Assert.False(ui.View.IsFrameRequested);

        // Playing never settles: frames are produced one at a time.
        player!.Play();
        ui.Platform.RenderFrames();
        Assert.True(ui.View.IsFrameRequested, ui.Window.DescribeFrameRequests());
        // A frame a little over a picture later draws the next one, the view alone.
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1.01 / 30));
        ui.Platform.RenderFrames();
        Assert.Equal(PictureColor(1), PixelAt(ui, 150, 80));
        Assert.Equal(new Rect(0, 0, 160, 90), ui.View.LastDamage);
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1));
        ui.Platform.RenderFrames();
        Assert.Equal(PictureColor(31), PixelAt(ui, 150, 80));

        // Paused, it asks for nothing more; a seek brings the picture there.
        player.Pause();
        ui.Frames();
        Assert.False(ui.View.IsFrameRequested);
        player.Seek(TimeSpan.FromSeconds(2));
        ui.Frames();
        Assert.Equal(PictureColor(60), PixelAt(ui, 150, 80));
        Assert.False(ui.View.IsFrameRequested);

        // Closed, it shows nothing and takes no room.
        player.Close();
        ui.Frames();
        Assert.Equal(0, view.BoundsInWindow.Width);
    }

    [Fact]
    public void A_surface_written_from_another_thread_is_drawn_on_the_windows_and_a_new_size_lays_the_view_out_again()
    {
        var surface = new VideoSurface();
        VideoView? view = null;
        Label? below = null;
        using var ui = new UIHarness(Window("Camera", size: new Size(200, 160), content: () =>
            StackPanel(content: () =>
            {
                view = VideoView(source: surface, horizontalAlignment: Alignment.Start);
                below = Label("below", horizontalAlignment: Alignment.Start);
            })));
        ui.Frames();
        Assert.Equal(0, view!.BoundsInWindow.Height);

        static void Fill(Span<byte> pixels, (byte B, byte G, byte R) color)
        {
            for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (color.B, color.G, color.R, 255);
        }
        var writer = Task.Run(() => surface.Write(40, 30, ((byte)0, (byte)0, (byte)255), static (p, c) => Fill(p, c)), TestContext.Current.CancellationToken);
        ui.Platform.RunUntil(writer);
        // The surface tells its change on the writer's thread; the view takes it to the window's.
        ui.Platform.RunUntil(() => view.BoundsInWindow.Height > 0, frames: true);
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 40, 30), view.BoundsInWindow);
        Assert.Equal(Color.FromRgb(255, 0, 0), PixelAt(ui, 20, 15));
        Assert.Equal(30, below!.BoundsInWindow.Y);

        writer = Task.Run(() => surface.Write(40, 30, ((byte)255, (byte)0, (byte)0), static (p, c) => Fill(p, c)), TestContext.Current.CancellationToken);
        ui.Platform.RunUntil(writer);
        ui.Platform.RunUntil(() => PixelAt(ui, 20, 15) == Color.FromRgb(0, 0, 255), frames: true);
        Assert.Equal(new Rect(0, 0, 40, 30), ui.View.LastDamage);
    }

    [Fact]
    public void A_video_view_reads_as_an_image_named_by_its_label()
    {
        using var ui = new UIHarness(Window("Video", size: new Size(200, 120), content: () =>
        {
            var player = UseMediaPlayer(s_clip);
            VideoView(player: player, accessibilityLabel: "Product tour");
        }), Options());
        ui.Frames();
        var nodes = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(nodes);
        var node = Assert.Single(nodes);
        Assert.Equal(AccessibilityRole.Image, node.Role);
        Assert.Equal("Product tour", node.Label);
    }

    [Fact]
    public void Where_the_platform_plays_no_media_opening_fails_saying_so()
    {
        MediaPlayer? player = null;
        using var ui = new UIHarness(Window("Video", size: new Size(200, 120), content: () =>
        {
            player = UseMediaPlayer(s_clip, autoPlay: true);
            VideoView(player: player);
        }), new HeadlessOptions { HasMedia = false });
        ui.Frames();
        Assert.Equal(MediaState.Failed, player!.State.Peek());
        Assert.Equal("This platform plays no media.", player.Error.Peek());
        Assert.False(ui.View.IsFrameRequested);
    }

    [Fact]
    public void The_player_goes_with_its_block()
    {
        var shown = new Signal<bool>(true);
        MediaPlayer? player = null;
        using var ui = new UIHarness(Window("Video", size: new Size(200, 120), content: () =>
            Show(() => shown.Value, () =>
            {
                player = UseMediaPlayer(s_clip, autoPlay: true);
                VideoView(player: player);
            })), Options());
        ui.Platform.RenderFrames();
        Assert.Equal(MediaState.Playing, player!.State.Peek());
        var media = ui.Platform.Media!;
        Assert.Single(media.Players);
        shown.Value = false;
        ui.Frames();
        Assert.Empty(media.Players);
        Assert.False(ui.View.IsFrameRequested);
    }

    [Fact]
    public void The_four_stretches_draw_the_video_as_they_say()
    {
        var surface = new VideoSurface();
        // The quarters ImageTests draws: red, green, blue, white, a black pixel at each corner.
        surface.Write(48, 24, 0, static (pixels, _) =>
        {
            for (var y = 0; y < 24; y++)
            {
                for (var x = 0; x < 48; x++)
                {
                    var (r, g, b) = (x < 24, y < 12) switch
                    {
                        (true, true) => (255, 0, 0),
                        (false, true) => (0, 160, 0),
                        (true, false) => (0, 0, 255),
                        _ => (255, 255, 255),
                    };
                    if ((x == 0 || x == 47) && (y == 0 || y == 23)) (r, g, b) = (0, 0, 0);
                    var i = ((y * 48) + x) * 4;
                    (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)b, (byte)g, (byte)r, 255);
                }
            }
        });
        using var ui = new UIHarness(Window("Video", size: new Size(260, 80), content: () =>
            StackPanel(orientation: Orientation.Horizontal, spacing: 10, padding: 10, content: () =>
            {
                foreach (var stretch in new[] { Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill })
                {
                    VideoView(source: surface, stretch: stretch, width: 50, height: 50, background: Colors.Gray,
                        horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start);
                }
            })));
        ui.Frames();
        // Placed and sampled as an image is: the same pixels as ImageTests' bitmap give its baseline.
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "image-stretches");
    }

    [Fact]
    public void Playing_allocates_nothing_per_frame()
    {
        MediaPlayer? player = null;
        // Frames aren't checked against a full redraw: that check allocates.
        using var ui = new UIHarness(Window("Video", size: new Size(200, 120), content: () =>
        {
            player = UseMediaPlayer(s_clip);
            VideoView(player: player, width: 160);
        }), Options(TimeSpan.FromHours(1)), checkFrames: false);
        ui.Frames();
        player!.Play();
        void Frame()
        {
            ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1.0 / 30));
            ui.Platform.RenderFrames();
        }
        for (var i = 0; i < 120; i++) Frame();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 10; i++) Frame();
        }));
    }

    [Fact]
    public void A_player_plays_sound_alone_to_its_end_without_a_picture()
    {
        var sound = new Uri("https://example.com/memo.m4a");
        MediaPlayer? player = null;
        using var ui = new UIHarness(Window("Sound", size: new Size(200, 120), content: () =>
        {
            player = UseMediaPlayer(sound, autoPlay: true);
            VideoView(player: player, accessibilityLabel: "Memo");
        }), new HeadlessOptions
        {
            MediaSources = new Dictionary<Uri, HeadlessMediaSource> { [sound] = new(TimeSpan.FromSeconds(2), HasVideo: false) },
        });
        ui.Frames();
        Assert.Equal(MediaState.Playing, player!.State.Peek());
        Assert.Equal(TimeSpan.FromSeconds(2), player.Duration.Peek());
        Assert.Null(player.VideoSize.Peek());
        Assert.Null(player.Video.PictureSize);
        // Playing sound alone, the view has no pictures to bring in, so it asks for no frames (Frames() above settled).
        Assert.False(ui.Window.DescribeFrameRequests().Contains("VideoView", StringComparison.Ordinal));
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(2.5));
        ui.Frames();
        Assert.Equal(MediaState.Ended, player.State.Peek());
        Assert.Null(player.Video.PictureSize);
    }

    private static HeadlessOptions CameraAllowed() => new()
    {
        PermissionStatuses = new Dictionary<PermissionKind, PermissionStatus> { [PermissionKind.Camera] = PermissionStatus.Granted },
    };

    [Fact]
    public void A_camera_the_user_hasnt_allowed_doesnt_start_and_says_why()
    {
        CameraFeed? camera = null;
        using var ui = new UIHarness(Window("Camera", size: new Size(200, 120), content: () =>
        {
            camera = UseCamera(start: true);
            VideoView(source: camera.Video);
        }));
        ui.Frames();
        Assert.False(camera!.IsRunning.Peek());
        Assert.Contains("hasn't allowed the app the camera", camera.Error.Peek(), StringComparison.Ordinal);
        Assert.Empty(ui.Platform.Media!.CameraSessions);
        // Nothing asked the user.
        Assert.Empty(ui.Platform.Permissions!.Asking);
    }

    [Fact]
    public void A_camera_feed_shows_the_pictures_the_camera_takes_on_its_thread_until_it_stops()
    {
        CameraFeed? camera = null;
        VideoView? view = null;
        var shown = new Signal<bool>(true);
        using var ui = new UIHarness(Window("Camera", size: new Size(200, 120), content: () =>
            Show(() => shown.Value, () =>
            {
                camera = UseCamera();
                view = VideoView(source: camera.Video, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start);
            })), CameraAllowed());
        ui.Frames();
        Assert.False(camera!.IsRunning.Peek());
        Assert.Empty(ui.Platform.Media!.CameraSessions);

        camera.Start();
        Assert.True(camera.IsRunning.Peek());
        Assert.Null(camera.Error.Peek());
        Assert.Equal("Headless Camera", camera.Camera.Peek()?.Name);
        var session = Assert.Single(ui.Platform.Media.CameraSessions);

        var pixels = new byte[40 * 30 * 4];
        for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (255, 0, 0, 255);
        ui.Platform.RunUntil(Task.Run(() => session.Deliver(40, 30, pixels), TestContext.Current.CancellationToken));
        ui.Platform.RunUntil(() => view!.BoundsInWindow.Width > 0, frames: true);
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 40, 30), view!.BoundsInWindow);
        Assert.Equal(Color.FromRgb(0, 0, 255), PixelAt(ui, 20, 15));

        // The system stops it: the feed says why, and its picture goes.
        session.Fail("The camera was disconnected.");
        ui.Frames();
        Assert.False(camera.IsRunning.Peek());
        Assert.Equal("The camera was disconnected.", camera.Error.Peek());
        Assert.Equal(0, view.BoundsInWindow.Width);

        // Started again and stopped by the app: no error; then started and gone with its block.
        camera.Start();
        Assert.True(camera.IsRunning.Peek());
        camera.Stop();
        Assert.False(camera.IsRunning.Peek());
        Assert.Null(camera.Error.Peek());
        Assert.Empty(ui.Platform.Media.CameraSessions);
        camera.Start();
        Assert.Single(ui.Platform.Media.CameraSessions);
        shown.Value = false;
        ui.Frames();
        Assert.Empty(ui.Platform.Media.CameraSessions);
    }
}
