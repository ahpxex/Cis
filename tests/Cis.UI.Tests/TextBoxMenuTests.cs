using Cis.Platform;
using Cis.Platform.Headless;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>The text box's own menu: what a misspelled word may be meant as, ignoring and learning it, Look Up, and the clipboard.</summary>
public class TextBoxMenuTests
{
    private static readonly string[] s_words = ["the", "cat", "sat", "on", "mat", "a", "note"];

    private static Menu OpenMenu(UIHarness ui) => Assert.IsType<Menu>(Assert.Single(ui.Window.Popups).Content);

    private static List<string> Items(Menu menu) => [.. menu.Entries.Children.ToArray().OfType<MenuItem>().Select(item => item.Text)];

    private static MenuItem Item(Menu menu, string text) => menu.Entries.Children.ToArray().OfType<MenuItem>().Single(item => item.Text == text);

    private static void Rest(UIHarness ui)
    {
        ui.Platform.AdvanceTime(TextBox.SpellingDelay);
        ui.Platform.RunPending();
        ui.Frames();
    }

    /// <summary>The middle of the word <paramref name="word"/> of <paramref name="box"/>'s text, where the box draws it, in the window.</summary>
    private static Point On(TextBox box, string word)
    {
        var start = box.Text.IndexOf(word, StringComparison.Ordinal);
        var bounds = box.AccessibilityText!.GetBounds(new TextRange(start, start + word.Length));
        return new Point(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
    }

    [Fact]
    public void A_secondary_press_on_a_misspelled_word_offers_what_it_may_be_meant_as_and_choosing_one_puts_it_in()
    {
        TextBox? box = null;
        var other = default(TextBox);
        using var ui = new UIHarness(Window("Notes", size: new Size(320, 200), content: () => StackPanel(padding: 10, spacing: 10, content: () =>
        {
            box = TextBox("teh cat", multiline: true, width: 300);
            other = TextBox("a teh note", multiline: true, width: 300);
        })), new HeadlessOptions { SpellingWords = s_words });
        ui.Frames();
        // The other box was checked while it had focus: it marks the word too.
        Assert.True(other!.Focus());
        Rest(ui);
        Assert.True(box!.Focus());
        Rest(ui);
        Assert.Equal([new TextRange(0, 3)], box.Misspelled);
        Assert.Equal([new TextRange(2, 5)], other.Misspelled);

        ui.Driver.Click(On(box, "teh"), button: PointerButtons.Secondary);
        ui.Frames();
        Assert.Equal(new TextRange(0, 3), box.Selection);
        var menu = OpenMenu(ui);
        Assert.Equal(["the", "Ignore Spelling", "Learn Spelling", "Look Up “teh”", "Cut", "Copy", "Paste", "Select All"], Items(menu));
        ui.Driver.Click(ui.Driver.PointOn(ui.Driver.Find("the", AccessibilityRole.MenuItem)));
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.Equal("the cat", box.Text);
        Assert.Same(box, ui.Window.FocusedElement);
        Rest(ui);
        Assert.Empty(box.Misspelled);

        // Learned: unmarked in every box, and known to the user's dictionary.
        box.Text = "teh cat";
        Rest(ui);
        ui.Driver.Click(On(box, "teh"), button: PointerButtons.Secondary);
        ui.Frames();
        ui.Driver.Click(ui.Driver.PointOn(ui.Driver.Find("Learn Spelling", AccessibilityRole.MenuItem)));
        ui.Frames();
        Assert.Contains("teh", ui.Platform.SpellChecker!.Learned);
        Assert.Empty(box.Misspelled);
        Assert.Empty(other.Misspelled);
        Rest(ui);
        Assert.Empty(box.Misspelled);
    }

    [Fact]
    public void Ignore_unmarks_the_word_in_this_box_only()
    {
        TextBox? box = null;
        TextBox? other = null;
        using var ui = new UIHarness(Window("Notes", size: new Size(320, 200), content: () => StackPanel(padding: 10, spacing: 10, content: () =>
        {
            box = TextBox("teh cat", multiline: true, width: 300);
            other = TextBox("teh", multiline: true, width: 300);
        })), new HeadlessOptions { SpellingWords = s_words });
        ui.Frames();
        Assert.True(box!.Focus());
        Rest(ui);
        box.Selection = new TextRange(1, 1);
        Assert.True(ui.Press(Key.F10, KeyModifiers.Shift));
        ui.Frames();
        Assert.Contains("Ignore Spelling", Items(OpenMenu(ui)));
        ui.Driver.Click(ui.Driver.PointOn(ui.Driver.Find("Ignore Spelling", AccessibilityRole.MenuItem)));
        ui.Frames();
        Assert.Empty(box.Misspelled);
        Rest(ui);
        Assert.Empty(box.Misspelled);
        Assert.Empty(ui.Platform.SpellChecker!.Learned);
        Assert.True(other!.Focus());
        Rest(ui);
        Assert.Equal([new TextRange(0, 3)], other.Misspelled);
    }

    [Fact]
    public async Task A_box_in_a_row_with_a_menu_shows_the_rows_until_it_is_typed_in()
    {
        var log = new List<string>();
        TextBox? title = null;
        using var ui = new UIHarness(Window("Rows", size: new Size(320, 200), content: () => StackPanel(padding: 10, spacing: 10, content: () =>
        {
            Card(accessibilityRole: AccessibilityRole.Group, accessibilityLabel: "Row", contextMenu: () => MenuItem("Delete", onClick: () => log.Add("delete")), content: () =>
            {
                title = TextBox("Groceries", style: TextBoxStyle.Plain, width: 200);
            });
            Button("Done");
        })), new HeadlessOptions { SpellingWords = s_words });
        ui.Frames();
        var at = On(title!, "Groceries");
        ui.Driver.Click(at, button: PointerButtons.Secondary);
        ui.Frames();
        Assert.Equal(["Delete"], Items(OpenMenu(ui)));
        Assert.False(title!.IsFocused);
        Assert.True(ui.Press(Key.Escape));
        ui.Frames();

        Assert.True(title.Focus());
        ui.Frames();
        ui.Driver.Click(at, button: PointerButtons.Secondary);
        ui.Frames();
        var menu = OpenMenu(ui);
        Assert.Equal(["Look Up “Groceries”", "Cut", "Copy", "Paste", "Select All"], Items(menu));
        Assert.Equal(new TextRange(0, 9), title.Selection);
        ui.Driver.Click(ui.Driver.PointOn(ui.Driver.Find("Copy", AccessibilityRole.MenuItem)));
        ui.Frames();
        Assert.Equal("Groceries", await ui.Platform.Clipboard.GetTextAsync());
        Assert.Empty(log);
    }

    [Fact]
    public void A_password_offers_neither_its_text_nor_its_words()
    {
        TextBox? box = null;
        using var ui = new UIHarness(Window("Sign in", size: new Size(320, 120), content: () => StackPanel(padding: 10, content: () =>
        {
            box = TextBox("hunter teh", password: true, width: 300);
        })), new HeadlessOptions { SpellingWords = s_words });
        ui.Frames();
        Assert.True(box!.Focus());
        box.SelectAll();
        Rest(ui);
        Assert.True(ui.Press(Key.F10, KeyModifiers.Shift));
        ui.Frames();
        var menu = OpenMenu(ui);
        Assert.Equal(["Cut", "Copy", "Paste", "Select All"], Items(menu));
        Assert.False(Item(menu, "Cut").IsEnabled);
        Assert.False(Item(menu, "Copy").IsEnabled);
        Assert.True(Item(menu, "Paste").IsEnabled);
        Assert.Empty(ui.Platform.SpellChecker!.Checks);
    }

    [Fact]
    public void Assistive_technology_can_show_a_boxs_menu_and_Look_Up_shows_the_word()
    {
        TextBox? box = null;
        using var ui = new UIHarness(Window("Notes", size: new Size(320, 120), content: () => StackPanel(padding: 10, content: () =>
        {
            box = TextBox("serendipity", width: 300, accessibilityLabel: "Word");
        })), new HeadlessOptions { SpellingWords = s_words });
        ui.Frames();
        var node = ui.Driver.Find("Word", AccessibilityRole.TextField);
        Assert.True((node.Actions & AccessibilityActions.ShowMenu) != 0);
        Assert.True(node.Perform(AccessibilityActions.ShowMenu));
        ui.Frames();
        _ = OpenMenu(ui);
        Assert.IsType<MenuItem>(ui.Window.FocusedElement);
        ui.Driver.Click(ui.Driver.PointOn(ui.Driver.Find("Look Up “serendipity”", AccessibilityRole.MenuItem)));
        ui.Frames();
        // Focus came to the box for its menu, and goes back to it.
        Assert.True(box!.IsFocused);
        Assert.Equal("serendipity", Assert.Single(ui.View.LookUps).Text);

        // Without the platform's look-up, no such item.
        using var without = new UIHarness(new TextBox("serendipity"), new Size(300, 80), new HeadlessOptions { SupportsLookUp = false });
        without.Frames();
        Assert.True(without.Window.Content!.Focus());
        Assert.True(without.Press(Key.F10, KeyModifiers.Shift));
        without.Frames();
        Assert.DoesNotContain(Items(OpenMenu(without)), item => item.StartsWith("Look Up", StringComparison.Ordinal));
    }
}
