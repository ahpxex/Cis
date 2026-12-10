namespace Cis.UI;

/// <summary>
/// A panel that places its children one after another, top to bottom (or left to right), with
/// <see cref="Spacing"/> between them. Across, each child is placed by its own alignment.
/// </summary>
/// <remarks>
/// Children are measured with unlimited length along the stack, so each takes the length it asks for; a stack panel in a
/// scroll view grows with its content.
/// </remarks>
public class StackPanel : Panel
{
    private Orientation _orientation;
    private float _spacing;

    public StackPanel()
    {
    }

    public StackPanel(Orientation orientation)
    {
        _orientation = orientation;
    }

    public Orientation Orientation
    {
        get => _orientation;
        set
        {
            if (_orientation == value) return;
            _orientation = value;
            InvalidateMeasure();
        }
    }

    /// <summary>The space between neighboring children, in logical units.</summary>
    public float Spacing
    {
        get => _spacing;
        set
        {
            if (!(value >= 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "Spacing is zero or more.");
            if (_spacing == value) return;
            _spacing = value;
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        var horizontal = _orientation == Orientation.Horizontal;
        var childAvailable = horizontal ? new Size(float.PositiveInfinity, available.Height) : new Size(available.Width, float.PositiveInfinity);
        var length = 0f;
        var across = 0f;
        var shown = 0;
        foreach (var child in Children)
        {
            child.Measure(childAvailable);
            if (!child.IsVisible) continue;
            var size = child.DesiredSize;
            length += horizontal ? size.Width : size.Height;
            across = MathF.Max(across, horizontal ? size.Height : size.Width);
            shown++;
        }
        if (shown > 1) length += _spacing * (shown - 1);
        return horizontal ? new Size(length, across) : new Size(across, length);
    }

    protected override void ArrangeOverride(Rect content)
    {
        var horizontal = _orientation == Orientation.Horizontal;
        var position = horizontal ? content.X : content.Y;
        var first = true;
        foreach (var child in Children)
        {
            if (!child.IsVisible)
            {
                child.Arrange(new Rect(horizontal ? position : content.X, horizontal ? content.Y : position, 0, 0));
                continue;
            }
            if (!first) position += _spacing;
            first = false;
            var size = child.DesiredSize;
            if (horizontal)
            {
                child.Arrange(new Rect(position, content.Y, size.Width, content.Height));
                position += size.Width;
            }
            else
            {
                child.Arrange(new Rect(content.X, position, content.Width, size.Height));
                position += size.Height;
            }
        }
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Orientation", Orientation.ToString());
        details.Add("Spacing", ElementDetails.Number(Spacing));
    }
}
