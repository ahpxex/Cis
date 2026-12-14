using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;

namespace Cis.UI.Tests;

/// <summary>The text box's spelling marks and looking words up, with the headless platform's spell checker.</summary>
public class TextBoxSpellingTests
{
    private static readonly string[] s_words = ["the", "cat", "sat", "on", "mat", "a", "dog", "ran", "home", "word", "words"];

    private static (UIHarness Ui, TextBox Box) Open(TextBox box, bool focus = true, HeadlessOptions? options = null)
    {
        // Another box to move focus to.
        var panel = new StackPanel { box, new TextBox("elsewhere") };
        panel.Padding = new Thickness(10);
        var ui = new UIHarness(panel, new Size(300, 160), options ?? new HeadlessOptions { SpellingWords = s_words });
        ui.Frames();
        if (focus)
        {
            Assert.True(box.Focus());
            ui.Frames();
        }
        return (ui, box);
    }

    /// <summary>Moves focus to the other box.</summary>
    private static bool Away(UIHarness ui) => ui.Window.Content!.GetChild(1).Focus();

    private static void Type(UIHarness ui, string text)
    {
        foreach (var c in text) ui.View.SendText(c.ToString());
        ui.Frames();
    }

    /// <summary>Lets typing rest long enough for the text to be checked, and the answer arrive.</summary>
    private static void Rest(UIHarness ui)
    {
        ui.Platform.AdvanceTime(TextBox.SpellingDelay);
        ui.Platform.RunPending();
        ui.Frames();
    }

    private static string Marked(TextBox box) => string.Join(" ", box.Misspelled.Select(r => box.Text[r.Start..r.End]));

    [Fact]
    public void Words_the_checker_doesnt_know_are_marked_once_typing_rests_but_not_the_word_being_typed()
    {
        var (ui, box) = Open(new TextBox { IsMultiline = true });
        using var opened = ui;
        Assert.True(box.ChecksSpelling);
        var checker = ui.Platform.SpellChecker!;

        Type(ui, "teh cat sta");
        Assert.Empty(box.Misspelled);
        var checks = checker.Checks.Count;
        Rest(ui);
        Assert.Equal(checks + 1, checker.Checks.Count);
        Assert.Equal("teh sta", Marked(box));
        // The caret is still in "sta": it isn't drawn marked until the caret leaves it.
        var typing = ui.View.Pixels.ToArray();
        Assert.True(ui.Press(Key.Home));
        ui.Frames();
        Assert.NotEqual(typing, ui.View.Pixels.ToArray());

        // An edit moves the marks after it with the text, and drops those it touches until the next check.
        Assert.True(ui.Press(Key.End));
        box.Selection = new TextRange(4, 7);
        ui.View.SendText("dgo");
        ui.Frames();
        Assert.Equal("teh sta", Marked(box));
        Assert.Equal([new TextRange(0, 3), new TextRange(8, 11)], box.Misspelled);
        box.Selection = new TextRange(2, 2);
        ui.View.SendText("x");
        Assert.Equal("sta", Marked(box));
        Rest(ui);
        Assert.Equal("texh dgo sta", Marked(box));
    }

    [Fact]
    public void A_line_checks_its_spelling_only_when_asked_and_only_while_it_has_focus()
    {
        var (ui, box) = Open(new TextBox("teh"), focus: false);
        using var opened = ui;
        var checker = ui.Platform.SpellChecker!;
        Assert.False(box.ChecksSpelling);
        Assert.True(box.Focus());
        Rest(ui);
        Assert.Empty(checker.Checks);
        Assert.Equal(0, checker.OpenDocuments);

        // Asked to, it checks as it takes focus, and not before.
        Assert.True(Away(ui));
        box.ChecksSpelling = true;
        Rest(ui);
        Assert.Empty(checker.Checks);
        Assert.True(box.Focus());
        Rest(ui);
        Assert.Equal([("teh", (string?)null)], checker.Checks);
        Assert.Equal("teh", Marked(box));
        // Marks stay as focus leaves, as on the page; the document goes with the box.
        Assert.True(Away(ui));
        ui.Frames();
        Assert.Equal("teh", Marked(box));
        Assert.Equal(1, checker.OpenDocuments);
        Assert.True(((StackPanel)ui.Window.Content!).Remove(box));
        ui.Frames();
        Assert.Equal(0, checker.OpenDocuments);
    }

    [Fact]
    public void A_password_and_read_only_text_are_never_checked_and_the_apps_text_drops_the_marks()
    {
        var (ui, box) = Open(new TextBox("teh dgo") { IsMultiline = true, SpellingLanguage = "en" });
        using var opened = ui;
        var checker = ui.Platform.SpellChecker!;
        Rest(ui);
        Assert.Equal("teh dgo", Marked(box));
        Assert.Equal([("teh dgo", (string?)"en")], checker.Checks);

        // The app's text: the marks go, and come back for the new text once it is checked.
        box.Text = "teh cat";
        Assert.Empty(box.Misspelled);
        Rest(ui);
        Assert.Equal("teh", Marked(box));

        // Typed, then made a password before the check: the secret never reaches the checker, and nothing is marked.
        Type(ui, " zzq");
        box.IsPassword = true;
        Rest(ui);
        Assert.Empty(box.Misspelled);
        Assert.DoesNotContain(checker.Checks, check => check.Text.Contains("zzq", StringComparison.Ordinal));
        box.IsPassword = false;
        box.IsReadOnly = true;
        Rest(ui);
        Assert.Empty(box.Misspelled);
        Assert.DoesNotContain(checker.Checks, check => check.Text.Contains("zzq", StringComparison.Ordinal));
        box.IsReadOnly = false;
        Rest(ui);
        Assert.Equal("teh zzq", Marked(box));
    }

    [Fact]
    public void What_an_input_method_is_composing_is_checked_once_it_is_text()
    {
        var (ui, box) = Open(new TextBox { IsMultiline = true });
        using var opened = ui;
        var checker = ui.Platform.SpellChecker!;
        Type(ui, "cat ");
        ui.View.SendComposition("teh", TextRange.Caret(3));
        Rest(ui);
        Rest(ui);
        Assert.DoesNotContain(checker.Checks, check => check.Text.Contains("teh", StringComparison.Ordinal));
        ui.View.SendText("teh");
        ui.Press(Key.Home);
        Rest(ui);
        Assert.Equal("teh", Marked(box));
    }

    [Fact]
    public void Without_a_spell_checker_nothing_is_marked()
    {
        var (ui, box) = Open(new TextBox("teh") { IsMultiline = true }, options: new HeadlessOptions());
        using var opened = ui;
        Rest(ui);
        Assert.Empty(box.Misspelled);
    }

    [Fact]
    public void The_marks_are_dotted_red_under_the_words()
    {
        var (ui, box) = Open(new TextBox("The cta sat on teh mat") { IsMultiline = true, Width = 260 });
        using var opened = ui;
        Rest(ui);
        Assert.Equal("cta teh", Marked(box));
        Assert.True(Away(ui));
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "textbox-misspelled");
    }

    [Fact]
    public void Looking_up_shows_the_word_under_the_gesture_where_the_box_draws_it()
    {
        var (ui, box) = Open(new TextBox("serendipity found") { IsMultiline = true });
        using var opened = ui;
        var bounds = box.BoundsInWindow;
        ui.View.SendGesture(new GestureEvent(GestureKind.LookUp, new Point(bounds.X + 30, bounds.Y + (bounds.Height / 2)), 0, GesturePhase.None, KeyModifiers.None, TimeSpan.Zero));
        var lookUp = Assert.Single(ui.View.LookUps);
        Assert.Equal("serendipity", lookUp.Text);
        Assert.Equal(ui.Window.Theme.FontSize, lookUp.FontSize);
        // At the start of the word's baseline: inside the box, below the text's top.
        Assert.InRange(lookUp.BaselineOrigin.X, bounds.X, bounds.X + 20);
        Assert.InRange(lookUp.BaselineOrigin.Y, bounds.Y + 8, bounds.Bottom - 4);

        // A password shows no words to look up.
        box.IsPassword = true;
        ui.Frames();
        ui.View.SendGesture(new GestureEvent(GestureKind.LookUp, new Point(bounds.X + 30, bounds.Y + (bounds.Height / 2)), 0, GesturePhase.None, KeyModifiers.None, TimeSpan.Zero));
        Assert.Single(ui.View.LookUps);
    }
    [Fact]
    public void Rows_of_boxes_scrolled_through_never_ask_the_checker()
    {
        // As a list of notes: boxes that check spelling, made and bound again as rows come into view.
        var list = new VirtualList(index => new TextBox { IsMultiline = true }.With(() => $"note teh {index.Value}", static (b, v) => b.Text = v))
        {
            Count = 500,
            RowHeight = 30,
        };
        using var ui = new UIHarness(list, new Size(200, 120), new HeadlessOptions { SpellingWords = s_words });
        ui.Frames();
        var checker = ui.Platform.SpellChecker!;
        for (var i = 0; i < 20; i++)
        {
            ui.View.SendScroll(new ScrollEvent(new Point(100, 60), new System.Numerics.Vector2(0, 90), ScrollUnit.Logical, GesturePhase.None, false, KeyModifiers.None, ui.Platform.Time));
            ui.Frames();
        }
        Rest(ui);
        Assert.Empty(checker.Checks);
        Assert.Equal(0, checker.OpenDocuments);
    }
}
