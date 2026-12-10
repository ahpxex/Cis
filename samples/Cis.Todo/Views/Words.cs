using System.Globalization;

namespace Cis.Todo;

/// <summary>How the app says days and priorities.</summary>
public static class Words
{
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

    /// <summary>The Monday after <paramref name="today"/> (a week on, on a Monday).</summary>
    public static DateOnly NextMonday(DateOnly today)
    {
        var days = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        return today.AddDays(days == 0 ? 7 : days);
    }

    /// <summary>The marks before a title: one to three exclamation marks.</summary>
    public static string Marks(Priority priority) => priority switch
    {
        Priority.Low => "!",
        Priority.Medium => "!!",
        Priority.High => "!!!",
        _ => "",
    };

    /// <summary>What the marks say, for assistive technology: "High priority".</summary>
    public static string PriorityName(Priority priority) => priority switch
    {
        Priority.Low => "Low priority",
        Priority.Medium => "Medium priority",
        Priority.High => "High priority",
        _ => "No priority",
    };
}
