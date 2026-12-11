using Cis.Text;
using Cis.UI;

namespace Cis.DevTools;

/// <summary>DevTools' colors and fonts. Those that depend on the theme are methods of it, for <c>Themed</c>.</summary>
public static class Palette
{
    /// <summary>Numbers, ids and values: set in a monospaced face where one is installed.</summary>
    public static readonly FontDescription Code = new(["SF Mono", "Menlo", "Courier New"]);

    public const float SmallSize = 12;

    /// <summary>The height of the strips over the panes, the same whether they hold buttons or only words.</summary>
    public const float HeaderHeight = 38;

    public static bool IsDark(Theme theme) => theme.Background.R + theme.Background.G + theme.Background.B < 1.5f;

    /// <summary>The toolbar's and the panes' headers' ground, a shade off the panes.</summary>
    public static Color Bar(Theme theme) => IsDark(theme) ? Color.FromRgb(38, 38, 42) : Color.FromRgb(240, 240, 243);

    /// <summary>The lines between parts of the window.</summary>
    public static Color Separator(Theme theme) => IsDark(theme) ? new Color(1, 1, 1, 0.12f) : new Color(0, 0, 0, 0.12f);

    /// <summary>An element's type, in its row of the tree.</summary>
    public static Color TypeName(Theme theme) => IsDark(theme) ? Color.FromRgb(120, 180, 255) : Color.FromRgb(20, 90, 190);

    /// <summary>The connection made, and waited for.</summary>
    public static readonly Color Connected = Color.FromRgb(52, 199, 89);

    public static readonly Color Waiting = Color.FromRgb(255, 159, 10);

    // The box model's layers, as browsers' developer tools color them.
    public static Color MarginBox(Theme theme) => IsDark(theme) ? Color.FromRgb(92, 70, 40) : Color.FromRgb(249, 204, 157);

    public static Color BorderBox(Theme theme) => IsDark(theme) ? Color.FromRgb(90, 84, 46) : Color.FromRgb(253, 221, 155);

    public static Color PaddingBox(Theme theme) => IsDark(theme) ? Color.FromRgb(56, 80, 50) : Color.FromRgb(195, 208, 139);

    public static Color ContentBox(Theme theme) => IsDark(theme) ? Color.FromRgb(42, 72, 100) : Color.FromRgb(139, 182, 194);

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

    public static Color ErrorRow(Theme theme) => IsDark(theme) ? new Color(1, 0.62f, 0.04f, 0.10f) : new Color(1, 0.62f, 0.04f, 0.08f);

    /// <summary>The row clicked in a list that isn't a tree.</summary>
    public static Color Selection(Theme theme) => theme.Selection;

    /// <summary>The cards of the performance pane, a shade off the pane.</summary>
    public static Color Card(Theme theme) => IsDark(theme) ? Color.FromRgb(44, 44, 48) : Color.FromRgb(255, 255, 255);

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
