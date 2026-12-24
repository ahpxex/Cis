using Cis.Platform;
using Cis.UI;
using static Cis.UI.Testing.Expectations;

namespace Cis.Todo.Tests;

/// <summary>
/// What the app shows outside its window, on the sample data: the menu bar's commands acting on what the window shows,
/// the Dock icon's count of today's reminders, and the notifications left with the system for the days to come.
/// </summary>
public class ShellTests
{
    [Fact]
    public void On_linux_every_command_is_in_the_button_beside_the_windows_own()
    {
        using var ui = new TodoHarness(names: SystemNames.Gnome, menus: WindowMenuStyle.Button);
        // No row of titles over the sidebar: one button, whose menu has them.
        Expect(ui.Ui.GetByRole(AccessibilityRole.MenuBar)).ToHaveCount(0);
        ui.Ui.GetByRole(AccessibilityRole.MenuButton, "Main Menu").Click();
        var items = ui.Ui.GetByRole(AccessibilityRole.Menu).GetByRole(AccessibilityRole.MenuItem);
        Expect(items).ToHaveLabels("File", "View", "Reminder");
        ui.Ui.GetByRole(AccessibilityRole.MenuItem, "File").Click();
        // Printing is only in the menus.
        Expect(ui.Ui.GetByRole(AccessibilityRole.MenuItem, "Print…")).ToBeVisible();
        Expect(ui.Ui).ToMatchScreenshot("reminders-main-menu");
        ui.Ui.GetByRole(AccessibilityRole.MenuItem, "New Reminder").Click();
        Assert.True(ui.App.View!.Selected.Peek()!.IsBlank);
    }

    [Fact]
    public void On_windows_the_menus_are_a_row_of_titles_over_the_sidebar()
    {
        using var ui = new TodoHarness(menus: WindowMenuStyle.Titles);
        Expect(ui.Ui.GetByRole(AccessibilityRole.MenuBar).GetByRole(AccessibilityRole.MenuItem)).ToHaveLabels("File", "Edit", "View", "Reminder");
        Expect(ui.Ui.GetByRole(AccessibilityRole.MenuButton, "Main Menu")).ToHaveCount(0);
    }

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
              "Export Again" Shift, Control+E (disabled)
              ---
              "Export as PDF…"
              "Print…" Control+P
            [Edit menu]
            "View"
              ✓ "Today" Control+Digit1
              "Scheduled" Control+Digit2
              "All" Control+Digit3
              "Flagged" Control+Digit4
              "Completed" Control+Digit5
              ---
              "Search" Control+F
              ---
              "Show Today in Notification Area"
              "Quick Add from Anywhere (Ctrl+Alt+Space)"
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
    public void The_dock_icons_menu_ticks_off_the_reminders_due_today()
    {
        using var ui = new TodoHarness();
        var menu = ui.Platform.AppTile!.Menu;
        var due = ui.Store.Reminders.Peek().Where(r => ui.Store.Belongs(SmartList.Today, r)).ToList();
        Assert.Equal(5, due.Count);
        Assert.Equal(["Due Today", .. due.Select(r => $"Complete “{r.Title.Peek()}”")], menu.Items.Select(i => i.Text));
        Assert.False(menu[0].IsEnabled);

        menu[1].Choose();
        Assert.True(due[0].IsDone);
        Assert.Equal("4", ui.Platform.AppTile.Badge);
        Assert.Equal(["Due Today", .. due.Skip(1).Select(r => $"Complete “{r.Title.Peek()}”")], menu.Items.Select(i => i.Text));
        // A title changed shows in the menu; a reminder due today from now on comes into it.
        due[1].Title.Value = "Water the herbs";
        Assert.Equal("Complete “Water the herbs”", menu[1].Text);
        foreach (var reminder in due.Skip(1)) ui.Store.SetDone(reminder, true);
        Assert.Equal(["Nothing Due Today"], menu.Items.Select(i => i.Text));
        var later = ui.Store.Reminders.Peek().First(r => !r.IsDone && r.Due.Peek() is null);
        later.Due.Value = ui.Store.Today.Peek();
        Assert.Equal(["Due Today", $"Complete “{later.Title.Peek()}”"], menu.Items.Select(i => i.Text));
    }

    [Fact]
    public void Shown_from_the_View_menu_todays_reminders_are_at_the_right_of_the_menu_bar_until_hidden_again()
    {
        using var ui = new TodoHarness();
        var bar = ui.Platform.MenuBar!;
        Assert.Empty(ui.Platform.StatusItems);

        bar.Find("View", "Show Today in Notification Area")!.Choose();
        Assert.True(bar.Find("View", "Show Today in Notification Area")!.IsChecked);
        var item = Assert.Single(ui.Platform.StatusItems);
        Assert.Equal("5", item.Text);
        Assert.NotNull(item.Icon);
        Assert.Equal("Due Today", item.ToolTip);
        Assert.Equal(ui.Platform.AppTile!.Menu.Items.Select(i => i.Text), item.Menu.Items.Select(i => i.Text));

        item.Menu[1].Choose();
        Assert.Equal("4", item.Text);
        Assert.Equal(5, item.Menu.Count);

        bar.Find("View", "Show Today in Notification Area")!.Choose();
        Assert.False(bar.Find("View", "Show Today in Notification Area")!.IsChecked);
        Assert.Empty(ui.Platform.StatusItems);
        Assert.True(item.IsDisposed);
        // Shown again, it is back as it was left.
        bar.Find("View", "Show Today in Notification Area")!.Choose();
        Assert.Equal("4", Assert.Single(ui.Platform.StatusItems).Text);
    }

    [Fact]
    public void Pressed_the_item_opens_a_panel_of_todays_reminders_to_add_to_and_tick_off()
    {
        using var ui = new TodoHarness();
        ui.Platform.MenuBar!.Find("View", "Show Today in Notification Area")!.Choose();
        var item = Assert.Single(ui.Platform.StatusItems);
        Assert.True(item.Press());
        var panel = ui.App.Windows.Single(window => window.Title == TodayPanel.Title);
        ui.Ui.SwitchTo(panel, focus: false);
        Expect(ui.Ui.GetByRole(AccessibilityRole.CheckBox)).ToHaveCount(5);
        Expect(ui.Ui).ToMatchScreenshot("today-panel");

        ui.Ui.Type("Water the herbs");
        ui.Ui.Press(Key.Enter);
        ui.Ui.Frames();
        Assert.Equal("6", item.Text);
        Expect(ui.Ui.GetByRole(AccessibilityRole.TextField)).ToHaveValue("");
        ui.Ui.GetByRole(AccessibilityRole.CheckBox, "Water the herbs").Click();
        Assert.Equal("5", item.Text);
        ui.Ui.Press(Key.Escape);
        Assert.False(panel.IsOpen);
    }

    private const string QuickAddCommand = "Quick Add from Anywhere (Ctrl+Alt+Space)";
    private static readonly MenuShortcut s_quickAddKeys = new(Key.Space, KeyModifiers.Control | KeyModifiers.Alt);

    [Fact]
    public void Quick_add_from_anywhere_opens_a_panel_over_other_apps_that_adds_a_reminder_for_today_until_turned_off()
    {
        using var ui = new TodoHarness();
        var bar = ui.Platform.MenuBar!;
        var shortcuts = ui.Platform.GlobalShortcuts!;
        Assert.False(bar.Find("View", QuickAddCommand)!.IsChecked);
        Assert.False(shortcuts.Press(s_quickAddKeys));

        bar.Find("View", QuickAddCommand)!.Choose();
        Assert.True(ui.App.QuickAdd);
        Assert.True(bar.Find("View", QuickAddCommand)!.IsChecked);
        Assert.Equal([s_quickAddKeys], shortcuts.Registered);

        // Pressed: a borderless, see-through panel that doesn't bring the app forward, its field with the keyboard. The
        // window stays where it was.
        var main = ui.App.MainWindow!;
        var mainView = ui.View;
        var activations = mainView.Activations;
        var count = ui.Store.Reminders.Peek().Count;
        Assert.True(shortcuts.Press(s_quickAddKeys));
        var panel = ui.Ui.SwitchTo(QuickAddPanel.Title);
        Assert.Same(panel, ui.App.QuickAddWindow);
        Assert.Equal(WindowKind.NonActivating, panel.Kind);
        Assert.True(panel.Borderless);
        Assert.True(panel.IsSeeThrough);
        Assert.Equal(activations, mainView.Activations);
        Assert.Equal(QuickAddPanel.Title, ui.Ui.Focused?.Label);
        Expect(ui.Ui).ToMatchScreenshot("quick-add");

        // Pressed again while open: the same panel, no other.
        Assert.True(shortcuts.Press(s_quickAddKeys));
        ui.Ui.Frames();
        Assert.Same(panel, ui.App.QuickAddWindow);
        Assert.Single(ui.Ui.Windows, w => w.Title == QuickAddPanel.Title);

        // Return adds it for today, in the first list, and closes the panel; the window, showing Today, chooses it.
        ui.Ui.Type("Call the plumber");
        ui.Ui.Press(Key.Enter);
        Assert.False(panel.IsOpen);
        Assert.Null(ui.App.QuickAddWindow);
        ui.Ui.SwitchTo(main);
        Assert.Equal(count + 1, ui.Store.Reminders.Peek().Count);
        var made = ui.Store.Reminders.Peek()[^1];
        Assert.Equal("Call the plumber", made.Title.Peek());
        Assert.Equal(TodoHarness.Today, made.Due.Peek());
        Assert.Same(ui.Store.Lists.Peek()[0], made.List);
        Assert.Same(made, ui.App.View!.Selected.Peek());

        // Escape closes it with nothing added, as does turning to another window.
        Assert.True(shortcuts.Press(s_quickAddKeys));
        ui.Ui.SwitchTo(QuickAddPanel.Title);
        ui.Ui.Type("Never mind");
        ui.Ui.Press(Key.Escape);
        Assert.Null(ui.App.QuickAddWindow);
        Assert.True(shortcuts.Press(s_quickAddKeys));
        ui.Ui.SwitchTo(QuickAddPanel.Title);
        ui.Ui.SwitchTo(main);
        Assert.Null(ui.App.QuickAddWindow);
        Assert.Equal(count + 1, ui.Store.Reminders.Peek().Count);

        bar.Find("View", QuickAddCommand)!.Choose();
        Assert.False(ui.App.QuickAdd);
        Assert.False(bar.Find("View", QuickAddCommand)!.IsChecked);
        Assert.Empty(shortcuts.Registered);
        Assert.False(shortcuts.Press(s_quickAddKeys));
    }

    [Fact]
    public void Quick_add_held_by_another_app_or_the_system_stays_off_and_the_window_says_who_has_its_keys()
    {
        using (var ui = new TodoHarness())
        {
            ui.Platform.GlobalShortcuts!.HoldInAnotherApp(s_quickAddKeys);
            ui.Platform.MenuBar!.Find("View", QuickAddCommand)!.Choose();
            ui.Frames();
            Assert.False(ui.App.QuickAdd);
            Assert.False(ui.Platform.MenuBar.Find("View", QuickAddCommand)!.IsChecked);
            var toast = Assert.Single(ui.App.MainWindow!.Toasts);
            Assert.Equal(NoticeStyle.Warning, toast.Style);
            Assert.Equal("Quick Add is off. Another app uses Ctrl+Alt+Space already.", toast.Message);

            // Given up there, it turns on.
            ui.Platform.GlobalShortcuts.ReleaseInAnotherApp(s_quickAddKeys);
            Assert.Equal(GlobalShortcutStatus.Registered, ui.App.SetQuickAdd(true));
            Assert.True(ui.App.QuickAdd);
        }
        using (var ui = new TodoHarness(systemShortcuts: [s_quickAddKeys]))
        {
            Assert.Equal(GlobalShortcutStatus.TakenBySystem, ui.App.SetQuickAdd(true));
            ui.Frames();
            Assert.False(ui.App.QuickAdd);
            Assert.Equal("Quick Add is off. Ctrl+Alt+Space is one of the system's shortcuts.",
                Assert.Single(ui.App.MainWindow!.Toasts).Message);
        }
        // A desktop that asks its user answers after it was turned on: refused, it is off again.
        using (var ui = new TodoHarness())
        {
            Assert.Equal(GlobalShortcutStatus.Registered, ui.App.SetQuickAdd(true));
            Assert.True(ui.Platform.GlobalShortcuts!.Refuse(s_quickAddKeys));
            ui.Frames();
            Assert.False(ui.App.QuickAdd);
            Assert.False(ui.Platform.MenuBar!.Find("View", QuickAddCommand)!.IsChecked);
            Assert.Equal("Quick Add is off. The system didn't let the app have Ctrl+Alt+Space.",
                Assert.Single(ui.App.MainWindow!.Toasts).Message);
            Assert.Equal(GlobalShortcutStatus.Registered, ui.App.SetQuickAdd(true));
        }
    }

    [Fact]
    public void Reminders_due_on_days_to_come_are_left_with_the_system_at_nine_on_their_day()
    {
        // The platform's clock starts at noon, UTC as its time zone, so today's nine o'clock has passed wherever it runs.
        using var ui = new TodoHarness(alerts: true);
        var center = ui.Platform.Notifications!;
        Assert.Empty(center.Posted);
        Settled(ui);
        Assert.Equal(1, center.AccessRequests);
        Assert.Equal(
            ["Book a table for Friday", "Pay the electricity bill", "Plan next sprint", "Return the library books", "Write the release notes"],
            center.Posted.Select(n => n.Title).Order());
        var today = ui.Store.Today.Peek();
        var table = center.Posted.Single(n => n.Title == "Book a table for Friday");
        Assert.Equal(new DateTimeOffset(today.AddDays(1).ToDateTime(TodoAlerts.AlertTime), TimeSpan.Zero), table.DeliverAt);
        Assert.Equal(ui.App.Alerts!.AlertOn(today.AddDays(1)), table.DeliverAt);
        Assert.Equal("Reminders", table.Body);
        Assert.Equal([TodoAlerts.DoneAction], table.Actions.Select(a => a.Id));

        // Changed, it is posted again; with no day, or done, taken back.
        var bill = ui.Store.Reminders.Peek().Single(r => r.Title.Peek() == "Pay the electricity bill");
        bill.Title.Value = "Pay the gas bill";
        Settled(ui);
        Assert.Contains("Pay the gas bill", center.Posted.Select(n => n.Title));
        Assert.Equal(5, center.Posted.Count);
        bill.Due.Value = null;
        Settled(ui);
        Assert.Equal(4, center.Posted.Count);
        var sprint = ui.Store.Reminders.Peek().Single(r => r.Title.Peek() == "Plan next sprint");
        ui.Store.SetDone(sprint, true);
        Settled(ui);
        Assert.Equal(3, center.Posted.Count);
        Assert.Equal(1, center.AccessRequests);
    }

    [Fact]
    public void A_title_typed_is_posted_once_with_what_was_typed_when_typing_stops()
    {
        using var ui = new TodoHarness(alerts: true);
        var center = ui.Platform.Notifications!;
        Settled(ui);
        var posts = center.PostCount;
        var table = ui.Store.Reminders.Peek().Single(r => r.Title.Peek() == "Book a table for Friday");
        foreach (var title in new[] { "Book a table for S", "Book a table for Sa", "Book a table for Sat" })
        {
            table.Title.Value = title;
            ui.Platform.AdvanceTime(TodoAlerts.Settle / 4);
        }
        Assert.Equal(posts, center.PostCount);
        Settled(ui);
        Assert.Equal(posts + 1, center.PostCount);
        Assert.Equal("Book a table for Sat", center.Posted.Single(n => n.Id == TodoAlerts.IdOf(table)).Title);
    }

    [Fact]
    public void Reminders_added_are_posted_and_those_deleted_or_moved_to_a_new_day_taken_back()
    {
        using var ui = new TodoHarness(alerts: true);
        var center = ui.Platform.Notifications!;
        Settled(ui);
        var store = ui.Store;
        var list = store.Lists.Peek()[0];
        var added = store.AddReminder(list, "Renew the passport");
        added.Due.Value = store.Today.Peek().AddDays(30);
        Settled(ui);
        Assert.Contains("Renew the passport", center.Posted.Select(n => n.Title));

        store.Remove(added);
        var library = store.Reminders.Peek().Single(r => r.Title.Peek() == "Return the library books");
        store.Remove(library);
        Settled(ui);
        Assert.DoesNotContain(center.Posted, n => n.Id == TodoAlerts.IdOf(added) || n.Id == TodoAlerts.IdOf(library));
        Assert.Equal(4, center.Posted.Count);

        // A new day takes back what was due on it, its nine o'clock having passed by noon.
        var tomorrow = store.Today.Peek().AddDays(1);
        var dueTomorrow = center.Posted.Count(n => n.DeliverAt == ui.App.Alerts!.AlertOn(tomorrow));
        Assert.True(dueTomorrow > 0);
        using (var later = new TodoHarness(alerts: true, followClock: true))
        {
            // Only checked here, the app's own day: the clock moving on to tomorrow moves the store with it.
            later.Platform.AdvanceTime(TimeSpan.FromDays(1));
            Assert.Equal(TodoHarness.Today.AddDays(1), later.Store.Today.Peek());
        }
        ui.Platform.AdvanceTime(TimeSpan.FromDays(1));
        store.Today.Value = tomorrow;
        Settled(ui);
        Assert.Equal(4 - dueTomorrow, center.Posted.Count);
    }

    [Fact]
    public void Its_button_ticks_the_reminder_off_and_pressing_it_shows_the_reminder()
    {
        using var ui = new TodoHarness(alerts: true);
        var center = ui.Platform.Notifications!;
        Settled(ui);
        var table = ui.Store.Reminders.Peek().Single(r => r.Title.Peek() == "Book a table for Friday");
        var library = ui.Store.Reminders.Peek().Single(r => r.Title.Peek() == "Return the library books");

        center.Respond(TodoAlerts.IdOf(table), TodoAlerts.DoneAction);
        Assert.True(table.IsDone);
        Settled(ui);
        Assert.DoesNotContain(center.Posted, n => n.Id == TodoAlerts.IdOf(table));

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
        Settled(ui);
        Assert.Empty(center.Posted);
        ui.Store.Reminders.Peek()[0].Due.Value = ui.Store.Today.Peek().AddDays(4);
        Settled(ui);
        Assert.Empty(center.Posted);
        Assert.Equal(1, center.AccessRequests);
    }

    [Fact]
    public void Changes_not_yet_settled_are_posted_as_the_app_exits()
    {
        using var ui = new TodoHarness(alerts: true);
        var center = ui.Platform.Notifications!;
        Settled(ui);
        var table = ui.Store.Reminders.Peek().Single(r => r.Title.Peek() == "Book a table for Friday");
        table.Title.Value = "Book a table for Saturday";
        ui.App.OnExiting();
        Assert.Equal("Book a table for Saturday", center.Posted.Single(n => n.Id == TodoAlerts.IdOf(table)).Title);
    }

    // Lets the changes made settle: the alerts post them once they stop for a while.
    private static void Settled(TodoHarness ui)
    {
        ui.Platform.AdvanceTime(TodoAlerts.Settle);
        ui.Frames();
    }
}
