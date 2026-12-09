namespace Cis.Todo;

/// <summary>The lists that gather reminders from every list by what they are: due, flagged, done.</summary>
public enum SmartList
{
    /// <summary>Due today, or overdue, and not done.</summary>
    Today,

    /// <summary>With a due day and not done, by day.</summary>
    Scheduled,

    /// <summary>Not done, in every list.</summary>
    All,

    /// <summary>Flagged and not done.</summary>
    Flagged,

    /// <summary>Done, the latest first.</summary>
    Completed,
}
