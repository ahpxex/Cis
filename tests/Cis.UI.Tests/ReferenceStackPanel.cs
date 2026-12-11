namespace Cis.UI.Tests;

/// <summary>
/// The stack panel's own layout from before it became a preset of <see cref="Flex"/>, kept unchanged so that
/// <see cref="StackPresetTests"/> can check the preset places everything where it did. Don't change it to follow the
/// panel: it is the record of what the panel did.
/// </summary>
internal sealed class ReferenceStackPanel : Panel
{
    public ReferenceStackPanel(Orientation orientation, float spacing)
    {
        Orientation = orientation;
        Spacing = spacing;
    }

    public Orientation Orientation { get; }

    public float Spacing { get; }

    protected override Size MeasureOverride(Size available)
    {
        var horizontal = Orientation == Orientation.Horizontal;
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
        if (shown > 1) length += Spacing * (shown - 1);
        return horizontal ? new Size(length, across) : new Size(across, length);
    }

    protected override void ArrangeOverride(Rect content)
    {
        var horizontal = Orientation == Orientation.Horizontal;
        var position = horizontal ? content.X : content.Y;
        var first = true;
        foreach (var child in Children)
        {
            if (!child.IsVisible)
            {
                child.Arrange(new Rect(horizontal ? position : content.X, horizontal ? content.Y : position, 0, 0));
                continue;
            }
            if (!first) position += Spacing;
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
}
