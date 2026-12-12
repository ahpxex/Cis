using Cis.UI;

namespace Cis.Todo;

/// <summary>
/// The app's colors and icons. The colors that depend on the theme are methods of it, for <c>Themed</c>:
/// <c>background: Themed(Palette.Sidebar)</c>.
/// </summary>
public static class Palette
{
    public static Color Of(ListColor color) => color switch
    {
        ListColor.Red => Color.FromRgb(255, 59, 48),
        ListColor.Orange => Color.FromRgb(255, 149, 0),
        ListColor.Yellow => Color.FromRgb(240, 186, 0),
        ListColor.Green => Color.FromRgb(52, 199, 89),
        ListColor.Purple => Color.FromRgb(175, 82, 222),
        ListColor.Brown => Color.FromRgb(162, 132, 94),
        _ => Color.FromRgb(0, 122, 255),
    };

    public static Color Of(SmartList list) => list switch
    {
        SmartList.Today => Color.FromRgb(0, 122, 255),
        SmartList.Scheduled => Color.FromRgb(255, 59, 48),
        SmartList.All => Color.FromRgb(88, 88, 94),
        SmartList.Flagged => Color.FromRgb(255, 149, 0),
        _ => Color.FromRgb(142, 142, 147),
    };

    public static VectorIcon IconOf(SmartList list) => list switch
    {
        SmartList.Today => TodoIcons.Today,
        SmartList.Scheduled => Icons.Calendar,
        SmartList.All => TodoIcons.Tray,
        SmartList.Flagged => Icons.Flag,
        _ => Icons.Check,
    };

    /// <summary>The color of a date that has passed, and of a flag.</summary>
    public static readonly Color Overdue = Color.FromRgb(255, 59, 48);

    public static readonly Color FlagColor = Color.FromRgb(255, 149, 0);

    /// <summary>Text of less importance, from the theme.</summary>
    public static Color Secondary(Theme theme) => theme.SecondaryForeground;

    public static bool IsDark(Theme theme) => theme.Background.R + theme.Background.G + theme.Background.B < 1.5f;

    /// <summary>The sidebar's ground: a little darker than the list beside it.</summary>
    public static Color Sidebar(Theme theme) => IsDark(theme) ? Color.FromRgb(36, 36, 40) : Color.FromRgb(236, 236, 240);

    /// <summary>The pane the reminders are in.</summary>
    public static Color Pane(Theme theme) => IsDark(theme) ? Color.FromRgb(28, 28, 30) : Colors.White;

    /// <summary>A tile at rest, a shade off the sidebar.</summary>
    public static Color Tile(Theme theme) => IsDark(theme) ? Color.FromRgb(58, 58, 62) : Color.FromRgb(250, 250, 252);

    /// <summary>The row of the list shown, in the sidebar.</summary>
    public static Color SidebarSelection(Theme theme) => IsDark(theme) ? new Color(1, 1, 1, 0.12f) : new Color(0, 0, 0, 0.09f);

    /// <summary>The reminder chosen, in the list.</summary>
    public static Color RowSelection(Theme theme) => IsDark(theme) ? new Color(0.25f, 0.5f, 1f, 0.22f) : new Color(0, 0.48f, 1f, 0.09f);

    /// <summary>The lines between reminders.</summary>
    public static Color Separator(Theme theme) => IsDark(theme) ? new Color(1, 1, 1, 0.10f) : new Color(0, 0, 0, 0.09f);
}
