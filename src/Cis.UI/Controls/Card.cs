using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// A surface that holds things that belong together: a <see cref="Box"/> filled with the theme's surface color, edged
/// in its border color, with the theme's card corner radius and 16 points of padding. A background, border, corner
/// radius or padding of its own takes the place of each.
/// </summary>
public class Card : Box
{
    protected override Thickness DefaultPadding => new(16);

    protected override CornerRadius DefaultCornerRadius => new(Theme.CardCornerRadius);

    protected override void OnRender(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (Background is null) context.FillRectangle(bounds, Theme.Surface, CornerRadius);
        if (BorderBrush is null && BorderWidth == 0) context.DrawBorder(bounds, 1, Theme.Border, CornerRadius);
        base.OnRender(context);
    }
}
