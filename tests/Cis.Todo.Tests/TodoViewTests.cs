namespace Cis.Todo.Tests;

/// <summary>What the pane lists for each view, and how the view keeps rows in place while the user works.</summary>
public class TodoViewTests
{
    private static readonly DateOnly s_today = TodoHarness.Today;

    [Fact]
    public void Scheduled_groups_by_day_after_what_is_overdue()
    {
        var view = new TodoView(TodoHarness.Sample());
        view.Show(new Showing.Smart(SmartList.Scheduled));
        Assert.Equal(["Overdue", "Today", "Tomorrow", "Friday, December 11", "Saturday, December 12", "Monday, December 14",
            "Tuesday, December 15"], view.Sections.Value.Select(s => s.Title));
        Assert.Equal(["Renew passport", "Reply to the design feedback"], Titles(view.Sections.Value[0]));
        Assert.Equal(["Call the dentist about the cleaning", "Review the layout pull request", "Water the plants"],
            Titles(view.Sections.Value[1]));
    }

    [Fact]
    public void All_groups_by_list_and_leaves_out_what_is_done_and_empty_lists()
    {
        var store = TodoHarness.Sample();
        store.AddList("Empty");
        var view = new TodoView(store);
        view.Show(new Showing.Smart(SmartList.All));
        Assert.Equal(["Reminders", "Groceries", "Work", "Home"], view.Sections.Value.Select(s => s.Title));
        Assert.DoesNotContain("Olive oil", Titles(view.Sections.Value[1]));
        Assert.Equal(15, view.Count);
    }

    [Fact]
    public void A_list_shows_its_done_reminders_last_and_only_when_asked()
    {
        var store = TodoHarness.Sample();
        var groceries = store.Lists.Value[1];
        var view = new TodoView(store);
        view.Show(new Showing.Custom(groceries));
        Assert.Equal(["Oat milk", "Eggs", "Sourdough loaf", "Lemons"], Titles(view.Sections.Value.Single()));
        groceries.ShowCompleted.Value = true;
        // The latest done first.
        Assert.Equal(["Oat milk", "Eggs", "Sourdough loaf", "Lemons", "Coffee beans", "Olive oil"], Titles(view.Sections.Value.Single()));
        Assert.Equal("Groceries", view.Title);
        Assert.Equal(4, view.Count);
    }

    [Fact]
    public void What_is_ticked_here_stays_put_until_the_view_changes()
    {
        var store = TodoHarness.Sample();
        var view = new TodoView(store);
        var dentist = store.Reminders.Value[0];
        view.SetDone(dentist, true);
        Assert.Contains(dentist, view.Ordered());
        Assert.Equal(4, view.Count);
        view.Show(new Showing.Smart(SmartList.Flagged));
        view.Show(new Showing.Smart(SmartList.Today));
        Assert.DoesNotContain(dentist, view.Ordered());
    }

    [Fact]
    public void New_reminders_take_what_the_view_shows()
    {
        var store = TodoHarness.Sample();
        var view = new TodoView(store);
        var today = view.Add()!;
        Assert.Equal(s_today, today.Due.Value);
        Assert.Equal(store.Lists.Value[0], today.List);
        Assert.Equal(today, view.Selected.Value);
        Assert.True(view.TakeFocusRequest(today));
        Assert.False(view.TakeFocusRequest(today));

        view.Show(new Showing.Smart(SmartList.Flagged));
        Assert.True(view.Add()!.Flagged.Value);

        var work = store.Lists.Value[2];
        view.Show(new Showing.Custom(work));
        var review = store.Reminders.Value.Single(r => r.Title.Value == "Review the layout pull request");
        var next = view.Add(after: review)!;
        Assert.Equal(work, next.List);
        Assert.Null(next.Due.Value);
        Assert.Equal(next, view.Ordered()[1]);

        view.Show(new Showing.Smart(SmartList.Completed));
        Assert.False(view.CanAdd);
        Assert.Null(view.Add());
        view.Search.Value = "milk";
        Assert.False(view.CanAdd);
    }

    [Fact]
    public void Searching_groups_what_it_finds_by_list_done_or_not()
    {
        var view = new TodoView(TodoHarness.Sample());
        view.Search.Value = "o";
        Assert.True(view.IsSearching);
        Assert.Equal("Results for “o”", view.Title);
        Assert.Contains("Back up the laptop", Titles(view.Sections.Value[0]));
        view.Search.Value = "zzz";
        Assert.Empty(view.Sections.Value);
        view.Show(new Showing.Smart(SmartList.All));
        Assert.False(view.IsSearching);
    }

    [Fact]
    public void Removing_the_chosen_reminder_chooses_the_next_or_else_the_one_before()
    {
        var store = TodoHarness.Sample();
        var view = new TodoView(store);
        var order = view.Ordered();
        view.Selected.Value = order[1];
        view.Remove(order[1]);
        Assert.Equal(order[2], view.Selected.Value);
        view.Selected.Value = order[^1];
        view.Remove(order[^1]);
        Assert.Equal(order[^2], view.Selected.Value);

        view.Selected.Value = null;
        view.MoveSelection(1);
        Assert.Equal(order[0], view.Selected.Value);
        view.MoveSelection(-1);
        Assert.Equal(order[0], view.Selected.Value);
    }

    [Fact]
    public void Days_read_as_a_list_says_them()
    {
        Assert.Equal("Today", Palette.Day(s_today, s_today));
        Assert.Equal("Tomorrow", Palette.Day(s_today.AddDays(1), s_today));
        Assert.Equal("Yesterday", Palette.Day(s_today.AddDays(-1), s_today));
        Assert.Equal("Saturday", Palette.Day(s_today.AddDays(3), s_today));
        Assert.Equal("Wed, Dec 16", Palette.Day(s_today.AddDays(7), s_today));
        Assert.Equal("Jan 2, 2027", Palette.Day(new DateOnly(2027, 1, 2), s_today));
        Assert.Equal(new DateOnly(2026, 12, 14), ReminderRow.NextMonday(s_today));
        Assert.Equal(new DateOnly(2026, 12, 21), ReminderRow.NextMonday(new DateOnly(2026, 12, 14)));
    }

    private static List<string> Titles(Section section) => [.. section.Items.Select(r => r.Title.Value)];
}
