using System.Collections.Immutable;
using Cis.Platform;
using Cis.Reactive;
using static Cis.Reactive.Reactive;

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

/// <summary>Where the keyboard is, among the places the app moves it to (anywhere else is none of these).</summary>
public abstract record Focus
{
    private Focus()
    {
    }

    public sealed record SearchBox : Focus;

    /// <summary>The row of a reminder, itself: the keys that choose, tick and delete go to it.</summary>
    public sealed record Row(Reminder Reminder) : Focus;

    /// <summary>The title of a reminder, being typed.</summary>
    public sealed record Title(Reminder Reminder) : Focus;

    /// <summary>The name of the list shown, over its reminders.</summary>
    public sealed record ListName(ReminderList List) : Focus;
}

/// <summary>A run of reminders under a heading (a day, a list), or under none.</summary>
/// <param name="Key">Tells sections apart as the view changes.</param>
/// <param name="List">The list the section is of, whose color its heading takes.</param>
/// <param name="Overdue">Whether it gathers what is past its day.</param>
public sealed record Section(string Key, string? Title, ImmutableArray<Reminder> Items, ReminderList? List = null, bool Overdue = false);

/// <summary>
/// A window's state besides the data: what is shown, what is searched for, which reminder is chosen, where the
/// keyboard is, and the reminders the user ticked or unticked here, which stay in place until the view changes (so a
/// tick doesn't make a row vanish under the pointer). It knows no elements: the window's controls are tied to it.
/// </summary>
public sealed class ViewState
{
    public ViewState(TodoStore store)
    {
        Store = store;
        Sections = new Computed<ImmutableArray<Section>>(WorkOutSections);
    }

    public TodoStore Store { get; }

    public Signal<Showing> Shown { get; } = new(new Showing.Smart(SmartList.Today));

    public Signal<string> Search { get; } = new("");

    public Signal<Reminder?> Selected { get; } = new(null);

    /// <summary>Where the keyboard is: setting it moves it there (once built, for what isn't yet).</summary>
    public Signal<Focus?> Focus { get; } = new(null);

    /// <summary>Reminders ticked, unticked or made in this view: they stay where they are until it changes.</summary>
    public Signal<ImmutableHashSet<Reminder>> Kept { get; } = new(ImmutableHashSet<Reminder>.Empty);

    /// <summary>What the pane lists, in order.</summary>
    public Computed<ImmutableArray<Section>> Sections { get; }

    public bool IsSearching => Search.Value.Trim().Length > 0;

    public bool IsShowing(SmartList list) => !IsSearching && Shown.Value is Showing.Smart smart && smart.List == list;

    public bool IsShowing(ReminderList list) => !IsSearching && ShownList == list;

    /// <summary>What the sidebar shows chosen: what is shown, but nothing during a search.</summary>
    public Showing? Chosen => IsSearching ? null : Shown.Value;

    /// <summary>The list the user made that is shown, if one is (not in a search).</summary>
    public ReminderList? ShownList => IsSearching ? null : (Shown.Value as Showing.Custom)?.List;

    // ---- Moving about ---------------------------------------------------------------------------------------------

    public void Show(SmartList list) => Show(new Showing.Smart(list));

    public void Show(ReminderList list) => Show(new Showing.Custom(list));

    /// <summary>Shows <paramref name="showing"/>, ending a search and forgetting what was kept and chosen.</summary>
    public void Show(Showing showing)
    {
        Batch(() =>
        {
            Search.Value = "";
            Shown.Value = showing;
            Kept.Value = ImmutableHashSet<Reminder>.Empty;
            Selected.Value = null;
        });
    }

    /// <summary>Makes a list and shows it, its name ready to be typed over.</summary>
    public void AddList()
    {
        Batch(() =>
        {
            var list = Store.AddList("New List");
            Show(list);
            Focus.Value = new Focus.ListName(list);
        });
    }

    /// <summary>Deletes the list shown, with its reminders, and goes back to Today.</summary>
    public void DeleteList(ReminderList list)
    {
        Batch(() =>
        {
            Store.RemoveList(list);
            Show(SmartList.Today);
        });
    }

    /// <summary>Takes the keyboard to the search box.</summary>
    public void StartSearch() => Focus.Value = new Focus.SearchBox();

    /// <summary>Chooses <paramref name="reminder"/> and gives the keyboard to its row, or to its title to type in.</summary>
    public void Choose(Reminder reminder, bool edit = false)
    {
        Batch(() =>
        {
            Selected.Value = reminder;
            Focus.Value = edit ? new Focus.Title(reminder) : new Focus.Row(reminder);
        });
    }

    /// <summary>Chooses <paramref name="reminder"/>, or lets it go if it was chosen; its row takes the keyboard either way.</summary>
    public void ToggleChosen(Reminder reminder)
    {
        Batch(() =>
        {
            Selected.Value = Selected.Peek() == reminder ? null : reminder;
            Focus.Value = new Focus.Row(reminder);
        });
    }

    /// <summary>Gives the keyboard back to the chosen reminder's row; to nothing, if none is chosen.</summary>
    public void FocusChosen() => Focus.Value = Selected.Peek() is { } chosen ? new Focus.Row(chosen) : null;

    /// <summary>Chooses the reminder <paramref name="step"/> rows from the chosen one (or the first or last) and focuses its row.</summary>
    public void MoveSelection(int step)
    {
        var order = Untracked(Ordered);
        if (order.Count == 0) return;
        var index = Selected.Peek() is { } selected ? order.IndexOf(selected) : -1;
        var next = index < 0 ? (step > 0 ? 0 : order.Count - 1) : Math.Clamp(index + step, 0, order.Count - 1);
        Choose(order[next]);
    }

    /// <summary>The reminders the pane shows, top to bottom.</summary>
    public List<Reminder> Ordered() => [.. Sections.Value.SelectMany(section => section.Items)];

    // ---- Changing reminders ---------------------------------------------------------------------------------------

    /// <summary>Ticks a reminder off or back, keeping it in place in this view.</summary>
    public void SetDone(Reminder reminder, bool done)
    {
        Batch(() =>
        {
            Kept.Value = Kept.Peek().Add(reminder);
            Store.SetDone(reminder, done);
        });
    }

    /// <summary>Whether the view has somewhere to put a new reminder (not Completed, not a search).</summary>
    public bool CanAdd => !IsSearching && !IsShowing(SmartList.Completed);

    /// <summary>
    /// Makes an empty reminder where the view puts new ones (its list, or the first list, due today in Today and
    /// Scheduled, flagged in Flagged), after <paramref name="after"/> if the view shows it (else at the end), chooses
    /// it and takes the keyboard to its title.
    /// </summary>
    public Reminder? Add(Reminder? after = null)
    {
        if (!Untracked(() => CanAdd)) return null;
        // One chosen before the view changed (in a search since ended) isn't here: following it would put the new
        // one in its list, which this view may not show.
        if (after is not null && !Untracked(Ordered).Contains(after)) after = null;
        Reminder? made = null;
        Batch(() =>
        {
            var shown = Shown.Peek();
            made = Store.AddReminder(ListForNew(after), "", after);
            if (shown is Showing.Smart { List: SmartList.Today or SmartList.Scheduled }) made.Due.Value = after?.Due.Peek() ?? Store.Today.Peek();
            if (shown is Showing.Smart { List: SmartList.Flagged }) made.Flagged.Value = true;
            Kept.Value = Kept.Peek().Add(made);
            Choose(made, edit: true);
        });
        return made;
    }

    /// <summary>Removes a reminder, choosing the one after it (or before, at the end) if it was chosen.</summary>
    public void Remove(Reminder reminder)
    {
        Batch(() =>
        {
            if (Selected.Peek() == reminder)
            {
                var order = Untracked(Ordered);
                var index = order.IndexOf(reminder);
                Selected.Value = index < 0 || order.Count == 1 ? null : order[index + 1 < order.Count ? index + 1 : index - 1];
            }
            Kept.Value = Kept.Peek().Remove(reminder);
            Store.Remove(reminder);
        });
    }

    /// <summary>Removes a reminder the user deleted, and gives the keyboard to the one chosen after it.</summary>
    public void Delete(Reminder reminder)
    {
        Batch(() =>
        {
            Remove(reminder);
            FocusChosen();
        });
    }

    // ---- Moving, copying and pasting reminders ------------------------------------------------------------------

    /// <summary>
    /// Whether reminders can be put in another order here by dragging them: not in a search's results, nor among the
    /// completed (in the order they were done).
    /// </summary>
    public bool CanReorder => !IsSearching && Shown.Value is not Showing.Smart { List: SmartList.Completed };

    /// <summary>
    /// Puts <paramref name="dragged"/> just before <paramref name="target"/> (or just after, <paramref name="after"/>):
    /// where it was dropped among the rows. Where the view groups reminders by list it also takes the target's list,
    /// and among the days to come the target's day.
    /// </summary>
    public void MoveNextTo(Reminder dragged, Reminder target, bool after)
    {
        if (dragged == target) return;
        var shown = Shown.Peek();
        var list = !IsSearching && shown is Showing.Custom or Showing.Smart { List: SmartList.All } ? target.List : dragged.List;
        var before = (Reminder?)target;
        if (after)
        {
            // What comes after the target in the store's order (the dragged one aside); none puts it after everything.
            var all = Store.Reminders.Peek();
            var next = all.IndexOf(target) + 1;
            if (next < all.Count && all[next] == dragged) next++;
            before = next < all.Count ? all[next] : null;
        }
        Batch(() =>
        {
            Kept.Value = Kept.Peek().Add(dragged);
            Store.Move(dragged, list, before);
            if (!IsSearching && shown is Showing.Smart { List: SmartList.Scheduled }) dragged.Due.Value = target.Due.Peek();
        });
    }

    /// <summary>
    /// Moves <paramref name="reminder"/> to the end of <paramref name="list"/>: dropped on the list in the sidebar, or
    /// below the rows of the list shown.
    /// </summary>
    public void MoveTo(Reminder reminder, ReminderList list) => Store.Move(reminder, list);

    /// <summary>Makes reminders of what was dropped on <paramref name="list"/> from elsewhere (text, or reminders of another copy of the app).</summary>
    public IReadOnlyList<Reminder> Accept(ClipboardContent content, ReminderList list) => Store.Add(list, ReminderTransfer.From(content));

    /// <summary>
    /// Makes reminders of what was dropped among the reminders from elsewhere, as a paste does (<see cref="AddHere"/>).
    /// </summary>
    public IReadOnlyList<Reminder> Accept(ClipboardContent content) => AddHere(ReminderTransfer.From(content));

    /// <summary>Copies the chosen reminder to <paramref name="clipboard"/>; whether one was chosen.</summary>
    public bool Copy(IClipboard clipboard)
    {
        if (Selected.Peek() is not { } chosen) return false;
        clipboard.Set(ReminderTransfer.Content([chosen]));
        return true;
    }

    /// <summary>Whether a paste here makes reminders: the view takes new ones, and the clipboard holds reminders or text.</summary>
    public bool CanPaste(IClipboard clipboard) =>
        Untracked(() => CanAdd) && (clipboard.HasData(ReminderTransfer.DataType) || (clipboard.Formats & ClipboardFormats.Text) != 0);

    /// <summary>
    /// Makes reminders of what is on <paramref name="clipboard"/> (reminders copied in full, else a line of text each)
    /// as <see cref="AddHere"/> does.
    /// </summary>
    public async Task Paste(IClipboard clipboard)
    {
        var drafts = clipboard.HasData(ReminderTransfer.DataType) && await clipboard.GetDataAsync(ReminderTransfer.DataType) is { } data
            ? ReminderTransfer.Read(data)
            : await clipboard.GetTextAsync() is { } text ? ReminderTransfer.FromText(text) : [];
        AddHere(drafts);
    }

    /// <summary>
    /// Makes reminders of <paramref name="drafts"/> after the chosen one, in its list or the view's, and chooses the last;
    /// as a new one does, those without a day take today's in Today and Scheduled, and are flagged in Flagged. None
    /// where the view takes no new ones.
    /// </summary>
    private IReadOnlyList<Reminder> AddHere(IReadOnlyList<ReminderDraft> drafts)
    {
        if (drafts.Count == 0 || !Untracked(() => CanAdd)) return [];
        var after = Selected.Peek() is { } chosen && Untracked(Ordered).Contains(chosen) ? chosen : null;
        var shown = Shown.Peek();
        var today = Store.Today.Peek();
        var fitted = drafts.Select(draft => shown switch
        {
            Showing.Smart { List: SmartList.Today or SmartList.Scheduled } when draft.Due is null => draft with { Due = after?.Due.Peek() ?? today },
            Showing.Smart { List: SmartList.Flagged } => draft with { Flagged = true },
            _ => draft,
        });
        IReadOnlyList<Reminder> made = [];
        Batch(() =>
        {
            made = Store.Add(ListForNew(after), fitted, after);
            Kept.Value = Kept.Peek().Union(made);
            Choose(made[^1]);
        });
        return made;
    }

    /// <summary>The list a new reminder goes in: <paramref name="after"/>'s, the view's, or the first (made if there is none).</summary>
    private ReminderList ListForNew(Reminder? after) =>
        after?.List ?? (Shown.Peek() as Showing.Custom)?.List ?? Store.Lists.Peek().FirstOrDefault() ?? Store.AddList("Reminders");

    /// <summary>Removes <paramref name="reminder"/> if its title was left blank: one never meant.</summary>
    public void DropIfBlank(Reminder reminder)
    {
        if (reminder.IsBlank && Store.Reminders.Peek().Contains(reminder)) Remove(reminder);
    }

    // ---- What the pane says ---------------------------------------------------------------------------------------

    public string Title => IsSearching ? $"Results for “{Search.Value.Trim()}”" : Shown.Value switch
    {
        Showing.Custom custom => custom.List.Name.Value,
        Showing.Smart smart => smart.List.ToString(),
        _ => "",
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

    private ImmutableArray<Section> WorkOutSections()
    {
        var kept = Kept.Value;
        var reminders = Store.Reminders;
        bool IsKept(Reminder reminder) => kept.Contains(reminder);
        if (IsSearching)
        {
            var found = Store.Search(Search.Value).ToList();
            return ByList(found.Contains);
        }
        return Shown.Value switch
        {
            Showing.Custom { List: var list } => [OneList(list)],
            Showing.Smart { List: SmartList.Scheduled } => ByDay(),
            Showing.Smart { List: SmartList.All } => ByList(r => !r.IsDone || IsKept(r)),
            Showing.Smart { List: SmartList.Completed } =>
                [new Section("list", null, [.. reminders.Where(r => r.IsDone || IsKept(r)).OrderByDescending(r => r.Completed.Value ?? DateTimeOffset.MaxValue)])],
            Showing.Smart { List: var smart } => [new Section("list", null, [.. reminders.Where(r => Store.Belongs(smart, r) || IsKept(r))])],
            _ => [],
        };

        // Under each list's name, those of its reminders that pass; lists with none are left out.
        ImmutableArray<Section> ByList(Func<Reminder, bool> passes) =>
        [
            .. Store.Lists
                .Select(list => new Section($"list {list.Id}", list.Name.Value, [.. reminders.Where(r => r.List == list && passes(r))], list))
                .Where(section => !section.Items.IsEmpty),
        ];

        // A list's own: those to do, and those done if it shows them, last, the latest done first.
        Section OneList(ReminderList list)
        {
            var mine = reminders.Where(r => r.List == list).ToList();
            var toDo = mine.Where(r => !r.IsDone || IsKept(r));
            var done = list.ShowCompleted.Value ? mine.Where(r => r.IsDone && !IsKept(r)).OrderByDescending(r => r.Completed.Value) : Enumerable.Empty<Reminder>();
            return new Section("list", null, [.. toDo.Concat(done)]);
        }

        // What is overdue, then a section for each day to come.
        ImmutableArray<Section> ByDay()
        {
            var today = Store.Today.Value;
            var dated = reminders.Where(r => r.Due.Value is not null && (Store.Belongs(SmartList.Scheduled, r) || IsKept(r))).ToList();
            var sections = ImmutableArray.CreateBuilder<Section>();
            var overdue = dated.Where(r => r.Due.Value < today).ToImmutableArray();
            if (!overdue.IsEmpty) sections.Add(new Section("overdue", "Overdue", overdue, Overdue: true));
            foreach (var day in dated.Select(r => r.Due.Value!.Value).Where(d => d >= today).Distinct().Order())
            {
                sections.Add(new Section($"day {day.DayNumber}", Words.DayHeading(day, today), [.. dated.Where(r => r.Due.Value == day)]));
            }
            return sections.ToImmutable();
        }
    }
}
