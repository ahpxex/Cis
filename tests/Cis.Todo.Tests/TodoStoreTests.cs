using Cis.Reactive;

namespace Cis.Todo.Tests;

/// <summary>The data: lists, reminders, and what belongs in each smart list.</summary>
public class TodoStoreTests
{
    private static readonly DateOnly s_today = TodoHarness.Today;

    [Fact]
    public void Smart_lists_hold_what_their_names_say()
    {
        var store = TodoHarness.NewStore();
        var list = store.AddList("Errands");
        var overdue = Make(store, list, "Overdue", due: s_today.AddDays(-1));
        var dueToday = Make(store, list, "Due today", due: s_today);
        var later = Make(store, list, "Later", due: s_today.AddDays(3), flagged: true);
        var undated = Make(store, list, "Undated");
        var done = Make(store, list, "Done", due: s_today, flagged: true);
        store.SetDone(done, true);

        Assert.Equal([overdue, dueToday], In(store, SmartList.Today));
        Assert.Equal([overdue, dueToday, later], In(store, SmartList.Scheduled));
        Assert.Equal([overdue, dueToday, later, undated], In(store, SmartList.All));
        Assert.Equal([later], In(store, SmartList.Flagged));
        Assert.Equal([done], In(store, SmartList.Completed));
        Assert.Equal(2, store.Count(SmartList.Today));
        Assert.Equal(4, store.Count(list));
        Assert.Equal(1, store.CountDone(list));
        Assert.Equal(1, store.CountDone());
        Assert.True(overdue.IsOverdue(s_today));
        Assert.False(dueToday.IsOverdue(s_today));

        // Moving the day on moves what is due with it.
        store.Today.Value = s_today.AddDays(3);
        Assert.Equal([overdue, dueToday, later], In(store, SmartList.Today));
    }

    [Fact]
    public void Lists_take_the_next_color_and_take_their_reminders_when_they_go()
    {
        var store = TodoHarness.NewStore();
        var first = store.AddList("A");
        var second = store.AddList("B");
        var red = store.AddList("C", ListColor.Red);
        var fourth = store.AddList("D");
        Assert.Equal(ListColor.Blue, first.Color.Value);
        Assert.Equal(ListColor.Purple, second.Color.Value);
        Assert.Equal(ListColor.Orange, fourth.Color.Value);
        Assert.Equal(ListColor.Red, red.Color.Value);

        var kept = store.AddReminder(first, "Kept");
        store.AddReminder(second, "Gone");
        store.RemoveList(second);
        Assert.Equal([first, red, fourth], store.Lists);
        Assert.Equal([kept], store.Reminders);
        Assert.NotEqual(first.Id, kept.Id);
    }

    [Fact]
    public void A_reminder_goes_right_after_the_one_it_follows()
    {
        var store = TodoHarness.NewStore();
        var list = store.AddList("A");
        var one = store.AddReminder(list, "One");
        var three = store.AddReminder(list, "Three");
        var two = store.AddReminder(list, "Two", after: one);
        Assert.Equal([one, two, three], store.Reminders);
    }

    [Fact]
    public void Done_reminders_note_when_and_clearing_removes_only_them()
    {
        var store = TodoHarness.NewStore();
        var a = store.AddList("A");
        var b = store.AddList("B");
        var first = store.AddReminder(a, "First");
        var second = store.AddReminder(a, "Second");
        var other = store.AddReminder(b, "Other");
        store.SetDone(first, true);
        var when = first.Completed.Value;
        Assert.NotNull(when);
        // Ticking off again keeps the first time.
        store.SetDone(first, true);
        Assert.Equal(when, first.Completed.Value);
        store.SetDone(other, true);

        store.ClearCompleted(a);
        Assert.Equal([second, other], store.Reminders);
        store.ClearCompleted();
        Assert.Equal([second], store.Reminders);

        store.SetDone(second, true);
        store.SetDone(second, false);
        Assert.Null(second.Completed.Value);
    }

    [Fact]
    public void Search_finds_titles_and_notes_ignoring_case()
    {
        var store = TodoHarness.Sample();
        Assert.Equal(["Lemons"], store.Search("tart").Select(r => r.Title.Value));
        Assert.Equal(["Renew passport"], store.Search(" PASSPORT ").Select(r => r.Title.Value));
        Assert.Empty(store.Search("   "));
    }

    /// <summary>
    /// The counts are kept as reminders change, not counted when read: after each of many changes of every kind (in a
    /// batch or not, to a reminder or to the list of them, and a new day) they are what counting them says, and what
    /// reads them was told when they changed.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void The_counts_kept_as_reminders_change_are_what_counting_them_says(int seed)
    {
        var random = new Random(seed);
        var store = TodoHarness.NewStore();
        var lists = new List<ReminderList> { store.AddList("A"), store.AddList("B"), store.AddList("C") };
        var seen = "";
        using var reader = new Effect(() => seen = Counts(store, store.Lists, (s, l) => s.Count(l), (s, l) => s.CountDone(l), s => s.CountDone(), (s, l) => s.Count(l)));

        Reminder Any() => store.Reminders.Peek()[random.Next(store.Reminders.Peek().Count)];
        DateOnly? AnyDay() => random.Next(3) == 0 ? null : store.Today.Peek().AddDays(random.Next(-3, 4));
        for (var step = 0; step < 600; step++)
        {
            var some = store.Reminders.Peek().Count > 0;
            var change = random.Next(12);
            switch (change)
            {
                case 0 or 1 when some:
                    store.SetDone(Any(), Any().Completed.Peek() is null);
                    break;
                case 2 when some:
                    Any().Due.Value = AnyDay();
                    break;
                case 3 when some:
                    Any().Flagged.Value = !Any().Flagged.Peek();
                    break;
                case 4 when some:
                    store.Move(Any(), lists[random.Next(lists.Count)], random.Next(2) == 0 ? null : Any());
                    break;
                case 5 when some:
                    store.Remove(Any());
                    break;
                case 6:
                    store.Today.Value = store.Today.Peek().AddDays(random.Next(-2, 3));
                    break;
                case 7:
                    // Several changes at once, to new reminders and old ones.
                    Reactive.Reactive.Batch(() =>
                    {
                        var made = store.AddReminder(lists[random.Next(lists.Count)], "In a batch");
                        made.Due.Value = AnyDay();
                        store.SetDone(Any(), true);
                        if (random.Next(2) == 0) store.Remove(Any());
                    });
                    break;
                case 8 when random.Next(8) == 0:
                    store.ClearCompleted(random.Next(2) == 0 ? null : lists[random.Next(lists.Count)]);
                    break;
                case 9 when random.Next(10) == 0 && lists.Count > 1:
                    var gone = lists[random.Next(lists.Count)];
                    store.RemoveList(gone);
                    lists.Remove(gone);
                    lists.Add(store.AddList($"List {step}"));
                    break;
                case 10 when random.Next(10) == 0:
                    // Every reminder told again at once, in another order and some of them twice taken out and put back.
                    store.Reminders.Reset([.. store.Reminders.Peek().OrderBy(_ => random.Next())]);
                    break;
                default:
                    var reminder = store.AddReminder(lists[random.Next(lists.Count)], $"Reminder {step}", some && random.Next(2) == 0 ? Any() : null);
                    reminder.Due.Value = AnyDay();
                    reminder.Flagged.Value = random.Next(4) == 0;
                    break;
            }

            var counted = Counts(store, store.Lists.Peek(), CountedTo, CountedDone, s => s.Reminders.Peek().Count(r => r.IsDone), (s, l) => s.Reminders.Peek().Count(r => s.Belongs(l, r)));
            Assert.Equal(counted, Counts(store, store.Lists.Peek(), (s, l) => s.Count(l), (s, l) => s.CountDone(l), s => s.CountDone(), (s, l) => s.Count(l)));
            Assert.Equal(counted, seen);
        }
        Assert.True(store.Reminders.Peek().Count > 20, "The changes left too few reminders to count.");

        static int CountedTo(TodoStore store, ReminderList list) => store.Reminders.Peek().Count(r => r.List == list && !r.IsDone);
        static int CountedDone(TodoStore store, ReminderList list) => store.Reminders.Peek().Count(r => r.List == list && r.IsDone);
    }

    private static string Counts(TodoStore store, IEnumerable<ReminderList> lists, Func<TodoStore, ReminderList, int> toDo,
        Func<TodoStore, ReminderList, int> done, Func<TodoStore, int> allDone, Func<TodoStore, SmartList, int> smart) =>
        string.Join(", ", Enum.GetValues<SmartList>().Select(l => $"{l} {smart(store, l)}")
            .Concat(lists.Select(l => $"{l.Name.Peek()} {toDo(store, l)} to do, {done(store, l)} done"))
            .Append($"{allDone(store)} done"));

    private static Reminder Make(TodoStore store, ReminderList list, string title, DateOnly? due = null, bool flagged = false)
    {
        var reminder = store.AddReminder(list, title);
        reminder.Due.Value = due;
        reminder.Flagged.Value = flagged;
        return reminder;
    }

    private static List<Reminder> In(TodoStore store, SmartList list) => [.. store.Reminders.Where(r => store.Belongs(list, r))];
}
