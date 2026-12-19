using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;
using Brush = Cis.Graphics.Brush;

namespace Cis.Todo.Tests;

/// <summary>
/// The app used as a user would: everything is found by what assistive technology reads it as, and changed by clicks,
/// typing and keys, with every frame checked along the way. It opens on the sample data, on <see cref="TodoHarness.Today"/>.
/// </summary>
public class TodoAppTests
{
    private static readonly string[] s_today =
        ["Call the dentist about the cleaning", "Renew passport", "Review the layout pull request", "Reply to the design feedback", "Water the plants"];

    private static readonly string[] s_groceries = ["Oat milk", "Eggs", "Sourdough loaf", "Lemons"];

    [Fact]
    public void The_window_goes_no_smaller_than_its_minimum_and_everything_fits_there()
    {
        // Every frame is audited: nothing spills out of where it was put.
        using var ui = new TodoHarness(size: new Size(200, 150));
        Assert.Equal(TodoWindow.MinSize, ui.View.Metrics.Size);
        Assert.Equal(s_today, ui.Rows());
        // A reminder chosen shows its options under it.
        ui.Click(ui.TitleField("Renew passport"));
        ui.View.Resize(new Size(100, 100));
        ui.Frames();
        Assert.Equal(TodoWindow.MinSize, ui.View.Metrics.Size);
    }

    [Fact]
    public void The_top_of_the_window_moves_it_and_everything_below_stays_clickable()
    {
        using var ui = new TodoHarness();
        // The title bar is overlaid: the sidebar and the list run up under the window's buttons, and keep clear of them.
        Assert.Equal(28, ui.View.Metrics.SafeArea.Top);
        var search = ui.Find("Search", AccessibilityRole.TextField);
        Assert.True(search.Bounds.Y >= 28);
        var add = ui.Find("New Reminder", AccessibilityRole.Button);
        Assert.True(add.Bounds.Y >= 28);

        // A press in that strip, over the sidebar or the list, moves the window rather than reaching the app.
        ui.Click(100, 12);
        ui.Click(600, 12);
        Assert.Equal(2, ui.View.TitleBarPresses);
        Assert.Equal(s_today, ui.Rows());

        // Just below it, the toolbar's button makes a reminder as ever.
        ui.Click(add);
        Assert.Equal(6, ui.Rows().Count);
        Assert.Equal(2, ui.View.TitleBarPresses);
    }

    [Fact]
    public void It_shows_its_icon_while_it_runs_and_its_icon_files_read_as_macOS_reads_them()
    {
        using var ui = new TodoHarness();
        var icon = Assert.IsType<Graphics.Bitmap>(ui.Platform.ApplicationIcon);
        var png = Path.Combine(AppContext.BaseDirectory, "AppIcon.png");
        Assert.Equal(Graphics.PngDecoder.Decode(File.ReadAllBytes(png)).Pixels.ToArray(), icon.Pixels.ToArray());
        AppIconFiles.Check(Path.Combine(AppContext.BaseDirectory, "AppIcon.icns"), png);
    }

    [Fact]
    public void Its_icon_file_for_Windows_reads_as_Windows_reads_it() => AppIconFiles.CheckIco(Path.Combine(AppContext.BaseDirectory, "AppIcon.ico"));

    [Fact]
    public void It_opens_on_Today_and_the_sidebar_shows_the_other_lists()
    {
        using var ui = new TodoHarness();
        Assert.Equal(s_today, ui.Rows());
        Assert.Equal(["Reminders", "Groceries", "Work", "Home"], ui.Lists());
        Assert.Equal(["Today", "5"], ui.PaneTexts().Take(2));

        ui.Click("Scheduled", AccessibilityRole.Button);
        Assert.Equal(10, ui.Rows().Count);
        Assert.Contains("Overdue", ui.Labels(AccessibilityRole.Text));
        Assert.Contains("Monday, December 14", ui.Labels(AccessibilityRole.Text));

        ui.ShowList("Groceries");
        Assert.Equal(s_groceries, ui.Rows());
        Assert.Equal("Groceries", ui.Find("List Name").Value);
        Assert.Contains("2 Completed", ui.Labels(AccessibilityRole.Text));

        ui.Click("Completed", AccessibilityRole.Button);
        Assert.Equal(["Update the roadmap", "Coffee beans", "Olive oil", "Back up the laptop"], ui.Rows());
        Assert.True(ui.Find("New Reminder").States.HasFlag(AccessibilityStates.Disabled));
    }

    [Fact]
    public void A_ticked_reminder_stays_until_the_list_is_shown_again()
    {
        using var ui = new TodoHarness();
        ui.Click("Water the plants", AccessibilityRole.CheckBox);
        Assert.True(ui.Find("Water the plants", AccessibilityRole.CheckBox).States.HasFlag(AccessibilityStates.Checked));
        Assert.NotNull(Reminder(ui, "Water the plants").Completed.Value);
        Assert.Equal(s_today, ui.Rows());
        Assert.Equal("4", ui.PaneTexts()[1]);

        ui.Click("Today", AccessibilityRole.Button);
        Assert.Equal(s_today[..^1], ui.Rows());
    }

    [Theory]
    [InlineData(KeyBindingStyle.Pc)]
    [InlineData(KeyBindingStyle.Apple)]
    public void The_shortcut_makes_a_reminder_and_Enter_the_next_until_one_is_left_blank(KeyBindingStyle keyBindings)
    {
        using var ui = new TodoHarness(keyBindings: keyBindings);
        ui.ShowList("Groceries");
        // The platform's shortcut modifier, Command with Apple's conventions and Control with the PC's; not the other.
        var other = keyBindings == KeyBindingStyle.Apple ? KeyModifiers.Control : KeyModifiers.Meta;
        Assert.False(ui.Press(Key.N, other));
        Assert.Equal(s_groceries, ui.Rows());
        ui.Press(Key.N, ui.Shortcut);
        Assert.Equal([.. s_groceries, "New Reminder"], ui.Rows());
        Assert.Equal(("Title", ""), (ui.Focused().Label, ui.Focused().Value));
        // Its details button is named as the row is, not after the empty title.
        Assert.True(ui.Driver.Has("Details of New Reminder", AccessibilityRole.Button));

        ui.Type("Butter");
        ui.Press(Key.Enter);
        ui.Type("Jam");
        ui.Press(Key.Enter);
        Assert.Equal([.. s_groceries, "Butter", "Jam", "New Reminder"], ui.Rows());
        // Enter in the blank one ends it.
        ui.Press(Key.Enter);
        Assert.Equal([.. s_groceries, "Butter", "Jam"], ui.Rows());
        Assert.Equal(2, ui.Store.Reminders.Count(r => r.Title.Value is "Butter" or "Jam" && r.List.Name.Value == "Groceries"));

        // The button makes one after the chosen reminder, as Enter does.
        ui.Click(ui.TitleField("Eggs"));
        ui.Click("New Reminder", AccessibilityRole.Button);
        ui.Type("Flour");
        Assert.Equal(["Oat milk", "Eggs", "Flour", "Sourdough loaf", "Lemons", "Butter", "Jam"], ui.Rows());
    }

    [Fact]
    public void A_click_below_the_reminders_makes_one_and_another_drops_it_if_left_blank()
    {
        using var ui = new TodoHarness();
        ui.ShowList("Groceries");
        ui.Click(600, 600);
        Assert.Equal([.. s_groceries, "New Reminder"], ui.Rows());
        Assert.Equal("Title", ui.Focused().Label);
        ui.Click(600, 600);
        Assert.Equal([.. s_groceries, "New Reminder"], ui.Rows());
        ui.Type("Salt");
        Assert.Equal([.. s_groceries, "Salt"], ui.Rows());
    }

    [Fact]
    public void A_blank_reminder_stays_while_the_window_is_away_and_goes_once_left_here()
    {
        using var ui = new TodoHarness();
        ui.ShowList("Groceries");
        ui.Press(Key.N, ui.Shortcut);
        // Another app comes forward and goes again: the reminder is still being written.
        ui.View.SetFocus(false);
        ui.Frames();
        ui.View.SetFocus(true);
        ui.Frames();
        Assert.Equal([.. s_groceries, "New Reminder"], ui.Rows());
        Assert.Equal("Title", ui.Focused().Label);
        ui.Click(ui.TitleField("Eggs"));
        Assert.Equal(s_groceries, ui.Rows());
    }

    [Fact]
    public void Keys_for_a_check_box_stay_with_it()
    {
        using var ui = new TodoHarness();
        ui.ShowList("Groceries");
        ui.Click("Eggs", AccessibilityRole.CheckBox);
        Assert.Equal((AccessibilityRole.CheckBox, "Eggs"), (ui.Focused().Role, ui.Focused().Label));
        ui.Press(Key.Backspace);
        ui.Press(Key.Delete);
        Assert.Equal(s_groceries, ui.Rows());
        // Space is the check box's own: it unticks.
        ui.Press(Key.Space);
        Assert.Null(Reminder(ui, "Eggs").Completed.Value);
    }

    [Fact]
    public void A_reminder_chosen_in_a_search_is_not_followed_once_it_ends()
    {
        using var ui = new TodoHarness();
        ui.ShowList("Groceries");
        ui.Press(Key.F, ui.Shortcut);
        ui.Type("passport");
        ui.Click(ui.TitleField("Renew passport"));
        ui.Click(ui.Find("Search"));
        ui.Retype("");
        Assert.Equal(s_groceries, ui.Rows());
        ui.Press(Key.N, ui.Shortcut);
        Assert.Equal([.. s_groceries, "New Reminder"], ui.Rows());
        Assert.Equal("Groceries", ui.Store.Reminders[^1].List.Name.Value);
    }

    [Fact]
    public void Rows_take_the_keyboard_to_move_tick_delete_and_edit()
    {
        using var ui = new TodoHarness();
        ui.ShowList("Groceries");
        ui.Click(ui.TitleField("Eggs"));
        Assert.Equal(("Title", "Eggs"), (ui.Focused().Label, ui.Focused().Value));
        // Escape leaves the title for the row.
        ui.Press(Key.Escape);
        Assert.Equal((AccessibilityRole.ListItem, "Eggs"), (ui.Focused().Role, ui.Focused().Label));

        ui.Press(Key.ArrowDown);
        Assert.Equal("Sourdough loaf", ui.Focused().Label);
        ui.Press(Key.Space);
        Assert.NotNull(Reminder(ui, "Sourdough loaf").Completed.Value);
        ui.Press(Key.Space);
        Assert.Null(Reminder(ui, "Sourdough loaf").Completed.Value);

        ui.Press(Key.Backspace);
        Assert.Equal(["Oat milk", "Eggs", "Lemons"], ui.Rows());
        Assert.Equal("Lemons", ui.Focused().Label);
        ui.Press(Key.ArrowUp);
        ui.Press(Key.ArrowUp);
        ui.Press(Key.ArrowUp);
        Assert.Equal("Oat milk", ui.Focused().Label);

        ui.Press(Key.Enter);
        Assert.Equal(("Title", "Oat milk"), (ui.Focused().Label, ui.Focused().Value));
        // Typing over the title, selected as the row hands over, renames it.
        ui.Type("Soy milk");
        Assert.Equal("Soy milk", ui.Store.Reminders[5].Title.Value);
        // A title cleared and left goes with its reminder.
        ui.Retype("");
        ui.Press(Key.Escape);
        Assert.Equal(["Eggs", "Lemons"], ui.Rows());
    }

    [Fact]
    public void A_misspelled_title_is_marked_and_its_menu_corrects_it()
    {
        using var ui = new TodoHarness(spellingWords: ["buy", "fresh", "lemons", "eggs", "oat", "milk", "sourdough", "loaf"]);
        ui.ShowList("Groceries");
        ui.Click(ui.TitleField("Eggs"));
        ui.Retype("Fresh lemnos");
        // Checked once typing rests.
        ui.Platform.AdvanceTime(TextBox.SpellingDelay);
        ui.Frames();
        Assert.Contains(("Fresh lemnos", null), ui.Platform.SpellChecker!.Checks);

        // The text box's own menu, at the keyboard: the word under the caret, corrected in place.
        ui.Press(Key.F10, KeyModifiers.Shift);
        Assert.Equal("lemons", ui.Driver.Labels(AccessibilityRole.MenuItem)[0]);
        ui.Click("lemons", AccessibilityRole.MenuItem);
        Assert.Equal(("Title", "Fresh lemons"), (ui.Focused().Label, ui.Focused().Value));
        Assert.Equal("Fresh lemons", Reminder(ui, "Fresh lemons").Title.Value);
    }

    [Fact]
    public void A_chosen_reminder_offers_a_day_a_flag_a_priority_and_deleting_it()
    {
        using var ui = new TodoHarness();
        ui.ShowList("Groceries");
        ui.Click(ui.TitleField("Eggs"));
        var eggs = Reminder(ui, "Eggs");

        ui.Click("Tomorrow", AccessibilityRole.Button);
        Assert.Equal(TodoHarness.Today.AddDays(1), eggs.Due.Value);
        Assert.Contains("Tomorrow", ui.Labels(AccessibilityRole.Text));
        ui.Click("Next Week", AccessibilityRole.Button);
        Assert.Equal(new DateOnly(2026, 12, 14), eggs.Due.Value);
        ui.Click("No Date", AccessibilityRole.Button);
        Assert.Null(eggs.Due.Value);
        Assert.False(ui.Has("No Date"));

        ui.Click("Flag", AccessibilityRole.Button);
        Assert.True(eggs.Flagged.Value);
        Assert.True(ui.Has("Flagged"));
        ui.Click("Priority: None", AccessibilityRole.Button);
        ui.Click("Priority: Low", AccessibilityRole.Button);
        Assert.Equal(Priority.Medium, eggs.Priority.Value);
        Assert.Contains("Medium priority", ui.Labels(AccessibilityRole.Text));
        Assert.Equal(1, ui.Store.Count(SmartList.Flagged) - 3);

        ui.Click("Delete", AccessibilityRole.Button);
        Assert.Equal(["Oat milk", "Sourdough loaf", "Lemons"], ui.Rows());
        Assert.DoesNotContain(eggs, ui.Store.Reminders);
        // The next one is chosen, with the keyboard.
        Assert.Equal("Sourdough loaf", ui.Focused().Label);
    }

    [Fact]
    public void Search_finds_across_lists_and_Escape_ends_it()
    {
        using var ui = new TodoHarness();
        ui.Press(Key.F, ui.Shortcut);
        Assert.Equal("Search", ui.Focused().Label);
        ui.Type("milk");
        Assert.Equal(["Oat milk"], ui.Rows());
        Assert.True(ui.Has("Results for “milk”"));
        ui.Retype("zzz");
        Assert.Empty(ui.Rows());
        Assert.True(ui.Has("No Results"));
        ui.Press(Key.Escape);
        Assert.Equal(s_today, ui.Rows());
    }

    [Fact]
    public void A_new_list_is_named_in_place_colored_and_deleted_after_asking()
    {
        using var ui = new TodoHarness();
        ui.Click("Add List", AccessibilityRole.Button);
        Assert.Equal(("List Name", "New List"), (ui.Focused().Label, ui.Focused().Value));
        Assert.True(ui.Has("No Reminders"));
        ui.Type("Books");
        ui.Press(Key.Enter);
        var books = Assert.Single(ui.Store.Lists, list => list.Name.Value == "Books");
        Assert.Equal("Books, 0", ui.ListItem("Books").Label);

        ui.Click("Red", AccessibilityRole.RadioButton);
        Assert.Equal(ListColor.Red, books.Color.Value);

        // A name cleared goes back to what it was.
        ui.Click(ui.Find("List Name"));
        ui.Retype("");
        ui.ShowList("Groceries");
        Assert.Equal("Books", books.Name.Value);

        ui.ShowList("Books");
        ui.Click(600, 600);
        ui.Type("Dune");
        ui.Click("Delete List", AccessibilityRole.Button);
        Assert.True(ui.Has("Delete it and its reminder?"));
        ui.Click("Cancel", AccessibilityRole.Button);
        Assert.Contains(books, ui.Store.Lists);
        ui.Click("Delete List", AccessibilityRole.Button);
        // Asking, the question's button (Cancel the default, as deleting destroys) takes the place of the one that asked.
        Assert.Equal("Cancel", ui.Focused().Label);
        ui.Click("Delete List", AccessibilityRole.Button);
        Assert.DoesNotContain(books, ui.Store.Lists);
        Assert.DoesNotContain(ui.Store.Reminders, r => r.Title.Value == "Dune");
        Assert.Equal(s_today, ui.Rows());
    }

    [Fact]
    public void Enter_in_a_list_name_ends_it_and_the_keyboard_goes_back_to_the_chosen_row_or_to_the_window()
    {
        using var ui = new TodoHarness();
        ui.ShowList("Groceries");
        ui.Click(ui.Find("List Name"));
        // With nothing chosen, nothing keeps the keyboard, so the window's keys work again.
        ui.Press(Key.Enter);
        Assert.DoesNotContain(ui.Nodes(), node => node.States.HasFlag(AccessibilityStates.Focused));
        ui.Press(Key.ArrowDown);
        Assert.Equal((AccessibilityRole.ListItem, "Oat milk"), (ui.Focused().Role, ui.Focused().Label));

        // With a reminder chosen, its row takes the keyboard back, from Enter and from Escape.
        ui.Click(ui.Find("List Name"));
        ui.Press(Key.Enter);
        Assert.Equal((AccessibilityRole.ListItem, "Oat milk"), (ui.Focused().Role, ui.Focused().Label));
        ui.Click(ui.Find("List Name"));
        ui.Press(Key.Escape);
        Assert.Equal((AccessibilityRole.ListItem, "Oat milk"), (ui.Focused().Role, ui.Focused().Label));
        ui.Press(Key.N, ui.Shortcut);
        Assert.Equal(("Title", ""), (ui.Focused().Label, ui.Focused().Value));
    }

    [Fact]
    public void Completed_reminders_show_on_request_and_clear_after_asking()
    {
        using var ui = new TodoHarness();
        ui.ShowList("Groceries");
        ui.Click("Show Completed", AccessibilityRole.Button);
        Assert.Equal([.. s_groceries, "Coffee beans", "Olive oil"], ui.Rows());
        ui.Click("Clear Completed", AccessibilityRole.Button);
        ui.Click("Clear", AccessibilityRole.Button);
        Assert.Equal(s_groceries, ui.Rows());
        Assert.Contains("0 Completed", ui.Labels(AccessibilityRole.Text));
        Assert.Equal(2, ui.Store.CountDone());
        ui.Click("Hide Completed", AccessibilityRole.Button);
        Assert.True(ui.Has("Show Completed"));
    }

    [Fact]
    public void Reminders_are_exported_to_the_file_the_user_names_and_the_window_says_so_and_can_show_it()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"cis-todo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            using var ui = new TodoHarness();
            var window = ui.App.MainWindow!;
            ui.Click("Export Reminders", AccessibilityRole.Button);
            var request = ui.View.SaveFileRequest;
            Assert.NotNull(request);
            Assert.Equal("Reminders.json", request.SuggestedName);
            Assert.Equal(["json"], Assert.Single(request.FileTypes).Extensions);

            var path = Path.Combine(folder, "Mine.json");
            ui.View.AnswerSaveFile(path);
            ui.Session.WaitUntil(() => window.Toasts.Count > 0);
            var toast = Assert.Single(window.Toasts);
            Assert.Equal(NoticeStyle.Success, toast.Style);
            Assert.Equal($"Exported {ui.Store.Reminders.Peek().Count} reminders to “Mine.json”.", toast.Message);

            // The copy is the app's own file: read back, it is the store as it was.
            var copy = TodoHarness.NewStore();
            new TodoStorage(path).Load(copy);
            Assert.Equal(TodoStorage.Serialize(ui.Store, withLastExport: false), TodoStorage.Serialize(copy));
            Assert.Equal([path], Directory.GetFiles(folder));

            // The toast can show the file where it went.
            ui.Click("Show in File Explorer", AccessibilityRole.Button);
            Assert.Equal([path], ui.Platform.RevealedFiles);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Exporting_again_writes_the_file_where_the_user_moved_it_and_offers_a_new_export_once_it_is_gone()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"cis-todo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            using var ui = new TodoHarness();
            var window = ui.App.MainWindow!;
            var bar = ui.Platform.MenuBar!;
            Assert.False(bar.Menus.Find("File", "Export Again")!.IsEnabled);
            ui.Click("Export Reminders", AccessibilityRole.Button);
            var path = Path.Combine(folder, "Mine.json");
            ui.View.AnswerSaveFile(path);
            ui.Session.WaitUntil(() => ui.Store.LastExport.Peek() is not null);
            Assert.Equal("Mine.json", ui.Store.LastExport.Peek()!.Name);
            Assert.Equal("Export Again to “Mine.json”", bar.Menus.Find("File", "Export Again to “Mine.json”")!.Text);

            // The user renames the file in the Finder and adds a reminder; Export Again writes it where it is now.
            var renamed = Path.Combine(folder, "Kept.json");
            ui.Platform.FileBookmarks!.Move(path, renamed);
            ui.Store.AddReminder(ui.Store.Lists[0], "Water the plants");
            var before = window.Toasts.Count;
            Assert.True(ui.Press(Key.E, ui.Shortcut | KeyModifiers.Shift));
            ui.Session.WaitUntil(() => window.Toasts.Count > before && window.Toasts[^1].Message.Contains("again", StringComparison.Ordinal));
            Assert.Equal($"Exported {ui.Store.Reminders.Peek().Count} reminders to “Kept.json” again.", window.Toasts[^1].Message);
            var copy = TodoHarness.NewStore();
            new TodoStorage(renamed).Load(copy);
            Assert.Contains(copy.Reminders.Peek(), r => r.Title.Peek() == "Water the plants");
            Assert.Equal([renamed], Directory.GetFiles(folder));
            // The bookmark was stale after the move: made again, and the new name shown.
            Assert.Equal("Kept.json", ui.Store.LastExport.Peek()!.Name);
            Assert.Equal(0, ui.Platform.FileBookmarks.OpenAccesses);

            // Kept with the data: the file read back still knows where to export again.
            var saved = TodoHarness.NewStore();
            var data = Path.Combine(folder, "todos.json");
            File.WriteAllBytes(data, TodoStorage.Serialize(ui.Store));
            new TodoStorage(data).Load(saved);
            Assert.Equal("Kept.json", saved.LastExport.Peek()!.Name);
            Assert.Equal(ui.Store.LastExport.Peek()!.Bookmark, saved.LastExport.Peek()!.Bookmark);
            File.Delete(data);

            // Gone: the window says so, offers a new export, and Export Again is off.
            File.Delete(renamed);
            before = window.Toasts.Count;
            bar.Menus.Find("File", "Export Again to “Kept.json”")!.Choose();
            ui.Session.WaitUntil(() => window.Toasts.Count > before && window.Toasts[^1].Style == NoticeStyle.Warning);
            Assert.Equal("“Kept.json” isn't there any more.", window.Toasts[^1].Message);
            Assert.Null(ui.Store.LastExport.Peek());
            Assert.False(bar.Menus.Find("File", "Export Again")!.IsEnabled);
            ui.Click("Export…", AccessibilityRole.Button);
            Assert.Equal(Export.Options, ui.View.SaveFileRequest);
            ui.View.CancelDialog();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Where_the_platform_keeps_no_bookmarks_an_export_is_not_offered_again()
    {
        var folder = Directory.CreateTempSubdirectory("cis-todo-");
        try
        {
            using var ui = new TodoHarness(fileBookmarks: false);
            var window = ui.App.MainWindow!;
            ui.Click("Export Reminders", AccessibilityRole.Button);
            ui.View.AnswerSaveFile(Path.Combine(folder.FullName, "Mine.json"));
            ui.Session.WaitUntil(() => window.Toasts.Count > 0);
            ui.Frames();
            Assert.Null(ui.Store.LastExport.Peek());
            Assert.False(ui.Platform.MenuBar!.Menus.Find("File", "Export Again")!.IsEnabled);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Cancelling_an_export_writes_nothing_and_says_nothing()
    {
        using var ui = new TodoHarness();
        ui.Click("Export Reminders", AccessibilityRole.Button);
        ui.View.CancelDialog();
        ui.Frames();
        Assert.False(ui.View.IsDialogUp);
        Assert.Empty(ui.App.MainWindow!.Toasts);
    }

    [Fact]
    public void An_export_that_fails_is_told_in_the_window()
    {
        using var ui = new TodoHarness();
        var window = ui.App.MainWindow!;
        ui.Click("Export Reminders", AccessibilityRole.Button);
        ui.View.AnswerSaveFile(new SaveDestination("Reminders.json", () => throw new IOException("The disk is full.")));
        ui.Session.WaitUntil(() => window.Toasts.Count > 0);
        var toast = Assert.Single(window.Toasts);
        Assert.Equal(NoticeStyle.Error, toast.Style);
        Assert.Equal("Couldn't export your reminders. The disk is full.", toast.Message);
    }

    [Fact]
    public void A_save_that_fails_is_told_in_the_window_and_can_be_tried_again()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"cis-todo-{Guid.NewGuid():N}");
        try
        {
            // A file where the app's folder should be: no write can make it.
            Directory.CreateDirectory(folder);
            var blocker = Path.Combine(folder, "blocked");
            File.WriteAllText(blocker, "");
            var storage = new TodoStorage(Path.Combine(blocker, "todos.json"));
            using var ui = new TodoHarness(storage: storage);
            ui.ShowList("Groceries");
            ui.Press(Key.N, ui.Shortcut);
            ui.Type("Butter");
            ui.Platform.AdvanceTime(TodoApp.SaveDelay);
            var window = ui.App.MainWindow!;
            ui.Session.WaitUntil(() => window.Toasts.Count > 0);
            var toast = Assert.Single(window.Toasts);
            Assert.StartsWith("Couldn't save your reminders.", toast.Message, StringComparison.Ordinal);
            Assert.Equal(NoticeStyle.Error, toast.Style);

            File.Delete(blocker);
            ui.Click("Try Again", AccessibilityRole.Button);
            Assert.Empty(window.Toasts);
            var loaded = TodoHarness.NewStore();
            storage.Load(loaded);
            Assert.Contains(loaded.Reminders, r => r.Title.Value == "Butter");
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Changes_are_saved_a_moment_later_and_when_the_window_closes()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"cis-todo-{Guid.NewGuid():N}");
        try
        {
            var storage = new TodoStorage(Path.Combine(folder, "todos.json"));
            using (var ui = new TodoHarness(storage: storage))
            {
                ui.ShowList("Groceries");
                ui.Press(Key.N, ui.Shortcut);
                ui.Type("Butter");
                ui.Platform.AdvanceTime(TodoApp.SaveDelay - TimeSpan.FromMilliseconds(1));
                Assert.False(storage.Exists);
                ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(1));
                // Written off the UI thread, which hears nothing of a write that went well.
                Assert.True(SpinWait.SpinUntil(() => storage.Exists, HeadlessPlatform.DefaultWait), "The change was never written.");
                Assert.Contains("Butter", File.ReadAllText(storage.Path), StringComparison.Ordinal);
                ui.Type(" and jam");
                ui.View.Dispose();
            }
            var loaded = TodoHarness.NewStore();
            storage.Load(loaded);
            Assert.Contains(loaded.Reminders, r => r.Title.Value == "Butter and jam");
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_day_moves_on_at_midnight_on_the_platform_clock()
    {
        // Half a minute before midnight on the platform's clock, the store's day.
        using var ui = new TodoHarness(followClock: true,
            startTime: TodoHarness.Today.ToDateTime(new TimeOnly(23, 59, 30), DateTimeKind.Utc));
        var before = ui.Rows();
        ui.Platform.AdvanceTime(TodoApp.DayCheckInterval - TimeSpan.FromSeconds(1));
        ui.Frames();
        Assert.Equal(TodoHarness.Today, ui.Store.Today.Value);

        // The check after midnight moves the day on, and Today shows what is due on the new one.
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1));
        ui.Frames();
        Assert.Equal(TodoHarness.Today.AddDays(1), ui.Store.Today.Value);
        Assert.NotEqual(before, ui.Rows());
        Assert.Equal(ui.Store.Reminders.Where(r => !r.IsDone && r.Due.Value <= TodoHarness.Today.AddDays(1))
            .Select(r => r.Title.Value).Order(), ui.Rows().Order());
    }

    [Theory]
    [InlineData("today", null)]
    [InlineData("scheduled", null)]
    [InlineData("groceries", "Eggs")]
    public void Looks_as_it_did(string name, string? chosen)
    {
        using var ui = new TodoHarness();
        switch (name)
        {
            case "scheduled":
                ui.Click("Scheduled", AccessibilityRole.Button);
                break;
            case "groceries":
                ui.ShowList("Groceries");
                ui.Click("Show Completed", AccessibilityRole.Button);
                break;
        }
        if (chosen is not null)
        {
            ui.Click(ui.TitleField(chosen));
            ui.Press(Key.Escape);
        }
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"reminders-{name}");
    }

    [Fact]
    public void Follows_the_system_into_dark()
    {
        using var ui = new TodoHarness(colorScheme: ColorScheme.Dark);
        ui.ShowList("Work");
        ui.Click(ui.TitleField("Write the release notes"));
        ui.Press(Key.Escape);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "reminders-dark");
        // And back, as the system switches at sunrise.
        ui.View.SetColorScheme(ColorScheme.Light);
        ui.Frames();
        Assert.Equal(ColorScheme.Light, ui.App.MainWindow!.ColorScheme);
    }

    /// <summary>
    /// In a high contrast theme of the system's, the app is in its colors alone: the lists' colors give way to its text
    /// color, the shown tile and the shown list are filled with its highlight (their words in its highlight's text), the
    /// discs are their icons alone, the tiles are edged, and the chosen reminder is outlined in the highlight. Dark (High
    /// Contrast Black) on a list with a reminder chosen, and light (High Contrast White) on Today.
    /// </summary>
    [Theory]
    [InlineData("Black")]
    [InlineData("White")]
    public void Takes_a_high_contrast_themes_colors(string name)
    {
        using var ui = new TodoHarness(contrast: ContrastPreference.HighContrast(ContrastThemes.ByName[name]));
        if (name == "Black")
        {
            ui.ShowList("Groceries");
            ui.Click("Show Completed", AccessibilityRole.Button);
            ui.Click(ui.TitleField("Eggs"));
            ui.Press(Key.Escape);
        }
        else
        {
            ui.Click(ui.TitleField("Call the dentist about the cleaning"));
            ui.Press(Key.Escape);
        }
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"reminders-high-contrast-{name.ToLowerInvariant()}");
    }

    /// <summary>
    /// Where the user asks for more contrast without the system's colors, the lists' colors reach the ratios the theme's
    /// own reach (words 4.5:1, marks 3:1), the tiles are edged in the theme's lines and the chosen reminder's tint is
    /// deeper.
    /// </summary>
    [Fact]
    public void Takes_more_contrast()
    {
        using var ui = new TodoHarness(contrast: ContrastPreference.Increased);
        ui.ShowList("Groceries");
        ui.Click("Show Completed", AccessibilityRole.Button);
        ui.Click(ui.TitleField("Eggs"));
        ui.Press(Key.Escape);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "reminders-increased-contrast");
    }

    /// <summary>
    /// The window follows what the user asks of contrast as it changes: the title of the list shown in its color, in
    /// the system's text color while a high contrast theme is on, made to read where more contrast is asked for, and in
    /// its own again after.
    /// </summary>
    [Fact]
    public void Follows_the_contrast_the_user_asks_for_as_it_changes()
    {
        using var ui = new TodoHarness();
        var window = ui.App.MainWindow!;
        var title = Descendants(window.Content!).OfType<Label>().Single(label => label.Text == "Today" && label.FontSize == 28);
        var today = Palette.Of(SmartList.Today);
        Assert.Same(Theme.Light, window.Theme);
        Assert.Equal<Brush?>(today, title.Foreground);

        var black = ContrastThemes.Black;
        ui.View.SetContrast(ContrastPreference.HighContrast(black));
        ui.Frames();
        Assert.Same(Theme.HighContrast(black), window.Theme);
        Assert.Equal<Brush?>(black.WindowText, title.Foreground);

        ui.View.SetContrast(ContrastPreference.Increased);
        ui.Frames();
        Assert.Same(Theme.For(ColorScheme.Light, ContrastPreference.Increased), window.Theme);
        var stronger = window.Theme.EnsureContrast(today, 4.5f);
        Assert.NotEqual(today, stronger);
        Assert.Equal<Brush?>(stronger, title.Foreground);

        ui.View.SetContrast(ContrastPreference.Standard);
        ui.Frames();
        Assert.Same(Theme.Light, window.Theme);
        Assert.Equal<Brush?>(today, title.Foreground);
    }

    private static IEnumerable<Element> Descendants(Element element)
    {
        for (var i = 0; i < element.ChildCount; i++)
        {
            var child = element.GetChild(i);
            yield return child;
            foreach (var below in Descendants(child)) yield return below;
        }
    }

    private static Reminder Reminder(TodoHarness ui, string title) => ui.Store.Reminders.Single(r => r.Title.Value == title);
}
