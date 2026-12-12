using Cis.Platform;
using Cis.Text;
using Cis.UI;

namespace Cis.DevTools;

/// <summary>DevTools' colors and fonts. Those that depend on the theme are methods of it, for <c>Themed</c>.</summary>
public static class Palette
{
    /// <summary>Numbers, ids and values: set in a monospaced face where one is installed.</summary>
    public static readonly FontDescription Code = new(["SF Mono", "Menlo", "Courier New"]);

    /// <summary>The size of secondary text: notes, counts, flags, values in the details.</summary>
    public const float SmallSize = 11;

    /// <summary>The height of the toolbar at the top of the window.</summary>
    public const float ToolbarHeight = 40;

    /// <summary>The height of the strips over the panes, the same whether they hold buttons or only words.</summary>
    public const float HeaderHeight = 30;

    /// <summary>The height of a row of the element tree and of the lists in the lower pane.</summary>
    public const float RowHeight = 20;

    /// <summary>
    /// DevTools' theme for the system's appearance: the framework's, made dense as developer tools are (smaller type,
    /// tighter controls) and with panes on the plainest ground, so the bars over them and the lines between them read
    /// as structure.
    /// </summary>
    public static Theme ThemeFor(ColorScheme scheme) => scheme == ColorScheme.Dark ? s_dark : s_light;

    private static readonly Theme s_light = Theme.Light with
    {
        Background = Color.FromRgb(255, 255, 255),
        Surface = Color.FromRgb(255, 255, 255),
        Foreground = Color.FromRgb(29, 29, 31),
        SecondaryForeground = Color.FromRgb(110, 110, 118),
        Border = Color.FromRgb(214, 214, 219),
        ControlFill = Color.FromRgb(255, 255, 255),
        ControlFillHover = Color.FromRgb(0, 0, 0).WithAlpha(0.06f),
        ControlFillPressed = Color.FromRgb(0, 0, 0).WithAlpha(0.11f),
        FontSize = 12,
        TitleFontSize = 13,
        ControlPadding = new Thickness(8, 3),
        ControlCornerRadius = 5,
        ScrollBarWidth = 5,
    };

    private static readonly Theme s_dark = Theme.Dark with
    {
        Background = Color.FromRgb(30, 30, 33),
        Surface = Color.FromRgb(40, 40, 44),
        Foreground = Color.FromRgb(228, 228, 232),
        SecondaryForeground = Color.FromRgb(150, 150, 158),
        Border = Color.FromRgb(66, 66, 72),
        ControlFill = Color.FromRgb(48, 48, 53),
        ControlFillHover = Color.FromRgb(255, 255, 255).WithAlpha(0.08f),
        ControlFillPressed = Color.FromRgb(255, 255, 255).WithAlpha(0.14f),
        FontSize = 12,
        TitleFontSize = 13,
        ControlPadding = new Thickness(8, 3),
        ControlCornerRadius = 5,
        ScrollBarWidth = 5,
    };

    public static bool IsDark(Theme theme) => theme.Background.R + theme.Background.G + theme.Background.B < 1.5f;

    /// <summary>The toolbar's and the panes' headers' ground, a shade off the panes.</summary>
    public static Color Bar(Theme theme) => IsDark(theme) ? Color.FromRgb(40, 40, 44) : Color.FromRgb(246, 246, 248);

    /// <summary>The lines between parts of the window.</summary>
    public static Color Separator(Theme theme) => IsDark(theme) ? new Color(1, 1, 1, 0.10f) : new Color(0, 0, 0, 0.10f);

    /// <summary>The ground of a toggle that is on (picking): the accent, faint.</summary>
    public static Color Toggled(Theme theme) => theme.Accent.WithAlpha(IsDark(theme) ? 0.24f : 0.13f);

    /// <summary>The well a segmented control's segments sit in, and the chosen segment on it.</summary>
    public static Color Well(Theme theme) => IsDark(theme) ? new Color(1, 1, 1, 0.07f) : new Color(0, 0, 0, 0.06f);

    public static Color ChosenSegment(Theme theme) => IsDark(theme) ? Color.FromRgb(78, 78, 84) : Color.FromRgb(255, 255, 255);

    // The element tree's words, colored as the markup of a web inspector: the type as a tag, the name as a string.

    /// <summary>An element's type.</summary>
    public static Color TypeName(Theme theme) => IsDark(theme) ? Color.FromRgb(252, 95, 163) : Color.FromRgb(155, 35, 147);

    /// <summary>An element's name, quoted.</summary>
    public static Color NameText(Theme theme) => IsDark(theme) ? Color.FromRgb(252, 106, 93) : Color.FromRgb(196, 26, 22);

    /// <summary>A small rounded badge's ground and words: an element's flags, an event's kind.</summary>
    public static Color Badge(Theme theme) => IsDark(theme) ? new Color(1, 1, 1, 0.09f) : new Color(0, 0, 0, 0.055f);

    public static Color BadgeText(Theme theme) => theme.SecondaryForeground;

    /// <summary>The connection made, and waited for.</summary>
    public static readonly Color Connected = Color.FromRgb(52, 199, 89);

    public static readonly Color Waiting = Color.FromRgb(255, 159, 10);

    // The box model's layers, as browsers' developer tools color them.
    public static Color MarginBox(Theme theme) => IsDark(theme) ? Color.FromRgb(92, 70, 40) : Color.FromRgb(249, 204, 157);

    public static Color BorderBox(Theme theme) => IsDark(theme) ? Color.FromRgb(90, 84, 46) : Color.FromRgb(253, 221, 155);

    public static Color PaddingBox(Theme theme) => IsDark(theme) ? Color.FromRgb(56, 80, 50) : Color.FromRgb(195, 208, 139);

    public static Color ContentBox(Theme theme) => IsDark(theme) ? Color.FromRgb(42, 72, 100) : Color.FromRgb(139, 182, 194);

    /// <summary>The edge of each of the box model's layers.</summary>
    public static Color BoxEdge(Theme theme) => IsDark(theme) ? new Color(0, 0, 0, 0.35f) : new Color(0, 0, 0, 0.14f);

    /// <summary>The text on the box model's layers, dark on their light colors and light on their dark ones.</summary>
    public static Color OnBox(Theme theme) => IsDark(theme) ? Color.FromRgb(235, 235, 240) : Color.FromRgb(30, 30, 34);

    // A frame's parts in the timeline.
    public static readonly Color Before = Color.FromRgb(175, 82, 222);

    public static readonly Color Layout = Color.FromRgb(10, 132, 255);

    public static readonly Color Compose = Color.FromRgb(48, 176, 90);

    public static Color Rest(Theme theme) => IsDark(theme) ? Color.FromRgb(110, 110, 118) : Color.FromRgb(170, 170, 178);

    /// <summary>The line at a frame's budget at 60 Hz.</summary>
    public static readonly Color Budget = Color.FromRgb(255, 69, 58);

    /// <summary>The mark on what the app wrote to standard error, and the ground of its row; a warning's red.</summary>
    public static Color ErrorText(Theme theme) => IsDark(theme) ? Color.FromRgb(255, 120, 110) : Color.FromRgb(200, 30, 30);

    public static Color ErrorRow(Theme theme) => IsDark(theme) ? new Color(1, 0.35f, 0.3f, 0.09f) : new Color(1, 0.23f, 0.19f, 0.055f);

    /// <summary>The row clicked in a list that isn't a tree.</summary>
    public static Color Selection(Theme theme) => theme.Selection;

    /// <summary>The cards of the performance pane, a shade off the pane.</summary>
    public static Color Card(Theme theme) => IsDark(theme) ? Color.FromRgb(38, 38, 42) : Color.FromRgb(250, 250, 251);

    // The charts' series: one color for each measure, and a second for the second line of a chart.
    public static readonly Color CpuSeries = Color.FromRgb(10, 132, 255);

    public static readonly Color MemorySeries = Color.FromRgb(175, 82, 222);

    public static readonly Color HeapSeries = Color.FromRgb(255, 159, 10);

    public static readonly Color AllocationSeries = Color.FromRgb(48, 176, 90);

    public static readonly Color WaitSeries = Color.FromRgb(255, 69, 58);

    public static readonly Color FpsSeries = Color.FromRgb(90, 200, 250);

    public static readonly Color ThreadSeries = Color.FromRgb(142, 142, 147);

    /// <summary>A chart's grid lines.</summary>
    public static Color Grid(Theme theme) => IsDark(theme) ? new Color(1, 1, 1, 0.08f) : new Color(0, 0, 0, 0.07f);
}
