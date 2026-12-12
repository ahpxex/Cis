using System.Collections.ObjectModel;
using Cis.Reactive;

namespace Cis.Todo;

/// <summary>
/// Everything the app keeps: the lists and the reminders in them, in the order they were made, and what day it is.
/// Reading <see cref="Lists"/>, <see cref="Reminders"/>, a count or a query while tracking ties the reader to the
/// changes that affect what it read. The lists and reminders are reactive lists, changed item by item: the sidebar's
/// rows follow the lists one by one, and what is worked out from the reminders (a smart list, a day's section) is
/// worked out afresh when they change.
/// </summary>
public sealed class TodoStore
{
    private readonly Func<DateTimeOffset> _now;
    private int _nextId = 1;

    /// <param name="today">The day it is; the app moves it on at midnight.</param>
    /// <param name="now">The time, for when reminders are made and done.</param>
    public TodoStore(DateOnly today, Func<DateTimeOffset> now)
    {
        ArgumentNullException.ThrowIfNull(now);
        _now = now;
        Today = new Signal<DateOnly>(today);
    }

    /// <summary>A store that follows the system's clock.</summary>
    public static TodoStore FromClock() => new(DateOnly.FromDateTime(DateTime.Now), () => DateTimeOffset.Now);

    public Signal<DateOnly> Today { get; }

    public ReactiveList<ReminderList> Lists { get; } = new();

    public ReactiveList<Reminder> Reminders { get; } = new();

    /// <summary>The ids the store gives out next; kept with the data, so ids stay unique across runs.</summary>
    public int NextId
    {
        get => _nextId;
        internal set => _nextId = value;
    }

    public DateTimeOffset Now => _now();

    // ---- Changes ---------------------------------------------------------------------------------------------------

    /// <summary>Makes a list after the others, in <paramref name="color"/> or the next color after the last list's.</summary>
    public ReminderList AddList(string name, ListColor? color = null)
    {
        var list = new ReminderList(_nextId++, name, color ?? NextColor(Lists.Peek()));
        Lists.Add(list);
        return list;
    }

    private static ListColor NextColor(ReadOnlyCollection<ReminderList> lists) =>
        lists.Count == 0 ? ListColor.Blue : (ListColor)(((int)lists[^1].Color.Peek() + 1) % Enum.GetValues<ListColor>().Length);

    /// <summary>Removes a list with every reminder in it.</summary>
    public void RemoveList(ReminderList list)
    {
        Reactive.Reactive.Batch(() =>
        {
            Reminders.RemoveAll(reminder => reminder.List == list);
            Lists.Remove(list);
        });
    }

    /// <summary>Makes a reminder in <paramref name="list"/>: right after <paramref name="after"/>, or after all.</summary>
    public Reminder AddReminder(ReminderList list, string title = "", Reminder? after = null)
    {
        ArgumentNullException.ThrowIfNull(list);
        var reminder = new Reminder(_nextId++, list, title, _now());
        var index = after is null ? -1 : Reminders.Peek().IndexOf(after);
        Reminders.Insert(index < 0 ? Reminders.Peek().Count : index + 1, reminder);
        return reminder;
    }

    public void Remove(Reminder reminder) => Reminders.Remove(reminder);

    /// <summary>Ticks a reminder off (now) or puts it back to do.</summary>
    public void SetDone(Reminder reminder, bool done)
    {
        if (reminder.Completed.Peek() is not null == done) return;
        reminder.Completed.Value = done ? _now() : null;
    }

    /// <summary>Removes the reminders done in <paramref name="list"/>, or in every list.</summary>
    public void ClearCompleted(ReminderList? list = null) =>
        Reminders.RemoveAll(reminder => (list is null || reminder.List == list) && reminder.Completed.Peek() is not null);

    // ---- Reading ---------------------------------------------------------------------------------------------------

    /// <summary>Whether <paramref name="reminder"/> belongs in <paramref name="list"/>.</summary>
    public bool Belongs(SmartList list, Reminder reminder) => list switch
    {
        SmartList.Today => !reminder.IsDone && reminder.Due.Value is { } due && due <= Today.Value,
        SmartList.Scheduled => !reminder.IsDone && reminder.Due.Value is not null,
        SmartList.All => !reminder.IsDone,
        SmartList.Flagged => !reminder.IsDone && reminder.Flagged.Value,
        _ => reminder.IsDone,
    };

    public int Count(SmartList list)
    {
        var count = 0;
        foreach (var reminder in Reminders)
        {
            if (Belongs(list, reminder)) count++;
        }
        return count;
    }

    /// <summary>How many reminders in <paramref name="list"/> are still to do.</summary>
    public int Count(ReminderList list)
    {
        var count = 0;
        foreach (var reminder in Reminders)
        {
            if (reminder.List == list && !reminder.IsDone) count++;
        }
        return count;
    }

    /// <summary>How many reminders in <paramref name="list"/>, or in every list, are done.</summary>
    public int CountDone(ReminderList? list = null)
    {
        var count = 0;
        foreach (var reminder in Reminders)
        {
            if ((list is null || reminder.List == list) && reminder.IsDone) count++;
        }
        return count;
    }

    /// <summary>The reminders whose title or notes hold <paramref name="text"/>, ignoring case, done or not.</summary>
    public IEnumerable<Reminder> Search(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return [];
        return Reminders.Where(reminder =>
            reminder.Title.Value.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
            reminder.Notes.Value.Contains(text, StringComparison.CurrentCultureIgnoreCase));
    }
}
