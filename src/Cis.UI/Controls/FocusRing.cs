using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// How controls draw the ring that shows where the keyboard is: in the theme's <see cref="Theme.FocusRing"/> color and
/// <see cref="Theme.FocusRingWidth"/>, around the shape it marks so it never covers the control's own edge, or within
/// it for a row of a list that has no room around it. One place, so every control's ring is the same.
/// </summary>
internal static class FocusRing
{
    /// <summary>
    /// The ring just outside <paramref name="shape"/>: each corner rounded by the shape's own plus the ring's width, so
    /// the ring's inner edge follows the shape's. In the error color, at the ring's opacity, while the control is
    /// <paramref name="invalid"/>.
    /// </summary>
    public static void DrawFocusRing(this DrawingContext context, Theme theme, Rect shape, CornerRadius radius, bool invalid = false)
    {
        var width = theme.FocusRingWidth;
        context.DrawBorder(shape.Inflate(width), width, RingColor(theme, invalid),
            new CornerRadius(radius.TopLeft + width, radius.TopRight + width, radius.BottomRight + width, radius.BottomLeft + width));
    }

    /// <summary>The ring just outside the circle at <paramref name="center"/> with <paramref name="radius"/>.</summary>
    public static void DrawFocusRing(this DrawingContext context, Theme theme, Point center, float radius)
    {
        var width = theme.FocusRingWidth;
        context.DrawCircleOutline(center, radius + (width / 2), width, theme.FocusRing);
    }

    /// <summary>
    /// The ring just inside <paramref name="shape"/>, its outer edge on the shape's: for rows of a list, which sit
    /// edge to edge and in a view that cuts what runs past it. Over a selection (<paramref name="onSelection"/>) in a
    /// theme with a selection foreground of its own (<see cref="Theme.SelectionForeground"/>), the ring is drawn in that,
    /// as the ring's own color needn't read on the selection's.
    /// </summary>
    public static void DrawFocusRingWithin(this DrawingContext context, Theme theme, Rect shape, CornerRadius radius, bool onSelection = false) =>
        context.DrawBorder(shape, theme.FocusRingWidth, onSelection && theme.SelectionForeground is { } over ? over : theme.FocusRing, radius);

    /// <summary>The ring's color: the theme's, or its error color at the same opacity while the control is invalid.</summary>
    private static Color RingColor(Theme theme, bool invalid) => invalid ? theme.Error.WithAlpha(theme.FocusRing.A) : theme.FocusRing;
}
