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

/// <summary>Shows a bitmap, sized to its space by <see cref="Stretch"/>.</summary>
/// <remarks>
/// <para>
/// Its own size is the bitmap's pixels over <see cref="Density"/>, in logical units. It asks for that, shrunk to fit
/// its space with the proportions kept (at its own size only cut, with <see cref="Stretch.None"/>); given a width or
/// height of its own, it asks for the bitmap's proportions at that scale. A slot larger than what it asked for (it is
/// stretched, or given both sides) has the bitmap fitted to it by <see cref="Stretch"/>. Without a bitmap it draws
/// only its background.
/// </para>
/// <para>
/// The bitmap is drawn as it is, sampled bilinearly: one drawn at less than about half its pixels aliases. Decode and
/// shrink a large image to the device pixels it is shown at (<see cref="BitmapScaler"/>) off the UI thread, and give
/// the image that, with the <see cref="Density"/> it was made for; that also keeps a smaller bitmap alive.
/// </para>
/// <para>To assistive technology it is an image, read as its <see cref="Element.AccessibilityLabel"/>.</para>
/// </remarks>
public sealed class Image : Element
{
    private Bitmap? _source;
    private Stretch _stretch = Stretch.Uniform;
    private float _density = 1;

    /// <summary>The bitmap shown, or null for none.</summary>
    public Bitmap? Source
    {
        get => _source;
        set
        {
            if (ReferenceEquals(_source, value)) return;
            var sizeChanged = NaturalSize(_source) != NaturalSize(value);
            _source = value;
            if (sizeChanged) InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>How the bitmap is sized to the image's space; <see cref="Stretch.Uniform"/> unless set.</summary>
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
    /// How many of the bitmap's pixels make a logical unit: 1 (the default) shows a pixel per unit, 2 is for a bitmap
    /// made for a display with two device pixels per unit, as a copy shrunk to the device size is.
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

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Image;

    private protected override bool SizeDependsOnChildren => false;

    protected override Size MeasureOverride(Size available)
    {
        var natural = NaturalSize(_source);
        if (natural.Width <= 0 || natural.Height <= 0) return Size.Zero;
        if (_stretch == Stretch.None) return new Size(Math.Min(natural.Width, available.Width), Math.Min(natural.Height, available.Height));
        // The bitmap's proportions, at the scale a width or height of the image's own sets (the other side follows),
        // else at its own size, shrunk to fit the space. A slot's size alone doesn't enlarge it.
        var byWidth = available.Width / natural.Width;
        var byHeight = available.Height / natural.Height;
        var scale = Math.Min(byWidth, byHeight);
        var ownSize = (!float.IsNaN(Width) && float.IsFinite(byWidth)) || (!float.IsNaN(Height) && float.IsFinite(byHeight));
        if (!ownSize) scale = Math.Min(1, scale);
        return new Size(natural.Width * scale, natural.Height * scale);
    }

    protected override void OnRender(DrawingContext context)
    {
        if (_source is not { } bitmap) return;
        var content = ContentBounds;
        if (content.IsEmpty) return;
        if (Placement(bitmap, content) is var (destination, source)) context.DrawBitmap(bitmap, destination, source);
    }

    /// <summary>Where the bitmap is drawn in <paramref name="content"/>, and which of its pixels; null if none show.</summary>
    internal (Rect Destination, Rect Source)? Placement(Bitmap bitmap, Rect content)
    {
        var natural = NaturalSize(bitmap);
        var whole = new Rect(0, 0, bitmap.Width, bitmap.Height);
        switch (_stretch)
        {
            case Stretch.Fill:
                return (content, whole);
            case Stretch.Uniform:
                {
                    var scale = Math.Min(content.Width / natural.Width, content.Height / natural.Height);
                    var size = new Size(natural.Width * scale, natural.Height * scale);
                    return (Centered(content, size), whole);
                }
            default:
                {
                    // At a scale that covers the content (UniformToFill), or at its own (None): the part of the bitmap
                    // that falls in the content is drawn there, so nothing is drawn past it.
                    var scale = _stretch == Stretch.None ? 1 : Math.Max(content.Width / natural.Width, content.Height / natural.Height);
                    var drawn = Centered(content, new Size(natural.Width * scale, natural.Height * scale));
                    var shown = drawn.Intersect(content);
                    if (shown.IsEmpty) return null;
                    // Logical units in the drawn bitmap to its pixels.
                    var pixels = bitmap.Width / drawn.Width;
                    var source = new Rect((shown.X - drawn.X) * pixels, (shown.Y - drawn.Y) * (bitmap.Height / drawn.Height),
                        shown.Width * pixels, shown.Height * (bitmap.Height / drawn.Height));
                    return (shown, source);
                }
        }
    }

    private Size NaturalSize(Bitmap? bitmap) => bitmap is null ? Size.Zero : new Size(bitmap.Width / _density, bitmap.Height / _density);

    private static Rect Centered(Rect area, Size size) =>
        new(area.X + ((area.Width - size.Width) / 2), area.Y + ((area.Height - size.Height) / 2), size.Width, size.Height);

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Source", Source is { } source ? $"{source.Width}×{source.Height} pixels" : "none");
        details.Add("Stretch", Stretch.ToString());
        details.Add("Density", ElementDetails.Number(Density));
    }
}
