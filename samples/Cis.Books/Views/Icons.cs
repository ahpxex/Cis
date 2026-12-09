using System.Numerics;
using Cis.Graphics;
using Cis.UI;
using static Cis.UI.Markup;
using Path = Cis.Graphics.Path;

namespace Cis.Books;

/// <summary>The app's icons.</summary>
public enum Icon
{
    /// <summary>An open book: what is being read.</summary>
    ReadingNow,

    /// <summary>Books standing on a shelf: the whole library.</summary>
    Library,

    /// <summary>A tick in a circle: books read to the end.</summary>
    Finished,

    Plus,

    /// <summary>Three dots: more about a book.</summary>
    More,

    /// <summary>A globe: a catalog of books online.</summary>
    Catalog,

    /// <summary>A magnifier: searching.</summary>
    Search,

    /// <summary>A ribbon: a page not marked.</summary>
    Bookmark,

    /// <summary>A filled ribbon: a page marked.</summary>
    Bookmarked,

    /// <summary>A marker pen over a line: highlighting a passage.</summary>
    Highlight,
}

/// <summary>
/// Draws the app's icons as paths on a 16 by 16 grid, scaled to the size asked for, in the foreground around them.
/// They only decorate (each sits beside, or in, something that says the same), so assistive technology skips them.
/// </summary>
public static class Icons
{
    private static readonly Path s_openBook = new PathBuilder()
        .MoveTo(8, 4.5f).CubicTo(new Point(6.5f, 3.2f), new Point(4, 2.8f), new Point(1.5f, 3.2f)).LineTo(1.5f, 12.8f).CubicTo(new Point(4, 12.4f), new Point(6.5f, 12.8f), new Point(8, 14))
        .CubicTo(new Point(9.5f, 12.8f), new Point(12, 12.4f), new Point(14.5f, 12.8f)).LineTo(14.5f, 3.2f).CubicTo(new Point(12, 2.8f), new Point(9.5f, 3.2f), new Point(8, 4.5f)).Close()
        .MoveTo(8, 4.5f).LineTo(8, 14)
        .Build();

    private static readonly Path s_shelf = new PathBuilder()
        .AddRoundedRect(new Rect(1.75f, 2.5f, 3, 11), new CornerRadius(0.6f))
        .AddRoundedRect(new Rect(5.75f, 2.5f, 3, 11), new CornerRadius(0.6f))
        .MoveTo(10.2f, 3.6f).LineTo(12.9f, 2.9f).LineTo(15, 12.6f).LineTo(12.3f, 13.3f).Close()
        .Build();

    private static readonly Path s_tick = new PathBuilder().MoveTo(5, 8.3f).LineTo(7.2f, 10.5f).LineTo(11.2f, 5.8f).Build();

    private static readonly Path s_globe = new PathBuilder()
        .MoveTo(1.5f, 8).LineTo(14.5f, 8)
        .MoveTo(8, 1.5f).CubicTo(new Point(4.6f, 4.6f), new Point(4.6f, 11.4f), new Point(8, 14.5f))
        .MoveTo(8, 1.5f).CubicTo(new Point(11.4f, 4.6f), new Point(11.4f, 11.4f), new Point(8, 14.5f))
        .Build();

    private static readonly Path s_handle = new PathBuilder().MoveTo(10.4f, 10.4f).LineTo(14, 14).Build();

    private static readonly Path s_ribbon = new PathBuilder()
        .MoveTo(4, 2).LineTo(12, 2).LineTo(12, 14.2f).LineTo(8, 11).LineTo(4, 14.2f).Close()
        .Build();

    private static readonly Path s_marker = new PathBuilder()
        .MoveTo(10.6f, 1.8f).LineTo(14.2f, 5.4f).LineTo(7.4f, 12.2f).LineTo(3.8f, 8.6f).Close()
        .MoveTo(3.8f, 8.6f).LineTo(2.2f, 13.8f).LineTo(7.4f, 12.2f)
        .Build();

    private static readonly Path s_plus = new PathBuilder().MoveTo(8, 2.5f).LineTo(8, 13.5f).MoveTo(2.5f, 8).LineTo(13.5f, 8).Build();

    /// <summary>An icon <paramref name="size"/> across, in <paramref name="color"/>, or else in the foreground around it.</summary>
    public static Paint Draw(Icon icon, float size, BrushValue? color = null, int? column = null, Alignment? verticalAlignment = null)
    {
        Paint? paint = null;
        paint = Paint((context, area) => Draw(context, icon, area.Width, paint!.InheritedForeground),
            width: size, height: size, foreground: color, column: column, verticalAlignment: verticalAlignment ?? Alignment.Center,
            accessibilityHidden: true);
        return paint;
    }

    /// <summary>Draws <paramref name="icon"/> at the origin, <paramref name="size"/> across.</summary>
    public static void Draw(DrawingContext context, Icon icon, float size, Brush brush)
    {
        var scale = size / 16;
        using var _ = context.PushTransform(Matrix3x2.CreateScale(scale));
        // Strokes stay about a point and a quarter wide whatever the size.
        var stroke = new StrokeStyle(MathF.Max(1.1f, 1.3f / scale), LineCap.Round, LineJoin.Round);
        switch (icon)
        {
            case Icon.ReadingNow:
                context.StrokePath(s_openBook, stroke, brush);
                break;
            case Icon.Library:
                context.StrokePath(s_shelf, stroke, brush);
                break;
            case Icon.Finished:
                context.DrawCircleOutline(new Point(8, 8), 6.5f, stroke.Width, brush);
                context.StrokePath(s_tick, stroke, brush);
                break;
            case Icon.Plus:
                context.StrokePath(s_plus, stroke, brush);
                break;
            case Icon.Catalog:
                context.DrawCircleOutline(new Point(8, 8), 6.5f, stroke.Width, brush);
                context.StrokePath(s_globe, stroke, brush);
                break;
            case Icon.Search:
                context.DrawCircleOutline(new Point(6.8f, 6.8f), 4.8f, stroke.Width, brush);
                context.StrokePath(s_handle, stroke, brush);
                break;
            case Icon.Bookmark:
                context.StrokePath(s_ribbon, stroke, brush);
                break;
            case Icon.Bookmarked:
                context.FillPath(s_ribbon, brush);
                context.StrokePath(s_ribbon, stroke, brush);
                break;
            case Icon.Highlight:
                context.StrokePath(s_marker, stroke, brush);
                break;
            case Icon.More:
                context.FillCircle(new Point(3.5f, 8), 1.4f, brush);
                context.FillCircle(new Point(8, 8), 1.4f, brush);
                context.FillCircle(new Point(12.5f, 8), 1.4f, brush);
                break;
        }
    }
}
