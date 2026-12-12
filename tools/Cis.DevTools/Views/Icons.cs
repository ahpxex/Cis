using Cis.Graphics;
using Cis.UI;
using static Cis.UI.Markup;
using Path = Cis.Graphics.Path;

namespace Cis.DevTools;

/// <summary>
/// The few glyphs DevTools draws beside words: picking an element, finding one, and chevrons for what opens and closes.
/// Each is drawn in a square of <see cref="Size"/> logical units, its paths made once.
/// </summary>
public static class Icons
{
    public const float Size = 14;

    private static readonly StrokeStyle s_stroke = new(1.3f, LineCap.Round, LineJoin.Round);

    // Picking: a box open at its lower right, where an arrow points into it, as web inspectors draw it.
    private static readonly Path s_pickFrame = new PathBuilder()
        .MoveTo(5.5f, 12.5f).LineTo(3, 12.5f).ArcTo(1.5f, 1.5f, 0, false, true, new Point(1.5f, 11))
        .LineTo(1.5f, 3).ArcTo(1.5f, 1.5f, 0, false, true, new Point(3, 1.5f))
        .LineTo(11, 1.5f).ArcTo(1.5f, 1.5f, 0, false, true, new Point(12.5f, 3))
        .LineTo(12.5f, 5.5f)
        .Build();

    private static readonly Path s_pickArrow = new PathBuilder()
        .MoveTo(7, 7).LineTo(13.2f, 9.4f).LineTo(10.4f, 10.4f).LineTo(9.4f, 13.2f).Close()
        .Build();

    // Finding: a magnifying glass.
    private static readonly Path s_search = new PathBuilder()
        .AddEllipse(new Rect(1.5f, 1.5f, 8, 8))
        .MoveTo(8.6f, 8.6f).LineTo(12.5f, 12.5f)
        .Build();

    // Chevrons, pointing down, up and right.
    private static readonly Path s_chevronDown = new PathBuilder().MoveTo(3.5f, 5.25f).LineTo(7, 8.75f).LineTo(10.5f, 5.25f).Build();
    private static readonly Path s_chevronUp = new PathBuilder().MoveTo(3.5f, 8.75f).LineTo(7, 5.25f).LineTo(10.5f, 8.75f).Build();
    private static readonly Path s_chevronRight = new PathBuilder().MoveTo(5.25f, 3.5f).LineTo(8.75f, 7).LineTo(5.25f, 10.5f).Build();

    /// <summary>The picking glyph, in the color <paramref name="color"/> gives (read while drawing, so it follows).</summary>
    public static void Pick(Func<Theme, Color> color)
    {
        var theme = UseTheme();
        Paint(width: Size, height: Size, accessibilityHidden: true, shrink: 0, draw: (context, _) =>
        {
            var brush = color(theme.Value);
            context.StrokePath(s_pickFrame, s_stroke, brush);
            context.FillPath(s_pickArrow, brush);
        });
    }

    /// <summary>The finding glyph, in the theme's secondary text color.</summary>
    public static void Search()
    {
        var theme = UseTheme();
        Paint(width: Size, height: Size, accessibilityHidden: true, shrink: 0,
            draw: (context, _) => context.StrokePath(s_search, s_stroke, theme.Value.SecondaryForeground));
    }

    /// <summary>
    /// What a drawer's button draws: a chevron pointing down while <paramref name="open"/> says the drawer is open (to
    /// put it away), up while it is closed (to bring it up); in the theme's secondary text color.
    /// </summary>
    public static void Drawer(Func<bool> open)
    {
        var theme = UseTheme();
        // A button's content, alone in it: not in a Flex, so no shrink: to say.
        Paint(width: Size, height: Size, accessibilityHidden: true,
            draw: (context, _) => context.StrokePath(open() ? s_chevronDown : s_chevronUp, s_stroke, theme.Value.SecondaryForeground));
    }

    /// <summary>
    /// What a heading that shows and hides what is under it draws: a chevron pointing down while <paramref name="open"/>
    /// says it shows, right while it doesn't; in the theme's secondary text color.
    /// </summary>
    public static void Disclosure(Func<bool> open)
    {
        var theme = UseTheme();
        Paint(width: Size, height: Size, accessibilityHidden: true, shrink: 0,
            draw: (context, _) => context.StrokePath(open() ? s_chevronDown : s_chevronRight, s_stroke, theme.Value.SecondaryForeground));
    }
}
