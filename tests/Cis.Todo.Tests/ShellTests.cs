using Cis.Platform;

namespace Cis.Todo.Tests;

/// <summary>
/// What the app shows outside its window, on the sample data: the menu bar's commands acting on what the window shows,
/// the Dock icon's count of today's reminders, and the notifications left with the system for the days to come.
/// </summary>
public class ShellTests
{
    [Fact]
    public void The_menu_bar_has_File_Edit_View_Reminder_and_Window()
    {
        using var ui = new TodoHarness();
        Assert.Equal(
            """
            "File"
              "New Reminder" Control+N
              "New List" Shift, Control+N
              ---
              "Export Reminders…" Control+E
            [Edit menu]
            "View"
              ✓ "Today" Control+Digit1
              "Scheduled" Control+Digit2
              "All" Control+Digit3
              "Flagged" Control+Digit4
              "Completed" Control+Digit5
              ---
              "Search" Control+F
            "Reminder"
              "Completed" Shift, Control+C (disabled)
              "Flagged" Shift, Control+F (disabled)
              ---
              "Delete" Control+Backspace (disabled)
            [Window menu]

            """, ui.Platform.MenuBar!.Menus.Describe());
    }

    [Fact]
    public void Its_File_menu_exports_as_the_toolbar_button_does()
    {
        using var ui = new TodoHarness();
        Assert.True(ui.Press(Key.E, ui.Shortcut));
        Assert.Equal(Export.Options, ui.View.SaveFileRequest);
        ui.View.CancelDialog();
        ui.Frames();
        Assert.Null(ui.View.SaveFileRequest);
    }

    [Fact]
    public void Its_View_menu_shows_a_smart_list_and_checks_the_one_shown()
    {
        using var ui = new TodoHarness();
        var bar = ui.Platform.MenuBar!;

        bar.Find("View", "Flagged")!.Choose();
        ui.Frames();
        Assert.Equal(["Call the dentist about the cleaning", "Review the layout pull request", "Return the library books"], ui.Rows());
        Assert.True(bar.Find("View", "Flagged")!.IsChecked);
        Assert.False(bar.Find("View", "Today")!.IsChecked);

        // The sidebar moves the check too, and the keys choose as the menu does.
        ui.ShowList("Groceries");
        Assert.False(bar.Find("View", "Flagged")!.IsChecked);
        Assert.True(ui.Press(Key.Digit1, ui.Shortcut));
        Assert.True(bar.Find("View", "Today")!.IsChecked);
    }

    [Fact]
    public void Its_Reminder_menu_acts_on_the_chosen_reminder_and_deletes_only_while_no_text_has_the_keyboard()
    {
        using var ui = new TodoHarness();
        var bar = ui.Platform.MenuBar!;
        ui.Press(Key.ArrowDown);
        var chosen = ui.App.View!.Selected.Peek()!;
        Assert.Equal("Call the dentist about the cleaning", chosen.Title.Peek());

        Assert.True(bar.Find("Reminder", "Flagged")!.IsChecked);
        bar.Find("Reminder", "Flagged")!.Choose();
        Assert.False(chosen.Flagged.Peek());
        Assert.False(bar.Find("Reminder", "Flagged")!.IsChecked);
        bar.Find("Reminder", "Completed")!.Choose();
        ui.Frames();
        Assert.True(chosen.IsDone);
        Assert.True(bar.Find("Reminder", "Completed")!.IsChecked);

        Assert.True(bar.Find("Reminder", "Delete")!.IsEnabled);
        Assert.True(ui.Press(Key.Backspace, ui.Shortcut));
        ui.Frames();
        Assert.DoesNotContain(chosen, ui.Store.Reminders.Peek());

        // A new reminder's title has the keyboard: Delete is the text's (to the start of the line) then.
        Assert.True(ui.Press(Key.N, ui.Shortcut));
        Assert.Equal("Title", ui.Focused().Label);
        Assert.False(bar.Find("Reminder", "Delete")!.IsEnabled);
    }

    [Fact]
    public void Command_Delete_in_a_reminders_notes_deletes_the_text_not_the_reminder()
    {
        using var ui = new TodoHarness();
        var bar = ui.Platform.MenuBar!;
        ui.Press(Key.ArrowDown);
        var chosen = ui.App.View!.Selected.Peek()!;
        ui.Frames();
        // The chosen reminder's notes, empty (another reminder shows notes of its own).
        ui.Click(ui.Driver.Find(n => n.Role == AccessibilityRole.TextArea && n.Label == "Notes" && string.IsNullOrEmpty(n.Value), "empty notes"));
        Assert.Equal("Notes", ui.Focused().Label);
        Assert.Equal(chosen, ui.App.View!.Selected.Peek());
        ui.Type("Ask about Friday");
        Assert.False(bar.Find("Reminder", "Delete")!.IsEnabled);

        ui.Press(Key.Backspace, ui.Shortcut);
        ui.Frames();
        Assert.Contains(chosen, ui.Store.Reminders.Peek());
        // The text's own command ran: to the start of the line (Mac) or of the word (PC), as the key bindings say.
        var notes = chosen.Notes.Peek();
        Assert.True(notes.Length < "Ask about Friday".Length && "Ask about Friday".StartsWith(notes, StringComparison.Ordinal), notes);
    }

    [Fact]
    public void Its_commands_are_disabled_while_no_window_is_open()
    {
        using var ui = new TodoHarness();
        var bar = ui.Platform.MenuBar!;
        Assert.True(bar.Find("File", "New Reminder")!.IsEnabled);
        ui.App.MainWindow!.Close();
        Assert.False(bar.Find("File", "New Reminder")!.IsEnabled);
        Assert.False(bar.Find("View", "Today")!.IsEnabled);
        Assert.False(bar.Find("View", "Today")!.IsChecked);
    }

    [Fact]
    public void The_dock_icon_counts_todays_reminders_overdue_included()
    {
        using var ui = new TodoHarness();
        var tile = ui.Platform.AppTile!;
        Assert.Equal("5", tile.Badge);

        ui.Click("Water the plants", AccessibilityRole.CheckBox);
        Assert.Equal("4", tile.Badge);
        foreach (var reminder in ui.Store.Reminders.Peek().Where(r => r.IsOverdue(ui.Store.Today.Peek()) || r.Due.Peek() == ui.Store.Today.Peek()))
        {
            ui.Store.SetDone(reminder, true);
        }
        Assert.Null(tile.Badge);
    }

    [Fact]
    public void Reminders_due_on_days_to_come_are_left_with_the_system_at_nine_on_their_day()
    {
        using var ui = new TodoHarness(alerts: true);
        var center = ui.Platform.Notifications!;
        Assert.Equal(1, center.AccessRequests);
        Assert.Equal(
            ["Book a table for Friday", "Pay the electricity bill", "Plan next sprint", "Return the library books", "Write the release notes"],
            center.Posted.Select(n => n.Title).Order());
        var today = ui.Store.Today.Peek();
        var table = center.Posted.Single(n => n.Title == "Book a table for Friday");
        Assert.Equal(TodoAlerts.AlertOn(today.AddDays(1)), table.DeliverAt);
        Assert.Equal("Reminders", table.Body);
        Assert.Equal([TodoAlerts.DoneAction], table.Actions.Select(a => a.Id));

        // Changed, it is posted again; with no day, or done, taken back.
        var bill = ui.Store.Reminders.Peek().Single(r => r.Title.Peek() == "Pay the electricity bill");
        bill.Title.Value = "Pay the gas bill";
        Assert.Contains("Pay the gas bill", center.Posted.Select(n => n.Title));
        Assert.Equal(5, center.Posted.Count);
        bill.Due.Value = null;
        Assert.Equal(4, center.Posted.Count);
        var sprint = ui.Store.Reminders.Peek().Single(r => r.Title.Peek() == "Plan next sprint");
        ui.Store.SetDone(sprint, true);
        Assert.Equal(3, center.Posted.Count);
        Assert.Equal(1, center.AccessRequests);
    }

    [Fact]
    public void Its_button_ticks_the_reminder_off_and_pressing_it_shows_the_reminder()
    {
        using var ui = new TodoHarness(alerts: true);
        var center = ui.Platform.Notifications!;
        var table = ui.Store.Reminders.Peek().Single(r => r.Title.Peek() == "Book a table for Friday");
        var library = ui.Store.Reminders.Peek().Single(r => r.Title.Peek() == "Return the library books");

        center.Respond(TodoAlerts.IdOf(table), TodoAlerts.DoneAction);
        Assert.True(table.IsDone);

        center.Respond(TodoAlerts.IdOf(library));
        ui.Frames();
        Assert.False(library.IsDone);
        Assert.Equal(library, ui.App.View!.Selected.Peek());
        Assert.Contains("Return the library books", ui.Rows());
        Assert.Equal("Return the library books", ui.Focused().Label);
        Assert.DoesNotContain(center.Posted, n => n.Id == TodoAlerts.IdOf(library));
    }

    [Fact]
    public void Where_the_user_says_no_nothing_is_posted_and_nothing_is_asked_again()
    {
        using var ui = new TodoHarness(alerts: true, grantsNotifications: false);
        var center = ui.Platform.Notifications!;
        Assert.Empty(center.Posted);
        ui.Store.Reminders.Peek()[0].Due.Value = ui.Store.Today.Peek().AddDays(4);
        Assert.Empty(center.Posted);
        Assert.Equal(1, center.AccessRequests);
    }
}
