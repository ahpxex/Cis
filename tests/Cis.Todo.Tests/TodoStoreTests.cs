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
        Assert.Equal([first, red, fourth], store.Lists.Value);
        Assert.Equal([kept], store.Reminders.Value);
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
        Assert.Equal([one, two, three], store.Reminders.Value);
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
        Assert.Equal([second, other], store.Reminders.Value);
        store.ClearCompleted();
        Assert.Equal([second], store.Reminders.Value);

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

    private static Reminder Make(TodoStore store, ReminderList list, string title, DateOnly? due = null, bool flagged = false)
    {
        var reminder = store.AddReminder(list, title);
        reminder.Due.Value = due;
        reminder.Flagged.Value = flagged;
        return reminder;
    }

    private static List<Reminder> In(TodoStore store, SmartList list) => [.. store.Reminders.Value.Where(r => store.Belongs(list, r))];
}
