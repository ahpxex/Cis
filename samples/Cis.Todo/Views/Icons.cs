using System.Numerics;
using Cis.Graphics;
using Cis.UI;
using static Cis.UI.Markup;
using Path = Cis.Graphics.Path;

namespace Cis.Todo;

/// <summary>The app's icons.</summary>
public enum Icon
{
    Calendar,
    CalendarToday,
    Tray,
    Flag,
    Checkmark,
    List,
    Plus,
    Info,
    Search,
}

/// <summary>
/// Draws the app's icons as paths on a 16 by 16 grid, scaled to the size asked for: an icon alone, or white on a
/// colored disc as the lists show theirs. They only decorate (each sits beside text that says the same), so
/// assistive technology skips them.
/// </summary>
public static class Icons
{
    private static readonly Path s_calendar = new PathBuilder()
        .AddRoundedRect(new Rect(2, 3, 12, 11), new CornerRadius(2))
        .MoveTo(2, 6.5f).LineTo(14, 6.5f)
        .MoveTo(5.5f, 1.5f).LineTo(5.5f, 4)
        .MoveTo(10.5f, 1.5f).LineTo(10.5f, 4)
        .Build();

    private static readonly Path s_tray = new PathBuilder()
        .MoveTo(2, 9).LineTo(4, 3).LineTo(12, 3).LineTo(14, 9).LineTo(14, 13).LineTo(2, 13).Close()
        .MoveTo(2, 9).LineTo(5.5f, 9).LineTo(6.5f, 10.5f).LineTo(9.5f, 10.5f).LineTo(10.5f, 9).LineTo(14, 9)
        .Build();

    private static readonly Path s_flagCloth = new PathBuilder()
        .MoveTo(4, 2.5f).LineTo(13, 2.5f).LineTo(11, 5.75f).LineTo(13, 9).LineTo(4, 9).Close()
        .Build();

    private static readonly Path s_flagPole = new PathBuilder().MoveTo(4, 2).LineTo(4, 14.5f).Build();

    private static readonly Path s_check = new PathBuilder().MoveTo(3.5f, 8.5f).LineTo(6.5f, 11.5f).LineTo(12.5f, 4.5f).Build();

    private static readonly Path s_listLines = new PathBuilder()
        .MoveTo(6.5f, 4).LineTo(13, 4)
        .MoveTo(6.5f, 8).LineTo(13, 8)
        .MoveTo(6.5f, 12).LineTo(13, 12)
        .Build();

    private static readonly Path s_plus = new PathBuilder().MoveTo(8, 2.5f).LineTo(8, 13.5f).MoveTo(2.5f, 8).LineTo(13.5f, 8).Build();

    private static readonly Path s_search = new PathBuilder()
        .AddEllipse(new Rect(2, 2, 9, 9))
        .MoveTo(9.8f, 9.8f).LineTo(14, 14)
        .Build();

    private static readonly Path s_infoStem = new PathBuilder().MoveTo(8, 7.5f).LineTo(8, 11.5f).Build();

    /// <summary>
    /// An icon <paramref name="size"/> across, in what <paramref name="color"/> works out (it is drawn again when what
    /// that reads changes), or else in the foreground around it.
    /// </summary>
    public static Paint Draw(Icon icon, float size, Func<Color>? color = null, Thickness? margin = null,
        Alignment? horizontalAlignment = null, Alignment? verticalAlignment = null, Prop<bool>? visible = null, int? column = null, int? row = null)
    {
        Paint? paint = null;
        paint = Paint((context, area) => Draw(context, icon, area.Width, color is null ? paint!.InheritedForeground : color()),
            width: size, height: size, margin: margin, horizontalAlignment: horizontalAlignment,
            verticalAlignment: verticalAlignment ?? Alignment.Center, visible: visible, column: column, row: row,
            accessibilityHidden: true);
        return paint;
    }

    /// <summary>
    /// <paramref name="icon"/> on a disc in what <paramref name="disc"/> works out, as the sidebar shows each list: in
    /// white, or in what <paramref name="glyph"/> works out.
    /// </summary>
    public static Paint Disc(Icon icon, float size, Func<Color> disc, Func<Color>? glyph = null, Thickness? margin = null,
        Alignment? horizontalAlignment = null, Alignment? verticalAlignment = null, int? column = null, int? row = null) =>
        Paint((context, area) =>
        {
            var radius = area.Width / 2;
            context.FillCircle(new Point(radius, radius), radius, disc());
            // The glyph fills about the middle three fifths of the disc.
            var inner = area.Width * 0.6f;
            using (context.PushTransform(Matrix3x2.CreateTranslation((area.Width - inner) / 2, (area.Width - inner) / 2)))
            {
                Draw(context, icon, inner, glyph?.Invoke() ?? Colors.White);
            }
        }, width: size, height: size, margin: margin, horizontalAlignment: horizontalAlignment,
            verticalAlignment: verticalAlignment ?? Alignment.Center, column: column, row: row, accessibilityHidden: true);

    /// <summary>Draws <paramref name="icon"/> at the origin, <paramref name="size"/> across.</summary>
    public static void Draw(DrawingContext context, Icon icon, float size, Brush brush)
    {
        var scale = size / 16;
        using var _ = context.PushTransform(Matrix3x2.CreateScale(scale));
        // Strokes stay about a point and a half wide whatever the size.
        var stroke = new StrokeStyle(MathF.Max(1.25f, 1.5f / scale), LineCap.Round, LineJoin.Round);
        switch (icon)
        {
            case Icon.Calendar:
                context.StrokePath(s_calendar, stroke, brush);
                break;
            case Icon.CalendarToday:
                context.StrokePath(s_calendar, stroke, brush);
                context.FillRectangle(new Rect(5, 8.5f, 3, 3), brush, new CornerRadius(0.75f));
                break;
            case Icon.Tray:
                context.StrokePath(s_tray, stroke, brush);
                break;
            case Icon.Flag:
                context.FillPath(s_flagCloth, brush);
                context.StrokePath(s_flagPole, stroke, brush);
                break;
            case Icon.Checkmark:
                context.StrokePath(s_check, stroke with { Width = stroke.Width * 1.3f }, brush);
                break;
            case Icon.List:
                context.FillCircle(new Point(3.5f, 4), 1.25f, brush);
                context.FillCircle(new Point(3.5f, 8), 1.25f, brush);
                context.FillCircle(new Point(3.5f, 12), 1.25f, brush);
                context.StrokePath(s_listLines, stroke, brush);
                break;
            case Icon.Plus:
                context.StrokePath(s_plus, stroke, brush);
                break;
            case Icon.Info:
                context.DrawCircleOutline(new Point(8, 8), 6.5f, stroke.Width, brush);
                context.FillCircle(new Point(8, 5), 1, brush);
                context.StrokePath(s_infoStem, stroke, brush);
                break;
            case Icon.Search:
                context.StrokePath(s_search, stroke, brush);
                break;
        }
    }
}
