using Cis.Graphics;

namespace Cis.Platform.Headless.Tests;

/// <summary>
/// How <see cref="HeadlessOptions.CheckSceneLifetime"/> catches a handler that changes what a renderer may still be
/// drawing, as reusing a display list too early does.
/// </summary>
public class SceneLifetimeTests
{
    /// <summary>Draws one recorded list per frame filling the view, and releases the one it drew before.</summary>
    private sealed class RecyclingHandler(Recycler recycler, DrawingContext recorder) : IViewHandler
    {
        private readonly DrawingContext _composer = new();
        private DisplayList? _drawn;
        private VideoFrame? _frame;

        /// <summary>A surface whose newest picture it draws over the fill each frame, letting go of the one before.</summary>
        public VideoSurface? Video { get; set; }

        /// <summary>Whether to give the picture it lets go back to the surface at once: too early, as with lists.</summary>
        public bool ReturnPictureEarly { get; set; }

        /// <summary>Run while the frame is produced, after the picture before is let go: another thread writing meanwhile.</summary>
        public Action? WhileProducing { get; set; }

        public HeadlessView? View { get; set; }

        public Color Fill { get; set; } = Colors.Red;

        /// <summary>The lists drawn, each once.</summary>
        public HashSet<DisplayList> Lists { get; } = [];

        /// <summary>Whether to reuse what it releases in the same frame: too early, as the frame before may still be drawn.</summary>
        public bool ReuseEarly { get; set; }

        public Rect? OnFrame(Scene target, in FrameTiming timing)
        {
            recycler.NextFrame();
            var previous = _drawn;
            if (previous is not null)
            {
                recorder.Release(previous);
                if (ReuseEarly) recycler.NextFrame();
            }
            var size = View!.Metrics.Size;
            recorder.FillRectangle(new Rect(0, 0, size.Width, size.Height), Fill);
            if (Video?.Acquire() is { } frame)
            {
                if (_frame is not null) recorder.Release(_frame);
                if (ReturnPictureEarly) recycler.NextFrame();
                WhileProducing?.Invoke();
                _frame = frame;
                recorder.DrawVideoFrame(frame, new Rect(2, 2, 16, 6));
            }
            _drawn = recorder.FinishDisplayList();
            Lists.Add(_drawn);
            _composer.DrawDisplayList(_drawn);
            _composer.FinishScene(target, Colors.White);
            return null;
        }

        public void OnMetricsChanged(in ViewMetrics metrics)
        {
        }

        public void OnColorSchemeChanged(ColorScheme scheme)
        {
        }

        public void OnScrollBarStyleChanged(ScrollBarStyle style)
        {
        }

        public void OnReducesMotionChanged(bool reduces)
        {
        }

        public void OnContrastChanged(in ContrastPreference contrast)
        {
        }

        public void OnTextScaleChanged(float scale)
        {
        }

        public void OnPopupPlaced(Rect? bounds)
        {
        }

        public void OnPlacementChanged(in WindowPlacement placement)
        {
        }

        public WindowRegion HitTestWindow(Point position) => WindowRegion.Content;

        public void OnPointer(in PointerEvent e)
        {
        }

        public void OnScroll(in ScrollEvent e)
        {
        }

        public void OnGesture(in GestureEvent e)
        {
        }

        public DropEffects OnDrag(in DragEvent e) => DropEffects.None;

        public bool OnEditCommand(EditCommand command, bool perform) => false;

        public bool OnKey(in KeyEvent e) => false;

        public void OnFocusChanged(bool focused)
        {
        }

        public void OnVisibilityChanged(bool visible)
        {
        }

        public bool OnCloseRequested() => true;

        public void OnClosed()
        {
        }

        public IAccessibilityTree? Accessibility => null;
    }

    private static readonly Color[] s_fills = [Colors.Red, Colors.Blue, Colors.Green];

    private static RecyclingHandler Open(HeadlessPlatform platform, Recycler recycler, DrawingContext recorder)
    {
        var handler = new RecyclingHandler(recycler, recorder);
        handler.View = (HeadlessView)platform.CreateView(new ViewOptions { Title = "test", Size = new Size(20, 10) }, handler);
        return handler;
    }

    [Fact]
    public void Reusing_a_list_from_the_frame_after_it_was_released_passes_and_in_the_same_frame_fails()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { CheckSceneLifetime = true });
        var recycler = new Recycler();
        var handler = Open(platform, recycler, new DrawingContext(recycler));
        for (var i = 0; i < 6; i++)
        {
            handler.Fill = s_fills[i % 3];
            handler.View!.RequestFrame();
            platform.RenderFrames();
        }
        // Two lists take turns: each is drawn again from the frame after the one it was released in.
        Assert.Equal(2, handler.Lists.Count);

        handler.ReuseEarly = true;
        handler.Fill = Colors.Black;
        handler.View!.RequestFrame();
        var error = Assert.Throws<InvalidOperationException>(() => platform.RenderFrames());
        Assert.Contains("changed what the scene of frame 6", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_view_reusing_what_another_views_scenes_hold_fails()
    {
        // Two views wrongly sharing a recycler: each frees, as its frames start, what the other released, though the
        // other's render thread may still be drawing it.
        var platform = new HeadlessPlatform(new HeadlessOptions { CheckSceneLifetime = true });
        var recycler = new Recycler();
        var recorder = new DrawingContext(recycler);
        var first = Open(platform, recycler, recorder);
        var second = Open(platform, recycler, recorder);
        platform.RenderFrames();
        first.Fill = second.Fill = Colors.Blue;
        first.View!.RequestFrame();
        second.View!.RequestFrame();
        // The first view releases its first list; the second's next frame frees it and draws with it.
        var error = Assert.Throws<InvalidOperationException>(() => platform.RenderFrames());
        Assert.Contains("of view 'test' draws", error.Message, StringComparison.Ordinal);

        // Each view with its own recycler is fine.
        platform = new HeadlessPlatform(new HeadlessOptions { CheckSceneLifetime = true });
        var a = new Recycler();
        var b = new Recycler();
        first = Open(platform, a, new DrawingContext(a));
        second = Open(platform, b, new DrawingContext(b));
        for (var i = 0; i < 6; i++)
        {
            first.Fill = second.Fill = s_fills[i % 3];
            first.View!.RequestFrame();
            second.View!.RequestFrame();
            platform.RenderFrames();
        }
    }

    private static void WritePicture(VideoSurface surface, byte value) =>
        surface.Write(8, 3, value, static (pixels, v) =>
        {
            pixels.Fill(v);
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        });

    [Fact]
    public void A_video_picture_let_go_is_written_again_only_once_no_scene_of_any_view_may_hold_it()
    {
        // Two views draw one surface while pictures are written between (and several per) frames.
        var platform = new HeadlessPlatform(new HeadlessOptions { CheckSceneLifetime = true, CheckDamage = true });
        var surface = new VideoSurface();
        var a = new Recycler();
        var b = new Recycler();
        var first = Open(platform, a, new DrawingContext(a));
        var second = Open(platform, b, new DrawingContext(b));
        first.Video = second.Video = surface;
        byte value = 0;
        for (var i = 0; i < 12; i++)
        {
            for (var j = 0; j <= i % 3; j++) WritePicture(surface, value += 9);
            first.View!.RequestFrame();
            if (i % 2 == 0) second.View!.RequestFrame();
            platform.RenderFrames();
        }

        // A writer on another thread writing meanwhile is fine, until a picture let go goes back in the frame it was
        // replaced in: the writer then writes over what the scene before still draws.
        first.WhileProducing = () => WritePicture(surface, value += 9);
        first.View!.RequestFrame();
        platform.RenderFrames();
        first.ReturnPictureEarly = true;
        WritePicture(surface, value += 9);
        first.View!.RequestFrame();
        var error = Assert.Throws<InvalidOperationException>(() => platform.RenderFrames());
        Assert.Contains("changed what the scene of frame", error.Message, StringComparison.Ordinal);
    }
}
