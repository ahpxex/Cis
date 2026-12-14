using Cis.Reactive;

namespace Cis.Todo;

/// <summary>How much a reminder matters: shown as one to three exclamation marks before its title.</summary>
public enum Priority
{
    None,
    Low,
    Medium,
    High,
}

/// <summary>
/// Something to do, in a list: what it is, notes on it, the day it is due, whether it is flagged and how much it
/// matters, and when it was done. Each is a signal, so whatever shows it follows it.
/// </summary>
public sealed class Reminder
{
    private readonly Signal<ReminderList> _list;

    internal Reminder(int id, ReminderList list, string title, DateTimeOffset created)
    {
        Id = id;
        _list = new Signal<ReminderList>(list);
        Title = new Signal<string>(title);
        Created = created;
    }

    /// <summary>Tells reminders apart, also two with the same title: rows showing them are kept by it.</summary>
    public int Id { get; }

    /// <summary>The list it is in (moved through <see cref="TodoStore.Move"/>); read while tracking, it ties the reader to a move.</summary>
    public ReminderList List
    {
        get => _list.Value;
        internal set => _list.Value = value;
    }

    public DateTimeOffset Created { get; }

    public Signal<string> Title { get; }

    public Signal<string> Notes { get; } = new("");

    /// <summary>The day it is due, if it has one.</summary>
    public Signal<DateOnly?> Due { get; } = new(null);

    public Signal<bool> Flagged { get; } = new(false);

    public Signal<Priority> Priority { get; } = new(Cis.Todo.Priority.None);

    /// <summary>When it was ticked off, or null while it is still to do (set through <see cref="TodoStore.SetDone"/>).</summary>
    public Signal<DateTimeOffset?> Completed { get; } = new(null);

    /// <summary>Whether its title is empty or only spaces: a reminder not yet written.</summary>
    public bool IsBlank => string.IsNullOrWhiteSpace(Title.Value);

    /// <summary>Whether it is done.</summary>
    public bool IsDone => Completed.Value is not null;

    /// <summary>Whether it is due before <paramref name="today"/> and not done.</summary>
    public bool IsOverdue(DateOnly today) => !IsDone && Due.Value is { } due && due < today;

    public override string ToString() => Title.Peek();
}
