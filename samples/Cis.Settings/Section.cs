using Cis.Graphics;

namespace Cis.Settings;

/// <summary>The pages of settings, as the sidebar lists them.</summary>
public enum Section
{
    General,
    Appearance,
    Notifications,
    Privacy,
}

/// <summary>What each section is called, says, and looks like in the sidebar.</summary>
public static class Sections
{
    public static string TitleOf(Section section) => section switch
    {
        Section.General => "General",
        Section.Appearance => "Appearance",
        Section.Notifications => "Notifications",
        Section.Privacy => "Privacy",
        _ => throw new ArgumentOutOfRangeException(nameof(section), section, null),
    };

    public static string DescriptionOf(Section section) => section switch
    {
        Section.General => "Your name, language, and how the app starts and updates.",
        Section.Appearance => "How the app looks. Changes show at once.",
        Section.Notifications => "What the app tells you, and when it keeps quiet.",
        Section.Privacy => "What the app shares, and starting over.",
        _ => throw new ArgumentOutOfRangeException(nameof(section), section, null),
    };

    /// <summary>The color of the section's tile, the same in light and dark as the system's are.</summary>
    public static Color TileOf(Section section) => section switch
    {
        Section.General => Color.FromRgb(142, 142, 147),
        Section.Appearance => Color.FromRgb(88, 86, 214),
        Section.Notifications => Color.FromRgb(240, 64, 56),
        Section.Privacy => Color.FromRgb(10, 122, 250),
        _ => throw new ArgumentOutOfRangeException(nameof(section), section, null),
    };

    private static readonly Graphics.Path s_sliders = new PathBuilder()
        .MoveTo(2, 4).LineTo(14, 4).MoveTo(2, 8).LineTo(14, 8).MoveTo(2, 12).LineTo(14, 12).Build();

    private static readonly Graphics.Path s_knobs = new PathBuilder()
        .AddEllipse(new Rect(8, 2, 4, 4)).AddEllipse(new Rect(3, 6, 4, 4)).AddEllipse(new Rect(9, 10, 4, 4)).Build();

    private static readonly Graphics.Path s_ring = new PathBuilder().AddEllipse(new Rect(2, 2, 12, 12)).Build();

    private static readonly Graphics.Path s_half = new PathBuilder().MoveTo(8, 2).ArcTo(6, 6, 0, false, true, new Point(8, 14)).Close().Build();

    private static readonly Graphics.Path s_bell = new PathBuilder()
        .MoveTo(4, 11).LineTo(4, 7.5f).CubicTo(new Point(4, 4.8f), new Point(5.8f, 3), new Point(8, 3)).CubicTo(new Point(10.2f, 3), new Point(12, 4.8f), new Point(12, 7.5f)).LineTo(12, 11)
        .LineTo(13.2f, 12.2f).LineTo(2.8f, 12.2f).Close()
        .AddEllipse(new Rect(6.6f, 12.6f, 2.8f, 2.4f)).Build();

    private static readonly Graphics.Path s_shackle = new PathBuilder()
        .MoveTo(5.5f, 8).LineTo(5.5f, 5.5f).ArcTo(2.5f, 2.5f, 0, false, true, new Point(10.5f, 5.5f)).LineTo(10.5f, 8).Build();

    private static readonly Graphics.Path s_lock = new PathBuilder().AddRoundedRect(new Rect(3.5f, 7.5f, 9, 7), new CornerRadius(1.6f)).Build();

    /// <summary>Draws the section's glyph, 16 units across at the origin, in <paramref name="brush"/>.</summary>
    public static void DrawGlyph(DrawingContext context, Section section, Brush brush)
    {
        var stroke = new StrokeStyle(1.6f, LineCap.Round, LineJoin.Round);
        switch (section)
        {
            case Section.General:
                context.StrokePath(s_sliders, stroke, brush);
                context.FillPath(s_knobs, brush);
                break;
            case Section.Appearance:
                context.StrokePath(s_ring, stroke, brush);
                context.FillPath(s_half, brush);
                break;
            case Section.Notifications:
                context.FillPath(s_bell, brush);
                break;
            case Section.Privacy:
                context.StrokePath(s_shackle, stroke, brush);
                context.FillPath(s_lock, brush);
                break;
        }
    }
}
