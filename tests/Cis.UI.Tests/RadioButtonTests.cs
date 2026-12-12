using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>How a radio button is chosen, how its set is one stop for Tab and moved through with the arrows, how it reads and shows.</summary>
public class RadioButtonTests
{
    private enum Size3
    {
        Small,
        Medium,
        Large,
    }

    /// <summary>Three radio buttons bound to one signal, with a button before and after them for Tab to come from and go to.</summary>
    private static (UIHarness Ui, Signal<Size3> Choice, RadioButton[] Radios) Open(Size3 start = Size3.Medium, bool middleDisabled = false)
    {
        var choice = new Signal<Size3>(start);
        var radios = new List<RadioButton>();
        var ui = new UIHarness(Window("Test", size: new Size(240, 200), content: () =>
            StackPanel(horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start, spacing: 4, content: () =>
            {
                Button("Before");
                radios.Add(RadioButton(choice, Size3.Small, text: "Small"));
                radios.Add(RadioButton(choice, Size3.Medium, text: "Medium", enabled: !middleDisabled));
                radios.Add(RadioButton(choice, Size3.Large, text: "Large"));
                Button("After");
            })));
        ui.Frames();
        return (ui, choice, [.. radios]);
    }

    private static void ClickOn(UIHarness ui, Element element)
    {
        var b = element.BoundsInWindow;
        ui.Click(b.X + 4, b.Y + b.Height / 2);
    }

    [Fact]
    public void Choosing_one_sets_the_signal_and_clears_the_others_and_choosing_it_again_keeps_it()
    {
        var (ui, choice, radios) = Open();
        using var _ = ui;
        Assert.Equal([false, true, false], radios.Select(r => r.IsChecked));

        ClickOn(ui, radios[2]);
        Assert.Equal(Size3.Large, choice.Value);
        Assert.Equal([false, false, true], radios.Select(r => r.IsChecked));
        // Pressed again it stays chosen: a radio button doesn't clear itself.
        ClickOn(ui, radios[2]);
        Assert.True(radios[2].IsChecked);

        // The app sets the signal: the set follows.
        choice.Value = Size3.Small;
        Assert.Equal([true, false, false], radios.Select(r => r.IsChecked));
        ui.Frames();
    }

    [Fact]
    public void Tab_stops_once_in_the_set_at_the_chosen_one_or_the_first_while_none_is()
    {
        var (ui, _, radios) = Open(Size3.Large);
        using var _ = ui;
        ui.Press(Key.Tab);
        Assert.Equal("Before", ((Label)((Button)ui.Window.FocusedElement!).Content!).Text);
        ui.Press(Key.Tab);
        Assert.Same(radios[2], ui.Window.FocusedElement);
        ui.Press(Key.Tab);
        Assert.Equal("After", ((Label)((Button)ui.Window.FocusedElement!).Content!).Text);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.Same(radios[2], ui.Window.FocusedElement);

        // With none chosen, the first is the stop, from either side.
        var (other, none, unchosen) = Open();
        using var __ = other;
        none.Value = (Size3)99;
        other.Frames();
        other.Press(Key.Tab);
        other.Press(Key.Tab);
        Assert.Same(unchosen[0], other.Window.FocusedElement);
        other.Press(Key.Tab);
        other.Press(Key.Tab, KeyModifiers.Shift);
        Assert.Same(unchosen[0], other.Window.FocusedElement);
        Assert.Equal((Size3)99, none.Value);
    }

    [Fact]
    public void The_arrows_move_through_the_set_around_its_ends_choosing_and_skip_one_that_cant_take_focus()
    {
        var (ui, choice, radios) = Open(Size3.Small, middleDisabled: true);
        using var _ = ui;
        radios[0].Focus();
        ui.Press(Key.ArrowDown);
        // The disabled middle one is passed over.
        Assert.Equal(Size3.Large, choice.Value);
        Assert.Same(radios[2], ui.Window.FocusedElement);
        Assert.True(radios[2].IsFocusVisible);
        ui.Press(Key.ArrowRight);
        Assert.Equal(Size3.Small, choice.Value);
        Assert.Same(radios[0], ui.Window.FocusedElement);
        ui.Press(Key.ArrowUp);
        Assert.Equal(Size3.Large, choice.Value);
        ui.Press(Key.ArrowLeft);
        Assert.Equal(Size3.Small, choice.Value);
        // With a modifier the arrow isn't the set's.
        Assert.False(ui.Press(Key.ArrowDown, KeyModifiers.Shift) && choice.Value != Size3.Small);
        Assert.Equal(Size3.Small, choice.Value);
        ui.Frames();
    }

    [Fact]
    public void Radio_buttons_without_a_group_are_a_set_with_their_siblings()
    {
        var first = new[] { new RadioButton("A") { IsChecked = true }, new RadioButton("B") };
        var second = new[] { new RadioButton("C"), new RadioButton("D") { IsChecked = true } };
        var left = new StackPanel { first[0], first[1] };
        var right = new StackPanel { second[0], second[1] };
        using var ui = new UIHarness(new StackPanel { left, right });
        ui.Frames();
        ui.Press(Key.Tab);
        Assert.Same(first[0], ui.Window.FocusedElement);
        ui.Press(Key.Tab);
        Assert.Same(second[1], ui.Window.FocusedElement);
        // The arrows stay in the set: from D around to C, not into the other set.
        ui.Press(Key.ArrowDown);
        Assert.Same(second[0], ui.Window.FocusedElement);
        Assert.True(second[0].IsChecked);
        // Clearing the others is the app's: without a binding, D stays chosen.
        Assert.True(second[1].IsChecked);
        Assert.True(first[0].IsChecked);
        ui.Frames();
    }

    [Fact]
    public void Assistive_technology_reads_a_radio_button_whether_it_is_chosen_and_presses_it()
    {
        var (ui, choice, _) = Open();
        using var __ = ui;
        var small = ui.Driver.Find("Small", AccessibilityRole.RadioButton);
        var medium = ui.Driver.Find("Medium", AccessibilityRole.RadioButton);
        Assert.Equal(AccessibilityStates.Focusable, small.States);
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Checked, medium.States);
        var inside = new List<IAccessibilityNode>();
        small.GetChildren(inside);
        Assert.Empty(inside);

        Assert.True(small.Perform(AccessibilityActions.Press));
        Assert.Equal(Size3.Small, choice.Value);
        // The harness checks both changes of state were told.
        ui.Frames();
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Checked, small.States);
        Assert.Equal(AccessibilityStates.Focusable, medium.States);
    }

    [Fact]
    public void The_control_function_reports_becoming_the_chosen_one()
    {
        var choice = new Signal<string>("a");
        var told = new List<string>();
        using var ui = new UIHarness(Window("Test", size: new Size(200, 100), content: () =>
            StackPanel(horizontalAlignment: Alignment.Start, content: () =>
            {
                RadioButton(choice, "a", text: "A", onChecked: () => told.Add("a"));
                RadioButton(choice, "b", text: "B", onChecked: () => told.Add("b"));
            })));
        ui.Frames();
        // Chosen from the start isn't a change.
        Assert.Empty(told);
        ui.Driver.Click("B", AccessibilityRole.RadioButton);
        choice.Value = "a";
        Assert.Equal(["b", "a"], told);
        ui.Frames();
    }

    [Fact]
    public void Radio_buttons_show_clear_chosen_hover_press_focus_and_disabled()
    {
        var hovered = new RadioButton("Hover");
        var pressed = new RadioButton("Pressed");
        // A set of its own, so Tab stops at it though another of the column is chosen.
        var focused = new RadioButton("Focus") { Group = new object() };
        var stack = new StackPanel
        {
            new RadioButton("Clear"),
            new RadioButton("Chosen") { IsChecked = true },
            hovered,
            pressed,
            focused,
            new RadioButton("Disabled") { IsEnabled = false },
            new RadioButton("Disabled chosen") { IsEnabled = false, IsChecked = true },
            new RadioButton { AccessibilityLabel = "Alone" },
        };
        stack.Spacing = 8;
        stack.Padding = 12;
        stack.HorizontalAlignment = Alignment.Start;
        stack.VerticalAlignment = Alignment.Start;
        using var ui = new UIHarness(stack, new Size(160, 240));
        ui.Frames();
        Assert.Equal(RadioButton.CircleSize, stack.GetChild(7).Bounds.Height);
        Assert.Equal(RadioButton.CircleSize, stack.GetChild(7).DesiredSize.Width);

        var p = pressed.BoundsInWindow;
        ui.Down(p.X + 5, p.Y + 5);
        focused.Focus();
        ui.Press(Key.Tab);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.True(focused.IsFocusVisible);
        var h = hovered.BoundsInWindow;
        ui.Move(h.X + 5, h.Y + 5, id: 2, type: PointerType.Pen);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "radio-buttons");
    }
}
