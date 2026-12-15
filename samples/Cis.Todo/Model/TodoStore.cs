using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Cis.Reactive;

namespace Cis.Todo;

/// <summary>
/// Everything the app keeps: the lists and the reminders in them, in the order they were made, and what day it is.
/// Reading <see cref="Lists"/>, <see cref="Reminders"/>, a count or a query while tracking ties the reader to the
/// changes that affect what it read. The lists and reminders are reactive lists, changed item by item: the sidebar's
/// rows follow the lists one by one, and what is worked out from the reminders (a smart list, a day's section) is
/// worked out afresh when they change.
/// </summary>
/// <remarks>
/// The counts (<see cref="Count(SmartList)"/>, <see cref="Count(ReminderList)"/>, <see cref="CountDone"/>) are kept as
/// the reminders change rather than counted when read, so a change costs what it touched however many reminders there
/// are: each reminder has an effect of its own that moves its one from the counts it left to those it joined, and the
/// reminders that come or go are noted as the list tells of them and counted or let go once it has changed. Like
/// anything an effect keeps, they are up to date once the change that touched them is over: read in the middle of a
/// batch, they are as they were before it.
/// </remarks>
public sealed class TodoStore
{
    private readonly Func<DateTimeOffset> _now;
    private int _nextId = 1;
    // By SmartList: how many reminders are in each.
    private readonly Signal<int>[] _smartCounts;
    // By list: how many reminders in it are to do and done; they last as long as the list.
    private readonly ConditionalWeakTable<ReminderList, ListCounts> _listCounts = new();
    // The reminders counted, with what each was last counted in.
    private readonly Dictionary<Reminder, Counted> _counted = [];
    // The reminders as the list last told of them, to know which ones a removal took.
    private readonly List<Reminder> _told = [];
    // The reminders that came (true) or went (false) since they were last counted, in order.
    private readonly List<(Reminder Reminder, bool Came)> _comings = [];
    // Moved on as reminders come or go: what has the ones noted counted runs then.
    private readonly Signal<int> _cameOrWent = new(0);

    /// <param name="today">The day it is; the app moves it on at midnight.</param>
    /// <param name="now">The time, for when reminders are made and done.</param>
    public TodoStore(DateOnly today, Func<DateTimeOffset> now)
    {
        ArgumentNullException.ThrowIfNull(now);
        _now = now;
        Today = new Signal<DateOnly>(today);
        _smartCounts = new Signal<int>[Enum.GetValues<SmartList>().Length];
        for (var i = 0; i < _smartCounts.Length; i++) _smartCounts[i] = new Signal<int>(0);
        // The store lasts as long as what it keeps: its effects belong to no block that could end before it.
        _ = Reminders.Follow(OnRemindersChanged);
        Reactive.Reactive.Detached(this, static self => _ = new Effect(self.CountComings));
    }

    /// <summary>A store that follows the system's clock.</summary>
    public static TodoStore FromClock() => new(DateOnly.FromDateTime(DateTime.Now), () => DateTimeOffset.Now);

    public Signal<DateOnly> Today { get; }

    public ReactiveList<ReminderList> Lists { get; } = new();

    public ReactiveList<Reminder> Reminders { get; } = new();

    /// <summary>
    /// The file the reminders were last exported to, which File › Export Again writes again wherever it went
    /// (<see cref="Export.Again"/>); null before any export, where the platform keeps no bookmarks, or once it's gone.
    /// </summary>
    public Signal<ExportTarget?> LastExport { get; } = new(null);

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

    /// <summary>
    /// Puts <paramref name="reminder"/> in <paramref name="list"/>, just before <paramref name="before"/> in the store's
    /// order (which every list's and smart list's follows), or after every reminder.
    /// </summary>
    public void Move(Reminder reminder, ReminderList list, Reminder? before = null)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        ArgumentNullException.ThrowIfNull(list);
        if (before == reminder) return;
        if (before is not null && !Reminders.Peek().Contains(before)) throw new ArgumentException("The reminder to go before isn't in the store.", nameof(before));
        var all = Reminders.Peek();
        var from = all.IndexOf(reminder);
        if (from < 0) throw new ArgumentException("The reminder isn't in the store.", nameof(reminder));
        // Where it goes once taken out from where it is.
        var to = before is null ? all.Count - 1 : all.IndexOf(before) - (all.IndexOf(before) > from ? 1 : 0);
        Reactive.Reactive.Batch(() =>
        {
            reminder.List = list;
            Reminders.Move(from, to);
        });
    }

    /// <summary>
    /// Makes reminders in <paramref name="list"/> from <paramref name="drafts"/> (what was copied or dragged in), in
    /// order, right after <paramref name="after"/> or after all.
    /// </summary>
    public IReadOnlyList<Reminder> Add(ReminderList list, IEnumerable<ReminderDraft> drafts, Reminder? after = null)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(drafts);
        var made = new List<Reminder>();
        Reactive.Reactive.Batch(() =>
        {
            foreach (var draft in drafts)
            {
                var reminder = AddReminder(list, draft.Title, made.Count > 0 ? made[^1] : after);
                reminder.Notes.Value = draft.Notes;
                reminder.Due.Value = draft.Due;
                reminder.Flagged.Value = draft.Flagged;
                reminder.Priority.Value = draft.Priority;
                made.Add(reminder);
            }
        });
        return made;
    }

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

    /// <summary>How many reminders are in <paramref name="list"/>.</summary>
    public int Count(SmartList list) => _smartCounts[(int)list].Value;

    /// <summary>How many reminders in <paramref name="list"/> are still to do.</summary>
    public int Count(ReminderList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return _listCounts.GetOrCreateValue(list).ToDo.Value;
    }

    /// <summary>How many reminders in <paramref name="list"/>, or in every list, are done.</summary>
    public int CountDone(ReminderList? list = null) =>
        list is null ? _smartCounts[(int)SmartList.Completed].Value : _listCounts.GetOrCreateValue(list).Done.Value;

    /// <summary>The reminders whose title or notes hold <paramref name="text"/>, ignoring case, done or not.</summary>
    public IEnumerable<Reminder> Search(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return [];
        return Reminders.Where(reminder =>
            reminder.Title.Value.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
            reminder.Notes.Value.Contains(text, StringComparison.CurrentCultureIgnoreCase));
    }

    // ---- Counting --------------------------------------------------------------------------------------------------

    private void OnRemindersChanged(ListChange change)
    {
        // Told in the middle of the change: what came and went is noted here, and counted once the change is over.
        var all = Reminders.Peek();
        switch (change.Kind)
        {
            case ListChangeKind.Inserted:
                for (var i = change.Index; i < change.Index + change.Count; i++)
                {
                    _told.Insert(i, all[i]);
                    _comings.Add((all[i], true));
                }
                break;
            case ListChangeKind.Removed:
                for (var i = change.Index; i < change.Index + change.Count; i++) _comings.Add((_told[i], false));
                _told.RemoveRange(change.Index, change.Count);
                break;
            case ListChangeKind.Moved:
                var moved = _told[change.Index];
                _told.RemoveAt(change.Index);
                _told.Insert(change.To, moved);
                return;
            case ListChangeKind.Replaced:
                for (var i = change.Index; i < change.Index + change.Count; i++)
                {
                    _comings.Add((_told[i], false));
                    _told[i] = all[i];
                    _comings.Add((all[i], true));
                }
                break;
            default:
                foreach (var reminder in _told) _comings.Add((reminder, false));
                _told.Clear();
                _told.AddRange(all);
                foreach (var reminder in _told) _comings.Add((reminder, true));
                break;
        }
        _cameOrWent.Value = _cameOrWent.Peek() + 1;
    }

    private void CountComings()
    {
        _ = _cameOrWent.Value;
        if (_comings.Count == 0) return;
        // The effects made here belong to no block, and what they read doesn't tie this one to it.
        Reactive.Reactive.Detached(this, static self =>
        {
            foreach (var (reminder, came) in self._comings)
            {
                if (came)
                {
                    var counted = new Counted();
                    self._counted.Add(reminder, counted);
                    counted.Effect = new Effect(() => self.Recount(reminder, counted));
                }
                else
                {
                    self._counted.Remove(reminder, out var counted);
                    counted!.Effect!.Dispose();
                    self.Shift(counted, 0, null);
                }
            }
            self._comings.Clear();
        });
    }

    /// <summary>Counts <paramref name="reminder"/> in what it is in now, rather than what it was in.</summary>
    private void Recount(Reminder reminder, Counted counted)
    {
        // What it reads is what decides where it belongs (as Belongs does): the day only while that matters.
        int smart;
        if (reminder.Completed.Value is not null)
        {
            smart = Bit(SmartList.Completed);
        }
        else
        {
            smart = Bit(SmartList.All);
            if (reminder.Due.Value is { } due) smart |= Bit(SmartList.Scheduled) | (due <= Today.Value ? Bit(SmartList.Today) : 0);
            if (reminder.Flagged.Value) smart |= Bit(SmartList.Flagged);
        }
        Shift(counted, smart, reminder.List);
    }

    /// <summary>
    /// Moves a reminder's one from the counts it was in to those of <paramref name="smart"/> and <paramref name="list"/>,
    /// writing only the counts that change (none at all, as nothing it is in changed).
    /// </summary>
    private void Shift(Counted counted, int smart, ReminderList? list)
    {
        var was = counted.Smart;
        for (var i = 0; i < _smartCounts.Length; i++)
        {
            var bit = 1 << i;
            if ((was & bit) == (smart & bit)) continue;
            Add(_smartCounts[i], (smart & bit) != 0 ? 1 : -1);
        }
        var wasDone = (was & Bit(SmartList.Completed)) != 0;
        var done = (smart & Bit(SmartList.Completed)) != 0;
        if (counted.List != list || wasDone != done)
        {
            if (counted.List is { } left) Add(_listCounts.GetOrCreateValue(left).Of(wasDone), -1);
            if (list is not null) Add(_listCounts.GetOrCreateValue(list).Of(done), 1);
        }
        counted.Smart = smart;
        counted.List = list;
    }

    private static void Add(Signal<int> count, int by) => count.Value = count.Peek() + by;

    private static int Bit(SmartList list) => 1 << (int)list;

    /// <summary>What a reminder is counted in: its smart lists (a bit for each) and its list.</summary>
    private sealed class Counted
    {
        public Effect? Effect;
        public int Smart;
        public ReminderList? List;
    }

    /// <summary>How many reminders in a list are to do, and how many done.</summary>
    private sealed class ListCounts
    {
        public Signal<int> ToDo { get; } = new(0);

        public Signal<int> Done { get; } = new(0);

        public Signal<int> Of(bool done) => done ? Done : ToDo;
    }
}

/// <summary>A file the reminders were exported to: its name when last seen, and the bookmark that finds it again.</summary>
public sealed record ExportTarget(string Name, byte[] Bookmark);
