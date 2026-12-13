using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Shows a <see cref="VectorIcon"/>, <see cref="Size"/> points across, in the text color around it (its own
/// <see cref="Element.Foreground"/> if it has one), turning the theme's disabled color while what holds it is disabled
/// as text does.
/// </summary>
/// <remarks>
/// An icon only decorates unless it is given an <see cref="Element.AccessibilityLabel"/>: beside text that says the
/// same, assistive technology skips it. Given one (an icon that is all a button shows has its label on the button
/// instead), it reads as an image with that name. With padding, a background and a corner radius it is an icon on a
/// tile, as a settings sidebar shows its sections.
/// </remarks>
public sealed class Icon : Element
{
    private VectorIcon? _source;
    private float _size = 16;

    public Icon()
    {
    }

    public Icon(VectorIcon? source)
    {
        _source = source;
    }

    /// <summary>The icon shown; null for none (only the background shows).</summary>
    public VectorIcon? Source
    {
        get => _source;
        set
        {
            if (ReferenceEquals(_source, value)) return;
            _source = value;
            InvalidateVisual();
        }
    }

    /// <summary>How many points across the icon is drawn (16 by default): its width and height, inside any padding.</summary>
    public float Size
    {
        get => _size;
        set
        {
            if (!(value >= 0 && float.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(value), value, "An icon size is zero or more, and finite.");
            if (_size == value) return;
            _size = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>The brush it draws in: its own foreground, else the disabled color around it while disabled, else the text color around it.</summary>
    internal Brush IconBrush => Foreground ?? (IsEffectivelyEnabled ? InheritedForeground : InheritedDisabledForeground);

    protected internal override AccessibilityRole? DefaultAccessibilityRole => AccessibilityLabel is null ? null : Platform.AccessibilityRole.Image;

    // Read as an image only while it has a name: given one or losing it, it joins or leaves the tree.
    private protected override void OnAccessibilityLabelChanged() => Window?.OnAccessibilityExposureChanged(this);

    private protected override bool SizeDependsOnChildren => false;

    protected override Size MeasureOverride(Size available) => new(_size, _size);

    protected override void OnRender(DrawingContext context)
    {
        if (_source is not { } source) return;
        var content = ContentBounds;
        // As large as the room it is given, up to its size, centered in it.
        var size = MathF.Min(_size, MathF.Min(content.Width, content.Height));
        if (!(size > 0)) return;
        var area = new Rect(content.X + ((content.Width - size) / 2), content.Y + ((content.Height - size) / 2), size, size);
        source.Draw(context, area, IconBrush);
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Size", ElementDetails.Number(_size));
        details.Add("Icon", _source is null ? "none" : $"{_source.Parts.Length} parts on a {ElementDetails.Number(_source.GridSize)}-unit grid");
    }
}
