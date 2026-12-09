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
}
