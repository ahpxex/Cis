using Cis.Platform;
using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// <c>focused: focus.Is(value)</c>: state says where the keyboard is. Setting the signal moves focus, focus moving
/// any way sets the signal, and neither runs away from the other.
/// </summary>
public class FocusBindingTests
{
    private enum Field
    {
        None,
        Name,
        Notes,
        Later,
    }

    private static UIHarness Open(Content content) => new(Window("Test", size: new Size(300, 200), content: content));

    [Fact]
    public void Setting_the_signal_moves_focus_and_focus_moving_sets_the_signal()
    {
        var focus = new Signal<Field>(Field.None);
        TextBox? name = null;
        TextBox? notes = null;
        Box? plain = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            name = TextBox("Ada", focused: focus.Is(Field.Name));
            notes = TextBox("", focused: focus.Is(Field.Notes));
            plain = Box(height: 30, focusable: true, background: Colors.Gray);
        }));
        ui.Frames();
        Assert.Null(ui.Window.FocusedElement);

        focus.Value = Field.Notes;
        Assert.Same(notes, ui.Window.FocusedElement);
        focus.Value = Field.Name;
        Assert.Same(name, ui.Window.FocusedElement);

        // Tab, the app and a click move it; the signal follows.
        ui.Press(Key.Tab);
        Assert.Same(notes, ui.Window.FocusedElement);
        Assert.Equal(Field.Notes, focus.Value);
        name!.Focus();
        Assert.Equal(Field.Name, focus.Value);
        var bounds = plain!.Bounds;
        ui.Click(bounds.X + 5, plain.Parent!.Bounds.Y + bounds.Y + 5);
        Assert.Same(plain, ui.Window.FocusedElement);
        Assert.Equal(Field.None, focus.Value);

        // A value no element is tied to takes focus from the one tied to the value before.
        focus.Value = Field.Notes;
        Assert.Same(notes, ui.Window.FocusedElement);
        focus.Value = Field.Later;
        Assert.Null(ui.Window.FocusedElement);
        Assert.Equal(Field.Later, focus.Value);
        ui.Frames();
    }

    [Fact]
    public void A_value_set_before_its_element_is_built_focuses_it_once_built()
    {
        var focus = new Signal<Field>(Field.Name);
        var showsNotes = new Signal<bool>(false);
        TextBox? name = null;
        TextBox? notes = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            name = TextBox("Ada", focused: focus.Is(Field.Name));
            Show(() => showsNotes.Value, () => notes = TextBox("", focused: focus.Is(Field.Notes)));
        }));
        // Asked while the window was being built: it focuses once the window shows.
        Assert.Same(name, ui.Window.FocusedElement);
        ui.Frames();
        Assert.True(name!.IsFocused);

        // Set first, built after, in one step: the new element takes it when its branch is built.
        Reactive.Reactive.Batch(() =>
        {
            focus.Value = Field.Notes;
            showsNotes.Value = true;
        });
        Assert.Same(notes, ui.Window.FocusedElement);
        Assert.Equal(Field.Notes, focus.Value);
        ui.Frames();
    }

    [Fact]
    public void The_element_with_focus_hidden_disabled_or_gone_sets_the_signal_to_none_and_comes_back_without_it()
    {
        var focus = new Signal<Field>(Field.None);
        var visible = new Signal<bool>(true);
        var enabled = new Signal<bool>(true);
        var shown = new Signal<bool>(true);
        TextBox? name = null;
        TextBox? notes = null;
        TextBox? later = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            name = TextBox("Ada", visible: visible, focused: focus.Is(Field.Name));
            notes = TextBox("", enabled: enabled, focused: focus.Is(Field.Notes));
            Show(() => shown.Value, () => later = TextBox("", focused: focus.Is(Field.Later)));
        }));
        ui.Frames();

        focus.Value = Field.Name;
        visible.Value = false;
        Assert.Equal(Field.None, focus.Value);
        focus.Value = Field.Notes;
        enabled.Value = false;
        Assert.Equal(Field.None, focus.Value);
        focus.Value = Field.Later;
        Assert.Same(later, ui.Window.FocusedElement);
        shown.Value = false;
        Assert.Equal(Field.None, focus.Value);
        Assert.Null(ui.Window.FocusedElement);

        // Back, none of them takes focus: the signal no longer names them.
        visible.Value = true;
        enabled.Value = true;
        shown.Value = true;
        Assert.Null(ui.Window.FocusedElement);
        Assert.Equal(Field.None, focus.Value);
        ui.Frames();
        GC.KeepAlive(name);
        GC.KeepAlive(notes);
    }

    [Fact]
    public void Leaving_the_window_keeps_the_signal_and_focus_is_there_on_coming_back()
    {
        var focus = new Signal<Field>(Field.Name);
        var lost = 0;
        TextBox? name = null;
        using var ui = Open(() => StackPanel(content: () =>
            name = TextBox("Ada", focused: focus.Is(Field.Name), onLostFocus: () => lost++)));
        ui.Frames();
        Assert.True(name!.IsFocused);

        ui.View.SetFocus(false);
        Assert.Equal(1, lost);
        Assert.Equal(Field.Name, focus.Value);
        Assert.Same(name, ui.Window.FocusedElement);
        ui.View.SetFocus(true);
        Assert.True(name.IsFocused);
        Assert.Equal(Field.Name, focus.Value);
        ui.Frames();
    }

    [Fact]
    public void Handlers_that_move_focus_as_it_moves_win_and_the_signal_ends_where_focus_does()
    {
        var focus = new Signal<Field>(Field.Name);
        TextBox? name = null;
        TextBox? notes = null;
        TextBox? later = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            // Leaving the name sends focus on to Later, wherever it was going.
            name = TextBox("Ada", focused: focus.Is(Field.Name), onLostFocus: () => focus.Value = Field.Later);
            notes = TextBox("", focused: focus.Is(Field.Notes));
            later = TextBox("", focused: focus.Is(Field.Later));
        }));
        ui.Frames();
        Assert.True(name!.IsFocused);

        focus.Value = Field.Notes;
        Assert.Same(later, ui.Window.FocusedElement);
        Assert.Equal(Field.Later, focus.Value);
        Assert.False(notes!.IsFocused);
        ui.Frames();
    }

    [Fact]
    public void An_element_takes_one_binding_and_a_binding_ties_one_element()
    {
        var focus = new Signal<string?>(null);
        var binding = focus.Is("name");
        var error = Assert.Throws<InvalidOperationException>(() => Open(() => StackPanel(content: () =>
        {
            TextBox("a", focused: binding);
            TextBox("b", focused: binding);
        })));
        Assert.Contains("one element", error.Message);
    }
}
