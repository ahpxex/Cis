using Cis.Platform;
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

    public static bool IsDark(Theme theme) => theme.ColorScheme == ColorScheme.Dark;

    /// <summary>The sidebar's ground: the theme's muted tone, set off from the list beside it.</summary>
    public static Color Sidebar(Theme theme) => theme.Muted;

    /// <summary>The pane the reminders are in.</summary>
    public static Color Pane(Theme theme) => theme.Background;

    /// <summary>A tile at rest: a raised control on the sidebar.</summary>
    public static Color Tile(Theme theme) => IsDark(theme) ? Color.Lerp(theme.ControlFill, theme.Foreground, 0.06f) : theme.ControlFill;

    /// <summary>The row of the list shown, in the sidebar.</summary>
    public static Color SidebarSelection(Theme theme) => theme.SelectedFill;

    /// <summary>The reminder chosen, in the list: a tint of the accent.</summary>
    public static Color RowSelection(Theme theme) => theme.Accent.WithAlpha(IsDark(theme) ? 0.22f : 0.09f);

    /// <summary>The lines between reminders.</summary>
    public static Color Separator(Theme theme) => theme.Border;
}
