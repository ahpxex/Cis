using Cis.Platform;
using Cis.UI;

namespace Cis.Todo;

/// <summary>
/// The app's colors and icons. The colors that depend on the theme are methods of it, for <c>Themed</c>:
/// <c>background: Themed(Palette.Sidebar)</c>.
/// </summary>
/// <remarks>
/// The lists' colors (<see cref="Of(ListColor)"/>, <see cref="Of(SmartList)"/>) are drawn as the theme has them through
/// the methods for what they color: <see cref="Text"/> for words, <see cref="Mark"/> for icons and discs,
/// <see cref="Accented"/> for a control in one. In a high contrast theme of the system's
/// (<see cref="Theme.HighContrastColors"/>) they give way to the theme's colors, whose roles are all the system pairs:
/// words and marks in its text color, controls in its accent, what is wrong in its error color, and a chosen reminder
/// outlined in the accent rather than tinted. Where the user asks for more contrast without the system's colors
/// (<see cref="Theme.HasIncreasedContrast"/>), they are made to reach the ratios the theme's own colors reach then:
/// 4.5:1 as words, 3:1 as marks (<see cref="Theme.EnsureContrast"/>), tints twice as opaque. The raw colors are what
/// the color picker offers and what is printed on paper.
/// </remarks>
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

    /// <summary>Whether <paramref name="theme"/> is in the colors of a high contrast theme of the system's, to which the app's own give way.</summary>
    public static bool InHighContrast(Theme theme) => theme.HighContrastColors is not null;

    /// <summary>Whether the user asks for more contrast in the app's own colors (not the system's).</summary>
    private static bool MoreContrast(Theme theme) => theme.HasIncreasedContrast && !InHighContrast(theme);

    /// <summary>
    /// Words in <paramref name="color"/> (a list's title and count, a section's heading, a priority's marks): the theme's
    /// text color in high contrast, reaching 4.5:1 where the user asks for more contrast.
    /// </summary>
    public static Color Text(Theme theme, Color color) =>
        InHighContrast(theme) ? theme.Foreground : MoreContrast(theme) ? theme.EnsureContrast(color, 4.5f) : color;

    /// <summary>
    /// An icon or a disc in <paramref name="color"/> (a flag, a list's disc): the theme's text color in high contrast,
    /// reaching 3:1 where the user asks for more contrast, as the theme's own marks do.
    /// </summary>
    public static Color Mark(Theme theme, Color color) =>
        InHighContrast(theme) ? theme.Foreground : MoreContrast(theme) ? theme.EnsureContrast(color, 3f) : color;

    /// <summary>
    /// The theme of a control drawn in <paramref name="color"/> (a reminder's check box in its list's, the flag button
    /// in the flag's): the theme as it is in high contrast, whose accent the system pairs with its text; the accent made
    /// to keep the theme's contrast (<see cref="Theme.WithAccent"/>) where the user asks for more.
    /// </summary>
    public static Theme Accented(Theme theme, Color color) =>
        InHighContrast(theme) ? theme : MoreContrast(theme) ? theme.WithAccent(color) : theme with { Accent = color };

    /// <summary>Words saying a reminder is overdue, and the buttons that delete: the theme's error color in high contrast.</summary>
    public static Color Warning(Theme theme) => InHighContrast(theme) ? theme.Error : Text(theme, Overdue);

    /// <summary>Text of less importance, from the theme.</summary>
    public static Color Secondary(Theme theme) => theme.SecondaryForeground;

    public static bool IsDark(Theme theme) => theme.ColorScheme == ColorScheme.Dark;

    /// <summary>The sidebar's ground: the theme's muted tone, set off from the list beside it.</summary>
    public static Color Sidebar(Theme theme) => theme.Muted;

    /// <summary>The pane the reminders are in.</summary>
    public static Color Pane(Theme theme) => theme.Background;

    /// <summary>A tile at rest: a raised control on the sidebar; in high contrast, the controls' face, edged (see <see cref="TileEdge"/>).</summary>
    public static Color Tile(Theme theme) =>
        InHighContrast(theme) ? theme.ControlFill : IsDark(theme) ? Color.Lerp(theme.ControlFill, theme.Foreground, 0.06f) : theme.ControlFill;

    /// <summary>
    /// A smart list's tile, <paramref name="shown"/> or not: filled with the list's color while shown; in high contrast,
    /// with the accent, as what is chosen is there.
    /// </summary>
    public static Color Tile(Theme theme, SmartList list, bool shown) =>
        !shown ? Tile(theme) : InHighContrast(theme) ? theme.Accent : MoreContrast(theme) ? theme.WithAccent(Of(list)).Accent : Of(list);

    /// <summary>What is drawn on a shown tile: white on the list's color, the accent's text color in high contrast.</summary>
    public static Color OnTile(Theme theme) => InHighContrast(theme) ? theme.AccentForeground : Colors.White;

    /// <summary>
    /// The edge of a smart list's tile: none, as its tone sets it off the sidebar; the theme's lines where the user asks
    /// for more contrast, as a tone barely apart from the sidebar's is then too little; and in high contrast, where the
    /// sidebar and the tiles are the one window color, the controls' outline.
    /// </summary>
    public static Color TileEdge(Theme theme) =>
        InHighContrast(theme) ? theme.ControlBorder : MoreContrast(theme) ? theme.Border : Colors.Transparent;

    /// <summary>The row of the list a dragged reminder would go to, in the sidebar: a tint the row's words read on in high contrast too.</summary>
    public static Color DropTarget(Theme theme) => InHighContrast(theme) ? theme.ControlFillPressed : theme.SelectedFill;

    /// <summary>
    /// The reminder chosen, in the list: a tint of the accent, twice as opaque where the user asks for more contrast,
    /// as the theme's tints are; none in high contrast, where it is outlined instead (<see cref="RowOutline"/>), as the
    /// row's text boxes are in the window's colors.
    /// </summary>
    public static Color RowSelection(Theme theme) =>
        InHighContrast(theme) ? Colors.Transparent : theme.Accent.WithAlpha((IsDark(theme) ? 0.22f : 0.09f) * (MoreContrast(theme) ? 2 : 1));

    /// <summary>The width of the outline around a reminder's row: in high contrast only, where it says which is chosen.</summary>
    public static float RowOutlineWidth(Theme theme) => InHighContrast(theme) ? 2 : 0;

    /// <summary>The outline around the reminder chosen, in high contrast: the accent.</summary>
    public static Color RowOutline(Theme theme) => InHighContrast(theme) ? theme.Accent : Colors.Transparent;

    /// <summary>The lines between reminders.</summary>
    public static Color Separator(Theme theme) => theme.Border;
}
