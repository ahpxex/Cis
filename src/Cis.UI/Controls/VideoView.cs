using Cis.Graphics;
using Cis.Platform;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// Shows video: a <see cref="MediaPlayer"/>'s (<see cref="Player"/>) or the pictures of a <see cref="VideoSurface"/>
/// something else writes, a camera's (<see cref="Source"/>), sized to its space by <see cref="Stretch"/>.
/// </summary>
/// <remarks>
/// <para>
/// Its own size is the video's, a pixel a logical unit, and it asks for that as an <see cref="Image"/> does for its
/// bitmap; before the first picture it has none, so give it a width (or a height) where the layout shouldn't move.
/// </para>
/// <para>
/// While its player plays video it asks for a frame after frame, as an animation does, and brings the player's picture
/// up to the one due as each starts; otherwise (paused, or playing sound alone) it asks for none, and draws again only when a picture is written (from any
/// thread: a camera's comes on its own) or the player brings one in (paused, after a seek). The picture it draws stays
/// as it is until the scenes drawing it are rendered, so a stream of pictures reuses a few buffers and allocates
/// nothing.
/// </para>
/// <para>To assistive technology it is an image, read as its <see cref="Element.AccessibilityLabel"/>.</para>
/// </remarks>
public sealed class VideoView : Element
{
    private readonly Action<VideoSurface> _surfaceChanged;
    private readonly Action _postedChange;
    private readonly Action _playerChanged;
    private readonly Action<Dispatcher> _opened;
    private MediaPlayer? _player;
    private VideoSurface? _source;
    private Stretch _stretch = Stretch.Uniform;
    // The surface whose changes it listens to: the one it shows, while it is in a window.
    private VideoSurface? _watched;
    // The picture its display list draws, held until a later frame lets it go.
    private VideoFrame? _shown;
    // The window's, known from when it opens: a picture written on another thread is drawn on it, even before the view
    // has drawn one.
    private Dispatcher? _dispatcher;
    // Whether a change on another thread was posted and not yet handled: one post at a time.
    private int _posted;
    private Size _measuredPixels;

    public VideoView()
    {
        _surfaceChanged = SurfaceChanged;
        _postedChange = PostedChange;
        _playerChanged = PlayerChanged;
        _opened = dispatcher => _dispatcher = dispatcher;
    }

    /// <summary>The player whose video it shows, or null; when set, <see cref="Source"/> isn't shown.</summary>
    public MediaPlayer? Player
    {
        get => _player;
        set
        {
            if (ReferenceEquals(_player, value)) return;
            if (Window is not null && _player is { } previous) previous.Changed -= _playerChanged;
            _player = value;
            if (Window is not null && value is not null) value.Changed += _playerChanged;
            Shown();
        }
    }

    /// <summary>A surface written elsewhere (a camera's) whose pictures it shows while it has no <see cref="Player"/>.</summary>
    public VideoSurface? Source
    {
        get => _source;
        set
        {
            if (ReferenceEquals(_source, value)) return;
            _source = value;
            Shown();
        }
    }

    /// <summary>How the video is sized to the view's space; <see cref="Stretch.Uniform"/> unless set.</summary>
    public Stretch Stretch
    {
        get => _stretch;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "Not a kind of stretch.");
            if (_stretch == value) return;
            _stretch = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>The surface it shows: the player's, else <see cref="Source"/>.</summary>
    internal VideoSurface? Surface => _player?.Video ?? _source;

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Image;

    private protected override bool SizeDependsOnChildren => false;

    protected override void OnAttached()
    {
        base.OnAttached();
        Window!.WhenOpened(_opened);
        _player?.Changed += _playerChanged;
        Shown();
    }

    protected override void OnDetached()
    {
        base.OnDetached();
        _player?.Changed -= _playerChanged;
        Watch(null);
        // The last scenes of its window may still draw the picture: it is left to the garbage collector rather than
        // given back to be written again (see VideoSurface).
        _shown = null;
        IsAnimating = false;
    }

    protected override Size MeasureOverride(Size available)
    {
        _measuredPixels = PictureSize();
        return StretchPlacement.Measure(_measuredPixels, available, _stretch, !float.IsNaN(Width), !float.IsNaN(Height));
    }

    protected override void OnRender(DrawingContext context)
    {
        var previous = _shown;
        _shown = Surface?.Acquire();
        // The picture drawn before is let go into the window's recycler: it goes back to its surface once no scene
        // drawing it can be rendered any more.
        if (previous is not null) context.Release(previous);
        if (_shown is not { } frame) return;
        if (_measuredPixels != new Size(frame.Width, frame.Height)) InvalidateMeasure();
        var content = ContentBounds;
        if (content.IsEmpty) return;
        var pixels = new Size(frame.Width, frame.Height);
        if (StretchPlacement.Place(pixels, pixels, content, _stretch) is var (destination, source)) context.DrawVideoFrame(frame, destination, source);
    }

    protected override void OnAnimationFrame(in FrameTiming timing)
    {
        // Brought up to the picture due; the surface tells of a new one, on this thread, and the view draws it.
        _player?.UpdateVideo();
    }

    // The player or surface shown changed, or the view joined a window: listen to the surface shown, and animate
    // while the player plays video (sound alone has no pictures to bring in; its size is known once it is ready, and
    // the player tells when it changes).
    private void Shown()
    {
        Watch(Window is null ? null : Surface);
        IsAnimating = Window is not null && _player is { } player && player.State.Peek() == MediaState.Playing && player.VideoSize.Peek() is not null;
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void Watch(VideoSurface? surface)
    {
        if (ReferenceEquals(_watched, surface)) return;
        _watched?.Changed -= _surfaceChanged;
        _watched = surface;
        surface?.Changed += _surfaceChanged;
    }

    private void PlayerChanged() => Shown();

    // A picture was written or the surface cleared, on any thread: drawn again on the window's.
    private void SurfaceChanged(VideoSurface surface)
    {
        if (_dispatcher is not { } dispatcher) return;
        if (dispatcher.CheckAccess())
        {
            Redraw();
            return;
        }
        if (Interlocked.Exchange(ref _posted, 1) == 0) dispatcher.Post(_postedChange);
    }

    private void PostedChange()
    {
        Volatile.Write(ref _posted, 0);
        if (Window is not null) Redraw();
    }

    private void Redraw()
    {
        InvalidateVisual();
        if (PictureSize() != _measuredPixels) InvalidateMeasure();
    }

    private Size PictureSize()
    {
        var size = Surface?.PictureSize ?? _player?.VideoSize.Peek();
        return size is var (width, height) ? new Size(width, height) : Size.Zero;
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Showing", _player is { } player ? $"a player, {player.State.Peek()}" : _source is not null ? "a surface" : "nothing");
        details.Add("Picture", PictureSize() is { Width: > 0 } size ? $"{size.Width}×{size.Height} pixels" : "none");
        details.Add("Stretch", Stretch.ToString());
    }
}
