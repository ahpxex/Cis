using System.Collections.Immutable;
using Cis.Reactive;
using Cis.UI;

namespace Cis.Todo;

/// <summary>What the main pane shows: one of the smart lists, or a list the user made.</summary>
public abstract record Showing
{
    private Showing()
    {
    }

    public sealed record Smart(SmartList List) : Showing;

    public sealed record Custom(ReminderList List) : Showing;
}

/// <summary>A run of reminders under a heading (a day, a list), or under none.</summary>
/// <param name="Key">Tells sections apart as the view changes.</param>
public sealed record Section(string Key, string? Title, ReminderList? List, ImmutableArray<Reminder> Items);

/// <summary>
/// The window's state besides the data: what is shown, what is searched for, which reminder is chosen, and the
/// reminders the user ticked or unticked here, which stay in place until the view changes (so a tick doesn't make a
/// row vanish under the pointer).
/// </summary>
public sealed class TodoView
{
    private readonly Dictionary<Reminder, Element> _rows = new();
    private Reminder? _focusWhenBuilt;
    private ReminderList? _renameWhenShown;

    public TodoView(TodoStore store)
    {
        Store = store;
        Shown = new Signal<Showing>(new Showing.Smart(SmartList.Today));
        Sections = new Computed<ImmutableArray<Section>>(WorkOutSections);
    }

    public TodoStore Store { get; }

    public Signal<Showing> Shown { get; }

    public Signal<string> Search { get; } = new("");

    public Signal<Reminder?> Selected { get; } = new(null);

    /// <summary>Reminders ticked, unticked or made in this view: they stay where they are until it changes.</summary>
    public Signal<ImmutableHashSet<Reminder>> Kept { get; } = new(ImmutableHashSet<Reminder>.Empty);

    /// <summary>What the pane lists, in order.</summary>
    public Computed<ImmutableArray<Section>> Sections { get; }

    public bool IsSearching => Search.Value.Trim().Length > 0;

    /// <summary>The sidebar's search box, for the shortcut that goes to it.</summary>
    public TextBox? SearchBox { get; set; }

    /// <summary>
    /// Shows <paramref name="showing"/>, ending a search and forgetting what was kept and chosen; with
    /// <paramref name="renameList"/>, the list's title takes focus to be named.
    /// </summary>
    public void Show(Showing showing, bool renameList = false)
    {
        Reactive.Reactive.Batch(() =>
        {
            _renameWhenShown = renameList ? (showing as Showing.Custom)?.List : null;
            Search.Value = "";
            Shown.Value = showing;
            Kept.Value = ImmutableHashSet<Reminder>.Empty;
            Selected.Value = null;
        });
    }

    /// <summary>Ticks a reminder off or back, keeping it in place in this view.</summary>
    public void SetDone(Reminder reminder, bool done)
    {
        Reactive.Reactive.Batch(() =>
        {
            Kept.Value = Kept.Peek().Add(reminder);
            Store.SetDone(reminder, done);
        });
    }

    // ---- Titles and counts ------------------------------------------------------------------------------------

    public string Title => IsSearching ? $"Results for “{Search.Value.Trim()}”" : Shown.Value switch
    {
        Showing.Custom custom => custom.List.Name.Value,
        Showing.Smart smart => Palette.NameOf(smart.List),
        _ => "",
    };

    public Color TitleColor => IsSearching ? Palette.Of(SmartList.All) : Shown.Value switch
    {
        Showing.Custom custom => Palette.Of(custom.List.Color.Value),
        Showing.Smart smart => Palette.Of(smart.List),
        _ => Colors.Gray,
    };

    /// <summary>The number beside the title: what is left to do there (or done, in Completed; found, in a search).</summary>
    public int Count
    {
        get
        {
            if (IsSearching) return Sections.Value.Sum(section => section.Items.Length);
            return Shown.Value switch
            {
                Showing.Custom custom => Store.Count(custom.List),
                Showing.Smart smart => Store.Count(smart.List),
                _ => 0,
            };
        }
    }

    // ---- New reminders ----------------------------------------------------------------------------------------

    /// <summary>Whether the view has somewhere to put a new reminder (not Completed, not a search).</summary>
    public bool CanAdd => !IsSearching && Shown.Value is not Showing.Smart { List: SmartList.Completed };

    /// <summary>
    /// Makes an empty reminder where the view puts new ones (its list, or the first list, due today in Today and
    /// Scheduled, flagged in Flagged), after <paramref name="after"/> if the view shows it (else at the end), chooses
    /// it and asks for its title to take focus once built.
    /// </summary>
    public Reminder? Add(Reminder? after = null)
    {
        if (!Reactive.Reactive.Untracked(() => CanAdd)) return null;
        // One chosen before the view changed (in a search since ended) isn't here: following it would put the new
        // one in its list, which this view may not show.
        if (after is not null && !Reactive.Reactive.Untracked(Ordered).Contains(after)) after = null;
        Reminder? made = null;
        Reactive.Reactive.Batch(() =>
        {
            var shown = Shown.Peek();
            var list = after?.List ?? (shown as Showing.Custom)?.List ?? Store.Lists.Peek().FirstOrDefault() ?? Store.AddList("Reminders");
            made = Store.AddReminder(list, "", after);
            if (shown is Showing.Smart { List: SmartList.Today or SmartList.Scheduled }) made.Due.Value = after?.Due.Peek() ?? Store.Today.Peek();
            if (shown is Showing.Smart { List: SmartList.Flagged }) made.Flagged.Value = true;
            Kept.Value = Kept.Peek().Add(made);
            Selected.Value = made;
            _focusWhenBuilt = made;
        });
        return made;
    }

    /// <summary>Whether <paramref name="reminder"/>'s title should take focus as its row is built (asked once).</summary>
    public bool TakeFocusRequest(Reminder reminder)
    {
        if (_focusWhenBuilt != reminder) return false;
        _focusWhenBuilt = null;
        return true;
    }

    /// <summary>Whether <paramref name="list"/>'s title should take focus as it is shown (asked once).</summary>
    public bool TakeRenameRequest(ReminderList list)
    {
        if (_renameWhenShown != list) return false;
        _renameWhenShown = null;
        return true;
    }

    /// <summary>Removes a reminder, choosing the one after it (or before, at the end) if it was chosen.</summary>
    public void Remove(Reminder reminder)
    {
        Reactive.Reactive.Batch(() =>
        {
            if (Selected.Peek() == reminder)
            {
                var order = Reactive.Reactive.Untracked(Ordered);
                var index = order.IndexOf(reminder);
                Selected.Value = index < 0 || order.Count == 1 ? null : order[index + 1 < order.Count ? index + 1 : index - 1];
            }
            Kept.Value = Kept.Peek().Remove(reminder);
            Store.Remove(reminder);
        });
    }

    // ---- Rows and the keyboard --------------------------------------------------------------------------------

    /// <summary>Notes the element showing <paramref name="reminder"/>, so the keyboard can move to it; until it goes.</summary>
    public void Register(Reminder reminder, Element row)
    {
        _rows[reminder] = row;
        Reactive.Reactive.OnCleanup(() =>
        {
            if (_rows.TryGetValue(reminder, out var shown) && shown == row) _rows.Remove(reminder);
        });
    }

    /// <summary>The reminders the pane shows, top to bottom.</summary>
    public List<Reminder> Ordered() => [.. Sections.Value.SelectMany(section => section.Items)];

    /// <summary>Chooses the reminder <paramref name="step"/> rows from the chosen one (or the first or last) and focuses its row.</summary>
    public void MoveSelection(int step)
    {
        var order = Reactive.Reactive.Untracked(Ordered);
        if (order.Count == 0) return;
        var index = Selected.Peek() is { } selected ? order.IndexOf(selected) : -1;
        var next = index < 0 ? (step > 0 ? 0 : order.Count - 1) : Math.Clamp(index + step, 0, order.Count - 1);
        Selected.Value = order[next];
        if (_rows.TryGetValue(order[next], out var row)) row.Focus();
    }

    /// <summary>Gives the keyboard to the chosen reminder's row, if it is shown.</summary>
    public void FocusSelected()
    {
        if (Selected.Peek() is { } selected && _rows.TryGetValue(selected, out var row)) row.Focus();
    }

    // ---- What the pane lists ----------------------------------------------------------------------------------

    private ImmutableArray<Section> WorkOutSections()
    {
        var kept = Kept.Value;
        var today = Store.Today.Value;
        var reminders = Store.Reminders.Value;
        if (IsSearching)
        {
            var found = Store.Search(Search.Value).ToList();
            return [.. Store.Lists.Value
                .Select(list => new Section($"list {list.Id}", list.Name.Value, list, [.. found.Where(r => r.List == list)]))
                .Where(section => !section.Items.IsEmpty)];
        }
        switch (Shown.Value)
        {
            case Showing.Custom { List: var list }:
                {
                    var show = list.ShowCompleted.Value;
                    var items = reminders.Where(r => r.List == list && (!r.IsDone || show || kept.Contains(r)));
                    // Done ones (not just ticked here) go last, the latest done first.
                    var ordered = items.Where(r => !r.IsDone || kept.Contains(r))
                        .Concat(items.Where(r => r.IsDone && !kept.Contains(r)).OrderByDescending(r => r.Completed.Value));
                    return [new Section("list", null, null, [.. ordered])];
                }
            case Showing.Smart { List: SmartList.Scheduled }:
                {
                    var dated = reminders.Where(r => r.Due.Value is not null && (Store.Belongs(SmartList.Scheduled, r) || kept.Contains(r))).ToList();
                    var sections = new List<Section>();
                    var overdue = dated.Where(r => r.Due.Value < today).ToImmutableArray();
                    if (!overdue.IsEmpty) sections.Add(new Section("overdue", "Overdue", null, overdue));
                    foreach (var day in dated.Select(r => r.Due.Value!.Value).Where(d => d >= today).Distinct().Order())
                    {
                        sections.Add(new Section($"day {day.DayNumber}", Palette.DayHeading(day, today), null, [.. dated.Where(r => r.Due.Value == day)]));
                    }
                    return [.. sections];
                }
            case Showing.Smart { List: SmartList.All }:
                return [.. Store.Lists.Value
                    .Select(list => new Section($"list {list.Id}", list.Name.Value, list,
                        [.. reminders.Where(r => r.List == list && (!r.IsDone || kept.Contains(r)))]))
                    .Where(section => !section.Items.IsEmpty)];
            case Showing.Smart { List: SmartList.Completed }:
                return [new Section("list", null, null,
                    [.. reminders.Where(r => r.IsDone || kept.Contains(r)).OrderByDescending(r => r.Completed.Value ?? DateTimeOffset.MaxValue)])];
            case Showing.Smart { List: var smart }:
                return [new Section("list", null, null, [.. reminders.Where(r => Store.Belongs(smart, r) || kept.Contains(r))])];
            default:
                return [];
        }
    }
}
