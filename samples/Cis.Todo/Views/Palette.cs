using System.Globalization;
using Cis.UI;

namespace Cis.Todo;

/// <summary>The app's colors, from the theme where it has them, and the words it shows for days.</summary>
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

    public static Icon IconOf(SmartList list) => list switch
    {
        SmartList.Today => Icon.CalendarToday,
        SmartList.Scheduled => Icon.Calendar,
        SmartList.All => Icon.Tray,
        SmartList.Flagged => Icon.Flag,
        _ => Icon.Checkmark,
    };

    public static string NameOf(SmartList list) => list.ToString();

    /// <summary>The color of a date that has passed, and of a flag.</summary>
    public static readonly Color Overdue = Color.FromRgb(255, 59, 48);

    public static readonly Color FlagColor = Color.FromRgb(255, 149, 0);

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

    /// <summary>A day as a list says it: Today, Tomorrow, Yesterday, a weekday within the week, else the date.</summary>
    public static string Day(DateOnly day, DateOnly today)
    {
        var days = day.DayNumber - today.DayNumber;
        return days switch
        {
            0 => "Today",
            1 => "Tomorrow",
            -1 => "Yesterday",
            > 1 and < 7 => day.ToString("dddd", CultureInfo.InvariantCulture),
            _ when day.Year == today.Year => day.ToString("ddd, MMM d", CultureInfo.InvariantCulture),
            _ => day.ToString("MMM d, yyyy", CultureInfo.InvariantCulture),
        };
    }

    /// <summary>A day as a heading says it: in full, after Today and Tomorrow.</summary>
    public static string DayHeading(DateOnly day, DateOnly today) => (day.DayNumber - today.DayNumber) switch
    {
        0 => "Today",
        1 => "Tomorrow",
        _ => day.ToString(day.Year == today.Year ? "dddd, MMMM d" : "dddd, MMMM d, yyyy", CultureInfo.InvariantCulture),
    };

    /// <summary>The marks before a title: one to three exclamation marks.</summary>
    public static string Marks(Priority priority) => priority switch
    {
        Priority.Low => "!",
        Priority.Medium => "!!",
        Priority.High => "!!!",
        _ => "",
    };
}
