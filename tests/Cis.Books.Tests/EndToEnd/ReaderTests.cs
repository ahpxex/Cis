using Cis.Platform;
using Cis.UI;
using Cis.UI.Testing;
using static Cis.UI.Testing.Expectations;

namespace Cis.Books.Tests.EndToEnd;

/// <summary>
/// Reading a book, end to end, in the app's walk book (four seasons, a link from winter to summer, "fox" twice): pages
/// turned with the keys and on into the next chapter, the contents, a link, bookmarks, highlights with a color and a
/// note, the reading settings, searching the book, scrolling rather than turning, and the book and its settings as the
/// reader left them when the app comes back.
/// </summary>
public sealed class ReaderTests : IDisposable
{
    private const string Title = "The Lamplighter's Almanac";

    private readonly ScratchLibrary _scratch = new();

    public void Dispose() => _scratch.Dispose();

    /// <summary>Launches the app opened with the walk book, which opens to read, and waits for its first page.</summary>
    private AppSession Read()
    {
        var ui = _scratch.Launch(open: [_scratch.WalkBook()]);
        Expect(Footer(ui)).ToHaveLabel("Page 1 of 2 · 1 page left in this chapter");
        return ui;
    }

    private static Locator Page(AppSession ui) => ui.GetByRole(AccessibilityRole.TextArea, Title);

    private static Locator Footer(AppSession ui) => ui.GetByText("Page ", LabelMatch.Prefix);

    /// <summary>The chapter's name over the page, beside the toolbar.</summary>
    private static Locator Chapter(AppSession ui, string name) => ui.GetByRole(AccessibilityRole.Text, name);

    private static Locator Contents(AppSession ui) => ui.GetByRole(AccessibilityRole.ScrollArea, "Contents");

    [Fact]
    public void Pages_turn_with_the_keys_on_into_the_next_chapter_and_back_and_the_footer_says_where()
    {
        using var ui = Read();
        Expect(Chapter(ui, "Winter")).ToBeVisible();
        Expect(Page(ui)).ToBeFocused();

        ui.Press(Key.ArrowRight);
        Expect(Footer(ui)).ToHaveLabel("Page 2 of 2 · Last page in this chapter");
        ui.Press(Key.ArrowRight);
        Expect(Chapter(ui, "Spring")).ToBeVisible();
        Expect(Footer(ui)).ToHaveLabel("Page 1 of 2 · 1 page left in this chapter");

        // Back before a chapter's first page is the last page of the one before.
        ui.Press(Key.ArrowLeft);
        Expect(Chapter(ui, "Winter")).ToBeVisible();
        Expect(Footer(ui)).ToHaveLabel("Page 2 of 2 · Last page in this chapter");
        ui.Press(Key.Home);
        Expect(Footer(ui)).ToHaveLabel("Page 1 of 2 · 1 page left in this chapter");
    }

    [Fact]
    public void The_contents_mark_where_the_reader_is_and_go_to_a_chapter()
    {
        using var ui = Read();
        ui.GetByRole(AccessibilityRole.ToggleButton, "Contents").Click();
        Expect(Contents(ui).GetByRole(AccessibilityRole.Button)).ToHaveLabels("Winter", "Spring", "Summer", "Autumn");
        Expect(Contents(ui).GetByRole(AccessibilityRole.Button, "Winter")).ToBeSelected();

        // Choosing one goes there and puts the contents away.
        Contents(ui).GetByRole(AccessibilityRole.Button, "Autumn").Click();
        Expect(Chapter(ui, "Autumn")).ToBeVisible();
        Expect(Contents(ui)).ToBeHidden();
        Expect(ui.GetByRole(AccessibilityRole.ToggleButton, "Contents")).Not.ToBeChecked();
    }

    [Fact]
    public void A_link_in_the_text_goes_where_it_leads_clicked_or_pressed_by_assistive_technology()
    {
        using var ui = Read();
        var link = Page(ui).GetByRole(AccessibilityRole.Link, "what the old lamps were made of");

        // Pressed as assistive technology presses it, wherever it is on the chapter's pages.
        link.Perform(AccessibilityActions.Press);
        Expect(Chapter(ui, "Summer")).ToBeVisible();

        // Clicked once it is on the page: on the next.
        ui.GetByRole(AccessibilityRole.ToggleButton, "Contents").Click();
        Contents(ui).GetByRole(AccessibilityRole.Button, "Winter").Click();
        // The chapter comes from the book's worker: wait for it before turning its page, or the key turns Summer's.
        Expect(Chapter(ui, "Winter")).ToBeVisible();
        ui.Press(Key.ArrowRight);
        Expect(Footer(ui)).ToHaveLabel("Page 2 of 2 · Last page in this chapter");
        link.Click();
        Expect(Chapter(ui, "Summer")).ToBeVisible();
    }

    [Fact]
    public void A_bookmark_marks_the_page_is_listed_with_the_contents_and_goes_back_to_it()
    {
        using var ui = Read();
        ui.Press(Key.ArrowRight);
        ui.Press(Key.ArrowRight);
        Expect(Chapter(ui, "Spring")).ToBeVisible();

        ui.GetByRole(AccessibilityRole.Button, "Add Bookmark").Click();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Remove Bookmark")).ToBeVisible();

        ui.Press(Key.Home);
        ui.GetByRole(AccessibilityRole.ToggleButton, "Contents").Click();
        Contents(ui).GetByRole(AccessibilityRole.Button, "Winter").Click();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Add Bookmark")).ToBeVisible();

        ui.GetByRole(AccessibilityRole.ToggleButton, "Contents").Click();
        Expect(Contents(ui).GetByText("Bookmarks")).ToBeVisible();
        Contents(ui).GetByRole(AccessibilityRole.Button, "Spring: ", LabelMatch.Prefix).Click();
        Expect(Chapter(ui, "Spring")).ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Remove Bookmark")).ToBeVisible();

        ui.GetByRole(AccessibilityRole.Button, "Remove Bookmark").Click();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Add Bookmark")).ToBeVisible();
        ui.GetByRole(AccessibilityRole.ToggleButton, "Contents").Click();
        Expect(Contents(ui).GetByText("Bookmarks")).ToBeHidden();
    }

    [Fact]
    public void Words_selected_are_highlighted_colored_noted_listed_and_taken_away()
    {
        using var ui = Read();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Highlight")).ToBeDisabled();

        Page(ui).SelectText("a small promise");
        ui.GetByRole(AccessibilityRole.Button, "Highlight").Click();
        var panel = ui.GetByRole(AccessibilityRole.Group, "Highlight");
        Expect(panel.GetByText("“a small promise”")).ToBeVisible();
        Expect(panel.GetByRole(AccessibilityRole.RadioButton, "Yellow")).ToBeChecked();

        panel.GetByRole(AccessibilityRole.RadioGroup, "Color").SelectOption("Green");
        Expect(panel.GetByRole(AccessibilityRole.RadioButton, "Green")).ToBeChecked();
        panel.GetByRole(AccessibilityRole.TextArea, "Note").Type("Like a lamp.");
        ui.Press(Key.Escape);
        Expect(panel).ToBeHidden();

        ui.GetByRole(AccessibilityRole.ToggleButton, "Contents").Click();
        Expect(Contents(ui).GetByText("Highlights")).ToBeVisible();
        // Read with its note, which shows under its words.
        Expect(Contents(ui).GetByRole(AccessibilityRole.Button, "Winter: a small promise. Note: Like a lamp.")).ToBeVisible();
        ui.GetByRole(AccessibilityRole.ToggleButton, "Contents").Click();

        // Selected again, the words open their highlight, which can go.
        Page(ui).SelectText("small");
        ui.GetByRole(AccessibilityRole.Button, "Highlight").Click();
        Expect(panel.GetByRole(AccessibilityRole.TextArea, "Note")).ToHaveValue("Like a lamp.");
        panel.GetByRole(AccessibilityRole.Button, "Remove Highlight").Click();
        Expect(panel).ToBeHidden();
        ui.GetByRole(AccessibilityRole.ToggleButton, "Contents").Click();
        Expect(Contents(ui).GetByText("Highlights")).ToBeHidden();
    }

    [Fact]
    public void Searching_the_book_lists_the_matches_and_one_goes_to_its_page()
    {
        using var ui = Read();
        ui.GetByRole(AccessibilityRole.Button, "Search Book").Click();
        var search = ui.GetByRole(AccessibilityRole.Group, "Search Book");
        search.GetByRole(AccessibilityRole.TextField, "Search for").Type("fox");
        // The matches come once the typing pauses.
        ui.AdvanceTime(TimeSpan.FromSeconds(1));
        Expect(search.GetByText("2 matches")).ToBeVisible();
        Expect(search.GetByRole(AccessibilityRole.ListItem)).ToHaveCount(2);

        search.GetByRole(AccessibilityRole.ListItem, "Autumn: ", LabelMatch.Prefix).Click();
        Expect(Chapter(ui, "Autumn")).ToBeVisible();

        // Escape empties the field, and again puts the search away.
        ui.Press(Key.Escape);
        Expect(search.GetByRole(AccessibilityRole.TextField, "Search for")).ToHaveValue("");
        ui.Press(Key.Escape);
        Expect(search).ToBeHidden();
    }

    [Fact]
    public void The_reading_settings_change_the_page_and_are_kept_for_next_time()
    {
        using (var ui = Read())
        {
            ui.GetByRole(AccessibilityRole.Button, "Reading Settings").Click();
            var settings = ui.GetByRole(AccessibilityRole.Group, "Reading Settings");
            Expect(settings.GetByRole(AccessibilityRole.Slider, "Text size")).ToHaveValue(19);

            // A step up as assistive technology takes it, then the largest from the keyboard.
            settings.GetByRole(AccessibilityRole.Slider, "Text size").Perform(AccessibilityActions.Increment);
            Expect(settings.GetByRole(AccessibilityRole.Slider, "Text size")).ToHaveValue(20);
            settings.GetByRole(AccessibilityRole.Slider, "Text size").Press(Key.End);
            settings.GetByRole(AccessibilityRole.Button, "Night").Click();
            settings.GetByRole(AccessibilityRole.RadioGroup, "Font").SelectOption("Sans Serif");
            settings.GetByRole(AccessibilityRole.CheckBox, "Justify Lines").Uncheck();
            Expect(settings.GetByRole(AccessibilityRole.Slider, "Text size")).ToHaveValue(32);
            Expect(settings.GetByRole(AccessibilityRole.Button, "Night")).ToBeSelected();
            ui.Press(Key.Escape);
            Expect(settings).ToBeHidden();
            // Larger text takes more pages (the footer is behind the settings while they are open).
            Expect(Footer(ui)).Not.ToHaveLabel("Page 1 of 2 · 1 page left in this chapter");
        }

        using var again = _scratch.Launch();
        again.GetByRole(AccessibilityRole.ListItem, Title).Click();
        again.GetByRole(AccessibilityRole.Button, "Reading Settings").Click();
        var kept = again.GetByRole(AccessibilityRole.Group, "Reading Settings");
        Expect(kept.GetByRole(AccessibilityRole.Slider, "Text size")).ToHaveValue(32);
        Expect(kept.GetByRole(AccessibilityRole.Button, "Night")).ToBeSelected();
        Expect(kept.GetByRole(AccessibilityRole.RadioButton, "Sans Serif")).ToBeChecked();
        Expect(kept.GetByRole(AccessibilityRole.CheckBox, "Justify Lines")).Not.ToBeChecked();
    }

    [Fact]
    public void In_scroll_mode_the_chapter_scrolls_and_reads_on_past_its_end()
    {
        using var ui = Read();
        ui.GetByRole(AccessibilityRole.RadioGroup, "Reading Mode").SelectOption("Scroll");
        Expect(ui.GetByRole(AccessibilityRole.RadioButton, "Scroll")).ToBeChecked();

        Page(ui).Scroll(100_000);
        Expect(Chapter(ui, "Winter")).ToBeVisible();
        // Scrolling that reached the end on its way stops there; the wheel turned on after resting there goes on into
        // the next chapter.
        ui.AdvanceTime(TimeSpan.FromSeconds(1));
        Page(ui).Scroll(2_000);
        Expect(Chapter(ui, "Spring")).ToBeVisible();
    }

    [Fact]
    public void The_book_opens_where_the_reader_left_it_and_is_on_the_reading_now_shelf()
    {
        using (var ui = Read())
        {
            ui.Press(Key.ArrowRight);
            ui.Press(Key.ArrowRight);
            Expect(Chapter(ui, "Spring")).ToBeVisible();
            ui.GetByRole(AccessibilityRole.Button, "‹ Library").Click();
            Expect(ui.GetByRole(AccessibilityRole.List, "Books").GetByRole(AccessibilityRole.ListItem)).ToHaveLabels(Title);
        }

        using var again = _scratch.Launch();
        again.GetByRole(AccessibilityRole.ListItem, "Reading Now", LabelMatch.Prefix).Click();
        Expect(again.GetByText("Reading Now")).Not.ToHaveCount(0);
        again.GetByRole(AccessibilityRole.ListItem, Title).Click();
        Expect(Chapter(again, "Spring")).ToBeVisible();
        Expect(Footer(again)).ToHaveLabel("Page 1 of 2 · 1 page left in this chapter");
    }
}
