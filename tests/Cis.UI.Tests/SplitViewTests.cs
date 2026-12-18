using System.Globalization;
using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>How a split view shares its room between its panes, how the pointer and the keys move its divider, and how it reads to assistive technology.</summary>
public class SplitViewTests
{
    private const float Y = 100;

    private static (UIHarness Ui, SplitView View, TestBox First, TestBox Second, List<float> Changes) Open(
        SplitView? view = null, Size? size = null, bool checkFrames = true)
    {
        view ??= new SplitView { AccessibilityLabel = "Sidebar" };
        var first = new TestBox(fill: Colors.White);
        var second = new TestBox(fill: Colors.White);
        view.First = first;
        view.Second = second;
        var changes = new List<float>();
        view.PositionChanged += changes.Add;
        var ui = new UIHarness(view, size ?? new Size(400, 200), checkFrames: checkFrames);
        ui.Frames();
        return (ui, view, first, second, changes);
    }

    /// <summary>Where the divider's line is, across: the middle of the band that takes the pointer.</summary>
    private static float Line(SplitView view) => view.EffectivePosition + (SplitView.DividerThickness / 2);

    [Fact]
    public void The_panes_share_the_room_at_the_position_in_half_without_one()
    {
        var (ui, view, first, second, _) = Open();
        using var _ = ui;
        Assert.True(float.IsNaN(view.Position));
        Assert.Equal(200, view.EffectivePosition);
        Assert.Equal(new Rect(0, 0, 200, 200), first.Bounds);
        Assert.Equal(new Rect(201, 0, 199, 200), second.Bounds);

        view.Position = 120;
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 120, 200), first.Bounds);
        Assert.Equal(new Rect(121, 0, 279, 200), second.Bounds);

        // One above the other.
        view.Orientation = Orientation.Vertical;
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 400, 120), first.Bounds);
        Assert.Equal(new Rect(0, 121, 400, 79), second.Bounds);

        Assert.Throws<ArgumentOutOfRangeException>(() => view.Position = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => view.Position = float.PositiveInfinity);
        Assert.Throws<ArgumentOutOfRangeException>(() => view.MinFirst = float.NaN);
    }

    [Fact]
    public void Laid_out_the_position_keeps_within_the_least_lengths_without_changing()
    {
        var (ui, view, first, second, changes) = Open(new SplitView { Position = 380, MinFirst = 100, MinSecond = 100 });
        using var _ = ui;
        // 400 wide: room for the second's least past the divider.
        Assert.Equal(299, view.EffectivePosition);
        Assert.Equal(380, view.Position);
        Assert.Equal(new Rect(300, 0, 100, 200), second.Bounds);

        // Wider again, the divider goes back where it was set.
        ui.View.Resize(new Size(600, 200));
        ui.Frames();
        Assert.Equal(380, view.EffectivePosition);
        Assert.Equal(new Rect(0, 0, 380, 200), first.Bounds);

        // Too narrow for both, the first pane's least wins.
        ui.View.Resize(new Size(150, 200));
        ui.Frames();
        Assert.Equal(100, view.EffectivePosition);
        Assert.Equal(new Rect(101, 0, 49, 200), second.Bounds);

        // Shorter than the first pane's least, the divider stops at the end: the panes stay within the split view (the
        // harness audits the layout every frame), the first showing its start.
        ui.View.Resize(new Size(50, 200));
        ui.Frames();
        Assert.Equal(49, view.EffectivePosition);
        Assert.Equal(new Rect(0, 0, 49, 200), first.Bounds);
        Assert.Equal(new Rect(50, 0, 0, 200), second.Bounds);
        Assert.Equal(new AccessibilityRange(49, 49, 49) { SmallChange = SplitView.KeyStep }, view.GetChild(view.ChildCount - 1).AccessibilityRange);
        Assert.Equal(380, view.Position);
        Assert.Empty(changes);
        // The band that takes the pointer stays within the split view at its ends, the line still where the divider is.
        var divider = view.GetChild(view.ChildCount - 1);
        Assert.Equal(new Rect(41, 0, SplitView.GripWidth, 200), divider.Bounds);
        view.MinFirst = 0;
        view.Position = 0;
        ui.Frames();
        Assert.Equal(new Rect(0, 0, SplitView.GripWidth, 200), divider.Bounds);
        Assert.Equal(new Rect(1, 0, 49, 200), second.Bounds);
    }

    [Fact]
    public void A_missing_pane_leaves_its_room_empty_and_a_disposed_one_leaves_its_slot()
    {
        var view = new SplitView { Position = 50 };
        var second = new TestBox(fill: Colors.White);
        view.Second = second;
        using var ui = new UIHarness(view, new Size(200, 100));
        ui.Frames();
        Assert.Null(view.First);
        Assert.Equal(new Rect(51, 0, 149, 100), second.Bounds);

        second.Dispose();
        Assert.Null(view.Second);
        ui.Frames();

        // Another pane replaces the one before, which is out of the tree, not disposed.
        var a = new TestBox();
        var b = new TestBox();
        view.First = a;
        view.First = b;
        Assert.Null(a.Parent);
        Assert.False(a.IsDisposed);
        Assert.Same(view, b.Parent);
        ui.Frames();
    }

    [Fact]
    public void With_unlimited_room_each_pane_takes_its_own_length()
    {
        var view = new SplitView { First = new TestBox(120, 40), Second = new TestBox(80, 60) };
        var scroll = new ScrollView(view) { HorizontalScroll = true, VerticalScroll = false };
        using var ui = new UIHarness(scroll, new Size(300, 100));
        ui.Frames();
        Assert.Equal(new Size(120 + SplitView.DividerThickness + 80, 60), view.DesiredSize);
    }

    [Fact]
    public void Dragging_the_divider_moves_it_from_where_it_was_taken_within_the_bounds_and_keeps_the_keyboard_where_it_was()
    {
        var (ui, view, _, _, changes) = Open(new SplitView { Position = 150, MinFirst = 60, MinSecond = 80 });
        using var _ = ui;
        var field = new TextBox();
        view.First = field;
        ui.Frames();
        ui.Click(20, 20);
        Assert.True(field.IsFocused);

        // Taken 3 units right of its line, it stays 3 units left of the pointer.
        ui.Move(Line(view) + 3, Y);
        Assert.Equal(PointerCursor.ResizeLeftRight, ui.View.Cursor);
        ui.Down(Line(view) + 3, Y);
        Assert.True(view.IsDragging);
        ui.Move(253.5f, Y + 50, buttons: PointerButtons.Primary);
        Assert.Equal(250, view.Position);
        // The pointer keeps its shape through the drag, off the divider.
        Assert.Equal(PointerCursor.ResizeLeftRight, ui.View.Cursor);
        // Past the ends, it stops at the least lengths.
        ui.Move(10, Y, buttons: PointerButtons.Primary);
        Assert.Equal(60, view.Position);
        ui.Move(399, Y, buttons: PointerButtons.Primary);
        Assert.Equal(319, view.Position);
        ui.Up(203.5f, Y);
        Assert.Equal(200, view.Position);
        Assert.False(view.IsDragging);
        Assert.Equal([250f, 60, 319, 200], changes);
        // The keyboard stayed in the field.
        Assert.True(field.IsFocused);
        ui.Frames();

        // Over a pane, its own shape.
        ui.Move(20, 20);
        Assert.Equal(PointerCursor.Text, ui.View.Cursor);

        // Vertical, the up-down arrows.
        view.Orientation = Orientation.Vertical;
        ui.Frames();
        ui.Move(200, Line(view));
        Assert.Equal(PointerCursor.ResizeUpDown, ui.View.Cursor);
        ui.Frames();
    }

    [Fact]
    public void A_drag_the_pointer_loses_puts_the_divider_back()
    {
        var (ui, view, _, _, changes) = Open(new SplitView { Position = 150 });
        using var _ = ui;
        ui.Down(Line(view), Y);
        ui.Move(300, Y, buttons: PointerButtons.Primary);
        Assert.Equal(300, view.Position);
        ui.Pointer(PointerEventKind.Cancel, 300, Y);
        Assert.Equal(150, view.Position);
        Assert.False(view.IsDragging);
        Assert.Equal(150, changes[^1]);
        ui.Frames();
    }

    [Fact]
    public void A_drag_is_told_as_it_starts_and_ends_with_its_steps_between_however_it_ends()
    {
        var (ui, view, _, _, _) = Open(new SplitView { Position = 150 });
        using var _ = ui;
        var told = new List<string>();
        view.DraggingChanged += dragging => told.Add(dragging ? "start" : "end");
        view.PositionChanged += position => told.Add(position.ToString(CultureInfo.InvariantCulture));

        // Let go: the last move, then the end.
        ui.Down(Line(view), Y);
        ui.Move(200, Y, buttons: PointerButtons.Primary);
        ui.Up(250, Y);
        Assert.Equal(["start", "200", "250", "end"], told);
        ui.Frames();

        // Taken by the system: the divider back where it was, then the end.
        told.Clear();
        ui.Down(Line(view), Y);
        ui.Move(300, Y, buttons: PointerButtons.Primary);
        ui.Pointer(PointerEventKind.Cancel, 300, Y);
        Assert.Equal(["start", "300", "250", "end"], told);
        ui.Frames();

        // Cut short by the split view leaving the window: the window cancels the pointer it captured, which puts the
        // divider back, then the end.
        told.Clear();
        ui.Down(Line(view), Y);
        ui.Move(100, Y, buttons: PointerButtons.Primary);
        ui.Window.Content = null;
        Assert.Equal(["start", "100", "250", "end"], told);
        Assert.False(view.IsDragging);

        // The keys and the app move it without a drag.
        told.Clear();
        view.Position = 120;
        Assert.Equal(["120"], told);
    }

    [Fact]
    public void With_the_second_pane_fixed_the_position_is_its_length_which_it_keeps_as_the_split_view_resizes()
    {
        var (ui, view, first, second, changes) = Open(new SplitView { Orientation = Orientation.Vertical, FixedPane = SplitPane.Second, Position = 60, MinFirst = 50 },
            new Size(300, 200));
        using var _ = ui;
        Assert.Equal(139, view.EffectivePosition);
        Assert.Equal(60, second.Bounds.Height);
        Assert.Equal(139, first.Bounds.Height);

        // Taller, the first pane takes the room; the second keeps its length, and the position doesn't change.
        ui.View.Resize(new Size(300, 400));
        ui.Frames();
        Assert.Equal(60, second.Bounds.Height);
        Assert.Equal(339, first.Bounds.Height);
        Assert.Empty(changes);

        // The keys and the user move the divider as ever; the position follows as the second pane's length.
        ui.Press(Key.Tab);
        ui.Press(Key.ArrowDown);
        Assert.Equal(50, view.Position);
        Assert.Equal(349, view.EffectivePosition);
        ui.Press(Key.End);
        Assert.Equal(0, view.Position);
        ui.Press(Key.Home);
        Assert.Equal(349, view.Position);
        Assert.Equal(50, view.EffectivePosition);

        // Kept within the least lengths when the split view is short, and back where it was when it is tall again.
        view.Position = 100;
        ui.Frames();
        ui.View.Resize(new Size(300, 120));
        ui.Frames();
        Assert.Equal(50, view.EffectivePosition);
        ui.View.Resize(new Size(300, 400));
        ui.Frames();
        Assert.Equal(100, second.Bounds.Height);
        Assert.Equal(100, view.Position);
    }

    [Fact]
    public void The_keys_step_the_divider_and_take_it_to_its_ends()
    {
        var (ui, view, _, _, _) = Open(new SplitView { Position = 150, MinFirst = 60, MinSecond = 80 });
        using var _ = ui;
        ui.Press(Key.Tab);
        var divider = Assert.IsType<SplitViewDivider>(ui.Window.FocusedElement);
        Assert.True(divider.IsFocusVisible);
        ui.Press(Key.ArrowRight);
        Assert.Equal(160, view.Position);
        ui.Press(Key.ArrowLeft);
        ui.Press(Key.ArrowLeft);
        Assert.Equal(140, view.Position);
        ui.Press(Key.End);
        Assert.Equal(319, view.Position);
        Assert.True(ui.Press(Key.ArrowRight));
        Assert.Equal(319, view.Position);
        ui.Press(Key.Home);
        Assert.Equal(60, view.Position);
        // With a modifier the key isn't the divider's.
        Assert.False(ui.Press(Key.ArrowRight, KeyModifiers.Shift));
        Assert.Equal(60, view.Position);
        // From half, the first step starts where the divider shows.
        view.Position = float.NaN;
        ui.Frames();
        ui.Press(Key.ArrowDown);
        Assert.Equal(210, view.Position);
        ui.Frames();
    }

    [Fact]
    public void A_disabled_split_view_ignores_the_user_but_not_the_app()
    {
        var (ui, view, _, _, changes) = Open(new SplitView { Position = 150 });
        using var _ = ui;
        view.IsEnabled = false;
        ui.Move(Line(view), Y);
        Assert.Equal(PointerCursor.Arrow, ui.View.Cursor);
        ui.Down(Line(view), Y);
        ui.Move(300, Y, buttons: PointerButtons.Primary);
        ui.Up(300, Y);
        ui.Press(Key.Tab);
        Assert.Null(ui.Window.FocusedElement);
        Assert.Equal(150, view.Position);
        view.Position = 90;
        Assert.Equal([90f], changes);
        ui.Frames();
    }

    [Fact]
    public void Assistive_technology_reads_the_divider_as_a_splitter_with_its_position_and_moves_it()
    {
        var (ui, view, _, _, _) = Open(new SplitView { Position = 150, MinFirst = 60, MinSecond = 80, AccessibilityLabel = "Sidebar" });
        using var _ = ui;
        var children = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(children);
        var node = Assert.Single(children);
        Assert.Equal(AccessibilityRole.Splitter, node.Role);
        Assert.Equal("Sidebar", node.Label);
        Assert.Equal(150.ToString(CultureInfo.CurrentCulture), node.Value);
        Assert.Equal(new AccessibilityRange(150, 60, 319) { SmallChange = SplitView.KeyStep }, node.Range);
        Assert.Equal(AccessibilityActions.Increment | AccessibilityActions.Decrement | AccessibilityActions.SetValue | AccessibilityActions.Focus, node.Actions);

        // The harness checks each change below was told.
        Assert.True(node.Perform(AccessibilityActions.Increment));
        Assert.Equal(160, view.Position);
        ui.Frames();
        Assert.True(node.Perform(AccessibilityActions.Decrement));
        Assert.Equal(new AccessibilityRange(150, 60, 319) { SmallChange = SplitView.KeyStep }, node.Range);
        ui.Frames();
        // The room changing moves the greatest; the label changing is read out.
        ui.View.Resize(new Size(500, 200));
        ui.Frames();
        Assert.Equal(new AccessibilityRange(150, 60, 419) { SmallChange = SplitView.KeyStep }, node.Range);
        view.AccessibilityLabel = "Inspector";
        ui.Frames();
        Assert.Equal("Inspector", node.Label);
        view.MinFirst = 200;
        ui.Frames();
        Assert.Equal(new AccessibilityRange(200, 200, 419) { SmallChange = SplitView.KeyStep }, node.Range);

        // Set, the first pane takes the length asked within its bounds, as dragging the divider there does.
        Assert.True(node.SetValue(260.4));
        Assert.Equal(260, view.Position);
        ui.Frames();
        Assert.True(node.SetValue(1000));
        Assert.Equal(new AccessibilityRange(419, 200, 419) { SmallChange = SplitView.KeyStep }, node.Range);
        ui.Frames();
        Assert.False(node.SetValue(double.NaN));
    }

    [Fact]
    public void The_control_function_builds_the_panes_and_binds_the_position_both_ways()
    {
        var position = new Signal<float>(140);
        var reported = new List<float>();
        SplitView? view = null;
        Label? left = null;
        using var ui = new UIHarness(Window("Test", size: new Size(400, 200), content: () =>
            view = SplitView(position: position, minFirst: 100, minSecond: 100, onPositionChanged: reported.Add, accessibilityLabel: "Sidebar",
                first: () => left = Label("Left"),
                second: () => Label("Right"))));
        ui.Frames();
        Assert.Same(left, view!.First);
        Assert.Equal("Right", Assert.IsType<Label>(view.Second).Text);
        Assert.Equal(140, view.Position);
        Assert.Empty(reported);

        // The user moves it: the signal follows.
        ui.Press(Key.Tab);
        ui.Press(Key.ArrowRight);
        Assert.Equal(150, position.Value);
        // The app moves the signal: the divider follows.
        position.Value = 220;
        Assert.Equal(220, view.Position);
        Assert.Equal([150f, 220], reported);
        ui.Frames();
        Assert.Equal(220, left!.Bounds.Width);

        // A pane is one element.
        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            using var other = new UIHarness(Window("Test", content: () => SplitView(first: () =>
            {
                Label("A");
                Label("B");
            })));
        });
        Assert.Contains("A split view's first pane", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_split_view_shows_its_divider_dragged_focused_and_in_both_themes()
    {
        static SplitView Make(Theme theme, float position)
        {
            var view = new SplitView
            {
                Position = position,
                First = new Box { Background = theme.Background },
                Second = new Box { Background = theme.Background },
                Theme = theme,
                Height = 60,
                AccessibilityLabel = "Split",
            };
            return view;
        }
        var plain = Make(Theme.Light, 40);
        var dragged = Make(Theme.Light, 90);
        var focused = Make(Theme.Light, 140);
        var dark = Make(Theme.Dark, 70);
        var stack = new StackPanel { plain, dragged, focused, dark };
        stack.Spacing = 8;
        stack.Padding = 8;
        stack.Background = Colors.White;
        using var ui = new UIHarness(stack, new Size(200, 288));
        ui.Frames();
        var d = dragged.BoundsInWindow;
        ui.Down(d.X + Line(dragged), d.Y + 30);
        // Tab from the dragged divider (which a press doesn't focus) goes to the first: on to the third with two more.
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        Assert.True(focused.GetChild(focused.ChildCount - 1).IsFocusVisible);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "split-views");
    }

    [Fact]
    public void Dragging_the_divider_allocates_nothing()
    {
        var (ui, view, _, _, _) = Open(new SplitView { Position = 100 }, checkFrames: false);
        using var _ = ui;
        void Drag()
        {
            ui.Down(Line(view), Y);
            for (var x = 120; x <= 300; x += 20)
            {
                ui.Move(x + 0.5f, Y, buttons: PointerButtons.Primary);
                ui.Frames();
            }
            ui.Up(100.5f, Y);
            ui.Frames();
        }
        for (var i = 0; i < 40; i++) Drag();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Drag));
    }
}
