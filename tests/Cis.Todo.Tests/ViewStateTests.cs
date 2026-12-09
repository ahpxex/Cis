namespace Cis.Todo.Tests;

/// <summary>
/// A window's state without the window: what the pane lists for each view, how it keeps rows in place while the user
/// works, and where it sends the keyboard.
/// </summary>
public class ViewStateTests
{
    private static readonly DateOnly s_today = TodoHarness.Today;

    [Fact]
    public void Scheduled_groups_by_day_after_what_is_overdue()
    {
        var view = new ViewState(TodoHarness.Sample());
        view.Show(SmartList.Scheduled);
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
        var view = new ViewState(store);
        view.Show(SmartList.All);
        Assert.Equal(["Reminders", "Groceries", "Work", "Home"], view.Sections.Value.Select(s => s.Title));
        Assert.DoesNotContain("Olive oil", Titles(view.Sections.Value[1]));
        Assert.Equal(15, view.Count);
    }

    [Fact]
    public void A_list_shows_its_done_reminders_last_and_only_when_asked()
    {
        var store = TodoHarness.Sample();
        var groceries = store.Lists.Value[1];
        var view = new ViewState(store);
        view.Show(groceries);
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
        var view = new ViewState(store);
        var dentist = store.Reminders.Value[0];
        view.SetDone(dentist, true);
        Assert.Contains(dentist, view.Ordered());
        Assert.Equal(4, view.Count);
        view.Show(SmartList.Flagged);
        view.Show(SmartList.Today);
        Assert.DoesNotContain(dentist, view.Ordered());
    }

    [Fact]
    public void New_reminders_take_what_the_view_shows()
    {
        var store = TodoHarness.Sample();
        var view = new ViewState(store);
        var today = view.Add()!;
        Assert.Equal(s_today, today.Due.Value);
        Assert.Equal(store.Lists.Value[0], today.List);
        Assert.Equal(today, view.Selected.Value);
        Assert.Equal(new Focus.Title(today), view.Focus.Value);

        view.Show(SmartList.Flagged);
        Assert.True(view.Add()!.Flagged.Value);

        var work = store.Lists.Value[2];
        view.Show(work);
        var review = store.Reminders.Value.Single(r => r.Title.Value == "Review the layout pull request");
        var next = view.Add(after: review)!;
        Assert.Equal(work, next.List);
        Assert.Null(next.Due.Value);
        Assert.Equal(next, view.Ordered()[1]);

        view.Show(SmartList.Completed);
        Assert.False(view.CanAdd);
        Assert.Null(view.Add());
        view.Search.Value = "milk";
        Assert.False(view.CanAdd);
    }

    [Fact]
    public void Searching_groups_what_it_finds_by_list_done_or_not()
    {
        var view = new ViewState(TodoHarness.Sample());
        view.Search.Value = "o";
        Assert.True(view.IsSearching);
        Assert.Equal("Results for “o”", view.Title);
        Assert.Contains("Back up the laptop", Titles(view.Sections.Value[0]));
        view.Search.Value = "zzz";
        Assert.Empty(view.Sections.Value);
        view.Show(SmartList.All);
        Assert.False(view.IsSearching);
    }

    [Fact]
    public void Removing_the_chosen_reminder_chooses_the_next_or_else_the_one_before()
    {
        var store = TodoHarness.Sample();
        var view = new ViewState(store);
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
    public void The_keyboard_goes_with_the_choice_and_after_a_delete_to_the_next_row()
    {
        var store = TodoHarness.Sample();
        var view = new ViewState(store);
        var order = view.Ordered();
        view.MoveSelection(1);
        Assert.Equal(new Focus.Row(order[0]), view.Focus.Value);
        view.MoveSelection(1);
        Assert.Equal(new Focus.Row(order[1]), view.Focus.Value);
        view.Choose(order[1], edit: true);
        Assert.Equal(new Focus.Title(order[1]), view.Focus.Value);

        // Deleting moves on to the next row; a blank one dropped as focus leaves it doesn't take the keyboard back.
        view.Delete(order[1]);
        Assert.Equal(new Focus.Row(order[2]), view.Focus.Value);
        var blank = view.Add()!;
        view.Focus.Value = null;
        view.DropIfBlank(blank);
        Assert.DoesNotContain(blank, store.Reminders.Value);
        Assert.Null(view.Focus.Value);
        // Not blank, it stays.
        view.DropIfBlank(order[0]);
        Assert.Contains(order[0], store.Reminders.Value);

        view.ToggleChosen(order[0]);
        Assert.Equal(order[0], view.Selected.Value);
        view.ToggleChosen(order[0]);
        Assert.Null(view.Selected.Value);
        Assert.Equal(new Focus.Row(order[0]), view.Focus.Value);
        view.FocusChosen();
        Assert.Null(view.Focus.Value);

        view.StartSearch();
        Assert.Equal(new Focus.SearchBox(), view.Focus.Value);
    }

    [Fact]
    public void A_new_list_is_shown_with_its_name_ready_and_a_deleted_one_goes_back_to_Today()
    {
        var store = TodoHarness.Sample();
        var view = new ViewState(store);
        view.AddList();
        var made = store.Lists.Value[^1];
        Assert.Equal("New List", made.Name.Value);
        Assert.True(view.IsShowing(made));
        Assert.Equal(new Focus.ListName(made), view.Focus.Value);
        view.DeleteList(made);
        Assert.DoesNotContain(made, store.Lists.Value);
        Assert.True(view.IsShowing(SmartList.Today));
    }

    [Fact]
    public void Days_read_as_a_list_says_them()
    {
        Assert.Equal("Today", Words.Day(s_today, s_today));
        Assert.Equal("Tomorrow", Words.Day(s_today.AddDays(1), s_today));
        Assert.Equal("Yesterday", Words.Day(s_today.AddDays(-1), s_today));
        Assert.Equal("Saturday", Words.Day(s_today.AddDays(3), s_today));
        Assert.Equal("Wed, Dec 16", Words.Day(s_today.AddDays(7), s_today));
        Assert.Equal("Jan 2, 2027", Words.Day(new DateOnly(2027, 1, 2), s_today));
        Assert.Equal(new DateOnly(2026, 12, 14), Words.NextMonday(s_today));
        Assert.Equal(new DateOnly(2026, 12, 21), Words.NextMonday(new DateOnly(2026, 12, 14)));
    }

    private static List<string> Titles(Section section) => [.. section.Items.Select(r => r.Title.Value)];
}
