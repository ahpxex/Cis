using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>How a check box is ticked and cleared, how it reads to assistive technology, and how it shows.</summary>
public class CheckBoxTests
{
    private static (UIHarness Ui, CheckBox Box, List<bool> Changes) Open(CheckBox? box = null)
    {
        box ??= new CheckBox("Done");
        var changes = new List<bool>();
        box.CheckedChanged += changes.Add;
        box.HorizontalAlignment = Alignment.Start;
        box.VerticalAlignment = Alignment.Start;
        box.Margin = new Thickness(10);
        var ui = new UIHarness(new Box(box) { Background = Colors.White });
        ui.Frames();
        return (ui, box, changes);
    }

    [Fact]
    public void A_click_on_the_box_or_its_text_switches_it()
    {
        var (ui, box, changes) = Open();
        using var _ = ui;
        Assert.False(box.IsChecked);
        // The box, then the text after it.
        ui.Click(15, 15);
        Assert.True(box.IsChecked);
        var b = box.BoundsInWindow;
        ui.Click(b.Right - 3, b.Y + b.Height / 2);
        Assert.False(box.IsChecked);
        Assert.Equal([true, false], changes);

        // Released elsewhere: nothing changes.
        ui.Down(15, 15);
        ui.Up(200, 150);
        Assert.False(box.IsChecked);
        Assert.Equal(2, changes.Count);
    }

    [Fact]
    public void A_focused_check_box_switches_on_Space_released_and_on_Enter()
    {
        var (ui, box, changes) = Open();
        using var _ = ui;
        ui.Press(Key.Tab);
        Assert.True(box.IsFocused);
        var space = new KeyEvent(KeyEventKind.Down, Key.Space, Key.Space, KeyModifiers.None, false, TimeSpan.Zero);
        ui.View.SendKey(space);
        Assert.False(box.IsChecked);
        ui.View.SendKey(space with { Kind = KeyEventKind.Up });
        Assert.True(box.IsChecked);
        ui.Press(Key.Enter);
        Assert.False(box.IsChecked);
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void A_disabled_check_box_ignores_the_user_but_not_the_app()
    {
        var (ui, box, changes) = Open();
        using var _ = ui;
        box.IsEnabled = false;
        ui.Click(15, 15);
        ui.Press(Key.Tab);
        ui.Press(Key.Enter);
        Assert.False(box.IsChecked);
        Assert.Null(ui.Window.FocusedElement);

        // The app still sets it; the change is told and drawn.
        box.IsChecked = true;
        Assert.Equal([true], changes);
        Assert.Equal(1, ui.Frames());
        // Setting what it is already changes nothing.
        box.IsChecked = true;
        Assert.Equal([true], changes);
        Assert.Equal(0, ui.Frames());
    }

    [Fact]
    public void Clicks_raise_Click_after_the_box_has_switched()
    {
        var (ui, box, _) = Open();
        using var __ = ui;
        var seen = new List<bool>();
        box.Click += () => seen.Add(box.IsChecked);
        ui.Click(15, 15);
        ui.Click(15, 15);
        Assert.Equal([true, false], seen);
    }

    [Fact]
    public void The_box_sits_before_its_content_and_alone_is_just_the_box()
    {
        var (ui, box, _) = Open();
        using var __ = ui;
        var label = (Label)box.Content!;
        Assert.Equal(CheckBox.BoxSize + CheckBox.Gap, label.BoundsInWindow.X - box.BoundsInWindow.X);
        Assert.True(box.Bounds.Height >= CheckBox.BoxSize);

        var (alone, bare, _) = Open(new CheckBox { AccessibilityLabel = "Select all" });
        using var ___ = alone;
        Assert.Equal(new Size(CheckBox.BoxSize, CheckBox.BoxSize), bare.Bounds.Size);
    }

    [Fact]
    public void Assistive_technology_reads_a_check_box_its_state_and_presses_it()
    {
        var box = new CheckBox("Send a copy");
        var ui = new UIHarness(new StackPanel { box, new Label("After") });
        using var _ = ui;
        ui.Frames();
        var tree = ui.View.Accessibility!;
        var children = new List<IAccessibilityNode>();
        tree.GetChildren(children);
        var node = children[0];
        Assert.Equal(AccessibilityRole.CheckBox, node.Role);
        Assert.Equal("Send a copy", node.Label);
        // A leaf: its text is its label, not a child.
        var inside = new List<IAccessibilityNode>();
        node.GetChildren(inside);
        Assert.Empty(inside);
        Assert.Equal(AccessibilityStates.Focusable, node.States);
        Assert.Equal(AccessibilityActions.Press | AccessibilityActions.Focus, node.Actions);

        // Pressing switches it; the harness checks the new state was told.
        Assert.True(node.Perform(AccessibilityActions.Press));
        Assert.True(box.IsChecked);
        ui.Frames();
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Checked, node.States);
        // So is a change by the app.
        box.IsChecked = false;
        ui.Frames();
        Assert.Equal(AccessibilityStates.Focusable, node.States);

        box.IsEnabled = false;
        ui.Frames();
        Assert.False(node.Perform(AccessibilityActions.Press));
        Assert.False(box.IsChecked);
    }

    [Fact]
    public void The_control_function_binds_a_signal_both_ways_and_reports_changes()
    {
        var done = new Signal<bool>(false);
        var text = new Signal<string>("Milk");
        var reported = new List<bool>();
        CheckBox? box = null;
        using var ui = new UIHarness(Window("Test", size: new Size(200, 100), content: () =>
            box = CheckBox(done, text: text, onCheckedChanged: reported.Add, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start)));
        ui.Frames();
        Assert.False(box!.IsChecked);
        Assert.Equal("Milk", ((Label)box.Content!).Text);

        // The user ticks it: the signal follows.
        ui.Click(5, 5);
        Assert.True(done.Value);
        Assert.Equal([true], reported);
        // The app clears the signal: the box follows, and reports it.
        done.Value = false;
        Assert.False(box.IsChecked);
        Assert.Equal([true, false], reported);
        text.Value = "Eggs";
        Assert.Equal("Eggs", ((Label)box.Content!).Text);
        ui.Frames();

        // A plain value sets where it starts and nothing more.
        CheckBox? fixedStart = null;
        using var other = new UIHarness(Window("Test", content: () => fixedStart = CheckBox(true)));
        other.Frames();
        Assert.True(fixedStart!.IsChecked);
        Assert.Null(fixedStart.Content);
    }

    [Fact]
    public void A_row_its_check_box_removes_goes_with_it()
    {
        var items = new Signal<IReadOnlyList<string>>(["a", "b", "c"]);
        StackPanel? rows = null;
        using var ui = new UIHarness(Window("Test", size: new Size(200, 200), content: () =>
            rows = StackPanel(horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start, content: () =>
                For(() => items.Value, item =>
                    CheckBox(false, text: item, onCheckedChanged: _ => items.Value = [.. items.Peek().Where(i => i != item)])))));
        ui.Frames();
        Assert.Equal(3, rows!.ChildCount);
        var second = (CheckBox)rows.GetChild(1);
        var b = second.BoundsInWindow;
        ui.Click(b.X + 5, b.Y + 5);
        Assert.Equal(["a", "c"], items.Value);
        Assert.Equal(["a", "c"], Enumerable.Range(0, rows.ChildCount).Select(i => ((Label)((CheckBox)rows.GetChild(i)).Content!).Text));
        ui.Frames();
        // Keyboard too: the focused box goes, and focus with it.
        ui.Press(Key.Tab);
        var first = (CheckBox)ui.Window.FocusedElement!;
        ui.Press(Key.Enter);
        Assert.Equal(["c"], items.Value);
        Assert.False(first.IsFocused);
        ui.Frames();
    }

    [Fact]
    public void Check_boxes_show_clear_ticked_hover_press_focus_and_disabled()
    {
        var hovered = new CheckBox("Hover");
        var pressed = new CheckBox("Pressed") { IsChecked = true };
        var focused = new CheckBox("Focus");
        var stack = new StackPanel
        {
            new CheckBox("Clear"),
            new CheckBox("Ticked") { IsChecked = true },
            hovered,
            pressed,
            focused,
            new CheckBox("Disabled") { IsEnabled = false },
            new CheckBox("Disabled ticked") { IsEnabled = false, IsChecked = true },
            new CheckBox { AccessibilityLabel = "Alone", IsChecked = true },
        };
        stack.Spacing = 8;
        stack.Padding = 12;
        stack.HorizontalAlignment = Alignment.Start;
        stack.VerticalAlignment = Alignment.Start;
        using var ui = new UIHarness(stack, new Size(160, 240));
        ui.Frames();

        var p = pressed.BoundsInWindow;
        ui.Down(p.X + 5, p.Y + 5);
        ui.Press(Key.Tab);
        Assert.True(focused.IsFocusVisible);
        var h = hovered.BoundsInWindow;
        ui.Move(h.X + 5, h.Y + 5, id: 2, type: PointerType.Pen);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "check-boxes");
    }

    /// <summary>The round style a list of things to do uses, in every state, in a tinted theme as a list's color.</summary>
    [Fact]
    public void Round_check_boxes_show_a_ring_and_a_dot_in_every_state()
    {
        static CheckBox Round(string text, bool ticked = false) => new(text) { Style = CheckBoxStyle.Round, IsChecked = ticked };
        var hovered = Round("Hover");
        var pressed = Round("Pressed");
        var focused = Round("Focus", ticked: true);
        var stack = new StackPanel
        {
            Round("Clear"),
            Round("Ticked", ticked: true),
            hovered,
            pressed,
            focused,
            new CheckBox("Disabled ticked") { Style = CheckBoxStyle.Round, IsChecked = true, IsEnabled = false },
            new CheckBox("Orange list") { Style = CheckBoxStyle.Round, IsChecked = true, Theme = Theme.Light with { Accent = Color.FromRgb(255, 149, 0) } },
        };
        stack.Spacing = 8;
        stack.Padding = 12;
        stack.HorizontalAlignment = Alignment.Start;
        stack.VerticalAlignment = Alignment.Start;
        using var ui = new UIHarness(stack, new Size(160, 240));
        ui.Frames();
        Assert.Equal(CheckBox.RoundSize, hovered.Bounds.Height);

        var p = pressed.BoundsInWindow;
        ui.Down(p.X + 5, p.Y + 5);
        focused.Focus();
        ui.Press(Key.Tab);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.True(focused.IsFocusVisible);
        var h = hovered.BoundsInWindow;
        ui.Move(h.X + 5, h.Y + 5, id: 2, type: PointerType.Pen);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "round-check-boxes");
    }

    /// <summary>A switch puts its words first and itself at the end, so one stretched across a row reads as a setting.</summary>
    [Fact]
    public void A_switch_sits_at_the_end_of_its_row_after_its_text_and_either_switches_it()
    {
        var box = new CheckBox("Wi-Fi") { Style = CheckBoxStyle.Switch, Width = 170 };
        var (ui, _, changes) = Open(box);
        using var _ = ui;
        var b = box.BoundsInWindow;
        var label = (Label)box.Content!;
        Assert.Equal(b.X, label.BoundsInWindow.X);
        Assert.True(label.BoundsInWindow.Right <= b.Right - CheckBox.SwitchWidth - CheckBox.Gap);
        Assert.Equal(CheckBox.SwitchHeight, b.Height);

        // The switch at the end, then the words at the start.
        ui.Click(b.Right - 8, b.Y + b.Height / 2);
        Assert.True(box.IsChecked);
        ui.Settle(ui.Platform.Options.RefreshInterval.TotalMilliseconds);
        ui.Click(b.X + 4, b.Y + b.Height / 2);
        Assert.False(box.IsChecked);
        ui.Settle(ui.Platform.Options.RefreshInterval.TotalMilliseconds);
        Assert.Equal([true, false], changes);

        var (alone, bare, _) = Open(new CheckBox { Style = CheckBoxStyle.Switch, AccessibilityLabel = "Bluetooth" });
        using var __ = alone;
        Assert.Equal(new Size(CheckBox.SwitchWidth, CheckBox.SwitchHeight), bare.Bounds.Size);
    }

    /// <summary>
    /// The knob slides over <see cref="CheckBox.SwitchTime"/> and then the window rests; switched before the window
    /// shows it, or set by the app while it isn't in a window, it is at its end at once.
    /// </summary>
    [Fact]
    public void A_switchs_knob_slides_to_the_other_end_and_then_the_window_rests()
    {
        var box = new CheckBox("Wi-Fi") { Style = CheckBoxStyle.Switch, IsChecked = true };
        var (ui, _, _) = Open(box);
        using var _ = ui;
        Assert.Equal(0, ui.Frames());

        box.IsChecked = false;
        var interval = ui.Platform.Options.RefreshInterval;
        var frames = 0;
        while (ui.Platform.RenderFrames() > 0)
        {
            frames++;
            ui.Platform.AdvanceTime(interval);
        }
        var expected = (int)Math.Round(CheckBox.SwitchTime / interval);
        Assert.InRange(frames, expected - 1, expected + 1);
        Assert.Equal(0, ui.Frames());

        // Out of the window and back: no knob moving while it was away.
        var parent = (Box)box.Parent!;
        parent.Remove(box);
        box.IsChecked = true;
        parent.Add(box);
        Assert.Equal(1, ui.Frames());
    }

    [Fact]
    public void Assistive_technology_reads_a_switch_as_one_and_a_change_of_style_as_another_node()
    {
        var box = new CheckBox("Wi-Fi") { Style = CheckBoxStyle.Switch };
        using var ui = new UIHarness(new StackPanel { box, new Label("After") });
        ui.Frames();
        var tree = ui.View.Accessibility!;
        var children = new List<IAccessibilityNode>();
        tree.GetChildren(children);
        var node = children[0];
        Assert.Equal((AccessibilityRole.Switch, "Wi-Fi"), (node.Role, node.Label));
        Assert.True(node.Perform(AccessibilityActions.Press));
        ui.Settle(ui.Platform.Options.RefreshInterval.TotalMilliseconds);
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Checked, node.States);

        // Drawn as a box, it reads as a check box: a node of another kind, so another node.
        box.Style = CheckBoxStyle.Standard;
        ui.Frames();
        Assert.False(node.IsAlive);
        children.Clear();
        tree.GetChildren(children);
        Assert.Equal((AccessibilityRole.CheckBox, AccessibilityStates.Focusable | AccessibilityStates.Checked), (children[0].Role, children[0].States));
    }

    [Fact]
    public void Switches_show_off_on_hover_press_focus_and_disabled_in_both_themes()
    {
        static CheckBox Switch(string text, bool on = false) => new(text) { Style = CheckBoxStyle.Switch, IsChecked = on };
        StackPanel Column(Theme theme, out CheckBox hovered, out CheckBox pressed, out CheckBox focused)
        {
            hovered = Switch("Hover");
            pressed = Switch("Pressed", on: true);
            focused = Switch("Focus");
            var column = new StackPanel
            {
                Switch("Off"),
                Switch("On", on: true),
                hovered,
                pressed,
                focused,
                new CheckBox("Disabled") { Style = CheckBoxStyle.Switch, IsEnabled = false },
                new CheckBox("Disabled on") { Style = CheckBoxStyle.Switch, IsChecked = true, IsEnabled = false },
            };
            column.Spacing = 8;
            column.Padding = 12;
            column.Width = 170;
            column.Theme = theme;
            column.Background = theme.Background;
            return column;
        }
        var light = Column(Theme.Light, out var hovered, out var pressed, out var focused);
        var dark = Column(Theme.Dark, out _, out var darkPressed, out _);
        var row = new StackPanel { light, dark };
        row.Orientation = Orientation.Horizontal;
        row.HorizontalAlignment = Alignment.Start;
        row.VerticalAlignment = Alignment.Start;
        using var ui = new UIHarness(row, new Size(340, 230));
        ui.Frames();

        var p = pressed.BoundsInWindow;
        ui.Down(p.Right - 8, p.Y + 8);
        var d = darkPressed.BoundsInWindow;
        ui.Down(d.Right - 8, d.Y + 8, id: 3, type: PointerType.Touch);
        focused.Focus();
        ui.Press(Key.Tab);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.True(focused.IsFocusVisible);
        var h = hovered.BoundsInWindow;
        ui.Move(h.Right - 8, h.Y + 8, id: 2, type: PointerType.Pen);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "switches");
    }
}
