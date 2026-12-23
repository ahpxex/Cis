using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI.Testing;

namespace Cis.UI.Tests;

/// <summary>The text box: text input, the platform's key bindings, the pointer, the clipboard, and its caret.</summary>
public class TextBoxTests
{
    private static (UIHarness Ui, TextBox Box) Open(TextBox box, Size? size = null, KeyBindingStyle bindings = KeyBindingStyle.Pc)
    {
        var ui = new UIHarness(new Box(box) { Padding = new Thickness(10) }, size ?? new Size(300, 200), new HeadlessOptions { KeyBindings = bindings });
        ui.Frames();
        Assert.True(box.Focus());
        ui.Frames();
        return (ui, box);
    }

    [Fact]
    public void What_the_text_is_goes_to_the_platform_and_a_secret_stays_the_password_flags()
    {
        var (ui, box) = Open(new TextBox("ada@example.com") { InputKind = TextInputKind.Email });
        Assert.Equal(TextInputKind.Email, ui.View.TextInputOptions.Kind);
        // Changed while it has focus: text input starts again with the new kind.
        box.InputKind = TextInputKind.Url;
        ui.Frames();
        Assert.Equal(TextInputKind.Url, ui.View.TextInputOptions.Kind);
        // A password is a secret whatever else the text is said to be, and only IsPassword says so.
        box.IsPassword = true;
        ui.Frames();
        Assert.Equal(TextInputKind.Password, ui.View.TextInputOptions.Kind);
        Assert.Throws<ArgumentException>(() => box.InputKind = TextInputKind.Password);
        box.IsPassword = false;
        ui.Frames();
        Assert.Equal(TextInputKind.Url, ui.View.TextInputOptions.Kind);
        ui.Dispose();

        // A number box takes a number, a search box words to search for.
        var (numbers, number) = Open(new NumberBox());
        Assert.Equal(TextInputKind.Number, number.InputKind);
        Assert.Equal(TextInputKind.Number, numbers.View.TextInputOptions.Kind);
        numbers.Dispose();
        var (searches, _) = Open(new SearchBox());
        Assert.Equal(TextInputKind.Search, searches.View.TextInputOptions.Kind);
        searches.Dispose();
    }

    [Fact]
    public void A_single_line_box_asks_for_more_height_when_its_text_takes_more()
    {
        var (ui, box) = Open(new TextBox("one"));
        var one = box.DesiredSize.Height;
        // Measured in two spaces, it keeps what it found for each, as in a row measuring it for the least it can be.
        box.Measure(new Size(200, float.PositiveInfinity));
        box.Measure(new Size(150, float.PositiveInfinity));

        // A program's text keeps its line break, so the line is two: asked again in a space it kept, it asks for them.
        box.Text = "one\ntwo";
        box.Measure(new Size(200, float.PositiveInfinity));
        Assert.True(box.DesiredSize.Height > one, $"{box.DesiredSize.Height} after {one}");
        ui.Frames();

        // Text as tall is laid out again without measuring the box or what holds it.
        box.Text = "three\nfour";
        Assert.False(box.IsLayoutDirty);
        ui.Frames();
    }

    private static void Type(UIHarness ui, string text)
    {
        foreach (var c in text) ui.View.SendText(c.ToString());
    }

    [Fact]
    public void Typed_and_composed_text_goes_in_at_the_caret_and_each_change_is_reported()
    {
        var (ui, box) = Open(new TextBox());
        using var opened = ui;
        var reported = new List<string>();
        box.TextChanged += reported.Add;
        Assert.NotNull(ui.View.TextInput);
        Type(ui, "say ");
        ui.View.SendComposition("n", TextRange.Caret(1));
        ui.View.SendComposition("ni", TextRange.Caret(2));
        ui.View.SendComposition("你好", new TextRange(0, 2));
        Assert.Equal(new TextRange(4, 6), ui.View.TextInput!.Composition);
        ui.View.SendText("你好");
        Assert.Equal("say 你好", box.Text);
        Assert.Equal(["s", "sa", "say", "say ", "say n", "say ni", "say 你好", "say 你好"], reported);
        // The input method made these changes: the platform isn't told of them.
        Assert.Equal(TextInputChanges.None, ui.View.TakeTextInputChanges() & ~TextInputChanges.Geometry);

        // The composition was one typing edit, merged with the typing before it.
        Assert.True(ui.Press(Key.Z, KeyModifiers.Control));
        Assert.Equal("", box.Text);
        Assert.True(ui.Press(Key.Y, KeyModifiers.Control));
        Assert.Equal("say 你好", box.Text);
        // The app's edits are told.
        Assert.Equal(TextInputChanges.Text | TextInputChanges.Selection, ui.View.TakeTextInputChanges() & ~TextInputChanges.Geometry);
    }

    /// <summary>
    /// A composition's underline breaks only at the clause being converted, which is thicker: not where the font changes
    /// within a clause (Latin and Chinese here, as kana and kanji in Japanese).
    /// </summary>
    [Fact]
    public void A_composition_is_underlined_whole_but_for_the_clause_being_converted()
    {
        var stack = new StackPanel { new TextBox() };
        stack.Padding = 12;
        using var ui = new UIHarness(stack, new Size(200, 56));
        Assert.True(((TextBox)stack.Children[0]).Focus());
        ui.View.SendText("say ");
        ui.View.SendComposition("ab日本cd中文", new TextRange(2, 6));
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "text-box-composition");
    }

    [Fact]
    public void A_box_that_selects_all_on_focus_does_so_from_Tab_and_the_app_but_a_press_places_the_caret()
    {
        var search = new TextBox("milk") { SelectsAllOnFocus = true };
        var other = new TextBox("eggs");
        var panel = new StackPanel { other, search };
        panel.Padding = new Thickness(10);
        using var ui = new UIHarness(panel, new Size(300, 200));
        ui.Frames();
        Assert.True(other.Focus());

        // From Tab: all of it, so typing replaces it.
        ui.Press(Key.Tab);
        Assert.Same(search, ui.Window.FocusedElement);
        Assert.Equal(new TextRange(0, 4), search.Selection);
        Type(ui, "oat");
        Assert.Equal("oat", search.Text);

        // The window going away and back leaves the selection.
        search.Selection = TextRange.Caret(1);
        ui.View.SetFocus(false);
        ui.View.SetFocus(true);
        Assert.Equal(TextRange.Caret(1), search.Selection);

        // From the app, all again; a box without it keeps its caret.
        Assert.True(other.Focus());
        Assert.Equal(TextRange.Caret(4), other.Selection);
        Assert.True(search.Focus());
        Assert.Equal(new TextRange(0, 3), search.Selection);

        // A press on it places the caret where it went down.
        Assert.True(other.Focus());
        var bounds = search.BoundsInWindow;
        ui.Click(bounds.X + 1, bounds.Center.Y);
        Assert.Same(search, ui.Window.FocusedElement);
        Assert.True(search.Selection.IsEmpty);
        ui.Frames();
    }

    [Fact]
    public void Keys_move_select_and_delete_by_graphemes_words_and_lines()
    {
        var (ui, box) = Open(new TextBox("hello brave world"));
        using var opened = ui;
        Assert.Equal(TextRange.Caret(17), box.Selection);
        ui.Press(Key.ArrowLeft, KeyModifiers.Control);
        Assert.Equal(TextRange.Caret(12), box.Selection);
        ui.Press(Key.ArrowLeft, KeyModifiers.Control | KeyModifiers.Shift);
        Assert.Equal(new TextRange(6, 12), box.Selection);
        // Moving without extending leaves the selection at the end it moves toward.
        ui.Press(Key.ArrowRight);
        Assert.Equal(TextRange.Caret(12), box.Selection);
        ui.Press(Key.Home, KeyModifiers.Shift);
        Assert.Equal(new TextRange(0, 12), box.Selection);
        ui.Press(Key.Delete);
        Assert.Equal("world", box.Text);
        ui.Press(Key.End);
        ui.Press(Key.Backspace);
        ui.Press(Key.Backspace);
        Assert.Equal("wor", box.Text);
        ui.Press(Key.Backspace, KeyModifiers.Control);
        Assert.Equal("", box.Text);
        // Both backspaces were one step; the word deleted another, the selection deleted a third.
        ui.Press(Key.Z, KeyModifiers.Control);
        Assert.Equal("wor", box.Text);
        ui.Press(Key.Z, KeyModifiers.Control);
        Assert.Equal("world", box.Text);
        ui.Press(Key.Z, KeyModifiers.Control);
        Assert.Equal("hello brave world", box.Text);
        Assert.Equal(new TextRange(0, 12), box.Selection);

        // Movement is used even where the caret can't go further.
        ui.Press(Key.Home);
        Assert.True(ui.Press(Key.ArrowLeft));
        Assert.Equal(TextRange.Caret(0), box.Selection);
        Assert.True(ui.Press(Key.A, KeyModifiers.Control));
        Assert.Equal(new TextRange(0, 17), box.Selection);
    }

    [Fact]
    public void The_Apple_bindings_move_by_paragraph_and_delete_to_its_end()
    {
        var (ui, box) = Open(new TextBox("one two\nthree") { IsMultiline = true }, bindings: KeyBindingStyle.Apple);
        using var opened = ui;
        ui.Press(Key.A, KeyModifiers.Control);
        Assert.Equal(TextRange.Caret(8), box.Selection);
        ui.Press(Key.ArrowUp);
        ui.Press(Key.E, KeyModifiers.Control);
        Assert.Equal(TextRange.Caret(7), box.Selection);
        // Ctrl+K at a paragraph's end takes the line break; then the rest of the paragraph.
        ui.Press(Key.K, KeyModifiers.Control);
        Assert.Equal("one twothree", box.Text);
        ui.Press(Key.ArrowLeft, KeyModifiers.Alt);
        ui.Press(Key.K, KeyModifiers.Control);
        Assert.Equal("one ", box.Text);
        ui.Press(Key.T, KeyModifiers.Control);
        Assert.Equal("on e", box.Text);
    }

    [Fact]
    public void Moving_up_and_down_keeps_the_x_across_a_short_line_and_runs_out_at_the_texts_ends()
    {
        var (ui, box) = Open(new TextBox("abcd\nb\nabcd") { IsMultiline = true });
        using var opened = ui;
        box.Selection = TextRange.Caret(3);
        ui.Press(Key.ArrowDown);
        Assert.Equal(TextRange.Caret(6), box.Selection);
        ui.Press(Key.ArrowDown);
        Assert.Equal(TextRange.Caret(10), box.Selection);
        ui.Press(Key.ArrowDown);
        Assert.Equal(TextRange.Caret(11), box.Selection);
        // Still at the x it started from.
        ui.Press(Key.ArrowUp, KeyModifiers.Shift);
        Assert.Equal(new TextRange(6, 11), box.Selection);
        ui.Press(Key.PageUp);
        Assert.Equal(TextRange.Caret(0), box.Selection);
        ui.Press(Key.End, KeyModifiers.Control);
        Assert.Equal(TextRange.Caret(11), box.Selection);

        // Enter starts a line here; a multi-line box grows with its lines.
        var height = box.DesiredSize.Height;
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Equal("abcd\nb\nabcd\n", box.Text);
        Assert.True(box.DesiredSize.Height > height);
    }

    [Fact]
    public void A_single_line_turns_line_breaks_typed_into_spaces_and_Enter_submits()
    {
        var (ui, box) = Open(new TextBox("c d"));
        using var opened = ui;
        ui.Platform.Clipboard.Text = "e\nf";
        ui.Press(Key.V, KeyModifiers.Control);
        Assert.Equal("c de f", box.Text);
        ui.View.SendText("\r\n!");
        Assert.Equal("c de f !", box.Text);
        ui.View.SendComposition("\n", TextRange.Caret(1));
        ui.View.SendText("x");
        Assert.Equal("c de f !x", box.Text);
        // Text the app sets is its own.
        box.Text = "c\nd";
        Assert.Equal("c\nd", box.Text);
        box.Text = "c de f";

        // Enter goes on to the system until something listens for it.
        Assert.False(ui.Press(Key.Enter));
        var submitted = 0;
        box.Submitted += () => submitted++;
        Assert.True(ui.Press(Key.Enter));
        Assert.Equal(1, submitted);
        Assert.Equal("c de f", box.Text);
    }

    [Fact]
    public void Escape_cancels_once_something_listens_in_one_line_or_several()
    {
        foreach (var multiline in new[] { false, true })
        {
            var (ui, box) = Open(new TextBox("keep") { IsMultiline = multiline });
            using var opened = ui;
            // It goes on to the system until something listens for it.
            Assert.False(ui.Press(Key.Escape));
            var canceled = 0;
            box.Canceled += () => canceled++;
            Assert.True(ui.Press(Key.Escape));
            Assert.Equal(1, canceled);
            // It changes nothing itself.
            Assert.Equal("keep", box.Text);
        }
    }

    /// <summary>
    /// Typing pinyin, Enter and Escape belong to the input method while it composes: Enter commits the reading as text
    /// and Escape drops it, without submitting or canceling the box (or reaching a handler above it).
    /// </summary>
    [Fact]
    public void Enter_and_Escape_while_composing_go_to_the_input_method_not_the_box()
    {
        var (ui, box) = Open(new TextBox(""));
        using var opened = ui;
        var submitted = 0;
        var canceled = 0;
        var keys = 0;
        box.Submitted += () => submitted++;
        box.Canceled += () => canceled++;
        box.Parent!.KeyDown += _ => keys++;

        ui.View.SendComposition("nihao", TextRange.Caret(5));
        Assert.True(ui.Press(Key.Enter));
        Assert.Equal("nihao", box.Text);
        Assert.Null(ui.View.TextInput!.Composition);
        Assert.Equal((0, 0, 0), (submitted, canceled, keys));

        ui.View.SendComposition("zai", TextRange.Caret(3));
        Assert.True(ui.Press(Key.Escape));
        Assert.Equal("nihao", box.Text);
        Assert.Equal((0, 0, 0), (submitted, canceled, keys));

        // With nothing composing, they are the box's again.
        Assert.True(ui.Press(Key.Enter));
        Assert.True(ui.Press(Key.Escape));
        Assert.Equal((1, 1), (submitted, canceled));
    }

    /// <summary>
    /// One line wrapped: the text shows over as many lines as the width needs and the box grows to fit, but it stays
    /// one paragraph, so Enter submits and a pasted line break becomes a space.
    /// </summary>
    [Fact]
    public void One_line_wrapped_grows_to_fit_and_still_submits_on_Enter()
    {
        var (ui, box) = Open(new TextBox("Call the plumber") { Wrapping = TextWrapping.Wrap, VerticalAlignment = Alignment.Start }, new Size(160, 200));
        using var opened = ui;
        var oneLine = box.Bounds.Height;
        box.Selection = TextRange.Caret(box.Text.Length);
        ui.View.SendText(" about the kitchen tap,\nwhich has been dripping since Tuesday");
        ui.Frames();
        Assert.Equal("Call the plumber about the kitchen tap, which has been dripping since Tuesday", box.Text);
        Assert.True(box.Bounds.Height > oneLine * 2, $"{box.Bounds.Height} should hold several lines of {oneLine}.");

        var submitted = 0;
        box.Submitted += () => submitted++;
        Assert.True(ui.Press(Key.Enter));
        Assert.Equal(1, submitted);
        Assert.DoesNotContain('\n', box.Text);

        // Up goes to the line above, within the one paragraph.
        Assert.True(ui.Press(Key.ArrowUp));
        Assert.True(box.Selection.Start < box.Text.Length);

        // Not wrapped again, it is one line that scrolls.
        box.Wrapping = TextWrapping.NoWrap;
        ui.Frames();
        Assert.Equal(oneLine, box.Bounds.Height);
    }

    /// <summary>An invalid box draws its border, and its focus ring, in the theme's error color, in light and dark.</summary>
    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void An_invalid_box_has_its_border_and_focus_ring_in_the_error_color(ColorScheme scheme)
    {
        var focused = new TextBox("not an address") { IsInvalid = true };
        var stack = new StackPanel
        {
            new TextBox("valid"),
            new TextBox("at rest") { IsInvalid = true },
            focused,
        };
        stack.Spacing = 10;
        stack.Padding = 12;
        stack.Width = 200;
        using var ui = new UIHarness(new Window { Content = stack, SizeToContent = SizeToContent.WidthAndHeight });
        ui.Window.Theme = Theme.For(scheme);
        ui.Frames();
        Assert.True(focused.Focus());
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"text-box-invalid-{scheme.ToString().ToLowerInvariant()}");

        // Valid again, it draws as any box.
        focused.IsInvalid = false;
        ui.Frames();
        Assert.False(focused.IsInvalid);
    }

    /// <summary>Standard and plain boxes, at rest and with focus, empty and with text, one line and wrapped.</summary>
    [Fact]
    public void Plain_boxes_draw_only_their_text_selection_and_caret()
    {
        var selected = new TextBox("Selected in a plain box") { Style = TextBoxStyle.Plain };
        var stack = new StackPanel
        {
            new TextBox("Standard"),
            new TextBox("Plain") { Style = TextBoxStyle.Plain },
            new TextBox("") { Style = TextBoxStyle.Plain, Placeholder = "Plain placeholder" },
            selected,
            new TextBox("A plain box of one line, wrapped at its width") { Style = TextBoxStyle.Plain, Wrapping = TextWrapping.Wrap },
        };
        stack.Spacing = 10;
        stack.Padding = 12;
        using var ui = new UIHarness(stack, new Size(200, 210));
        ui.Frames();
        Assert.Equal(default, selected.Padding);
        Assert.True(selected.Focus());
        selected.Selection = new TextRange(0, 8);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "text-box-styles");
    }

    [Fact]
    public void Copy_cut_and_paste_go_through_the_clipboard_except_where_the_box_forbids_them()
    {
        var (ui, box) = Open(new TextBox("copy me"));
        using var opened = ui;
        var clipboard = ui.Platform.Clipboard;
        box.Selection = new TextRange(5, 7);
        Assert.True(ui.Press(Key.C, KeyModifiers.Control));
        Assert.Equal("me", clipboard.Text);
        box.Selection = new TextRange(0, 5);
        ui.Press(Key.X, KeyModifiers.Control);
        Assert.Equal(("copy ", "me"), (clipboard.Text, box.Text));
        ui.Press(Key.End);
        ui.Press(Key.V, KeyModifiers.Control);
        Assert.Equal("mecopy ", box.Text);

        // Read-only: selected and copied, never edited, and text input sends it no text.
        box.IsReadOnly = true;
        Assert.True(ui.View.TextInputOptions.IsReadOnly);
        box.SelectAll();
        Assert.True(ui.Press(Key.C, KeyModifiers.Control));
        Assert.False(ui.Press(Key.X, KeyModifiers.Control));
        Assert.False(ui.Press(Key.V, KeyModifiers.Control));
        Assert.False(ui.Press(Key.Backspace));
        Assert.False(ui.Press(Key.Z, KeyModifiers.Control));
        Assert.Throws<InvalidOperationException>(() => ui.View.SendText("x"));
        Assert.Equal("mecopy ", box.Text);

        // A password is never copied, nor cut.
        box.IsReadOnly = false;
        box.IsPassword = true;
        clipboard.Text = "kept";
        box.SelectAll();
        Assert.False(ui.Press(Key.C, KeyModifiers.Control));
        Assert.False(ui.Press(Key.X, KeyModifiers.Control));
        Assert.Equal("kept", clipboard.Text);
    }

    [Fact]
    public void A_password_shows_a_bullet_for_each_grapheme_and_moves_over_them_whole()
    {
        // "a", a thumbs up with a skin tone (four UTF-16 units, one grapheme), "b".
        var (ui, box) = Open(new TextBox("a\U0001F44D\U0001F3FDb") { IsPassword = true });
        using var opened = ui;
        Assert.Equal(TextInputKind.Password, ui.View.TextInputOptions.Kind);
        var input = ui.View.TextInput!;
        Assert.Equal("••••••", input.GetText(new TextRange(0, 6)));
        ui.Press(Key.ArrowLeft);
        Assert.Equal(TextRange.Caret(5), box.Selection);
        ui.Press(Key.ArrowLeft);
        Assert.Equal(TextRange.Caret(1), box.Selection);
        ui.Press(Key.Delete);
        Assert.Equal("ab", box.Text);
        // Its words don't show: moving by word goes to the ends, and a double click selects it all.
        ui.Press(Key.ArrowRight, KeyModifiers.Control);
        Assert.Equal(TextRange.Caret(2), box.Selection);
        var bounds = box.BoundsInWindow;
        ui.Click(bounds.X + 20, bounds.Center.Y);
        ui.Click(bounds.X + 20, bounds.Center.Y, clicks: 2);
        Assert.Equal(new TextRange(0, 2), box.Selection);
    }

    [Fact]
    public void Clicking_places_the_caret_double_and_triple_clicks_select_words_and_paragraphs_and_drags_extend_them()
    {
        var (ui, box) = Open(new TextBox("alpha beta\ngamma") { IsMultiline = true });
        using var opened = ui;
        var input = ui.View.TextInput!;
        // Where offsets are on the screen, as the input method sees them.
        var beta = input.GetBounds(new TextRange(6, 10));
        var gamma = input.GetBounds(new TextRange(11, 16));
        Assert.True(beta.Width > 0 && gamma.Y > beta.Y);

        ui.Click(beta.X + 1, beta.Center.Y);
        Assert.Equal(TextRange.Caret(6), box.Selection);
        ui.Click(beta.Right - 1, beta.Center.Y, KeyModifiers.Shift);
        Assert.Equal(new TextRange(6, 10), box.Selection);
        ui.Click(beta.Center.X, beta.Center.Y, clicks: 2);
        Assert.Equal(new TextRange(6, 10), box.Selection);
        ui.Click(beta.Center.X, beta.Center.Y, clicks: 3);
        Assert.Equal(new TextRange(0, 10), box.Selection);

        // A drag selects from where it was pressed; after a double click, by whole words.
        ui.Down(beta.X + 1, beta.Center.Y);
        ui.Move(gamma.Center.X, gamma.Center.Y, buttons: PointerButtons.Primary);
        ui.Up(gamma.Center.X, gamma.Center.Y);
        Assert.Equal(6, box.Selection.Start);
        Assert.InRange(box.Selection.End, 12, 15);
        ui.Down(beta.Center.X, beta.Center.Y, clicks: 2);
        ui.Move(gamma.Center.X, gamma.Center.Y, buttons: PointerButtons.Primary);
        Assert.Equal(new TextRange(6, 16), box.Selection);
        ui.Move(1, beta.Center.Y, buttons: PointerButtons.Primary);
        Assert.Equal(new TextRange(0, 10), box.Selection);
        ui.Up(1, beta.Center.Y, clicks: 2);

        // The input method finds offsets by point, and nothing outside the box.
        Assert.Equal(6, input.GetOffsetAt(new Point(beta.X + 1, beta.Center.Y)));
        Assert.Null(input.GetOffsetAt(new Point(299, 199)));
    }

    [Fact]
    public void The_app_interrupting_a_composition_keeps_its_text_and_tells_the_platform()
    {
        var other = new Button("other");
        var box = new TextBox();
        using var ui = new UIHarness(new StackPanel { box, other }, new Size(300, 200));
        ui.Frames();
        box.Focus();
        ui.View.SendComposition("ni", TextRange.Caret(2));
        _ = ui.View.TakeTextInputChanges();
        // A click in the box ends it where it stands.
        var bounds = box.BoundsInWindow;
        ui.Click(bounds.X + 2, bounds.Center.Y);
        Assert.Null(ui.View.TextInput!.Composition);
        Assert.Equal("ni", box.Text);
        Assert.True(ui.View.TakeTextInputChanges().HasFlag(TextInputChanges.CompositionEnded));

        // So does focus moving away, before text input ends.
        ui.View.SendComposition("hao", TextRange.Caret(3));
        other.Focus();
        Assert.Null(ui.View.TextInput);
        Assert.Equal("haoni", box.Text);
        box.Focus();
        ui.Press(Key.Z, KeyModifiers.Control);
        Assert.Equal("ni", box.Text);
    }

    [Fact]
    public void Setting_the_same_text_keeps_the_caret_and_the_history_and_new_text_is_told()
    {
        var (ui, box) = Open(new TextBox());
        using var opened = ui;
        Type(ui, "abc");
        ui.Press(Key.ArrowLeft);
        _ = ui.View.TakeTextInputChanges();
        box.Text = "abc";
        Assert.Equal(TextRange.Caret(2), box.Selection);
        Assert.True(box.CanUndo);
        Assert.Equal(TextInputChanges.None, ui.View.TakeTextInputChanges() & ~TextInputChanges.Geometry);
        box.Text = "new";
        Assert.Equal(TextRange.Caret(3), box.Selection);
        Assert.False(box.CanUndo);
        Assert.Equal(TextInputChanges.Text | TextInputChanges.Selection, ui.View.TakeTextInputChanges() & ~TextInputChanges.Geometry);
    }

    [Fact]
    public void A_long_line_scrolls_to_keep_the_caret_in_the_box()
    {
        var (ui, box) = Open(new TextBox(new string('m', 80)), new Size(160, 80));
        using var opened = ui;
        ui.Frames();
        var input = ui.View.TextInput!;
        var bounds = box.BoundsInWindow;
        var caret = input.GetBounds(TextRange.Caret(80));
        Assert.InRange(caret.X, bounds.X, bounds.Right);
        ui.Press(Key.Home);
        ui.Frames();
        caret = input.GetBounds(TextRange.Caret(0));
        Assert.InRange(caret.X, bounds.X, bounds.X + 20);
        Assert.True(input.GetBounds(TextRange.Caret(80)).X > bounds.Right);
    }

    [Fact]
    public void A_multi_line_box_in_a_scroll_view_brings_the_caret_into_view()
    {
        var box = new TextBox { IsMultiline = true };
        var scroll = new ScrollView { Content = box };
        using var ui = new UIHarness(scroll, new Size(200, 100));
        ui.Frames();
        box.Focus();
        for (var i = 0; i < 20; i++)
        {
            ui.View.SendText("line");
            ui.Press(Key.Enter);
        }
        ui.Frames();
        Assert.True(scroll.Offset.Y > 0);
        var caret = ui.View.TextInput!.GetBounds(box.Selection);
        Assert.InRange(caret.Bottom, 0, 100.5f);
        ui.Press(Key.Home, KeyModifiers.Control);
        ui.Frames();
        Assert.Equal(0, scroll.Offset.Y);
    }

    [Fact]
    public void The_union_of_a_selection_covers_every_line_and_the_bounds_only_the_first()
    {
        var (ui, box) = Open(new TextBox("alpha beta\ngamma") { IsMultiline = true });
        using var opened = ui;
        var input = ui.View.TextInput!;
        var caret = TextRange.Caret(3);
        Assert.Equal(input.GetBounds(caret), input.GetUnionBounds(caret));

        ui.Press(Key.A, KeyModifiers.Control);
        Assert.Equal(new TextRange(0, 16), box.Selection);
        var first = input.GetBounds(box.Selection);
        var union = input.GetUnionBounds(box.Selection);
        Assert.True(union.Contains(first), $"{union} holds the first line's {first}");
        Assert.Equal(first.Top, union.Top);
        Assert.True(union.Height >= 2 * first.Height - 0.01f, $"{union} spans both lines of {first}");
        // The second line's part is where the caret goes on it.
        Assert.True(union.Contains(input.GetBounds(TextRange.Caret(13)).Center));
    }

    [Fact]
    public void Text_shows_inside_the_border_and_within_a_scroll_view_that_clips_it()
    {
        var (ui, box) = Open(new TextBox("text"));
        using (ui) Assert.Equal(box.BoundsInWindow.Deflate(new Thickness(1)), ui.View.TextInput!.VisibleBounds);

        // A box taller than the scroll view around it shows only what the scroll view does, while a selection
        // reaches past it.
        var tall = new TextBox(string.Join('\n', Enumerable.Range(0, 20).Select(i => $"line {i}"))) { IsMultiline = true };
        var scroll = new ScrollView { Content = tall };
        using var scrolled = new UIHarness(scroll, new Size(200, 100));
        scrolled.Frames();
        Assert.True(tall.Focus());
        scrolled.Frames();
        var input = scrolled.View.TextInput!;
        var visible = input.VisibleBounds;
        Assert.True(tall.BoundsInWindow.Height > 100, $"the box is taller than the view: {tall.BoundsInWindow}");
        Assert.False(visible.IsEmpty);
        Assert.True(scroll.BoundsInWindow.Contains(visible), $"{visible} is within the scroll view's {scroll.BoundsInWindow}");
        Assert.True(tall.BoundsInWindow.Deflate(new Thickness(1)).Contains(visible));
        Assert.True(input.GetUnionBounds(new TextRange(0, tall.Text.Length)).Bottom > visible.Bottom);
    }

    [Fact]
    public void The_caret_blinks_with_a_frame_only_when_it_changes_and_activity_shows_it_again()
    {
        var (ui, box) = Open(new TextBox("text"));
        using var opened = ui;
        var half = InputSettings.Default.CaretBlink!.Value.Shown;
        ui.Platform.AdvanceTime(half - TimeSpan.FromMilliseconds(20));
        Assert.Equal(0, ui.Frames());
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(30));
        Assert.Equal(1, ui.Frames());
        ui.Platform.AdvanceTime(half);
        Assert.Equal(1, ui.Frames());
        // Typing shows it at once, and the blink starts over.
        ui.View.SendText("!");
        Assert.Equal(1, ui.Frames());
        ui.Platform.AdvanceTime(half - TimeSpan.FromMilliseconds(20));
        Assert.Equal(0, ui.Frames());

        // A selection has no caret to blink, and neither has a box without focus. (The frame already asked for
        // can't be taken back: it comes, and changes nothing.)
        box.SelectAll();
        ui.Frames();
        ui.Platform.AdvanceTime(half);
        Assert.InRange(ui.Frames(), 0, 1);
        ui.Platform.AdvanceTime(half * 4);
        Assert.Equal(0, ui.Frames());
        box.Selection = TextRange.Caret(0);
        ui.Frames();
        ui.View.SetFocus(false);
        ui.Frames();
        ui.Platform.AdvanceTime(half);
        Assert.InRange(ui.Frames(), 0, 1);
        ui.Platform.AdvanceTime(half * 4);
        Assert.Equal(0, ui.Frames());
    }

    private static (UIHarness Ui, TextBox Box) OpenWith(InputSettings settings)
    {
        var box = new TextBox("text");
        var ui = new UIHarness(new Box(box) { Padding = new Thickness(10) }, new Size(300, 200), new HeadlessOptions { InputSettings = settings });
        ui.Frames();
        Assert.True(box.Focus());
        ui.Frames();
        return (ui, box);
    }

    [Fact]
    public void The_caret_shows_and_hides_as_long_as_the_users_setting_says()
    {
        var (ui, box) = OpenWith(InputSettings.Default with
        {
            CaretBlink = new CaretBlink(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(700)),
        });
        using var opened = ui;
        Assert.True(box.IsCaretShown);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(190));
        Assert.Equal(0, ui.Frames());
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(20));
        Assert.Equal(1, ui.Frames());
        Assert.False(box.IsCaretShown);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(680));
        Assert.Equal(0, ui.Frames());
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(20));
        Assert.Equal(1, ui.Frames());
        Assert.True(box.IsCaretShown);
    }

    [Fact]
    public void A_caret_the_user_doesnt_want_blinking_shows_steadily_asking_for_no_frames()
    {
        var (ui, box) = OpenWith(InputSettings.Default with { CaretBlink = null });
        using var opened = ui;
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(5));
        Assert.Equal(0, ui.Frames());
        Assert.True(box.IsCaretShown);
        ui.View.SendText("!");
        ui.Frames();
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(5));
        Assert.Equal(0, ui.Frames());
        Assert.True(box.IsCaretShown);
    }

    [Fact]
    public void The_user_changing_the_blink_starts_it_again_shown()
    {
        // The system tells an application of the change: the window is its.
        var box = new TextBox("text");
        var app = new Application(() => new Window { InitialSize = new Size(300, 200), Content = new Box(box) { Padding = new Thickness(10) } });
        using var ui = AppSession.Launch(app, new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions()) });
        Assert.True(box.Focus());
        ui.Session.Frames();
        ui.Platform.AdvanceTime(InputSettings.Default.CaretBlink!.Value.Shown + TimeSpan.FromMilliseconds(10));
        ui.Session.Frames();
        Assert.False(box.IsCaretShown);

        // Hidden as the blink stops: it shows, and stays.
        ui.Platform.SetInputSettings(InputSettings.Default with { CaretBlink = null });
        Assert.True(ui.Session.Frames() > 0);
        Assert.True(box.IsCaretShown);
        // The frame the blink asked for already can't be taken back: it comes, and changes nothing.
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(3));
        Assert.InRange(ui.Session.Frames(), 0, 1);
        Assert.True(box.IsCaretShown);
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(3));
        Assert.Equal(0, ui.Session.Frames());

        // Blinking again, at the new rate, from now.
        var fast = new CaretBlink(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
        ui.Platform.SetInputSettings(InputSettings.Default with { CaretBlink = fast });
        ui.Session.Frames();
        Assert.True(box.IsCaretShown);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(100));
        Assert.Equal(1, ui.Session.Frames());
        Assert.False(box.IsCaretShown);
    }

    [Fact]
    public void Blinking_allocates_nothing_once_warm()
    {
        var box = new TextBox("steady");
        using var ui = new UIHarness(new Box(box) { Padding = new Thickness(10) }, new Size(300, 120), checkFrames: false);
        ui.Frames();
        box.Focus();
        ui.Frames();
        void Blink()
        {
            for (var i = 0; i < 8; i++)
            {
                ui.Platform.AdvanceTime(InputSettings.Default.CaretBlink!.Value.Shown);
                if (ui.Platform.RenderFrames() != 1) throw new InvalidOperationException("The caret didn't blink.");
            }
        }
        Blink();
        Assert.Equal(0, Allocations.Measure(Blink));
    }

    [Fact]
    public void Moving_the_box_tells_the_platform_its_caret_moved()
    {
        var (ui, box) = Open(new TextBox("abc"));
        using var opened = ui;
        _ = ui.View.TakeTextInputChanges();
        box.Margin = new Thickness(20, 0, 0, 0);
        ui.Frames();
        Assert.Equal(TextInputChanges.Geometry, ui.View.TakeTextInputChanges());
        var caret = ui.View.TextInput!.GetBounds(TextRange.Caret(3));
        Assert.True(caret.X > box.BoundsInWindow.X + 20);
    }
}
