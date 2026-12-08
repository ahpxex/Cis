using Cis.Platform;

namespace Cis.UI.Tests;

/// <summary>How a window starts and ends the platform's text input for the element that has focus.</summary>
public class TextInputTests
{
    /// <summary>An element that takes text: a client that only records what it is sent.</summary>
    private sealed class TypingBox : Element, ITextInputClient
    {
        private TextInputOptions _options;

        public TypingBox()
        {
            Focusable = true;
        }

        public List<TextCommandKind> Commands { get; } = [];

        public bool TakesText { get; set; } = true;

        public TextInputOptions Options
        {
            get => _options;
            set
            {
                _options = value;
                InvalidateTextInput();
            }
        }

        protected internal override ITextInputClient? TextInputClient => TakesText ? this : null;

        protected internal override TextInputOptions TextInputOptions => _options;

        public void Notify(TextInputChanges changes) => NotifyTextInputChanged(changes);

        public void Changed() => InvalidateTextInput();

        int ITextInputClient.Length => 0;

        TextRange ITextInputClient.Selection => default;

        TextRange? ITextInputClient.Composition => null;

        string ITextInputClient.GetText(TextRange range) => "";

        void ITextInputClient.SetSelection(TextRange selection)
        {
        }

        void ITextInputClient.CommitText(string text, TextRange? replace)
        {
        }

        void ITextInputClient.SetComposition(string text, TextRange selection, TextRange? replace)
        {
        }

        void ITextInputClient.FinishComposition()
        {
        }

        bool ITextInputClient.OnCommand(TextInputCommand command)
        {
            Commands.Add(command.Kind);
            return true;
        }

        Rect ITextInputClient.GetBounds(TextRange range) => default;

        Rect ITextInputClient.GetUnionBounds(TextRange range) => default;

        Rect ITextInputClient.VisibleBounds => default;

        int? ITextInputClient.GetOffsetAt(Point point) => null;

        protected override Size MeasureOverride(Size available) => new(40, 20);
    }

    [Fact]
    public void Text_input_is_active_exactly_while_an_element_that_takes_text_has_focus_in_a_focused_window()
    {
        var box = new TypingBox();
        var other = new TypingBox { TakesText = false };
        using var ui = new UIHarness(new StackPanel { box, other });
        Assert.Null(ui.View.TextInput);

        Assert.True(box.Focus());
        Assert.Same(box, ui.View.TextInput);
        Assert.True(other.Focus());
        Assert.Null(ui.View.TextInput);
        box.Focus();

        // Away while the window doesn't have the platform's focus, back when it does.
        ui.View.SetFocus(false);
        Assert.Null(ui.View.TextInput);
        ui.View.SetFocus(true);
        Assert.Same(box, ui.View.TextInput);

        // An element that stops taking text ends it when it says so.
        box.TakesText = false;
        box.Changed();
        Assert.Null(ui.View.TextInput);
        box.TakesText = true;
        box.Changed();
        Assert.Same(box, ui.View.TextInput);

        // Gone with the element, disabled or removed.
        box.IsEnabled = false;
        Assert.Null(ui.View.TextInput);
        box.IsEnabled = true;
        box.Focus();
        ((StackPanel)ui.Window.Content!).Remove(box);
        Assert.Null(ui.View.TextInput);
    }

    [Fact]
    public void New_options_start_text_input_again_and_changes_are_told_only_while_it_is_the_elements()
    {
        var box = new TypingBox();
        var other = new TypingBox();
        using var ui = new UIHarness(new StackPanel { box, other });
        box.Options = new TextInputOptions(IsReadOnly: true);
        box.Focus();
        Assert.True(ui.View.TextInputOptions.IsReadOnly);
        box.Options = new TextInputOptions(TextInputKind.Password);
        Assert.Equal(new TextInputOptions(TextInputKind.Password), ui.View.TextInputOptions);

        box.Notify(TextInputChanges.Selection);
        // Not the active element: the headless view would throw if a notice reached it while inactive, and must not
        // see this one either way.
        other.Notify(TextInputChanges.Text);
        Assert.Equal(TextInputChanges.Selection, ui.View.TakeTextInputChanges());
        ui.View.SetFocus(false);
        box.Notify(TextInputChanges.Geometry);
        ui.View.SetFocus(true);
        Assert.Equal(TextInputChanges.None, ui.View.TakeTextInputChanges());
    }

    [Fact]
    public void Keys_the_tree_leaves_reach_the_focused_client_as_editing_commands()
    {
        var box = new TypingBox();
        using var ui = new UIHarness(box);
        box.Focus();
        Assert.True(ui.Press(Key.ArrowLeft, KeyModifiers.Shift));
        Assert.True(ui.Press(Key.Backspace));
        Assert.Equal([TextCommandKind.MoveLeft, TextCommandKind.DeleteBackward], box.Commands);

        // A key an element handles on the way never becomes a command.
        box.KeyDown += e => e.Handled = e.Key == Key.Enter;
        ui.Press(Key.Enter);
        Assert.Equal(2, box.Commands.Count);
    }
}
