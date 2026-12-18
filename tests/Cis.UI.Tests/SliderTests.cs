using System.Globalization;
using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>How a slider keeps its value on the slider, how the pointer and the keys move it, how it reads to assistive technology, and how it shows.</summary>
public class SliderTests
{
    // The slider is 218 wide at (10, 10): the thumb's center travels 200 units, from x 19 to 219, at y 21.
    private const float Left = 19;
    private const float Travel = 200;
    private const float Y = 21;

    private static (UIHarness Ui, Slider Slider, List<double> Changes) Open(Slider? slider = null, bool checkFrames = true)
    {
        slider ??= new Slider { AccessibilityLabel = "Volume" };
        var changes = new List<double>();
        slider.ValueChanged += changes.Add;
        slider.Width = Travel + Slider.ThumbSize;
        slider.HorizontalAlignment = Alignment.Start;
        slider.VerticalAlignment = Alignment.Start;
        slider.Margin = new Thickness(10);
        var ui = new UIHarness(new Box(slider) { Background = Colors.White }, new Size(260, 120), checkFrames: checkFrames);
        ui.Frames();
        return (ui, slider, changes);
    }

    private static float At(double fraction) => Left + (float)(fraction * Travel);

    [Fact]
    public void The_value_stays_on_a_step_within_the_bounds()
    {
        var slider = new Slider { Minimum = 10, Maximum = 30, Step = 2 };
        Assert.Equal(10, slider.Value);
        slider.Value = 17.2;
        Assert.Equal(18, slider.Value);
        slider.Value = 99;
        Assert.Equal(30, slider.Value);
        slider.Value = double.NegativeInfinity;
        Assert.Equal(10, slider.Value);
        Assert.Throws<ArgumentException>(() => slider.Value = double.NaN);
        Assert.Throws<ArgumentException>(() => slider.Step = -1);
        Assert.Throws<ArgumentException>(() => slider.Maximum = double.PositiveInfinity);

        // A maximum off the steps is reached only as far as the last step below it, as HTML's range input does.
        slider.Maximum = 25;
        Assert.Equal(24, slider.EffectiveMaximum);
        slider.Value = 25;
        Assert.Equal(24, slider.Value);
        // A maximum below the minimum is the minimum.
        slider.Maximum = 4;
        Assert.Equal(10, slider.EffectiveMaximum);
        Assert.Equal(10, slider.Value);

        // A value given on a step is kept as given, even where adding up the steps wouldn't give it exactly.
        var tenths = new Slider { Step = 0.1 };
        tenths.Value = 0.3;
        Assert.Equal(0.3, tenths.Value);
        Assert.Equal(1, tenths.EffectiveMaximum);
        Assert.Equal(0.1, tenths.SmallChange);
    }

    /// <summary>
    /// Bounds with more decimals than a step (a float widened to a double, 1.6217880249023438) are kept exactly: the
    /// values worked out from the step are rounded to the decimals the bounds and step are written with, never past the
    /// bounds.
    /// </summary>
    [Fact]
    public void Values_from_steps_never_fall_outside_bounds_with_many_decimals()
    {
        var minimum = (double)1.621788f;
        var slider = new Slider { Minimum = minimum, Maximum = minimum + 1, Step = 0.1 };
        Assert.Equal(minimum, slider.Value);
        Assert.InRange(slider.EffectiveMaximum, minimum, minimum + 1);
        slider.Value = 99;
        Assert.Equal(slider.EffectiveMaximum, slider.Value);
        slider.Value = minimum + 0.3;
        Assert.InRange(slider.Value, minimum, minimum + 1);
        // A range shorter than a step holds the minimum alone.
        slider.Maximum = minimum + 0.05;
        Assert.Equal(minimum, slider.EffectiveMaximum);
        Assert.Equal(minimum, slider.Value);

        // A step written with an exponent counts its decimals: a hundred thousandth keeps five.
        var fine = new Slider { Maximum = 0.001, Step = 1e-5 };
        var (ui, _, _) = Open(fine);
        using var _ = ui;
        ui.Down(At(0.333), Y);
        Assert.Equal(Math.Round(fine.Value, 5), fine.Value);
        Assert.Equal(0.00033, fine.Value, 1e-12);
    }

    [Fact]
    public void Changing_the_bounds_or_the_step_moves_the_value_onto_them_and_reports_it()
    {
        var (ui, slider, changes) = Open(new Slider { Maximum = 100, Value = 50 });
        using var _ = ui;
        slider.Maximum = 40;
        Assert.Equal(40, slider.Value);
        slider.Step = 15;
        Assert.Equal(30, slider.Value);
        // A bound that leaves the value where it is reports nothing.
        slider.Minimum = -15;
        Assert.Equal(30, slider.Value);
        Assert.Equal([40.0, 30], changes);
        ui.Frames();
    }

    [Fact]
    public void A_press_on_the_track_jumps_there_and_drags_on_and_one_on_the_thumb_takes_it_where_pressed()
    {
        var (ui, slider, changes) = Open(new Slider { Maximum = 100, Step = 1, AccessibilityLabel = "Volume" });
        using var _ = ui;
        ui.Down(At(0.25), Y);
        Assert.Equal(25, slider.Value);
        Assert.True(slider.IsDragging);
        ui.Move(At(0.6), Y + 40, buttons: PointerButtons.Primary);
        Assert.Equal(60, slider.Value);
        // Past the ends, the value stays at them.
        ui.Move(At(1.5), Y, buttons: PointerButtons.Primary);
        Assert.Equal(100, slider.Value);
        ui.Move(-50, Y, buttons: PointerButtons.Primary);
        Assert.Equal(0, slider.Value);
        ui.Up(At(0.4) + 0.3f, 300);
        Assert.Equal(40, slider.Value);
        Assert.False(slider.IsDragging);
        Assert.Equal([25.0, 60, 100, 0, 40], changes);
        ui.Frames();

        // Pressed off its center, the thumb doesn't jump: it moves as far as the pointer does.
        ui.Down(At(0.4) + 6, Y);
        Assert.Equal(40, slider.Value);
        ui.Move(At(0.5) + 6, Y, buttons: PointerButtons.Primary);
        Assert.Equal(50, slider.Value);
        ui.Up(At(0.5) + 6, Y);
        Assert.True(slider.IsFocused);
        ui.Frames();
    }

    [Fact]
    public void A_drag_the_pointer_loses_puts_the_value_back()
    {
        var (ui, slider, changes) = Open(new Slider { Value = 0.5 });
        using var _ = ui;
        ui.Down(At(0.5), Y);
        ui.Move(At(0.9), Y, buttons: PointerButtons.Primary);
        Assert.Equal(0.9, slider.Value, 1e-6);
        ui.Pointer(PointerEventKind.Cancel, At(0.9), Y);
        Assert.Equal(0.5, slider.Value);
        Assert.False(slider.IsDragging);
        Assert.Equal(0.5, changes[^1]);
        ui.Frames();
    }

    [Fact]
    public void Values_from_the_pointer_keep_the_decimals_of_the_step()
    {
        var (ui, slider, _) = Open(new Slider { Minimum = 0.5, Maximum = 2.5, Step = 0.1 });
        using var __ = ui;
        for (var i = 0; i <= 20; i++)
        {
            ui.Down(At(i / 20.0), Y);
            ui.Up(At(i / 20.0), Y);
            Assert.Equal(Math.Round(0.5 + (i / 10.0), 1), slider.Value);
            Assert.Equal(slider.Value.ToString(CultureInfo.InvariantCulture).Length, Math.Round(slider.Value, 1).ToString(CultureInfo.InvariantCulture).Length);
        }
        ui.Frames();
    }

    [Fact]
    public void The_keys_step_page_and_go_to_the_ends_and_are_used_even_at_an_end()
    {
        var (ui, slider, _) = Open(new Slider { Minimum = 10, Maximum = 30, Step = 1, Value = 16, AccessibilityLabel = "Size" });
        using var __ = ui;
        ui.Press(Key.Tab);
        Assert.True(slider.IsFocused);
        ui.Press(Key.ArrowRight);
        ui.Press(Key.ArrowUp);
        Assert.Equal(18, slider.Value);
        ui.Press(Key.ArrowLeft);
        ui.Press(Key.ArrowDown);
        ui.Press(Key.ArrowDown);
        Assert.Equal(15, slider.Value);
        // A tenth of the range, in whole steps.
        Assert.Equal(2, slider.LargeChange);
        ui.Press(Key.PageUp);
        Assert.Equal(17, slider.Value);
        ui.Press(Key.PageDown);
        ui.Press(Key.PageDown);
        Assert.Equal(13, slider.Value);
        ui.Press(Key.End);
        Assert.Equal(30, slider.Value);
        // At the end the key is still the slider's, so a scrolling area around it doesn't take it.
        Assert.True(ui.Press(Key.ArrowRight));
        Assert.Equal(30, slider.Value);
        ui.Press(Key.Home);
        Assert.Equal(10, slider.Value);
        // With a modifier the key isn't the slider's.
        Assert.False(ui.Press(Key.ArrowRight, KeyModifiers.Shift));
        Assert.Equal(10, slider.Value);
        ui.Frames();

        // Without a step, the arrows move a hundredth of the range.
        var (other, continuous, _) = Open(new Slider { Maximum = 200 });
        using var ___ = other;
        other.Press(Key.Tab);
        other.Press(Key.ArrowRight);
        Assert.Equal(2, continuous.Value);
        Assert.Equal(20, continuous.LargeChange);
    }

    [Fact]
    public void A_disabled_slider_ignores_the_user_but_not_the_app()
    {
        var (ui, slider, changes) = Open();
        using var _ = ui;
        slider.IsEnabled = false;
        ui.Down(At(0.5), Y);
        ui.Up(At(0.5), Y);
        ui.Press(Key.Tab);
        ui.Press(Key.ArrowRight);
        Assert.Equal(0, slider.Value);
        Assert.Null(ui.Window.FocusedElement);
        slider.Value = 0.75;
        Assert.Equal([0.75], changes);
        ui.Frames();
    }

    [Fact]
    public void Assistive_technology_reads_a_slider_its_number_and_steps_it()
    {
        var slider = new Slider { Minimum = 10, Maximum = 30, Step = 1, Value = 16, AccessibilityLabel = "Text size" };
        var (ui, _, _) = Open(slider);
        using var __ = ui;
        var children = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(children);
        var node = Assert.Single(children);
        Assert.Equal(AccessibilityRole.Slider, node.Role);
        Assert.Equal("Text size", node.Label);
        Assert.Equal(16.ToString(CultureInfo.CurrentCulture), node.Value);
        Assert.Equal(new AccessibilityRange(16, 10, 30) { SmallChange = 1, LargeChange = 2 }, node.Range);
        Assert.Equal(AccessibilityActions.Increment | AccessibilityActions.Decrement | AccessibilityActions.SetValue | AccessibilityActions.Focus, node.Actions);

        // Stepping is the arrows' step; the harness checks every change below was told.
        Assert.True(node.Perform(AccessibilityActions.Increment));
        Assert.Equal(17, slider.Value);
        ui.Frames();
        Assert.True(node.Perform(AccessibilityActions.Decrement));
        Assert.True(node.Perform(AccessibilityActions.Decrement));
        Assert.Equal(new AccessibilityRange(15, 10, 30) { SmallChange = 1, LargeChange = 2 }, node.Range);
        ui.Frames();
        // The app moving it, or its bounds, is told too, and the actions stay the same at an end.
        slider.Value = 10;
        ui.Frames();
        Assert.Equal(AccessibilityActions.Increment | AccessibilityActions.Decrement | AccessibilityActions.SetValue | AccessibilityActions.Focus, node.Actions);
        slider.Maximum = 20;
        ui.Frames();
        Assert.Equal(new AccessibilityRange(10, 10, 20) { SmallChange = 1, LargeChange = 1 }, node.Range);
        slider.ValueText = v => $"{v} pt";
        ui.Frames();
        Assert.Equal("10 pt", node.Value);

        slider.IsEnabled = false;
        ui.Frames();
        Assert.False(node.Perform(AccessibilityActions.Increment));
        Assert.Equal(10, slider.Value);
    }

    [Fact]
    public void Assistive_technology_sets_a_slider_s_number_as_dragging_there_would()
    {
        var slider = new Slider { Minimum = 10, Maximum = 30, Step = 2, Value = 16, AccessibilityLabel = "Text size" };
        var (ui, _, _) = Open(slider);
        using var __ = ui;
        var children = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(children);
        var node = Assert.Single(children);
        var changes = new List<double>();
        slider.ValueChanged += changes.Add;

        // On a step and within the bounds, told to the app as the user's change; the harness checks it was told.
        Assert.True(node.SetValue(21.2));
        Assert.Equal(22, slider.Value);
        ui.Frames();
        Assert.True(node.SetValue(99));
        Assert.Equal(new AccessibilityRange(30, 10, 30) { SmallChange = 2, LargeChange = 2 }, node.Range);
        ui.Frames();
        Assert.Equal([22.0, 30.0], changes);

        // Not a number, a string, or while disabled: nothing.
        Assert.False(node.SetValue(double.NaN));
        Assert.False(node.SetValue(double.PositiveInfinity));
        Assert.False(node.SetValue("12"));
        slider.IsEnabled = false;
        ui.Frames();
        Assert.False(node.SetValue(12));
        Assert.Equal(30, slider.Value);
    }

    [Fact]
    public void Without_text_of_its_own_a_value_reads_to_a_hundredth_of_the_range()
    {
        var slider = new Slider { Value = 0.4237 };
        Assert.Equal(0.42.ToString(CultureInfo.CurrentCulture), slider.AccessibilityValue);
        slider.Maximum = 100;
        slider.Value = 37.4;
        Assert.Equal(37.ToString(CultureInfo.CurrentCulture), slider.AccessibilityValue);
        slider.Step = 0.25;
        slider.Value = 37.5;
        Assert.Equal(37.5.ToString(CultureInfo.CurrentCulture), slider.AccessibilityValue);
    }

    [Fact]
    public void The_control_function_binds_a_signal_both_ways_with_the_bounds_set_first()
    {
        var size = new Signal<double>(16);
        var maximum = new Signal<double>(30);
        var reported = new List<double>();
        Slider? slider = null;
        using var ui = new UIHarness(Window("Test", size: new Size(240, 60), content: () =>
            slider = Slider(size, minimum: 10, maximum: maximum, step: 1, valueText: v => $"{v} pt", onValueChanged: reported.Add,
                accessibilityLabel: "Text size", horizontalAlignment: Alignment.Stretch, verticalAlignment: Alignment.Start)));
        ui.Frames();
        // 16 is within 10 to 30: it is where the slider starts, and nothing goes back.
        Assert.Equal(16, slider!.Value);
        Assert.Equal(16, size.Value);
        Assert.Empty(reported);
        Assert.Equal("16 pt", slider.AccessibilityValue);

        // The user moves it: the signal follows.
        ui.Press(Key.Tab);
        ui.Press(Key.ArrowRight);
        Assert.Equal(17, size.Value);
        // The app moves the signal: the slider follows.
        size.Value = 12;
        Assert.Equal(12, slider.Value);
        // The bound moves under the value: the value moves onto it, and goes back to the signal.
        size.Value = 28;
        maximum.Value = 20;
        Assert.Equal(20, slider.Value);
        Assert.Equal(20, size.Value);
        Assert.Equal([17.0, 12, 28, 20], reported);
        ui.Frames();

        // A value given off the slider goes back as the one it holds, so the two agree from the start.
        var tooBig = new Signal<double>(40);
        Slider? clamped = null;
        using var other = new UIHarness(Window("Test", content: () => clamped = Slider(tooBig, minimum: 10, maximum: 30)));
        other.Frames();
        Assert.Equal(30, clamped!.Value);
        Assert.Equal(30, tooBig.Value);

        // A plain value is only where it starts.
        Slider? plain = null;
        using var third = new UIHarness(Window("Test", content: () => plain = Slider(0.25)));
        third.Frames();
        Assert.Equal(0.25, plain!.Value);
    }

    [Fact]
    public void Every_value_given_off_the_slider_goes_back_once_as_the_one_it_holds()
    {
        // A binding of a read and a write, which counts what goes back.
        var level = new Signal<double>(50);
        var written = new List<double>();
        Slider? slider = null;
        using var ui = new UIHarness(Window("Test", content: () =>
            slider = Slider(new Binding<double>(() => level.Value, v =>
            {
                written.Add(v);
                level.Value = v;
            }), maximum: 100, step: 1)));
        ui.Frames();
        Assert.Empty(written);

        // Off the slider, and moving it: what it holds goes back with its change.
        level.Value = 140;
        Assert.Equal(100, slider!.Value);
        Assert.Equal(100, level.Value);
        // Off the slider again, where it already is: nothing changes on it, and still what it holds goes back.
        level.Value = 99.6;
        Assert.Equal(100, slider.Value);
        Assert.Equal(100, level.Value);
        // Between its steps, from where it is.
        level.Value = 62.4;
        Assert.Equal(62, slider.Value);
        Assert.Equal(62, level.Value);
        level.Value = 61.8;
        Assert.Equal(62, level.Value);
        // On a step: it moves there, and holds the value given, so nothing goes back.
        level.Value = 30;
        Assert.Equal(30, slider.Value);
        // Each value given off the slider went back once: never twice, through both its change and the binding.
        Assert.Equal([100.0, 100, 62, 62], written);
        // The user's changes go back as they are made.
        ui.Press(Key.Tab);
        ui.Press(Key.ArrowRight);
        Assert.Equal([100.0, 100, 62, 62, 31], written);
        ui.Frames();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void A_value_given_with_the_bounds_that_take_it_is_kept_whichever_is_set_first(bool valueFirst, bool inHandler)
    {
        var level = new Signal<double>(100);
        var maximum = new Signal<double>(100);
        Slider? slider = null;
        Button? button = null;
        void Set()
        {
            if (valueFirst) level.Value = 150;
            maximum.Value = 200;
            if (!valueFirst) level.Value = 150;
        }
        using var ui = new UIHarness(Window("Test", content: () => StackPanel(content: () =>
        {
            slider = Slider(level, maximum: maximum, step: 1, accessibilityLabel: "Level");
            button = Button("Set", onClick: Set);
        })));
        ui.Frames();
        Assert.Equal(100, slider!.Value);

        if (inHandler)
        {
            var center = button!.Bounds.Center;
            ui.Click(center.X, center.Y);
        }
        else
        {
            Reactive.Reactive.Batch(Set);
        }
        Assert.Equal(150, slider.Value);
        Assert.Equal(150, level.Value);
        ui.Frames();
    }

    [Fact]
    public void A_slider_takes_the_width_it_is_given_or_a_default_without_a_limit()
    {
        var stretched = new Slider { AccessibilityLabel = "A" };
        var alone = new Slider { AccessibilityLabel = "B" };
        using var ui = new UIHarness(new StackPanel { stretched, new StackPanel(Orientation.Horizontal) { alone } }, new Size(300, 100));
        ui.Frames();
        Assert.Equal(new Size(300, Slider.DefaultHeight), stretched.Bounds.Size);
        Assert.Equal(new Size(Slider.DefaultWidth, Slider.DefaultHeight), alone.Bounds.Size);
    }

    [Fact]
    public void Sliders_show_their_value_hover_drag_focus_and_disabled_in_both_themes()
    {
        static Slider Make(double value, string label) => new() { Value = value, AccessibilityLabel = label, Width = 180 };
        var hovered = Make(0.5, "Hover");
        var dragged = Make(0.7, "Drag");
        var focused = Make(1, "Focus");
        var dark = new StackPanel { Make(0.3, "Dark"), new Slider { Value = 0.6, IsEnabled = false, AccessibilityLabel = "Dark disabled", Width = 180 } };
        dark.Theme = Theme.Dark;
        dark.Background = Theme.Dark.Background;
        dark.Spacing = 8;
        dark.Padding = 8;
        var stack = new StackPanel
        {
            Make(0, "Empty"),
            Make(0.25, "Quarter"),
            hovered,
            dragged,
            focused,
            new Slider { Value = 0.4, IsEnabled = false, AccessibilityLabel = "Disabled", Width = 180 },
            dark,
        };
        stack.Spacing = 8;
        stack.Padding = 12;
        stack.HorizontalAlignment = Alignment.Start;
        stack.VerticalAlignment = Alignment.Start;
        using var ui = new UIHarness(stack, new Size(220, 300));
        ui.Frames();

        var d = dragged.BoundsInWindow;
        // The press focuses the dragged slider; Tab moves on to the next.
        ui.Down(d.X + 9 + (0.7f * 162), d.Y + 11);
        ui.Press(Key.Tab);
        Assert.True(focused.IsFocusVisible);
        var h = hovered.BoundsInWindow;
        ui.Move(h.X + 9 + (0.5f * 162), h.Y + 11, id: 2, type: PointerType.Pen);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "sliders");
    }

    [Fact]
    public void Dragging_a_slider_allocates_nothing()
    {
        var (ui, _, _) = Open(new Slider { Maximum = 100, Step = 1 }, checkFrames: false);
        using var __ = ui;
        void Drag()
        {
            ui.Down(At(0.1), Y);
            for (var i = 2; i <= 9; i++)
            {
                ui.Move(At(i / 10.0), Y, buttons: PointerButtons.Primary);
                ui.Frames();
            }
            ui.Up(At(0.9), Y);
            ui.Frames();
        }
        for (var i = 0; i < 40; i++) Drag();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Drag));
    }
}
