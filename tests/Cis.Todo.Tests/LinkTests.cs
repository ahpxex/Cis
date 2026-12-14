namespace Cis.Todo.Tests;

/// <summary>
/// Links of the app's scheme, as another app or a web page opens them: read as untrusted, they show a list or offer a
/// reminder, which is added once the user says so.
/// </summary>
public class LinkTests
{
    private static TodoLink? Parse(string url) => TodoLink.Parse(new Uri(url));

    [Fact]
    public void Links_show_a_smart_list_or_a_list_by_name_or_offer_a_reminder()
    {
        Assert.Equal(new TodoLink.ShowSmart(SmartList.Today), Parse("cis-todo://show/today"));
        Assert.Equal(new TodoLink.ShowSmart(SmartList.Completed), Parse("CIS-TODO://Show/Completed/"));
        Assert.Equal(new TodoLink.ShowList("Groceries & more"), Parse("cis-todo://show/list?name=Groceries%20%26+more"));
        Assert.Equal(new TodoLink.Add(new ReminderDraft("Buy stamps", "At the post office", new DateOnly(2026, 12, 24), Flagged: true), "Home"),
            Parse("cis-todo://new?title=Buy+stamps&notes=At%20the%20post%20office&due=2026-12-24&flagged=true&list=Home"));
        Assert.Equal(new TodoLink.Add(new ReminderDraft("Milk"), null), Parse("cis-todo://new?title=Milk&title=Bread&unknown=1"));
    }

    [Theory]
    [InlineData("https://example.org/show/today")]
    [InlineData("cis-todo://show/tomorrow")]
    [InlineData("cis-todo://show/list")]
    [InlineData("cis-todo://show/list?name=%20%20")]
    [InlineData("cis-todo://new")]
    [InlineData("cis-todo://new?title=%0A%09")]
    [InlineData("cis-todo://new/more?title=Milk")]
    [InlineData("cis-todo://delete?title=Milk")]
    public void A_link_not_of_those_forms_asks_nothing(string url) => Assert.Null(Parse(url));

    [Fact]
    public void What_a_link_carries_is_read_as_untrusted()
    {
        var add = Assert.IsType<TodoLink.Add>(Parse("cis-todo://new?title=Line%0Aone%0D%0Atwo&due=24%2F12%2F2026&flagged=yes&notes=" + new string('n', 6000)));
        // Line breaks in a title as spaces, a date of another form and a flag not "true" read as missing, long notes cut.
        Assert.Equal("Line one  two", add.Draft.Title);
        Assert.Null(add.Draft.Due);
        Assert.False(add.Draft.Flagged);
        Assert.Equal(TodoLink.MaxNotesLength, add.Draft.Notes.Length);
        var long_ = Assert.IsType<TodoLink.Add>(Parse("cis-todo://new?title=" + string.Concat(Enumerable.Repeat("%F0%9F%93%9D", 400))));
        // Cut to the most, not in the middle of a character.
        Assert.True(long_.Draft.Title.Length <= TodoLink.MaxTitleLength);
        Assert.False(char.IsHighSurrogate(long_.Draft.Title[^1]));
    }

    [Fact]
    public void A_link_shows_what_it_names_and_says_so_when_it_cant()
    {
        using var ui = new TodoHarness();
        Assert.Equal([TodoLink.Scheme], ui.App.UrlSchemes);
        ui.Platform.OpenUrls(new Uri("cis-todo://show/flagged"));
        ui.Frames();
        Assert.Equal("Flagged", ui.PaneTexts()[0]);
        ui.Platform.OpenUrls(new Uri("cis-todo://show/list?name=groceries"));
        ui.Frames();
        Assert.Equal(["Oat milk", "Eggs", "Sourdough loaf", "Lemons"], ui.Rows());

        ui.Platform.OpenUrls(new Uri("cis-todo://show/list?name=Garden"), new Uri("cis-todo://open"));
        ui.Frames();
        Assert.True(ui.Has("There's no list named “Garden”."));
        Assert.True(ui.Has("That link isn't one Reminders can open."));
    }

    [Fact]
    public void A_later_run_hands_its_links_to_the_running_one_which_otherwise_comes_forward()
    {
        using var ui = new TodoHarness();
        ui.Platform.StartSecondInstance(["--data", "/tmp/elsewhere", "cis-todo://show/flagged", "https://example.org/"]);
        ui.Frames();
        Assert.Equal("Flagged", ui.PaneTexts()[0]);

        var activations = ui.View.Activations;
        ui.Platform.StartSecondInstance([]);
        ui.Frames();
        Assert.Equal(activations + 1, ui.View.Activations);
        Assert.Equal("Flagged", ui.PaneTexts()[0]);
    }

    [Fact]
    public void A_reminder_a_link_offers_is_added_once_the_user_says_so()
    {
        using var ui = new TodoHarness();
        ui.Platform.OpenUrls(new Uri("cis-todo://new?title=Buy+stamps&list=Home&due=2026-12-10"));
        ui.Frames();
        var asked = ui.View.AlertRequest!;
        Assert.Equal("Add “Buy stamps” to Home?", asked.Title);
        Assert.Equal("A link from another app or a web page asks to add this reminder, due Tomorrow.", asked.Message);
        Assert.Equal(["Add Reminder", "Cancel"], asked.Buttons.Select(button => button.Text));

        ui.View.AnswerAlert(1);
        ui.Frames();
        Assert.DoesNotContain(ui.Store.Reminders.Peek(), reminder => reminder.Title.Peek() == "Buy stamps");

        ui.Platform.OpenUrls(new Uri("cis-todo://new?title=Buy+stamps&list=Home&due=2026-12-10"));
        ui.Frames();
        ui.View.AnswerAlert(0);
        ui.Frames();
        var made = ui.App.View!.Selected.Peek()!;
        Assert.Equal(("Buy stamps", "Home", new DateOnly(2026, 12, 10)), (made.Title.Peek(), made.List.Name.Peek(), made.Due.Peek()));
        Assert.Equal("Home", (ui.App.View.Shown.Peek() as Showing.Custom)?.List.Name.Peek());
        Assert.Contains("Buy stamps", ui.Rows());
    }

    [Fact]
    public void A_reminder_offered_for_a_list_that_isnt_there_goes_to_the_first()
    {
        using var ui = new TodoHarness();
        ui.Platform.OpenUrls(new Uri("cis-todo://new?title=Call+Sam&list=Nowhere"));
        ui.Frames();
        Assert.Equal("Add “Call Sam” to Reminders?", ui.View.AlertRequest!.Title);
        ui.View.AnswerAlert(0);
        ui.Frames();
        Assert.Equal("Reminders", ui.App.View!.Selected.Peek()!.List.Name.Peek());
    }
}
