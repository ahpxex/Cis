using System.Text;
using Cis.Platform;
using Cis.Platform.Headless;
using static Cis.UI.Testing.Expectations;

namespace Cis.Todo.Tests;

/// <summary>
/// Reminders moved, copied and dragged: put in another order or list by dragging their rows, copied, cut and pasted
/// through the Edit menu, and made of text or reminders dragged in from another app (another copy of this one too).
/// </summary>
public class TransferTests
{
    private static readonly string[] s_groceries = ["Oat milk", "Eggs", "Sourdough loaf", "Lemons"];

    private static Reminder Reminder(TodoHarness ui, string title) => ui.Store.Reminders.Peek().Single(reminder => reminder.Title.Peek() == title);

    // ---- What a copy or a drag carries --------------------------------------------------------------------------

    [Fact]
    public void Reminders_carried_read_back_in_full_and_as_text_and_html_for_other_apps()
    {
        var store = TodoHarness.Sample();
        var lemons = store.Reminders.Peek().Single(reminder => reminder.Title.Peek() == "Lemons");
        var passport = store.Reminders.Peek().Single(reminder => reminder.Title.Peek() == "Renew passport");
        lemons.Flagged.Value = true;
        var content = ReminderTransfer.Content([lemons, passport]);

        Assert.Equal("Lemons\nRenew passport", content.Text);
        Assert.Equal("<ul><li>Lemons</li><li>Renew passport</li></ul>", content.Html);
        Assert.Equal(
        [
            new ReminderDraft("Lemons", "Three, for the tart.", Flagged: true),
            new ReminderDraft("Renew passport", "Photos are in the top drawer; the form wants the old passport too.", TodoHarness.Today.AddDays(-2),
                Priority: Priority.High),
        ], ReminderTransfer.From(content));
        // A title is markup to no app: it is escaped in HTML.
        lemons.Title.Value = "Salt & <pepper>";
        Assert.Equal("<ul><li>Salt &amp; &lt;pepper&gt;</li></ul>", ReminderTransfer.Content([lemons]).Html);
    }

    [Fact]
    public void Text_makes_a_reminder_of_each_line_that_holds_more_than_spaces()
    {
        Assert.Equal([new ReminderDraft("Milk"), new ReminderDraft("Bread")], ReminderTransfer.FromText("  Milk \r\n\n   \nBread"));
        Assert.Empty(ReminderTransfer.FromText(""));
        Assert.Equal(ReminderTransfer.MaxReminders, ReminderTransfer.FromText(string.Join('\n', Enumerable.Repeat("x", 5000))).Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{\"title\": \"Not a list\"}")]
    [InlineData("[[[[[[[[\"too deep\"]]]]]]]]")]
    [InlineData("[1, \"two\", null, {\"title\": 3}, {\"title\": \"  \"}, {\"notes\": \"no title\"}]")]
    public void Data_it_cannot_make_sense_of_makes_no_reminders(string json) =>
        Assert.Empty(ReminderTransfer.Read(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Fields_of_the_wrong_kind_in_data_from_elsewhere_read_as_missing()
    {
        const string Json = """
            [{"title": "Tea", "notes": 7, "due": "tomorrow", "flagged": "yes", "priority": "Urgent"},
             {"title": "Jam", "due": "2026-12-24", "flagged": true, "priority": "Low", "unknown": [1, 2]}]
            """;
        Assert.Equal(
            [new ReminderDraft("Tea"), new ReminderDraft("Jam", Due: new DateOnly(2026, 12, 24), Flagged: true, Priority: Priority.Low)],
            ReminderTransfer.Read(Encoding.UTF8.GetBytes(Json)));
        // A number names no priority, though the enum has one by that number.
        Assert.Equal(Priority.None, ReminderTransfer.Read(Encoding.UTF8.GetBytes("""[{"title": "x", "priority": "2"}]"""))[0].Priority);
    }

    [Fact]
    public void No_more_reminders_are_made_of_data_than_the_most_one_paste_makes()
    {
        var json = "[" + string.Join(',', Enumerable.Repeat("{\"title\": \"x\"}", ReminderTransfer.MaxReminders + 10)) + "]";
        Assert.Equal(ReminderTransfer.MaxReminders, ReminderTransfer.Read(Encoding.UTF8.GetBytes(json)).Count);
    }

    // ---- The store ------------------------------------------------------------------------------------------------

    [Fact]
    public void A_reminder_moves_before_another_or_to_the_end_of_a_list_and_counts_follow()
    {
        var store = TodoHarness.Sample();
        var groceries = store.Lists.Peek().Single(list => list.Name.Peek() == "Groceries");
        var home = store.Lists.Peek().Single(list => list.Name.Peek() == "Home");
        Reminder Named(string title) => store.Reminders.Peek().Single(reminder => reminder.Title.Peek() == title);
        string[] Titles(ReminderList list) => [.. store.Reminders.Peek().Where(r => r.List == list && !r.IsDone).Select(r => r.Title.Peek())];
        var homeCount = new Cis.Reactive.Computed<int>(() => store.Count(home));
        Assert.Equal(3, homeCount.Value);

        store.Move(Named("Lemons"), groceries, before: Named("Eggs"));
        Assert.Equal(["Oat milk", "Lemons", "Eggs", "Sourdough loaf"], Titles(groceries));
        store.Move(Named("Oat milk"), groceries);
        Assert.Equal(["Lemons", "Eggs", "Sourdough loaf", "Oat milk"], Titles(groceries));

        store.Move(Named("Eggs"), home, before: Named("Water the plants"));
        Assert.Equal(["Fix the squeaky door", "Eggs", "Water the plants", "Return the library books"], Titles(home));
        Assert.Equal(4, homeCount.Value);
        // Before one of another list: there in the store's order, which the smart lists show.
        store.Move(Named("Lemons"), groceries, before: Named("Fix the squeaky door"));
        Assert.Equal("Groceries", Named("Lemons").List.Name.Peek());
        var all = store.Reminders.Peek();
        Assert.Equal(all.IndexOf(Named("Fix the squeaky door")) - 1, all.IndexOf(Named("Lemons")));
    }

    // ---- Dragging rows --------------------------------------------------------------------------------------------

    /// <summary>
    /// Where a press drags the row of <paramref name="title"/>: the row itself, above its title (a press on the title
    /// selects its words, one on the check box ticks it).
    /// </summary>
    private static Point Grip(TodoHarness ui, string title)
    {
        var row = ui.Find(title, AccessibilityRole.ListItem).Bounds;
        return new Point(row.X + 31, row.Y + 3);
    }

    /// <summary>
    /// Presses on the row of <paramref name="title"/> and moves far enough to drag it. The press chooses the reminder,
    /// whose row grows by what a chosen one offers: where the others are is read after it, as the user sees them.
    /// </summary>
    private static Point StartDrag(TodoHarness ui, string title)
    {
        var start = Grip(ui, title);
        ui.Driver.MoveTo(start);
        ui.Driver.Down(start);
        var moved = start with { Y = start.Y + 6 };
        ui.Driver.MoveTo(moved);
        Assert.NotNull(ui.Platform.DragSession);
        ui.Frames();
        return moved;
    }

    /// <summary>The row of <paramref name="title"/>, a quarter of the way down (<paramref name="lower"/>: three quarters).</summary>
    private static Point On(TodoHarness ui, string title, bool lower)
    {
        var row = ui.Find(title, AccessibilityRole.ListItem).Bounds;
        return new Point(row.X + (row.Width / 2), row.Y + (row.Height * (lower ? 0.75f : 0.25f)));
    }

    /// <summary>Drags the row of <paramref name="title"/> to <paramref name="to"/> (worked out once the drag has started) and drops it.</summary>
    private static void Drag(TodoHarness ui, string title, Func<Point> to)
    {
        var at = StartDrag(ui, title);
        var end = to();
        for (var i = 1; i <= 4; i++) ui.Driver.MoveTo(new Point(at.X + ((end.X - at.X) * i / 4), at.Y + ((end.Y - at.Y) * i / 4)));
        ui.Driver.Up(end);
        ui.Frames();
    }

    /// <summary>Chooses the reminder <paramref name="title"/> by its row (a click on its title would put the caret there).</summary>
    private static void Choose(TodoHarness ui, string title)
    {
        var grip = Grip(ui, title);
        ui.Click(grip.X, grip.Y);
        Assert.Equal(title, ui.App.View!.Selected.Peek()?.Title.Peek());
    }

    [Fact]
    public void A_row_dragged_onto_another_goes_before_or_after_it_whichever_half_it_is_dropped_on()
    {
        using var ui = new TodoHarness();
        ui.ShowList("Groceries");
        Assert.Equal(s_groceries, ui.Rows());

        Drag(ui, "Lemons", () => On(ui, "Eggs", lower: false));
        Assert.Equal(["Oat milk", "Lemons", "Eggs", "Sourdough loaf"], ui.Rows());
        Drag(ui, "Oat milk", () => On(ui, "Sourdough loaf", lower: true));
        Assert.Equal(["Lemons", "Eggs", "Sourdough loaf", "Oat milk"], ui.Rows());
        // Dropped on itself, it stays; nothing was ticked or edited by the presses that dragged.
        Drag(ui, "Eggs", () => On(ui, "Eggs", lower: true));
        Assert.Equal(["Lemons", "Eggs", "Sourdough loaf", "Oat milk"], ui.Rows());
        Assert.All(ui.Store.Reminders.Peek().Where(r => r.List.Name.Peek() == "Groceries" && !r.IsDone), r => Assert.False(r.IsBlank));
        Assert.True(ui.Platform.DragSession!.IsEnded);
    }

    [Fact]
    public void A_line_shows_where_a_dragged_row_would_go()
    {
        using var ui = new TodoHarness();
        ui.ShowList("Groceries");
        StartDrag(ui, "Lemons");
        var over = On(ui, "Eggs", lower: true);
        ui.Driver.MoveTo(over);
        ui.Frames();
        Expect(ui.Ui.GetByRole(AccessibilityRole.ScrollArea, "Reminders")).ToMatchScreenshot("reordering");
        ui.Driver.Up(over);
        ui.Frames();
        Assert.Equal(["Oat milk", "Eggs", "Lemons", "Sourdough loaf"], ui.Rows());
    }

    [Fact]
    public void Among_the_days_to_come_a_row_dragged_to_another_day_takes_it()
    {
        using var ui = new TodoHarness();
        ui.Click("Scheduled", AccessibilityRole.Button);
        Drag(ui, "Write the release notes", () => On(ui, "Book a table for Friday", lower: true));
        Assert.Equal(TodoHarness.Today.AddDays(1), Reminder(ui, "Write the release notes").Due.Peek());
        // It stays in its list, which the row it was dropped on isn't.
        Assert.Equal("Work", Reminder(ui, "Write the release notes").List.Name.Peek());
    }

    [Fact]
    public void Rows_keep_their_order_in_a_search_and_among_the_completed()
    {
        using var ui = new TodoHarness();
        ui.Click("Completed", AccessibilityRole.Button);
        var before = ui.Rows();
        Drag(ui, before[^1]!, () => On(ui, before[0]!, lower: false));
        Assert.Equal(before, ui.Rows());
    }

    [Fact]
    public void A_row_dragged_onto_a_list_in_the_sidebar_moves_to_its_end()
    {
        using var ui = new TodoHarness();
        ui.ShowList("Groceries");
        Drag(ui, "Eggs", () =>
        {
            var home = ui.ListItem("Home").Bounds;
            return new Point(home.X + (home.Width / 2), home.Y + (home.Height / 2));
        });
        Assert.Equal(["Oat milk", "Sourdough loaf", "Lemons"], ui.Rows());
        Assert.Equal("Groceries, 3", ui.ListItem("Groceries").Label);
        Assert.Equal("Home, 4", ui.ListItem("Home").Label);

        ui.ShowList("Home");
        Assert.Equal(["Fix the squeaky door", "Water the plants", "Return the library books", "Eggs"], ui.Rows());
    }

    [Fact]
    public void A_row_dragged_out_of_the_app_carries_its_title_and_stays()
    {
        using var ui = new TodoHarness();
        ui.ShowList("Groceries");
        StartDrag(ui, "Lemons");
        var session = Assert.IsType<HeadlessDragSession>(ui.Platform.DragSession);
        Assert.Equal("Lemons", session.Start.Content!.Text);
        Assert.Equal(DropEffects.Copy, session.Start.Allowed);
        Assert.Equal([new ReminderDraft("Lemons", "Three, for the tart.")], ReminderTransfer.From(session.Start.Content));

        session.DropElsewhere(DropEffects.Copy);
        ui.Frames();
        Assert.Equal(s_groceries, ui.Rows());
    }

    // ---- Dragged in from elsewhere ----------------------------------------------------------------------------

    [Fact]
    public void Text_dragged_in_from_another_app_makes_reminders_in_the_list_it_is_dropped_on()
    {
        using var ui = new TodoHarness();
        var home = ui.ListItem("Home").Bounds;
        var drag = ui.View.DragContent(new ClipboardContent { Text = "Paint the fence\nCall the plumber" });
        Assert.Equal(DropEffects.Copy, drag.MoveTo(new Point(home.X + 40, home.Y + (home.Height / 2))));
        Assert.Equal(DropEffects.Copy, drag.Drop());
        ui.Frames();
        Assert.Equal("Home, 5", ui.ListItem("Home").Label);
        ui.ShowList("Home");
        Assert.Equal(["Fix the squeaky door", "Water the plants", "Return the library books", "Paint the fence", "Call the plumber"], ui.Rows());
    }

    [Fact]
    public void Reminders_dragged_in_from_another_copy_of_the_app_come_in_full_where_they_are_dropped()
    {
        using var ui = new TodoHarness();
        Assert.Contains(ReminderTransfer.DataType, ui.Platform.RegisteredDataTypes);
        ui.ShowList("Groceries");
        Choose(ui, "Eggs");
        var other = TodoHarness.Sample();
        var door = other.Reminders.Peek().Single(reminder => reminder.Title.Peek() == "Fix the squeaky door");
        // Only the app's own kind: no text, which would make a reminder however it was read.
        var content = ReminderTransfer.Content([door]) with { Text = null, Html = null };
        var drag = ui.View.DragContent(content);
        var below = ui.Find("Reminders", AccessibilityRole.ScrollArea).Bounds;
        Assert.Equal(DropEffects.Copy, drag.MoveTo(new Point(below.X + 100, below.Bottom - 20)));
        drag.Drop();
        ui.Frames();

        // After the chosen one, chosen in turn.
        Assert.Equal(["Oat milk", "Eggs", "Fix the squeaky door", "Sourdough loaf", "Lemons"], ui.Rows());
        var made = ui.App.View!.Selected.Peek()!;
        Assert.Equal(("Fix the squeaky door", Priority.Low, "Groceries"), (made.Title.Peek(), made.Priority.Peek(), made.List.Name.Peek()));
    }

    [Fact]
    public void What_is_neither_text_nor_reminders_is_refused()
    {
        using var ui = new TodoHarness();
        var home = ui.ListItem("Home").Bounds;
        var drag = ui.View.DragContent(new ClipboardContent { Url = new Uri("https://example.com/") });
        Assert.Equal(DropEffects.None, drag.MoveTo(new Point(home.X + 40, home.Y + (home.Height / 2))));
        Assert.Equal(DropEffects.None, drag.Drop());
        ui.Frames();
        Assert.Equal("Home, 3", ui.ListItem("Home").Label);
    }

    // ---- Copy, cut and paste --------------------------------------------------------------------------------------

    [Fact]
    public void A_chosen_reminder_is_copied_and_pasted_in_full_after_the_one_chosen_there()
    {
        using var ui = new TodoHarness();
        ui.View.SetFocus(true);
        ui.ShowList("Groceries");
        Assert.False(ui.View.IsEditCommandEnabled(EditCommand.Copy));
        Choose(ui, "Lemons");
        Assert.True(ui.View.ChooseEditCommand(EditCommand.Copy));
        var copied = ui.Platform.Clipboard.Content;
        Assert.Equal("Lemons", copied.Text);
        Assert.True(copied.Data.ContainsKey(ReminderTransfer.DataType));

        ui.ShowList("Home");
        Choose(ui, "Fix the squeaky door");
        Assert.True(ui.View.ChooseEditCommand(EditCommand.Paste));
        ui.Ui.WaitUntil(() => ui.Rows().Count == 4);
        Assert.Equal(["Fix the squeaky door", "Lemons", "Water the plants", "Return the library books"], ui.Rows());
        var pasted = ui.App.View!.Selected.Peek()!;
        Assert.Equal(("Lemons", "Three, for the tart.", "Home"), (pasted.Title.Peek(), pasted.Notes.Peek(), pasted.List.Name.Peek()));
        // The copy is another reminder: the one copied stays where it was.
        Assert.Equal("Groceries, 4", ui.ListItem("Groceries").Label);
    }

    [Fact]
    public void Cut_takes_the_reminder_away_and_paste_puts_it_back_elsewhere()
    {
        using var ui = new TodoHarness();
        ui.View.SetFocus(true);
        ui.ShowList("Groceries");
        Choose(ui, "Eggs");
        Assert.True(ui.View.ChooseEditCommand(EditCommand.Cut));
        ui.Frames();
        Assert.Equal(["Oat milk", "Sourdough loaf", "Lemons"], ui.Rows());

        ui.ShowList("Work");
        Assert.True(ui.View.ChooseEditCommand(EditCommand.Paste));
        ui.Ui.WaitUntil(() => ui.Rows().Contains("Eggs"));
        Assert.Equal("Eggs", ui.Rows()[^1]);
    }

    [Fact]
    public void Text_copied_in_another_app_pastes_as_a_reminder_a_line_and_today_takes_them_for_today()
    {
        using var ui = new TodoHarness();
        ui.View.SetFocus(true);
        ui.Platform.Clipboard.Content = new ClipboardContent { Text = "Post the letters\nBuy stamps\n" };
        Assert.True(ui.View.ChooseEditCommand(EditCommand.Paste));
        ui.Ui.WaitUntil(() => ui.Rows().Contains("Buy stamps"));
        Assert.Equal(TodoHarness.Today, Reminder(ui, "Post the letters").Due.Peek());
        Assert.Equal(TodoHarness.Today, Reminder(ui, "Buy stamps").Due.Peek());

        // Nothing to paste, nowhere to paste it, or text being typed: the Edit menu's item is the text box's then.
        ui.Platform.Clipboard.Content = new ClipboardContent { Url = new Uri("https://example.com/") };
        Assert.False(ui.View.IsEditCommandEnabled(EditCommand.Paste));
        ui.Platform.Clipboard.Content = new ClipboardContent { Text = "x" };
        ui.Click("Completed", AccessibilityRole.Button);
        Assert.False(ui.View.IsEditCommandEnabled(EditCommand.Paste));
    }
}
