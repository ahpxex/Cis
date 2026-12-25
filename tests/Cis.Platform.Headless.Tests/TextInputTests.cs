using System.Text;
using Cis.Graphics;

namespace Cis.Platform.Headless.Tests;

/// <summary>The text input contract: the headless view playing an input method against a client, and the key bindings.</summary>
public class TextInputTests
{
    /// <summary>A plain editable: text, a selection and a composition, changed as the contract says.</summary>
    private sealed class Editable : ITextInputClient
    {
        public StringBuilder Text { get; } = new();
        public TextRange Selection { get; set; }
        public TextRange? Composition { get; set; }
        public List<TextInputCommand> Commands { get; } = [];
        public bool UseCommands { get; set; } = true;
        // Breaks the contract on purpose, to see the view's checks catch it.
        public bool LeaveCaretBehind { get; set; }
        public bool IsPassword { get; set; }

        public int Length => Text.Length;

        public string GetText(TextRange range) => IsPassword ? new string('\u2022', range.Length) : Text.ToString(range.Start, range.Length);

        public void SetSelection(TextRange selection) => Selection = selection;

        public void CommitText(string text, TextRange? replace = null)
        {
            var target = Replace(text, replace);
            Composition = null;
            Selection = TextRange.Caret(LeaveCaretBehind ? target.Start : target.Start + text.Length);
        }

        public void SetComposition(string text, TextRange selection, TextRange? replace = null)
        {
            var target = Replace(text, replace);
            Composition = text.Length == 0 ? null : new TextRange(target.Start, target.Start + text.Length);
            Selection = new TextRange(target.Start + selection.Start, target.Start + selection.End);
        }

        public void FinishComposition() => Composition = null;

        public bool OnCommand(TextInputCommand command)
        {
            Commands.Add(command);
            return UseCommands;
        }

        public Rect GetBounds(TextRange range) => new(range.Start * 10, 0, range.Length * 10, 20);

        public Rect GetUnionBounds(TextRange range) => GetBounds(range);

        public Rect VisibleBounds => new(0, 0, 1000, 20);

        public int? GetOffsetAt(Point point) => Math.Clamp((int)MathF.Round(point.X / 10), 0, Length);

        private TextRange Replace(string text, TextRange? replace)
        {
            var target = replace ?? Composition ?? Selection;
            Text.Remove(target.Start, target.Length).Insert(target.Start, text);
            return target;
        }
    }

    private sealed class KeyHandler : IViewHandler
    {
        private readonly DrawingContext _context = new();

        public List<Key> Keys { get; } = [];
        public bool UseKeys { get; set; }

        public bool OnKey(in KeyEvent e)
        {
            Keys.Add(e.Key);
            return UseKeys;
        }

        public void OnMetricsChanged(in ViewMetrics metrics)
        {
        }

        public void OnColorSchemeChanged(ColorScheme scheme)
        {
        }

        public void OnScrollBarStyleChanged(ScrollBarStyle style)
        {
        }

        public void OnReducesMotionChanged(bool reduces)
        {
        }

        public void OnContrastChanged(in ContrastPreference contrast)
        {
        }

        public void OnTextScaleChanged(float scale)
        {
        }

        public void OnPopupPlaced(Rect? bounds)
        {
        }

        public void OnPlacementChanged(in WindowPlacement placement)
        {
        }

        public WindowRegion HitTestWindow(Point position) => WindowRegion.Content;

        public void OnPointer(in PointerEvent e)
        {
        }

        public void OnScroll(in ScrollEvent e)
        {
        }

        public void OnGesture(in GestureEvent e)
        {
        }

        public DropEffects OnDrag(in DragEvent e) => DropEffects.None;

        /// <summary>The Edit menu's commands the handler was asked of or given, and those it takes.</summary>
        public List<(EditCommand Command, bool Perform)> EditCommands { get; } = [];
        public HashSet<EditCommand> EditCommandsTaken { get; } = [];

        public bool OnEditCommand(EditCommand command, bool perform)
        {
            EditCommands.Add((command, perform));
            return EditCommandsTaken.Contains(command);
        }

        public void OnFocusChanged(bool focused)
        {
        }

        public void OnVisibilityChanged(bool visible)
        {
        }

        public Rect? OnFrame(Scene target, in FrameTiming timing)
        {
            _context.FinishScene(target, Colors.White);
            return null;
        }

        public bool OnCloseRequested() => true;

        public void OnClosed()
        {
        }

        public IAccessibilityTree? Accessibility => null;
    }

    private static (HeadlessView View, KeyHandler Handler) Open(KeyBindingStyle bindings = KeyBindingStyle.Pc)
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { KeyBindings = bindings });
        var handler = new KeyHandler();
        var view = (HeadlessView)platform.CreateView(new ViewOptions(), handler);
        view.SetFocus(true);
        return (view, handler);
    }

    private static KeyEvent Down(Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        new(KeyEventKind.Down, key, key, modifiers, false, TimeSpan.Zero);

    [Fact]
    public void The_Edit_menu_goes_to_text_being_edited_as_its_options_allow_and_else_to_the_handler()
    {
        var (view, handler) = Open();
        handler.EditCommandsTaken.Add(EditCommand.Paste);

        // No text being edited: the handler is asked, and given the command chosen if it takes it; a key bound to one
        // of the menu's commands, left by the handler, chooses it.
        Assert.True(view.IsEditCommandEnabled(EditCommand.Paste));
        Assert.False(view.IsEditCommandEnabled(EditCommand.Copy));
        Assert.True(view.ChooseEditCommand(EditCommand.Paste));
        Assert.False(view.ChooseEditCommand(EditCommand.Copy));
        Assert.Equal([(EditCommand.Paste, false), (EditCommand.Copy, false), (EditCommand.Paste, false), (EditCommand.Paste, true), (EditCommand.Copy, false)], handler.EditCommands);
        handler.EditCommands.Clear();
        Assert.True(view.SendKey(Down(Key.V, KeyModifiers.Control)));
        Assert.False(view.SendKey(Down(Key.C, KeyModifiers.Control)));
        Assert.Equal([(EditCommand.Paste, false), (EditCommand.Paste, true), (EditCommand.Copy, false)], handler.EditCommands);
        handler.EditCommands.Clear();

        // Text being edited takes them itself, as its options allow: a password is never copied, a read-only text only
        // copied and selected.
        var editable = new Editable();
        view.SetTextInput(editable, new TextInputOptions(TextInputKind.Password));
        Assert.False(view.IsEditCommandEnabled(EditCommand.Copy));
        Assert.False(view.ChooseEditCommand(EditCommand.Copy));
        Assert.True(view.ChooseEditCommand(EditCommand.Paste));
        view.SetTextInput(editable, new TextInputOptions(IsReadOnly: true));
        Assert.False(view.IsEditCommandEnabled(EditCommand.Paste));
        Assert.True(view.ChooseEditCommand(EditCommand.SelectAll));
        Assert.Equal([TextCommandKind.Paste, TextCommandKind.SelectAll], editable.Commands.Select(command => command.Kind));
        Assert.Empty(handler.EditCommands);

        view.SetFocus(false);
        Assert.Throws<InvalidOperationException>(() => view.ChooseEditCommand(EditCommand.Paste));
    }

    [Fact]
    public void Committed_text_replaces_the_selection_then_the_composition_then_the_range_given()
    {
        var (view, _) = Open();
        var editable = new Editable();
        view.SetTextInput(editable, new TextInputOptions(IsMultiline: true));
        Assert.Same(editable, view.TextInput);
        Assert.True(view.TextInputOptions.IsMultiline);

        view.SendText("hello");
        view.SendSelection(new TextRange(1, 4));
        view.SendText("ipp");
        Assert.Equal("hippo", editable.Text.ToString());
        Assert.Equal(TextRange.Caret(4), editable.Selection);

        // Composing replaces the selection, then the composition, until it is committed.
        view.SendSelection(TextRange.Caret(5));
        view.SendComposition("ni", TextRange.Caret(2));
        view.SendComposition("你", TextRange.Caret(1));
        Assert.Equal(new TextRange(5, 6), editable.Composition);
        view.SendText("你好");
        Assert.Equal("hippo你好", editable.Text.ToString());

        // An input method replaces committed text it chose to convert again, wherever the caret is.
        view.SendText("河马", new TextRange(0, 5));
        Assert.Equal("河马你好", editable.Text.ToString());
        Assert.Equal(TextRange.Caret(2), editable.Selection);
    }

    [Fact]
    public void A_composition_can_be_emptied_or_finished_as_it_stands()
    {
        var (view, _) = Open();
        var editable = new Editable();
        view.SetTextInput(editable);
        view.SendText("ab");
        view.SendComposition("xy", new TextRange(0, 2));
        Assert.Equal(new TextRange(2, 4), editable.Selection);
        view.SendComposition("", TextRange.Caret(0));
        Assert.Equal("ab", editable.Text.ToString());

        view.SendComposition("z", TextRange.Caret(1));
        view.FinishComposition();
        Assert.Equal("abz", editable.Text.ToString());
        Assert.Null(editable.Composition);
    }

    [Fact]
    public void A_client_that_breaks_the_contract_is_caught_and_ranges_outside_the_text_are_refused()
    {
        var (view, _) = Open();
        var editable = new Editable { LeaveCaretBehind = true };
        view.SetTextInput(editable);
        Assert.Throws<InvalidOperationException>(() => view.SendText("a"));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.SendText("a", new TextRange(0, 5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.SendComposition("ab", TextRange.Caret(3)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextRange(2, 1));
    }

    [Fact]
    public void A_single_line_editable_gets_line_breaks_as_spaces_and_a_read_only_one_gets_no_text()
    {
        var (view, _) = Open();
        var editable = new Editable();
        view.SetTextInput(editable);
        view.SendText("one\r\ntwo\nthree\u2029");
        Assert.Equal("one two three ", editable.Text.ToString());
        view.SendComposition("a\rb", TextRange.Caret(3));
        Assert.Equal("a b", editable.GetText(editable.Composition!.Value));
        view.FinishComposition();

        view.SetTextInput(editable, new TextInputOptions(IsReadOnly: true));
        Assert.Throws<InvalidOperationException>(() => view.SendText("x"));
        Assert.Throws<InvalidOperationException>(() => view.SendComposition("x", TextRange.Caret(1)));
        // Selections and commands still arrive.
        view.SendSelection(new TextRange(0, 3));
        Assert.True(view.SendKey(Down(Key.ArrowLeft)));
        Assert.Equal("one two three a b", editable.Text.ToString());

        var plain = "no breaks";
        Assert.Same(plain, TextInputOptions.ToSingleLine(plain));
        Assert.Equal("a  b ", TextInputOptions.ToSingleLine("a\v\fb\u0085"));
    }

    /// <summary>
    /// A password reads back as bullets, one for each code unit (dead keys compose even where input methods are off):
    /// the view checks text and compositions against that, and a password client that gives its text away is caught.
    /// </summary>
    [Fact]
    public void A_password_reads_back_as_bullets()
    {
        var (view, _) = Open();
        var password = new TextInputOptions(TextInputKind.Password);
        var editable = new Editable { IsPassword = true };
        view.SetTextInput(editable, password);
        view.SendText("se");
        view.SendComposition("\u00B4", TextRange.Caret(1));
        view.SendComposition("\u00E9", TextRange.Caret(1));
        view.FinishComposition();
        view.SendText("cr\U0001F511t");
        Assert.Equal("se\u00E9cr\U0001F511t", editable.Text.ToString());

        var leaky = new Editable();
        view.SetTextInput(leaky, password);
        Assert.Throws<InvalidOperationException>(() => view.SendText("x"));
    }

    [Fact]
    public void Keys_the_handler_leaves_become_editing_commands_only_while_text_input_is_active()
    {
        var (view, handler) = Open();
        var editable = new Editable();
        Assert.False(view.SendKey(Down(Key.Backspace)));

        view.SetTextInput(editable);
        Assert.True(view.SendKey(Down(Key.Backspace)));
        Assert.True(view.SendKey(Down(Key.ArrowLeft, KeyModifiers.Shift | KeyModifiers.Control)));
        // A key without a binding, or one the client doesn't use, goes on to the system.
        Assert.False(view.SendKey(Down(Key.F5)));
        editable.UseCommands = false;
        Assert.False(view.SendKey(Down(Key.Delete)));
        // A key the handler uses never becomes a command.
        handler.UseKeys = true;
        editable.UseCommands = true;
        Assert.True(view.SendKey(Down(Key.Enter)));

        Assert.Equal([Key.Backspace, Key.Backspace, Key.ArrowLeft, Key.F5, Key.Delete, Key.Enter], handler.Keys);
        Assert.Equal(
            [
                new TextInputCommand(TextCommandKind.DeleteBackward),
                new TextInputCommand(TextCommandKind.MoveWordLeft, Extend: true),
                new TextInputCommand(TextCommandKind.DeleteForward),
            ],
            editable.Commands);

        view.SetTextInput(null);
        Assert.Null(view.TextInput);
        Assert.Throws<InvalidOperationException>(() => view.SendText("a"));
    }

    [Fact]
    public void Changes_the_app_tells_accumulate_until_taken_and_only_while_text_input_is_active()
    {
        var (view, _) = Open();
        Assert.Throws<InvalidOperationException>(() => view.NotifyTextInputChanged(TextInputChanges.Text));
        view.SetTextInput(new Editable());
        view.NotifyTextInputChanged(TextInputChanges.Text);
        view.NotifyTextInputChanged(TextInputChanges.Selection | TextInputChanges.Geometry);
        Assert.Equal(TextInputChanges.Text | TextInputChanges.Selection | TextInputChanges.Geometry, view.TakeTextInputChanges());
        Assert.Equal(TextInputChanges.None, view.TakeTextInputChanges());

        // Starting text input for another client starts afresh.
        view.NotifyTextInputChanged(TextInputChanges.CompositionEnded);
        view.SetTextInput(new Editable());
        Assert.Equal(TextInputChanges.None, view.TakeTextInputChanges());

        view.Dispose();
        Assert.Null(view.TextInput);
    }

    [Theory]
    [InlineData(KeyBindingStyle.Pc, Key.ArrowLeft, KeyModifiers.Control, TextCommandKind.MoveWordLeft)]
    [InlineData(KeyBindingStyle.Pc, Key.Home, KeyModifiers.None, TextCommandKind.MoveLineStart)]
    [InlineData(KeyBindingStyle.Pc, Key.End, KeyModifiers.Control, TextCommandKind.MoveDocumentEnd)]
    [InlineData(KeyBindingStyle.Pc, Key.Backspace, KeyModifiers.Control, TextCommandKind.DeleteWordBackward)]
    [InlineData(KeyBindingStyle.Pc, Key.V, KeyModifiers.Control, TextCommandKind.Paste)]
    [InlineData(KeyBindingStyle.Pc, Key.Y, KeyModifiers.Control, TextCommandKind.Redo)]
    [InlineData(KeyBindingStyle.Pc, Key.Insert, KeyModifiers.Shift, TextCommandKind.Paste)]
    [InlineData(KeyBindingStyle.Apple, Key.ArrowLeft, KeyModifiers.Alt, TextCommandKind.MoveWordLeft)]
    [InlineData(KeyBindingStyle.Apple, Key.ArrowRight, KeyModifiers.Meta, TextCommandKind.MoveLineRight)]
    [InlineData(KeyBindingStyle.Apple, Key.ArrowUp, KeyModifiers.Meta, TextCommandKind.MoveDocumentStart)]
    [InlineData(KeyBindingStyle.Apple, Key.Backspace, KeyModifiers.Meta, TextCommandKind.DeleteToLineStart)]
    [InlineData(KeyBindingStyle.Apple, Key.A, KeyModifiers.Control, TextCommandKind.MoveParagraphStart)]
    [InlineData(KeyBindingStyle.Apple, Key.K, KeyModifiers.Control, TextCommandKind.DeleteToParagraphEnd)]
    [InlineData(KeyBindingStyle.Apple, Key.Z, KeyModifiers.Meta | KeyModifiers.Shift, TextCommandKind.Redo)]
    public void Keys_bind_to_their_platforms_commands(KeyBindingStyle style, Key key, KeyModifiers modifiers, TextCommandKind kind) =>
        Assert.Equal(kind, TextKeyBindings.Lookup(Down(key, modifiers), style)?.Kind);

    [Fact]
    public void Shift_extends_movements_and_unbound_combinations_and_key_ups_bind_nothing()
    {
        Assert.Equal(new TextInputCommand(TextCommandKind.MoveRight, true), TextKeyBindings.Lookup(Down(Key.ArrowRight, KeyModifiers.Shift), KeyBindingStyle.Pc));
        Assert.True(TextKeyBindings.Lookup(Down(Key.ArrowRight), KeyBindingStyle.Pc)!.Value.IsMovement);
        Assert.False(new TextInputCommand(TextCommandKind.DeleteBackward).IsMovement);
        // Home doesn't move the caret on macOS; Command+C isn't a PC shortcut, nor Control+C an Apple one.
        Assert.Null(TextKeyBindings.Lookup(Down(Key.Home), KeyBindingStyle.Apple));
        Assert.Null(TextKeyBindings.Lookup(Down(Key.C, KeyModifiers.Meta), KeyBindingStyle.Pc));
        Assert.Null(TextKeyBindings.Lookup(Down(Key.C, KeyModifiers.Control), KeyBindingStyle.Apple));
        Assert.Null(TextKeyBindings.Lookup(Down(Key.ArrowLeft, KeyModifiers.Control | KeyModifiers.Alt), KeyBindingStyle.Pc));
        Assert.Null(TextKeyBindings.Lookup(new KeyEvent(KeyEventKind.Up, Key.Backspace, Key.Backspace, KeyModifiers.None, false, TimeSpan.Zero), KeyBindingStyle.Pc));
    }
    [Fact]
    public void A_service_reads_the_selection_and_what_it_returns_replaces_it_where_the_text_can_be_edited()
    {
        var (view, _) = Open();
        var client = new Editable();
        client.Text.Append("hello world");
        view.SetTextInput(client);
        string? read = null;

        // Nothing selected: no service is offered.
        Assert.False(view.UseService(text => read = text));
        Assert.Null(read);

        client.Selection = new TextRange(6, 11);
        Assert.True(view.UseService(text => read = text));
        Assert.Equal("world", read);
        Assert.True(view.UseService(text => text.ToUpperInvariant(), returnsText: true));
        Assert.Equal("hello WORLD", client.Text.ToString());
        Assert.Equal(TextRange.Caret(11), client.Selection);

        // Read-only: services read it, but give nothing back.
        client.Selection = new TextRange(0, 5);
        view.SetTextInput(client, new TextInputOptions { IsReadOnly = true });
        Assert.False(view.UseService(text => "bye", returnsText: true));
        Assert.True(view.UseService(text => read = text));
        Assert.Equal("hello", read);

        // A password: never offered.
        client.IsPassword = true;
        view.SetTextInput(client, new TextInputOptions { Kind = TextInputKind.Password });
        Assert.False(view.UseService(text => read = text));
        Assert.Equal("hello", read);
    }

    [Fact]
    public void The_emoji_panel_opens_for_text_being_edited_and_types_what_is_picked()
    {
        var (view, _) = Open();
        var client = new Editable();
        Assert.True(view.SupportsEmojiPanel);
        Assert.False(view.TryShowEmojiPanel());
        view.SetTextInput(client, new TextInputOptions { IsReadOnly = true });
        Assert.False(view.TryShowEmojiPanel());
        Assert.Throws<InvalidOperationException>(() => view.PickEmoji("🙂"));

        view.SetTextInput(client);
        Assert.True(view.TryShowEmojiPanel());
        view.PickEmoji("🙂");
        Assert.False(view.IsEmojiPanelOpen);
        Assert.Equal("🙂", client.Text.ToString());

        var platform = new HeadlessPlatform(new HeadlessOptions { SupportsEmojiPanel = false });
        var without = (HeadlessView)platform.CreateView(new ViewOptions(), new KeyHandler());
        Assert.False(without.SupportsEmojiPanel);
        Assert.False(without.TryShowEmojiPanel());
    }

    [Fact]
    public void Looking_up_text_is_recorded_unless_the_platform_has_no_such_thing()
    {
        var (view, _) = Open();
        var word = new LookUpText("serendipity", new Point(10, 20), 13);
        Assert.True(view.SupportsLookUp);
        Assert.True(view.TryLookUp(word));
        Assert.Equal([word], view.LookUps);
        Assert.Throws<ArgumentException>(() => { _ = view.TryLookUp(word with { Text = "" }); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = view.TryLookUp(word with { FontSize = 0 }); });

        var platform = new HeadlessPlatform(new HeadlessOptions { SupportsLookUp = false });
        var without = (HeadlessView)platform.CreateView(new ViewOptions(), new KeyHandler());
        Assert.False(without.SupportsLookUp);
        Assert.False(without.TryLookUp(word));
        Assert.Empty(without.LookUps);
    }
}
