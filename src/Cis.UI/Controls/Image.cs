using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>How an <see cref="Image"/> sizes its bitmap to the space it has.</summary>
public enum Stretch
{
    /// <summary>At its own size, centered; what runs past the image's bounds is cut.</summary>
    None,

    /// <summary>Stretched to fill the space, its proportions not kept.</summary>
    Fill,

    /// <summary>As large as fits whole, its proportions kept, centered; the space it leaves shows the background.</summary>
    Uniform,

    /// <summary>As small as fills the space, its proportions kept, centered; what runs past is cut (a cover's tile).</summary>
    UniformToFill,
}

/// <summary>Whether an animated picture an <see cref="Image"/> shows moves.</summary>
public enum ImagePlayback
{
    /// <summary>
    /// It plays, unless the user asks for less motion (<see cref="Window.ReducesMotion"/>): then its first frame shows,
    /// or the one shown when they asked.
    /// </summary>
    Automatic,

    /// <summary>It plays, whatever the user asked for in general: for a picture they started themselves.</summary>
    Playing,

    /// <summary>It stays at the frame shown, the first if it hasn't played.</summary>
    Paused,
}

/// <summary>
/// Shows a picture, sized to its space by <see cref="Stretch"/>: a bitmap, an animated one, which plays, or an SVG,
/// drawn sharp at any size (<see cref="ImageDecoder.DecodeImage"/> gives whichever a file is).
/// </summary>
/// <remarks>
/// <para>
/// Its own size is the picture's (a bitmap's is its pixels over <see cref="Density"/>), in logical units. It asks for
/// that, shrunk to fit its space with the proportions kept (at its own size only cut, with <see cref="Stretch.None"/>);
/// given a width or height of its own, it asks for the picture's proportions at that scale. A slot larger than what it
/// asked for (it is stretched, or given both sides) has the picture fitted to it by <see cref="Stretch"/>. Without a
/// picture it draws only its background.
/// </para>
/// <para>
/// A bitmap is drawn as it is, sampled bilinearly: one drawn at less than about half its pixels aliases. Decode and
/// shrink a large image to the device pixels it is shown at (<see cref="BitmapScaler"/>) off the UI thread, and give
/// the image that, with the <see cref="Density"/> it was made for; that also keeps a smaller bitmap alive.
/// </para>
/// <para>
/// An animated picture plays from its first frame while it is drawn at least partly in view, each frame for its time
/// and as many times as the file says, then rests on its last; hidden or scrolled away it waits, and starts over in
/// another window. Its window produces a frame only when the picture's next is due, which another thread decodes
/// meanwhile, and playing allocates nothing. A frame found damaged ends it at the one before.
/// </para>
/// <para>
/// To assistive technology it is an image, read as its <see cref="Element.AccessibilityLabel"/>; without one, an SVG
/// is read as its title.
/// </para>
/// </remarks>
public sealed class Image : Element
{
    private DrawableImage? _source;
    private Stretch _stretch = Stretch.Uniform;
    private float _density = 1;
    private ImagePlayback _playback;
    // Plays an animated source, from when it is first drawn in a window until it leaves it.
    private ImagePlayer? _player;
    // The animated source's frame its display list draws (null: the first frame's bitmap, or no animation), held until
    // a later one takes its place.
    private VideoFrame? _drawn;

    /// <summary>The picture shown, or null for none: a <see cref="Bitmap"/>, <see cref="AnimatedBitmap"/> or <see cref="SvgImage"/>.</summary>
    public DrawableImage? Source
    {
        get => _source;
        set
        {
            if (ReferenceEquals(_source, value)) return;
            var sizeChanged = NaturalSize(_source) != NaturalSize(value);
            var labelChanged = TitleOf(_source) != TitleOf(value);
            _source = value;
            _player = null;
            MovesAtTimes = false;
            if (sizeChanged) InvalidateMeasure();
            InvalidateVisual();
            if (labelChanged) NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }
    }

    /// <summary>How the picture is sized to the image's space; <see cref="Stretch.Uniform"/> unless set.</summary>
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

    /// <summary>
    /// How many of a bitmap's pixels make a logical unit: 1 (the default) shows a pixel per unit, 2 is for a bitmap
    /// made for a display with two device pixels per unit, as a copy shrunk to the device size is. An SVG has no
    /// pixels: its size is what it says.
    /// </summary>
    public float Density
    {
        get => _density;
        set
        {
            if (!(value > 0 && float.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(value), value, "A density is positive and finite.");
            if (_density == value) return;
            _density = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>
    /// Whether an animated picture moves; <see cref="ImagePlayback.Automatic"/> unless set. One that played as often as
    /// its file says plays again from the start when this is set to playing after having been paused.
    /// </summary>
    public ImagePlayback Playback
    {
        get => _playback;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "Not a kind of playback.");
            if (_playback == value) return;
            if (_playback == ImagePlayback.Paused && _player is { HasEnded: true }) _player = null;
            _playback = value;
            InvalidateVisual();
        }
    }

    /// <summary>The index of the animated picture's frame shown, for tests and tools; 0 for the first, and for a picture that doesn't move.</summary>
    internal int FrameIndex => _player?.Index ?? 0;

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Image;

    protected internal override string? DefaultAccessibilityLabel => TitleOf(_source);

    private protected override bool SizeDependsOnChildren => false;

    protected override void OnDetached()
    {
        base.OnDetached();
        MovesAtTimes = false;
        // The last scenes of its window may still draw the frame: it is left to the garbage collector rather than given
        // back to be written again (see VideoSurface).
        _player = null;
        _drawn = null;
    }

    protected override Size MeasureOverride(Size available) =>
        StretchPlacement.Measure(NaturalSize(_source), available, _stretch, !float.IsNaN(Width), !float.IsNaN(Height));

    protected override void OnRender(DrawingContext context)
    {
        var previous = _drawn;
        _drawn = null;
        if (_source is AnimatedBitmap animated && Window is { } window)
        {
            _player ??= new ImagePlayer(this, animated);
            // The setting is tracked: when it changes, the image is drawn again and plays or stops.
            var plays = Plays(window.ReducesMotion);
            MovesAtTimes = plays && !_player.HasEnded;
            if (!plays) _player.Pause();
            _drawn = _player.Frame;
        }
        // Let go into the window's recycler: it goes back to its surface once no scene drawing it can be rendered.
        if (previous is not null && !ReferenceEquals(previous, _drawn)) context.Release(previous);
        if (_source is not { } image) return;
        var content = ContentBounds;
        if (content.IsEmpty || Placement(image, content) is not var (destination, source)) return;
        switch (image)
        {
            case Bitmap bitmap:
                context.DrawBitmap(bitmap, destination, source);
                break;
            case AnimatedBitmap when _drawn is { } frame:
                context.DrawVideoFrame(frame, destination, source);
                break;
            case AnimatedBitmap still:
                context.DrawBitmap(still.FirstFrame, destination, source);
                break;
            case SvgImage svg:
                DrawShapes(context, svg, destination, source, Window?.Scale ?? 1);
                break;
            default:
                break;
        }
    }

    /// <summary>Draws the part of <paramref name="svg"/> its placement gives, its edges on device pixels as a bitmap's would be.</summary>
    private static void DrawShapes(DrawingContext context, SvgImage svg, Rect destination, Rect source, float scale)
    {
        var size = svg.NaturalSize;
        var (perX, perY) = (destination.Width / source.Width, destination.Height / source.Height);
        var left = destination.X - (source.X * perX);
        var top = destination.Y - (source.Y * perY);
        var whole = Rect.FromLTRB(Snap(left), Snap(top), Snap(left + (size.Width * perX)), Snap(top + (size.Height * perY)));
        if (whole.IsEmpty) return;
        var cut = source != new Rect(0, 0, size.Width, size.Height);
        if (cut) context.PushClip(destination);
        svg.Draw(context, whole, scale);
        if (cut) context.PopClip();

        float Snap(float edge) => MathF.Round(edge * scale) / scale;
    }

    private bool Plays(bool reducesMotion) =>
        _playback == ImagePlayback.Playing || (_playback == ImagePlayback.Automatic && !reducesMotion);

    internal override TimeSpan? NextMoveAt(TimeSpan frameTime) => _player?.NextMoveAt(frameTime);

    protected override void OnAnimationFrame(in FrameTiming timing)
    {
        // A frame brought up and not drawn yet is drawn first.
        if (_player is not { } player || !ReferenceEquals(player.Frame, _drawn)) return;
        // Stopped since it was drawn: this frame draws it at rest, not moved on once more.
        if (!Plays(Window!.ReducesMotionNow)) return;
        if (player.MoveOn(timing.TargetTime)) InvalidateVisual();
    }

    /// <summary>Where the picture is drawn in <paramref name="content"/>, and which part of it (in its own size's units); null if none show.</summary>
    internal (Rect Destination, Rect Source)? Placement(DrawableImage image, Rect content) =>
        StretchPlacement.Place(NaturalSize(image), image.NaturalSize, content, _stretch);

    private Size NaturalSize(DrawableImage? image) => image switch
    {
        null => Size.Zero,
        SvgImage => image.NaturalSize,
        _ => new Size(image.NaturalSize.Width / _density, image.NaturalSize.Height / _density),
    };

    private static string? TitleOf(DrawableImage? image) => (image as SvgImage)?.Title;

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Source", _source switch
        {
            Bitmap bitmap => $"{bitmap.Width}×{bitmap.Height} pixels",
            AnimatedBitmap animated => $"{animated.Width}×{animated.Height} pixels, frame {FrameIndex + 1} of {animated.FrameCount}",
            SvgImage svg => $"an SVG of {ElementDetails.Number(svg.NaturalSize.Width)}×{ElementDetails.Number(svg.NaturalSize.Height)}",
            _ => "none",
        });
        details.Add("Stretch", Stretch.ToString());
        details.Add("Density", ElementDetails.Number(Density));
        if (_source is AnimatedBitmap) details.Add("Playback", _player is { HasEnded: true } ? "ended" : Playback.ToString());
    }
}
