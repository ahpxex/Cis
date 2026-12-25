using Cis.Platform;
using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>How a window routes pointers, keys and focus to its elements.</summary>
public class InputTests
{
    private static TestBox At(float x, float y, float width, float height) =>
        new(width, height) { Margin = new Thickness(x, y, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };

    [Fact]
    public void A_pointer_hits_the_topmost_element_that_takes_it_and_falls_through_what_doesnt()
    {
        var below = At(0, 0, 100, 100);
        below.Background = Colors.Red;
        var above = At(50, 50, 100, 100);
        above.Background = Colors.Blue;
        var bare = At(0, 0, 40, 40);
        var clipped = At(0, 0, 0, 0);
        clipped.Width = clipped.Height = 20;
        clipped.ClipToBounds = true;
        var overflowing = At(10, 10, 50, 50);
        overflowing.Background = Colors.Green;
        clipped.AddChild(overflowing);
        var root = new TestBox();
        root.AddChild(below);
        root.AddChild(above);
        root.AddChild(bare);
        root.AddChild(clipped);
        using var ui = new UIHarness(root);
        ui.Frames();

        Assert.Same(above, ui.Window.HitTest(new Point(60, 60)));
        Assert.Same(below, ui.Window.HitTest(new Point(30, 60)));
        // Nothing drawn and nothing listening: the pointer goes through to what is under it.
        Assert.Same(below, ui.Window.HitTest(new Point(5, 30)));
        // A clipped element's children are only hit inside it.
        Assert.Same(overflowing, ui.Window.HitTest(new Point(15, 15)));
        Assert.Same(below, ui.Window.HitTest(new Point(25, 25)));
        Assert.Null(ui.Window.HitTest(new Point(160, 20)));

        above.IsHitTestVisible = false;
        Assert.Same(below, ui.Window.HitTest(new Point(60, 60)));
        below.IsVisible = false;
        ui.Frames();
        Assert.Null(ui.Window.HitTest(new Point(60, 60)));
    }

    [Fact]
    public void A_cursor_can_follow_a_signal_and_be_an_image_or_nothing()
    {
        var held = new Signal<bool>(false);
        var brush = PointerCursor.FromImage(new Cis.Graphics.Bitmap(4, 4, new byte[64]), new Point(1, 1));
        using var ui = new UIHarness(Window("Cursors", size: new Size(100, 150), content: () => StackPanel(content: () =>
        {
            Box(height: 50, background: Colors.Blue, cursor: Bind(() => held.Value ? PointerCursor.Grabbing : PointerCursor.Grab));
            Box(height: 50, background: Colors.Red, cursor: brush);
            Box(height: 50, background: Colors.Green, cursor: PointerCursor.Hidden);
        })));
        ui.Move(10, 10);
        Assert.Equal(PointerCursor.Grab, ui.View.Cursor);
        held.Value = true;
        Assert.Equal(PointerCursor.Grabbing, ui.View.Cursor);
        ui.Move(10, 60);
        Assert.Same(brush, ui.View.Cursor);
        ui.Move(10, 110);
        Assert.Equal(PointerCursor.Hidden, ui.View.Cursor);
    }

    [Fact]
    public void The_pointer_takes_the_shape_of_what_it_is_over_or_of_what_holds_it_and_the_arrow_elsewhere()
    {
        var text = new TextBox { Width = 100, Height = 30, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var link = At(0, 50, 50, 20);
        link.Background = Colors.Blue;
        link.Cursor = PointerCursor.PointingHand;
        var inner = At(5, 5, 10, 10);
        inner.Background = Colors.Red;
        link.AddChild(inner);
        var grip = At(0, 100, 20, 20);
        grip.Background = Colors.Green;
        grip.Cursor = PointerCursor.ResizeLeftRight;
        var root = new TestBox();
        root.AddChild(text);
        root.AddChild(link);
        root.AddChild(grip);
        using var ui = new UIHarness(root, new Size(300, 200));
        ui.Frames();
        Assert.Equal(PointerCursor.Arrow, ui.View.Cursor);

        ui.Move(10, 10);
        Assert.Equal(PointerCursor.Text, ui.View.Cursor);
        // What is in an element without a shape of its own takes the element's.
        ui.Move(8, 58);
        Assert.Equal(PointerCursor.PointingHand, ui.View.Cursor);
        ui.Move(250, 150);
        Assert.Equal(PointerCursor.Arrow, ui.View.Cursor);

        // Dragging: the shape of what holds the pointer, wherever it goes, until it is let go.
        ui.Down(10, 110);
        Assert.Equal(PointerCursor.ResizeLeftRight, ui.View.Cursor);
        ui.Move(10, 10);
        Assert.Equal(PointerCursor.ResizeLeftRight, ui.View.Cursor);
        ui.Up(10, 10);
        Assert.Equal(PointerCursor.Text, ui.View.Cursor);

        // Changed or disabled under a still pointer: at once.
        text.IsEnabled = false;
        ui.Frames();
        Assert.Equal(PointerCursor.Arrow, ui.View.Cursor);
        ui.Move(20, 60);
        link.Cursor = null;
        Assert.Equal(PointerCursor.Arrow, ui.View.Cursor);
        link.Cursor = PointerCursor.PointingHand;
        Assert.Equal(PointerCursor.PointingHand, ui.View.Cursor);

        // A finger has no pointer to shape; the mouse leaving leaves the arrow.
        ui.Move(10, 110, id: 2, type: PointerType.Touch);
        Assert.Equal(PointerCursor.PointingHand, ui.View.Cursor);
        ui.Pointer(PointerEventKind.Leave, 20, 60);
        Assert.Equal(PointerCursor.Arrow, ui.View.Cursor);
    }

    [Fact]
    public void Pointer_events_bubble_from_the_element_hit_until_one_handles_them()
    {
        var log = new List<string>();
        var leaf = At(10, 10, 20, 20).Listen(log, "leaf");
        var middle = At(0, 0, 50, 50).Listen(log, "middle", handle: true);
        middle.AddChild(leaf);
        var root = new TestBox().Listen(log, "root");
        root.AddChild(middle);
        using var ui = new UIHarness(root);
        ui.Frames();

        ui.Down(15, 15);
        Assert.Equal(["leaf down", "middle down"], log);
        log.Clear();
        ui.Up(15, 15);
        Assert.Equal(["leaf up", "middle up"], log);
        log.Clear();
        ui.Down(100, 100);
        Assert.Equal(["root down"], log);
    }

    [Fact]
    public void The_element_pressed_gets_the_pointer_until_it_goes_up_wherever_it_moves()
    {
        var log = new List<string>();
        var a = At(0, 0, 50, 50).Listen(log, "a");
        var b = At(60, 0, 50, 50).Listen(log, "b");
        var root = new TestBox();
        root.AddChild(a);
        root.AddChild(b);
        using var ui = new UIHarness(root);
        ui.Frames();

        ui.Down(10, 10);
        Assert.Same(a, ui.Window.GetCapture(1));
        ui.Move(80, 10, buttons: PointerButtons.Primary);
        ui.Up(80, 10);
        Assert.Equal(["a down", "a move", "a up"], log);
        Assert.Null(ui.Window.GetCapture(1));
        log.Clear();
        // Released, the pointer goes where it is again.
        ui.Move(80, 10);
        Assert.Equal(["b move"], log);

        // Each pointer has its own capture.
        log.Clear();
        ui.Down(10, 10, id: 1, type: PointerType.Touch);
        ui.Down(80, 10, id: 2, type: PointerType.Touch);
        ui.Move(80, 20, id: 1, type: PointerType.Touch, buttons: PointerButtons.Primary);
        ui.Move(10, 20, id: 2, type: PointerType.Touch, buttons: PointerButtons.Primary);
        Assert.Equal(["a down", "b down", "a move", "b move"], log);
    }

    [Fact]
    public void An_element_that_loses_a_pointers_capture_is_told_without_it_going_up()
    {
        var log = new List<string>();
        var a = At(0, 0, 50, 50).Listen(log, "a");
        var b = At(60, 0, 50, 50).Listen(log, "b");
        var root = new TestBox().Listen(log, "root");
        root.AddChild(a);
        root.AddChild(b);
        // The root takes the pointer from the element pressed, as a scroller does once the pointer drags.
        root.PointerMove += e => e.Capture(root);
        using var ui = new UIHarness(root);
        ui.Frames();

        ui.Down(10, 10);
        ui.Move(20, 10, buttons: PointerButtons.Primary);
        Assert.Equal(["a down", "root down", "a move", "root move", "a cancel"], log);
        Assert.Same(root, ui.Window.GetCapture(1));

        // Hidden, disabled or removed while holding the capture: told once, and nothing more reaches it.
        foreach (var lose in new Action[] { () => b.IsVisible = false, () => b.IsEnabled = false, () => root.RemoveChild(b) })
        {
            ui.Up(20, 10);
            b.IsVisible = true;
            b.IsEnabled = true;
            if (b.Parent is null) root.AddChild(b);
            ui.Frames();
            log.Clear();
            ui.Down(70, 10);
            lose();
            ui.Up(70, 10);
            Assert.Equal(["b down", "root down", "b cancel"], log.Take(3));
            Assert.DoesNotContain("b up", log);
        }

        // The system taking the pointer away tells only the holder.
        root.AddChild(b);
        ui.Frames();
        log.Clear();
        ui.Down(70, 10);
        ui.Pointer(PointerEventKind.Cancel, 70, 10);
        Assert.Equal(["b down", "root down", "b cancel"], log);
        Assert.Null(ui.Window.GetCapture(1));
    }

    [Fact]
    public void A_control_that_captures_on_down_through_a_child_is_told_whenever_it_loses_the_pointer()
    {
        var log = new List<string>();
        var icon = At(5, 5, 10, 10);
        icon.Background = Colors.Blue;
        var button = At(0, 0, 50, 50).Listen(log, "button");
        button.AddChild(icon);
        button.PointerDown += e => e.Capture(button);
        var scroller = new TestBox().Listen(log, "scroller");
        scroller.AddChild(button);
        using var ui = new UIHarness(scroller);
        ui.Frames();

        var losses = new (string Name, Action Lose, Action Restore)[]
        {
            ("hidden", () => button.IsVisible = false, () => button.IsVisible = true),
            ("disabled", () => button.IsEnabled = false, () => button.IsEnabled = true),
            ("removed", () => scroller.RemoveChild(button), () => scroller.AddChild(button)),
            ("cancelled", () => ui.Pointer(PointerEventKind.Cancel, 10, 10), () => { }),
            ("taken", () => scroller.PointerMove += TakeOnce, () => { }),
        };
        foreach (var (name, lose, restore) in losses)
        {
            log.Clear();
            // The press lands on the child, which takes no events itself.
            ui.Down(10, 10);
            Assert.Same(button, ui.Window.GetCapture(1));
            lose();
            if (name == "taken") ui.Move(12, 10, buttons: PointerButtons.Primary);
            Assert.True(log.Contains("button cancel"), $"{name}: {string.Join(", ", log)}");
            Assert.DoesNotContain("scroller cancel", log);
            ui.Up(10, 10);
            restore();
            ui.Frames();
        }

        // The child the press landed on leaving changes nothing: the button holds the pointer.
        log.Clear();
        ui.Down(10, 10);
        button.RemoveChild(icon);
        ui.Up(30, 30);
        Assert.Equal(["button down", "scroller down", "button up", "scroller up"], log);

        void TakeOnce(PointerEventArgs e)
        {
            scroller.PointerMove -= TakeOnce;
            e.Capture(scroller);
        }
    }

    [Fact]
    public void A_disabled_element_takes_the_pointer_but_nothing_it_receives_reaches_it_or_its_ancestors()
    {
        var log = new List<string>();
        var child = At(0, 0, 50, 50).Listen(log, "child");
        var parent = new TestBox().Listen(log, "parent");
        parent.AddChild(child);
        using var ui = new UIHarness(parent);
        ui.Frames();

        child.IsEnabled = false;
        ui.Move(10, 10);
        ui.Click(10, 10);
        Assert.Empty(log);
        Assert.True(child.IsPointerOver);

        // Disabling an ancestor disables the subtree.
        child.IsEnabled = true;
        parent.IsEnabled = false;
        Assert.False(child.IsEffectivelyEnabled);
        ui.Click(10, 10);
        Assert.Empty(log);
    }

    [Fact]
    public void A_release_whose_handler_removes_what_is_under_the_pointer_hovers_what_is_there_now()
    {
        var button = new Button("Remove") { Margin = new Thickness(10, 10, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var root = new TestBox();
        root.AddChild(button);
        button.Click += () => root.RemoveChild(button);
        using var ui = new UIHarness(root);
        ui.Frames();
        var center = button.BoundsInWindow.Center;

        ui.Click(center.X, center.Y);
        Assert.Null(button.Parent);
        Assert.False(button.IsPointerOver);

        // Put back, it is hovered once by the pointer over it, and no longer once the pointer leaves.
        root.AddChild(button);
        ui.Frames();
        ui.Move(center.X, center.Y);
        Assert.True(button.IsPointerOver);
        ui.Pointer(PointerEventKind.Leave, center.X, center.Y);
        Assert.False(button.IsPointerOver);
        Assert.False(root.IsPointerOver);
    }

    [Fact]
    public void Hover_covers_the_element_under_the_pointer_and_its_ancestors_and_follows_it()
    {
        var a = At(0, 0, 50, 50);
        a.Background = Colors.Red;
        var b = At(60, 0, 50, 50);
        b.Background = Colors.Blue;
        var root = new TestBox();
        root.AddChild(a);
        root.AddChild(b);
        using var ui = new UIHarness(root);
        ui.Frames();

        ui.Pointer(PointerEventKind.Enter, 10, 10);
        Assert.True(a.IsPointerOver);
        Assert.True(root.IsPointerOver);
        ui.Move(70, 10);
        Assert.False(a.IsPointerOver);
        Assert.True(b.IsPointerOver);
        Assert.True(root.IsPointerOver);
        ui.Pointer(PointerEventKind.Leave, 70, 10);
        Assert.False(b.IsPointerOver);
        Assert.False(root.IsPointerOver);

        // Two pointers over one element: it stays hovered until both leave.
        ui.Move(10, 10, id: 1);
        ui.Move(20, 10, id: 2, type: PointerType.Pen);
        ui.Pointer(PointerEventKind.Leave, 10, 10, id: 1);
        Assert.True(a.IsPointerOver);
        ui.Pointer(PointerEventKind.Leave, 20, 10, id: 2, type: PointerType.Pen);
        Assert.False(a.IsPointerOver);

        // A finger that lifts hovers nowhere.
        ui.Down(10, 10, id: 3, type: PointerType.Touch);
        Assert.True(a.IsPointerOver);
        ui.Up(10, 10, id: 3, type: PointerType.Touch);
        Assert.False(a.IsPointerOver);

        // Hiding what a pointer hovers lets go of it.
        ui.Move(10, 10);
        a.IsVisible = false;
        Assert.False(a.IsPointerOver);
        Assert.False(root.IsPointerOver);
    }

    private static TestBox Hovering(TestBox box, List<string> log, string name)
    {
        box.PointerEnter += () => log.Add($"{name} enter");
        box.PointerLeave += () => log.Add($"{name} leave");
        return box;
    }

    [Fact]
    public void Enter_and_leave_come_once_per_visit_outermost_in_and_innermost_out()
    {
        var log = new List<string>();
        // The row draws nothing: listening is what makes it take the pointer across its bounds.
        var row = Hovering(At(0, 0, 100, 40), log, "row");
        var child = Hovering(At(0, 0, 40, 40), log, "child");
        child.Background = Colors.Red;
        row.AddChild(child);
        var root = new TestBox();
        root.AddChild(row);
        using var ui = new UIHarness(root);
        ui.Frames();

        ui.Move(80, 20);
        Assert.Equal(["row enter"], log);
        ui.Move(90, 30);
        ui.Move(20, 20);
        Assert.Equal(["row enter", "child enter"], log);
        ui.Move(120, 20);
        Assert.Equal(["row enter", "child enter", "child leave", "row leave"], log);
        log.Clear();

        // Coming straight onto the child: the row first.
        ui.Move(20, 20);
        Assert.Equal(["row enter", "child enter"], log);
        ui.Pointer(PointerEventKind.Leave, 20, 20);
        Assert.Equal(["row enter", "child enter", "child leave", "row leave"], log);
        log.Clear();

        // A second pointer over the row doesn't enter it again, and it leaves with the last one.
        ui.Move(80, 20, id: 1);
        ui.Move(85, 20, id: 2, type: PointerType.Pen);
        ui.Pointer(PointerEventKind.Leave, 80, 20, id: 1);
        Assert.Equal(["row enter"], log);
        ui.Pointer(PointerEventKind.Leave, 85, 20, id: 2, type: PointerType.Pen);
        Assert.Equal(["row enter", "row leave"], log);
    }

    [Fact]
    public void Enter_and_leave_follow_the_tree_changing_under_a_still_pointer_and_skip_what_leaves_it()
    {
        var log = new List<string>();
        var row = Hovering(At(0, 0, 100, 40), log, "row");
        var child = Hovering(At(0, 0, 40, 40), log, "child");
        child.Background = Colors.Red;
        row.AddChild(child);
        var root = new TestBox();
        root.AddChild(row);
        using var ui = new UIHarness(root);
        ui.Frames();
        ui.Move(20, 20);
        log.Clear();

        // What leaves the tree is told nothing, and the row the pointer is still over doesn't flicker.
        row.RemoveChild(child);
        ui.Frames();
        Assert.Empty(log);
        Assert.True(row.IsPointerOver);

        // Put back under the still pointer, the child is entered once laid out.
        row.AddChild(child);
        ui.Frames();
        Assert.Equal(["child enter"], log);
        log.Clear();

        // Moved away from a still pointer, an element is left once laid out.
        child.Margin = new Thickness(60, 0, 0, 0);
        ui.Frames();
        Assert.Equal(["child leave"], log);
        log.Clear();

        // The row itself leaving and coming back: nothing on the way out, and entered again on the way in.
        root.RemoveChild(row);
        ui.Frames();
        Assert.Empty(log);
        root.AddChild(row);
        ui.Frames();
        Assert.Equal(["row enter"], log);
    }

    /// <summary>A row that shows a button while the pointer is over it: the button appearing under the pointer is part of the row.</summary>
    [Fact]
    public void A_handler_showing_a_child_under_the_pointer_keeps_the_hover_and_hides_it_on_leave()
    {
        var log = new List<string>();
        var row = Hovering(At(0, 0, 100, 40), log, "row");
        var button = Hovering(At(60, 0, 40, 40), log, "button");
        button.Background = Colors.Blue;
        button.IsVisible = false;
        row.AddChild(button);
        row.PointerEnter += () => button.IsVisible = true;
        row.PointerLeave += () => button.IsVisible = false;
        var root = new TestBox();
        root.AddChild(row);
        using var ui = new UIHarness(root);
        ui.Frames();

        ui.Move(80, 20);
        Assert.True(button.IsVisible);
        ui.Frames();
        Assert.Equal(["row enter", "button enter"], log);
        Assert.True(button.IsPointerOver);
        ui.Move(150, 20);
        Assert.Equal(["row enter", "button enter", "button leave", "row leave"], log);
        Assert.False(button.IsVisible);
    }

    [Fact]
    public void Drawing_that_reads_interaction_states_is_redrawn_when_they_change()
    {
        var box = At(0, 0, 50, 50);
        box.Background = Colors.White;
        box.Focusable = true;
        box.RenderWith = c =>
        {
            if (box.IsPointerOver) c.FillRectangle(new Rect(0, 0, 10, 10), Colors.Red);
            if (box.IsFocusVisible) c.DrawBorder(new Rect(0, 0, 50, 50), 2, Colors.Blue);
        };
        var other = At(60, 0, 50, 50);
        other.Background = Colors.White;
        var root = new TestBox();
        root.AddChild(box);
        root.AddChild(other);
        using var ui = new UIHarness(root);
        ui.Frames();
        var renders = box.Renders;

        ui.Move(10, 10);
        Assert.Equal(1, ui.Frames());
        Assert.Equal(renders + 1, box.Renders);
        // The element is drawn anew, all of it.
        Assert.Equal(new Rect(0, 0, 50, 50), ui.View.LastDamage);
        ui.Press(Key.Tab);
        Assert.Equal(1, ui.Frames());
        Assert.Equal(renders + 2, box.Renders);
        // A state nothing drew with changes nothing.
        ui.Move(70, 10);
        Assert.Equal(1, ui.Frames());
        Assert.Equal(renders + 3, box.Renders);
        _ = other.IsPointerOver;
        Assert.Equal(0, ui.Frames());
    }

    [Fact]
    public void Tab_moves_focus_through_focusable_shown_enabled_elements_in_tree_order_and_wraps()
    {
        var a = new TestBox { Focusable = true };
        var group = new TestBox();
        var b = new TestBox { Focusable = true };
        var hidden = new TestBox { Focusable = true, IsVisible = false };
        var disabledGroup = new TestBox { IsEnabled = false };
        var inDisabled = new TestBox { Focusable = true };
        disabledGroup.AddChild(inDisabled);
        var notFocusable = new TestBox();
        var c = new TestBox { Focusable = true };
        group.AddChild(b);
        group.AddChild(hidden);
        group.AddChild(disabledGroup);
        group.AddChild(notFocusable);
        var root = new TestBox();
        root.AddChild(a);
        root.AddChild(group);
        root.AddChild(c);
        using var ui = new UIHarness(root);
        ui.Frames();

        var order = new List<Element?>();
        for (var i = 0; i < 4; i++)
        {
            Assert.True(ui.Press(Key.Tab));
            order.Add(ui.Window.FocusedElement);
        }
        Assert.Equal([a, b, c, a], order);
        order.Clear();
        for (var i = 0; i < 4; i++)
        {
            ui.Press(Key.Tab, KeyModifiers.Shift);
            order.Add(ui.Window.FocusedElement);
        }
        Assert.Equal([c, b, a, c], order);

        // Focus given by the keyboard shows.
        Assert.True(c.IsFocused);
        Assert.True(c.IsFocusVisible);
        // Tab with another modifier isn't a focus move.
        Assert.False(ui.Press(Key.Tab, KeyModifiers.Control));
        Assert.Same(c, ui.Window.FocusedElement);
    }

    [Fact]
    public void Tab_with_nothing_focusable_does_nothing_and_ends()
    {
        var root = new TestBox();
        root.AddChild(new TestBox());
        using var ui = new UIHarness(root);
        ui.Frames();
        ui.Press(Key.Tab);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.Null(ui.Window.FocusedElement);
    }

    [Fact]
    public void A_press_focuses_the_nearest_focusable_element_without_showing_it_and_elsewhere_takes_focus_away()
    {
        var log = new List<string>();
        var inner = At(10, 10, 20, 20);
        inner.Background = Colors.Red;
        var field = At(0, 0, 50, 50).Listen(log, "field");
        field.Focusable = true;
        field.AddChild(inner);
        var root = new TestBox { Background = Colors.White };
        root.AddChild(field);
        using var ui = new UIHarness(root);
        ui.Frames();

        ui.Click(15, 15);
        Assert.Same(field, ui.Window.FocusedElement);
        Assert.True(field.IsFocused);
        Assert.False(field.IsFocusVisible);
        Assert.Contains("field got focus", log);

        // Tab then shows it; a press hides it again.
        ui.Press(Key.Tab);
        Assert.True(field.IsFocusVisible);
        ui.Click(15, 15);
        Assert.False(field.IsFocusVisible);

        log.Clear();
        ui.Click(100, 100);
        Assert.Null(ui.Window.FocusedElement);
        Assert.Equal(["field lost focus"], log);
    }

    [Fact]
    public void A_press_on_what_leaves_focus_be_keeps_it_where_it_is_and_tab_still_reaches_it()
    {
        // A page with the keyboard, and a toolbar beside it: a button that leaves focus be, a field that takes it, and
        // space between them.
        var page = At(0, 0, 100, 100);
        page.Background = Colors.Red;
        page.Focusable = true;
        var button = At(110, 0, 20, 20);
        button.Background = Colors.Green;
        button.Focusable = true;
        button.FocusOnPress = false;
        var field = At(140, 0, 20, 20);
        field.Background = Colors.Blue;
        field.Focusable = true;
        var toolbar = At(100, 0, 100, 30);
        toolbar.Background = Colors.Gray;
        toolbar.FocusOnPress = false;
        var root = new TestBox { Background = Colors.White };
        root.AddChild(page);
        root.AddChild(toolbar);
        root.AddChild(button);
        root.AddChild(field);
        using var ui = new UIHarness(root);
        ui.Frames();

        ui.Click(50, 50);
        Assert.Same(page, ui.Window.FocusedElement);
        ui.Click(115, 5);
        Assert.Same(page, ui.Window.FocusedElement);
        ui.Click(180, 20);
        Assert.Same(page, ui.Window.FocusedElement);

        // What takes focus still does, and Tab reaches the button.
        ui.Click(145, 5);
        Assert.Same(field, ui.Window.FocusedElement);
        ui.Click(50, 50);
        ui.Press(Key.Tab);
        Assert.Same(button, ui.Window.FocusedElement);

        // A press elsewhere, on what has no say, still takes focus away.
        ui.Click(50, 150);
        Assert.Null(ui.Window.FocusedElement);
    }

    [Fact]
    public void Keys_go_to_the_focused_element_and_up_and_the_window_says_whether_they_were_used()
    {
        var log = new List<string>();
        var leaf = new TestBox { Focusable = true }.Listen(log, "leaf");
        var root = new TestBox().Listen(log, "root");
        root.AddChild(leaf);
        using var ui = new UIHarness(root);
        ui.Frames();

        // Nothing focused: keys go to the root.
        Assert.False(ui.Press(Key.A));
        Assert.Equal(["root key A"], log);
        log.Clear();
        Assert.True(leaf.Focus());
        log.Clear();
        Assert.False(ui.Press(Key.A));
        Assert.Equal(["leaf key A", "root key A"], log);

        log.Clear();
        root.KeyDown += e => e.Handled = e.Key == Key.Enter;
        Assert.True(ui.Press(Key.Enter));
        // An element that handles Tab keeps focus where it is.
        leaf.KeyDown += e => e.Handled = e.Key == Key.Tab;
        Assert.True(ui.Press(Key.Tab));
        Assert.Same(leaf, ui.Window.FocusedElement);
    }

    [Fact]
    public void Focus_follows_the_view_and_leaves_elements_that_can_no_longer_have_it()
    {
        var log = new List<string>();
        var box = new TestBox { Focusable = true }.Listen(log, "box");
        var root = new TestBox();
        root.AddChild(box);
        using var ui = new UIHarness(root);
        ui.Frames();
        ui.Press(Key.Tab);
        Assert.Equal(["box got focus"], log);

        log.Clear();
        ui.View.SetFocus(false);
        Assert.False(box.IsFocused);
        Assert.False(box.IsFocusVisible);
        Assert.Same(box, ui.Window.FocusedElement);
        ui.View.SetFocus(true);
        Assert.True(box.IsFocused);
        Assert.True(box.IsFocusVisible);
        Assert.Equal(["box lost focus", "box got focus"], log);

        foreach (var lose in new Action[] { () => box.IsVisible = false, () => box.IsEnabled = false, () => box.Focusable = false, () => root.RemoveChild(box) })
        {
            box.IsVisible = true;
            box.IsEnabled = true;
            box.Focusable = true;
            if (box.Parent is null) root.AddChild(box);
            Assert.True(box.Focus());
            lose();
            Assert.Null(ui.Window.FocusedElement);
            Assert.False(box.IsFocused);
        }

        // What can't have focus doesn't take it.
        box.IsVisible = true;
        box.IsEnabled = false;
        Assert.False(box.Focus());
        Assert.False(new TestBox { Focusable = true }.Focus());
    }

    [Fact]
    public void Focus_events_tell_handlers_when_focus_moves_or_the_window_comes_and_goes_but_not_when_an_element_goes()
    {
        var log = new List<string>();
        var a = new TestBox(20, 20) { Focusable = true };
        var b = new TestBox(20, 20) { Focusable = true };
        foreach (var (box, name) in new[] { (a, "a"), (b, "b") })
        {
            box.GotFocus += () => log.Add($"{name} got");
            box.LostFocus += () => log.Add($"{name} lost");
        }
        var root = new StackPanel { a, b };
        root.Background = Colors.White;
        using var ui = new UIHarness(root);
        ui.Frames();

        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        ui.Click(100, 100);
        Assert.Equal(["a got", "a lost", "b got", "b lost"], log);
        log.Clear();
        Assert.True(a.Focus());
        ui.View.SetFocus(false);
        // Moved while the window doesn't have the platform's focus: nobody has keyboard focus to get or lose.
        Assert.True(b.Focus());
        ui.View.SetFocus(true);
        Assert.Equal(["a got", "a lost", "b got"], log);

        // An element that can't keep focus loses it without a word.
        ui.Click(100, 100);
        log.Clear();
        foreach (var lose in new Action[] { () => b.IsVisible = false, () => b.IsEnabled = false, () => b.Focusable = false, () => root.Remove(b) })
        {
            b.IsVisible = true;
            b.IsEnabled = true;
            b.Focusable = true;
            if (b.Parent is null) root.Add(b);
            Assert.True(b.Focus());
            lose();
            Assert.Null(ui.Window.FocusedElement);
        }
        Assert.Equal(["b got", "b got", "b got", "b got"], log);
    }

    [Fact]
    public void A_handler_of_focus_leaving_that_moves_it_again_wins_and_each_element_is_told_in_pairs()
    {
        var log = new List<string>();
        var boxes = new TestBox[3];
        for (var i = 0; i < boxes.Length; i++)
        {
            var name = (char)('a' + i);
            boxes[i] = new TestBox(20, 20) { Focusable = true, Background = Colors.Gray };
            boxes[i].GotFocus += () => log.Add($"{name} got");
            boxes[i].LostFocus += () => log.Add($"{name} lost");
        }
        var (a, b, c) = (boxes[0], boxes[1], boxes[2]);
        var root = new StackPanel { a, b, c };
        using var ui = new UIHarness(root);
        ui.Frames();
        Assert.True(a.Focus());
        // Leaving a sends focus to c instead of b.
        var once = true;
        a.LostFocus += () =>
        {
            if (!once) return;
            once = false;
            c.Focus();
        };
        log.Clear();
        ui.Press(Key.Tab);
        Assert.Same(c, ui.Window.FocusedElement);
        Assert.True(c.IsFocused);
        Assert.Equal(["a lost", "c got"], log);
        Assert.False(b.IsFocused);

        // Getting focus, c hands it on to a: c is told it lost it after it got it.
        log.Clear();
        b.Focus();
        var hand = true;
        c.GotFocus += () =>
        {
            if (!hand) return;
            hand = false;
            a.Focus();
        };
        c.Focus();
        Assert.Same(a, ui.Window.FocusedElement);
        Assert.Equal(["c lost", "b got", "b lost", "c got", "c lost", "a got"], log);
    }

    [Fact]
    public void A_holder_told_it_lost_the_pointer_as_it_is_removed_may_change_the_tree()
    {
        // As a slider whose value handler, run as its drag is cut short, disposes the panel the slider was in.
        var log = new List<string>();
        var holder = new TestBox(40, 20) { Background = Colors.Blue }.Listen(log, "holder");
        var panel = new StackPanel { new TestBox(40, 20), holder };
        var other = new TestBox(40, 20) { Background = Colors.Gray };
        var root = new StackPanel { panel, other };
        root.Background = Colors.White;
        using (var ui = new UIHarness(root))
        {
            ui.Frames();
            holder.Canceled = panel.Dispose;
            var at = holder.BoundsInWindow;
            ui.Down(at.X + 5, at.Y + 5);
            panel.Remove(holder);
            Assert.Equal(["holder down", "holder cancel"], log);
            Assert.True(panel.IsDisposed);
            Assert.False(holder.IsDisposed);
            Assert.Null(holder.Parent);
            Assert.Null(holder.Window);
            Assert.Same(other, Assert.Single(root.Children.ToArray()));
            ui.Up(at.X + 5, at.Y + 5);
            ui.Frames();
        }

        // In a grid, the handler takes away a child before the holder: each child keeps its own cell.
        var first = new TestBox(30, 20);
        var pressed = new TestBox(30, 20) { Background = Colors.Blue }.Listen(log, "pressed");
        var last = new TestBox(30, 20);
        var grid = new Grid { Columns = [40, 40, 40] };
        grid.Add(first, 0, 0);
        grid.Add(pressed, 0, 1);
        grid.Add(last, 0, 2);
        using (var ui = new UIHarness(grid))
        {
            ui.Frames();
            pressed.Canceled = () => grid.Remove(first);
            var at = pressed.BoundsInWindow;
            ui.Down(at.X + 5, at.Y + 5);
            grid.Remove(pressed);
            Assert.Same(last, Assert.Single(grid.Children.ToArray()));
            Assert.Equal(new GridCell(0, 2), grid.GetCell(last));
            ui.Up(at.X + 5, at.Y + 5);
            ui.Frames();
            Assert.Equal(80, last.BoundsInWindow.X);
        }
    }

    [Fact]
    public void A_holder_told_it_lost_the_pointer_as_the_content_is_replaced_may_set_the_content_again()
    {
        // As a slider whose value handler, run as its drag is cut short, puts something else in the window.
        var log = new List<string>();
        var holder = new TestBox(40, 20) { Background = Colors.Blue }.Listen(log, "holder");
        var replacement = new TestBox(30, 30) { Background = Colors.Gray };
        var later = new TestBox(30, 30) { Background = Colors.Red };
        using (var ui = new UIHarness(holder))
        {
            ui.Frames();
            holder.Canceled = () => ui.Window.Content = later;
            ui.Down(5, 5);
            ui.Window.Content = replacement;
            // The handler's content stands; the one it replaced never joined the window.
            Assert.Equal(["holder down", "holder cancel"], log);
            Assert.Same(later, ui.Window.Content);
            Assert.Same(ui.Window, later.Window);
            Assert.Null(replacement.Window);
            Assert.Null(holder.Window);
            ui.Up(5, 5);
            ui.Frames();
            Assert.Same(later, ui.Window.HitTest(new Point(5, 5)));
        }

        // Or it closes the window: the content set is disposed with it.
        var other = new TestBox(40, 20) { Background = Colors.Blue };
        var next = new TestBox(30, 30);
        using (var ui = new UIHarness(other))
        {
            ui.Frames();
            other.Canceled = ui.Window.Close;
            ui.Down(5, 5);
            ui.Window.Content = next;
            Assert.True(ui.View.IsClosed);
            Assert.Null(ui.Window.Content);
            Assert.True(next.IsDisposed);
            Assert.Null(other.Window);
        }
    }

    [Fact]
    public void A_press_whose_focus_handlers_remove_what_was_pressed_ends_there()
    {
        var log = new List<string>();
        var field = new TestBox(40, 20) { Focusable = true, Background = Colors.Gray };
        var target = new TestBox(40, 20) { Focusable = true, Background = Colors.Blue }.Listen(log, "target");
        var root = new StackPanel { field, target };
        root.Background = Colors.White;
        using var ui = new UIHarness(root);
        ui.Frames();
        Assert.True(field.Focus());
        // As an edit box that commits when focus leaves and is replaced by what it edited.
        field.LostFocus += () => root.Remove(target);
        var at = target.BoundsInWindow;
        ui.Click(at.X + 5, at.Y + 5);
        Assert.Null(target.Parent);
        Assert.Null(ui.Window.FocusedElement);
        // The press took the pointer for the target before focus moved; it was let go of, and nothing reached it.
        // It never got focus, so it isn't told it lost it.
        Assert.Equal(["target cancel"], log);
    }

    [Fact]
    public void A_press_whose_hover_handlers_remove_what_was_pressed_or_close_the_window_takes_no_pointer()
    {
        var log = new List<string>();
        var target = new TestBox(40, 20) { Background = Colors.Blue }.Listen(log, "target");
        var root = new StackPanel { new TestBox(40, 20), target };
        using var ui = new UIHarness(root);
        ui.Frames();
        // As a row that hides what it shows while hovered, the pointer arriving with the press.
        target.PointerEnter += () => root.Remove(target);
        var at = target.BoundsInWindow;
        ui.Down(at.X + 5, at.Y + 5);
        Assert.Null(target.Parent);
        Assert.Null(ui.Window.GetCapture(1));
        Assert.DoesNotContain("target down", log);
        ui.Up(at.X + 5, at.Y + 5);

        var other = new TestBox(40, 20) { Background = Colors.Blue };
        using var closing = new UIHarness(new StackPanel { other });
        closing.Frames();
        other.PointerEnter += () => closing.Window.Close();
        closing.Down(5, 5);
        Assert.False(closing.Window.IsOpen);
        Assert.Null(closing.Window.GetCapture(1));
    }

    [Fact]
    public void A_handler_that_causes_more_input_gets_arguments_of_its_own()
    {
        var log = new List<string>();
        var box = At(0, 0, 50, 50).Listen(log, "box");
        box.Focusable = true;
        using var ui = new UIHarness(box);
        ui.Frames();
        box.Focus();
        log.Clear();
        PointerEventArgs? outer = null;
        box.PointerDown += e =>
        {
            outer = e;
            ui.Press(Key.A);
            // The key's arguments didn't overwrite the pointer's.
            Assert.Same(box, e.Source);
            Assert.Equal(PointerEventKind.Down, e.Kind);
        };
        ui.Down(10, 10);
        Assert.NotNull(outer);
        Assert.Equal(["box down", "box key A"], log);
    }

    [Fact]
    public void Input_handlers_run_as_a_batch()
    {
        var count = new Signal<int>(0);
        var runs = 0;
        using var effect = new Effect(() =>
        {
            _ = count.Value;
            runs++;
        });
        var box = At(0, 0, 50, 50);
        box.PointerDown += _ =>
        {
            count.Value++;
            count.Value++;
        };
        using var ui = new UIHarness(box);
        ui.Frames();
        ui.Down(10, 10);
        Assert.Equal(2, runs);
    }
}
