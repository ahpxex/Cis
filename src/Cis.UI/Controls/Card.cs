using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// A surface that holds things that belong together: a <see cref="Box"/> filled with the theme's surface color, edged
/// in its border color a point wide (laid out as a border is, around the padding), with the theme's card corner radius
/// and 16 points of padding. A background, border color or width, corner radius or padding of its own takes the place
/// of each; a transparent border color leaves the edge out.
/// </summary>
public class Card : Box
{
    protected override Thickness DefaultPadding => new(16);

    protected override CornerRadius DefaultCornerRadius => new(Theme.CardCornerRadius);

    private protected override float DefaultBorderWidth => 1;

    protected override void OnRender(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (Background is null) context.FillRectangle(bounds, Theme.Surface, CornerRadius);
        // The element draws a border with both a color and a width of its own; the card draws the rest, filling in its own.
        if (BorderBrush is null || BorderWidth == 0)
        {
            context.DrawBorder(bounds, BorderWidth > 0 ? BorderWidth : DefaultBorderWidth, BorderBrush ?? Theme.Border, CornerRadius);
        }
        base.OnRender(context);
    }
}
