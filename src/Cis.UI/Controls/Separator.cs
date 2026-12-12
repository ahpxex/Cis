using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// A thin line between things: across what holds it (<see cref="Orientation.Horizontal"/>, the default) or down it,
/// <see cref="Thickness"/> points thick, in the theme's border color unless it has a <see cref="Element.Foreground"/>
/// of its own. Inset it with a margin. It only divides, so assistive technology skips it.
/// </summary>
public sealed class Separator : Element
{
    private Orientation _orientation = Orientation.Horizontal;
    private float _thickness = 1;

    /// <summary>Whether the line runs across (the default) or down.</summary>
    public Orientation Orientation
    {
        get => _orientation;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "Not an orientation.");
            if (_orientation == value) return;
            _orientation = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>How many points thick the line is (1 by default).</summary>
    public float Thickness
    {
        get => _thickness;
        set
        {
            if (!(value > 0 && float.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(value), value, "A thickness is positive and finite.");
            if (_thickness == value) return;
            _thickness = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    private protected override bool SizeDependsOnChildren => false;

    // As long as it is given along the line, its thickness across it.
    protected override Size MeasureOverride(Size available) =>
        _orientation == Orientation.Horizontal ? new Size(0, _thickness) : new Size(_thickness, 0);

    protected override void OnRender(DrawingContext context)
    {
        var content = ContentBounds;
        var line = _orientation == Orientation.Horizontal
            ? new Rect(content.X, content.Y + ((content.Height - _thickness) / 2), content.Width, _thickness)
            : new Rect(content.X + ((content.Width - _thickness) / 2), content.Y, _thickness, content.Height);
        if (line.Width > 0 && line.Height > 0) context.FillRectangle(line, Foreground ?? Theme.Border);
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Orientation", _orientation.ToString());
        details.Add("Thickness", ElementDetails.Number(_thickness));
    }
}
