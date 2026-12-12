using System.Globalization;
using System.Text;

namespace Cis.UI;

/// <summary>
/// The icons that come with Cis, drawn on a 16 by 16 grid in strokes a point and a half wide at that size: for
/// <see cref="Icon"/>, or drawn directly (<see cref="VectorIcon.Draw"/>).
/// </summary>
public static class Icons
{
    /// <summary>A magnifying glass: search, find.</summary>
    public static VectorIcon Search { get; } = VectorIcon.Stroked(Circle(6.75f, 6.75f, 4.5f) + "M10.1 10.1L14 14");

    /// <summary>A plus: add, new.</summary>
    public static VectorIcon Plus { get; } = VectorIcon.Stroked("M8 2.5V13.5M2.5 8H13.5");

    /// <summary>A minus: remove, less.</summary>
    public static VectorIcon Minus { get; } = VectorIcon.Stroked("M2.5 8H13.5");

    /// <summary>A cross: close, clear, dismiss.</summary>
    public static VectorIcon Close { get; } = VectorIcon.Stroked("M3.75 3.75L12.25 12.25M12.25 3.75L3.75 12.25");

    /// <summary>A tick: done, chosen.</summary>
    public static VectorIcon Check { get; } = new(IconPart.Stroke("M3 8.5L6.5 12L13 4.5", 1.15f));

    /// <summary>A chevron pointing down: opens below, expanded.</summary>
    public static VectorIcon ChevronDown { get; } = VectorIcon.Stroked("M4 6L8 10L12 6");

    /// <summary>A chevron pointing up: opens above, collapse.</summary>
    public static VectorIcon ChevronUp { get; } = VectorIcon.Stroked("M4 10L8 6L12 10");

    /// <summary>A chevron pointing left: back, previous.</summary>
    public static VectorIcon ChevronLeft { get; } = VectorIcon.Stroked("M10 4L6 8L10 12");

    /// <summary>A chevron pointing right: forward, next, collapsed.</summary>
    public static VectorIcon ChevronRight { get; } = VectorIcon.Stroked("M6 4L10 8L6 12");

    /// <summary>Three dots in a row: more actions.</summary>
    public static VectorIcon More { get; } = new(IconPart.Fill(Circle(3.25f, 8, 1.4f) + Circle(8, 8, 1.4f) + Circle(12.75f, 8, 1.4f)));

    /// <summary>Three lines: a menu, a list of options.</summary>
    public static VectorIcon Menu { get; } = VectorIcon.Stroked("M2.5 4H13.5M2.5 8H13.5M2.5 12H13.5");

    /// <summary>A gear: settings, preferences.</summary>
    public static VectorIcon Settings { get; } = new(IconPart.Stroke(Gear()), IconPart.Stroke(Circle(8, 8, 2.25f)));

    /// <summary>A bin: delete.</summary>
    public static VectorIcon Trash { get; } = VectorIcon.Stroked("M2.5 4H13.5M6 4V2.5H10V4M3.75 4L4.5 13.5H11.5L12.25 4M6.75 6.75V11M9.25 6.75V11");

    /// <summary>A pencil: edit, rename.</summary>
    public static VectorIcon Edit { get; } = VectorIcon.Stroked("M10.5 2.75L13.25 5.5L5.5 13.25H2.75V10.5ZM9 4.25L11.75 7");

    /// <summary>Two sheets, one over the other: copy, duplicate.</summary>
    public static VectorIcon Copy { get; } = VectorIcon.Stroked("M6.25 5.5H12.5Q13.5 5.5 13.5 6.5V12.75Q13.5 13.75 12.5 13.75H6.25Q5.25 13.75 5.25 12.75V6.5Q5.25 5.5 6.25 5.5ZM2.5 10.5V3.5Q2.5 2.5 3.5 2.5H10.5");

    /// <summary>A flag on a pole: flagged, marked.</summary>
    public static VectorIcon Flag { get; } = new(IconPart.Fill("M4 2.5H13L11 5.75L13 9H4Z"), IconPart.Stroke("M4 2V14.5"));

    /// <summary>A bookmark ribbon: saved, bookmarked.</summary>
    public static VectorIcon Bookmark { get; } = VectorIcon.Stroked("M4 2.5H12V14L8 10.75L4 14Z");

    /// <summary>A star: favorite.</summary>
    public static VectorIcon Star { get; } = VectorIcon.Stroked(StarOutline(8, 8.6f, 6.6f, 2.8f));

    /// <summary>A calendar page: a date, scheduled.</summary>
    public static VectorIcon Calendar { get; } = VectorIcon.Stroked("M4 3H12Q14 3 14 5V12Q14 14 12 14H4Q2 14 2 12V5Q2 3 4 3ZM2 6.5H14M5.5 1.5V4M10.5 1.5V4");

    /// <summary>A clock face: time, recent.</summary>
    public static VectorIcon Clock { get; } = VectorIcon.Stroked(Circle(8, 8, 6.25f) + "M8 4.5V8L10.5 9.5");

    /// <summary>A bell: notifications, alerts.</summary>
    public static VectorIcon Bell { get; } = VectorIcon.Stroked("M4 11.5V7.5A4 4 0 0 1 12 7.5V11.5L13.25 12.75H2.75ZM6.5 14.25H9.5");

    /// <summary>A closed padlock: locked, private.</summary>
    public static VectorIcon Lock { get; } = VectorIcon.Stroked("M5 7.5H11Q12.5 7.5 12.5 9V12.5Q12.5 14 11 14H5Q3.5 14 3.5 12.5V9Q3.5 7.5 5 7.5ZM5.25 7.5V5.25A2.75 2.75 0 0 1 10.75 5.25V7.5");

    /// <summary>A folder: a collection, a place.</summary>
    public static VectorIcon Folder { get; } = VectorIcon.Stroked("M2 4.25Q2 3.25 3 3.25H6L7.5 4.75H13Q14 4.75 14 5.75V12Q14 13 13 13H3Q2 13 2 12Z");

    /// <summary>A sheet with a folded corner: a document, a file.</summary>
    public static VectorIcon Document { get; } = VectorIcon.Stroked("M4 1.75H9.5L12.5 4.75V14.25H4ZM9.5 1.75V4.75H12.5");

    /// <summary>A house: home, the start.</summary>
    public static VectorIcon Home { get; } = VectorIcon.Stroked("M2 7.5L8 2.5L14 7.5M3.75 6.25V13.5H12.25V6.25");

    /// <summary>A head and shoulders: a person, an account.</summary>
    public static VectorIcon Person { get; } = VectorIcon.Stroked(Circle(8, 5.25f, 2.75f) + "M2.75 14A5.25 5 0 0 1 13.25 14");

    /// <summary>A funnel: filter.</summary>
    public static VectorIcon Filter { get; } = VectorIcon.Stroked("M2 3H14L9.5 8.5V13L6.5 14.25V8.5Z");

    /// <summary>A circling arrow: reload, refresh.</summary>
    public static VectorIcon Refresh { get; } = VectorIcon.Stroked("M13.25 8A5.25 5.25 0 1 1 11.7 4.3M12 1.75V4.6H9.15");

    /// <summary>An arrow down onto a line: download, save to the device.</summary>
    public static VectorIcon Download { get; } = VectorIcon.Stroked("M8 2V10.75M4.5 7.25L8 10.75L11.5 7.25M3 13.75H13");

    /// <summary>An arrow up out of a tray: share, export.</summary>
    public static VectorIcon Share { get; } = VectorIcon.Stroked("M8 1.75V10M5 4.75L8 1.75L11 4.75M5.5 7H4V14H12V7H10.5");

    /// <summary>A window with a sidebar: show or hide the sidebar.</summary>
    public static VectorIcon Sidebar { get; } = VectorIcon.Stroked("M3.5 2.75H12.5Q14 2.75 14 4.25V11.75Q14 13.25 12.5 13.25H3.5Q2 13.25 2 11.75V4.25Q2 2.75 3.5 2.75ZM6.25 2.75V13.25");

    /// <summary>Four squares: show as a grid (of tiles, covers).</summary>
    public static VectorIcon Grid { get; } = VectorIcon.Stroked("M2.75 2.75H6.75V6.75H2.75ZM9.25 2.75H13.25V6.75H9.25ZM2.75 9.25H6.75V13.25H2.75ZM9.25 9.25H13.25V13.25H9.25Z");

    /// <summary>Three lines with bullets: show as a list.</summary>
    public static VectorIcon List { get; } = new(IconPart.Stroke("M6 4H13.75M6 8H13.75M6 12H13.75"), IconPart.Fill(Circle(2.75f, 4, 1) + Circle(2.75f, 8, 1) + Circle(2.75f, 12, 1)));

    /// <summary>A window in three columns: show in columns.</summary>
    public static VectorIcon Columns { get; } = VectorIcon.Stroked("M3.5 2.75H12.5Q14 2.75 14 4.25V11.75Q14 13.25 12.5 13.25H3.5Q2 13.25 2 11.75V4.25Q2 2.75 3.5 2.75ZM6 2.75V13.25M10 2.75V13.25");

    /// <summary>An i in a circle: information, details.</summary>
    public static VectorIcon Info { get; } = new(IconPart.Stroke(Circle(8, 8, 6.25f) + "M8 7.25V11.5"), IconPart.Fill(Circle(8, 4.85f, 1)));

    /// <summary>An exclamation mark in a triangle: a warning.</summary>
    public static VectorIcon Warning { get; } = new(IconPart.Stroke("M8 2L14.5 13.5H1.5ZM8 6.25V9.5"), IconPart.Fill(Circle(8, 11.6f, 0.95f)));

    /// <summary>A cross in a circle: an error, a failure.</summary>
    public static VectorIcon Error { get; } = VectorIcon.Stroked(Circle(8, 8, 6.25f) + "M5.75 5.75L10.25 10.25M10.25 5.75L5.75 10.25");

    /// <summary>A sun: light appearance.</summary>
    public static VectorIcon Sun { get; } = VectorIcon.Stroked(Circle(8, 8, 2.75f) + Rays(8, 8, 4.75f, 6.5f, 8));

    /// <summary>A crescent moon: dark appearance.</summary>
    public static VectorIcon Moon { get; } = VectorIcon.Stroked("M13.5 9.75A6 6 0 1 1 6.25 2.5A4.75 4.75 0 0 0 13.5 9.75Z");

    /// <summary>Every icon here with its name, in the order above: for a catalogue of them.</summary>
    public static IReadOnlyList<KeyValuePair<string, VectorIcon>> All { get; } =
    [
        new("Search", Search),
        new("Plus", Plus),
        new("Minus", Minus),
        new("Close", Close),
        new("Check", Check),
        new("ChevronDown", ChevronDown),
        new("ChevronUp", ChevronUp),
        new("ChevronLeft", ChevronLeft),
        new("ChevronRight", ChevronRight),
        new("More", More),
        new("Menu", Menu),
        new("Settings", Settings),
        new("Trash", Trash),
        new("Edit", Edit),
        new("Copy", Copy),
        new("Flag", Flag),
        new("Bookmark", Bookmark),
        new("Star", Star),
        new("Calendar", Calendar),
        new("Clock", Clock),
        new("Bell", Bell),
        new("Lock", Lock),
        new("Folder", Folder),
        new("Document", Document),
        new("Home", Home),
        new("Person", Person),
        new("Filter", Filter),
        new("Refresh", Refresh),
        new("Download", Download),
        new("Share", Share),
        new("Sidebar", Sidebar),
        new("Grid", Grid),
        new("List", List),
        new("Columns", Columns),
        new("Info", Info),
        new("Warning", Warning),
        new("Error", Error),
        new("Sun", Sun),
        new("Moon", Moon),
    ];

    /// <summary>A circle as SVG path data: two half arcs from its leftmost point.</summary>
    private static string Circle(float cx, float cy, float r) =>
        Data($"M{cx - r} {cy}A{r} {r} 0 1 0 {cx + r} {cy}A{r} {r} 0 1 0 {cx - r} {cy}Z");

    /// <summary>A gear's outline: eight square-topped teeth around the middle of the grid.</summary>
    private static string Gear()
    {
        var data = new StringBuilder();
        for (var tooth = 0; tooth < 8; tooth++)
        {
            var angle = tooth * MathF.PI / 4;
            Vertex(data, tooth == 0 ? 'M' : 'L', angle - 0.3f, 5.1f);
            Vertex(data, 'L', angle - 0.17f, 6.75f);
            Vertex(data, 'L', angle + 0.17f, 6.75f);
            Vertex(data, 'L', angle + 0.3f, 5.1f);
        }
        return data.Append('Z').ToString();
    }

    /// <summary>A star's outline: <paramref name="points"/> points between two radii.</summary>
    private static string StarOutline(float cx, float cy, float outer, float inner, int points = 5)
    {
        var data = new StringBuilder();
        for (var i = 0; i < points * 2; i++)
        {
            // From the top, going round.
            var angle = (i * MathF.PI / points) - (MathF.PI / 2);
            var r = i % 2 == 0 ? outer : inner;
            data.Append(i == 0 ? 'M' : 'L').Append(Number(cx + (r * MathF.Cos(angle)))).Append(' ').Append(Number(cy + (r * MathF.Sin(angle))));
        }
        return data.Append('Z').ToString();
    }

    /// <summary><paramref name="count"/> rays around a point, from one radius to another.</summary>
    private static string Rays(float cx, float cy, float from, float to, int count)
    {
        var data = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            var angle = i * 2 * MathF.PI / count;
            var (sin, cos) = MathF.SinCos(angle);
            data.Append('M').Append(Number(cx + (from * cos))).Append(' ').Append(Number(cy + (from * sin)))
                .Append('L').Append(Number(cx + (to * cos))).Append(' ').Append(Number(cy + (to * sin)));
        }
        return data.ToString();
    }

    private static void Vertex(StringBuilder data, char command, float angle, float radius)
    {
        var (sin, cos) = MathF.SinCos(angle);
        data.Append(command).Append(Number(8 + (radius * cos))).Append(' ').Append(Number(8 + (radius * sin)));
    }

    private static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Data(FormattableString data) => data.ToString(CultureInfo.InvariantCulture);
}
