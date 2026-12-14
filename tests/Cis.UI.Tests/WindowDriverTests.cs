using Cis.Platform;

namespace Cis.UI.Tests;

/// <summary>The window driver: finding by what assistive technology reads, and input sent as a user gives it.</summary>
public class WindowDriverTests
{
    [Fact]
    public void Finding_by_label_and_role_returns_the_one_node_and_says_what_the_window_has_when_there_is_none_or_more()
    {
        var stack = new StackPanel { new Button("Save"), new Button("Cancel"), new Label("Save") };
        using var ui = new UIHarness(stack, new Size(200, 150));
        ui.Frames();
        var driver = ui.Driver;

        Assert.Equal(AccessibilityRole.Button, driver.Find("Save", AccessibilityRole.Button).Role);
        Assert.Equal(AccessibilityRole.Text, driver.Find("Save", AccessibilityRole.Text).Role);
        Assert.Equal(2, driver.FindAll("Save").Count);
        Assert.True(driver.Has("Cancel"));
        Assert.False(driver.Has("Cancel", AccessibilityRole.Text));
        Assert.Null(driver.TryFind("Delete"));
        Assert.Equal(["Save", "Cancel"], driver.Labels(AccessibilityRole.Button));

        var none = Assert.Throws<InvalidOperationException>(() => driver.Find("Delete", AccessibilityRole.Button));
        Assert.StartsWith("Nothing in the window is read as \"Delete\" with role Button.\nThe window has:\n", none.Message, StringComparison.Ordinal);
        Assert.Contains("Button \"Save\" (0,0 ", none.Message, StringComparison.Ordinal);
        Assert.Contains("Button \"Cancel\" (", none.Message, StringComparison.Ordinal);
        Assert.Contains("Text \"Save\" (", none.Message, StringComparison.Ordinal);
        var two = Assert.Throws<InvalidOperationException>(() => driver.Find("Save"));
        Assert.StartsWith("2 nodes in the window are read as \"Save\":\n  Button \"Save\" (", two.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A click gives the window the keyboard, as the user's click on a window does, so what it focuses has focus; the
    /// other button's press leaves it as it was.
    /// </summary>
    [Fact]
    public void A_click_gives_a_window_without_the_keyboard_the_keyboard_and_focuses_what_it_presses()
    {
        var box = new TextBox { AccessibilityLabel = "Name", Width = 120, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(box, new Size(200, 100));
        ui.View.SetFocus(false);
        ui.Frames();
        Assert.False(ui.Window.HasFocus);

        // A secondary press shows the box's menu, without giving the window the keyboard.
        ui.Driver.Click(ui.Driver.Find("Name"), button: PointerButtons.Secondary);
        ui.Frames();
        Assert.False(ui.Window.HasFocus);
        Assert.IsType<Menu>(Assert.Single(ui.Window.Popups).Content);
        ui.Window.Popups[0].Close();
        ui.Frames();

        ui.Driver.Click(ui.Driver.Find("Name"));
        ui.Frames();
        Assert.True(ui.Window.HasFocus);
        Assert.True(box.IsFocused);
    }

    /// <summary>An app closing the window as it gets the keyboard: the click's press reaches nothing, as the user's would.</summary>
    [Fact]
    public void A_click_on_a_window_that_closes_as_it_gets_the_keyboard_presses_nothing()
    {
        var box = new TextBox { AccessibilityLabel = "Name", Width = 120, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(box, new Size(200, 100));
        Assert.True(box.Focus());
        ui.View.SetFocus(false);
        ui.Frames();
        var point = ui.Driver.PointOn(ui.Driver.Find("Name"));
        box.GotFocus += () => ui.Window.Close();

        ui.Driver.Click(point);
        Assert.False(ui.Window.IsOpen);
    }

    [Fact]
    public void Clicking_a_node_moves_the_mouse_to_its_middle_first_and_a_drag_holds_the_button_down_on_the_way()
    {
        var log = new List<string>();
        var target = new TestBox(40, 20)
        {
            HorizontalAlignment = Alignment.Start,
            VerticalAlignment = Alignment.Start,
            AccessibilityLabel = "Target",
            AccessibilityRole = AccessibilityRole.Button
        };
        target.Listen(log, "target");
        // The event arguments are reused, so what each said is kept as it comes.
        var pointers = new List<(Point Position, PointerButtons Buttons)>();
        target.PointerMove += e => pointers.Add((e.Position, e.Buttons));
        target.PointerDown += e => pointers.Add((e.Position, e.Buttons));
        target.PointerUp += e => pointers.Add((e.Position, e.Buttons));
        using var ui = new UIHarness(target);
        ui.Frames();

        ui.Driver.Click("Target");
        Assert.Equal(["target move", "target down", "target up"], log);
        Assert.All(pointers, e => Assert.Equal(new Point(20, 10), e.Position));
        Assert.Equal([PointerButtons.None, PointerButtons.Primary, PointerButtons.None], pointers.Select(e => e.Buttons));

        log.Clear();
        pointers.Clear();
        ui.Driver.Drag(new Point(5, 5), new Point(25, 15), steps: 2);
        Assert.Equal(["target move", "target down", "target move", "target move", "target up"], log);
        Assert.Equal([PointerButtons.None, PointerButtons.Primary, PointerButtons.Primary, PointerButtons.Primary, PointerButtons.None],
            pointers.Select(e => e.Buttons));
        Assert.Equal(new Point(15, 10), pointers[2].Position);
        Assert.Equal(new Point(25, 15), pointers[4].Position);
    }

    [Fact]
    public void A_node_out_of_sight_or_gone_is_not_clicked_and_one_brought_into_view_is()
    {
        var clicked = new List<string>();
        var stack = new StackPanel();
        for (var i = 0; i < 20; i++)
        {
            var name = $"Item {i}";
            var button = new Button(name) { Height = 40 };
            button.Click += () => clicked.Add(name);
            stack.Add(button);
        }
        using var ui = new UIHarness(new ScrollView { Content = stack, Height = 100 }, new Size(200, 150));
        ui.Frames();
        var driver = ui.Driver;

        var far = driver.Find("Item 12", AccessibilityRole.Button);
        var error = Assert.Throws<InvalidOperationException>(() => driver.Click(far));
        Assert.StartsWith("Button \"Item 12\" (", error.Message, StringComparison.Ordinal);
        Assert.Contains("is not what is at its middle", error.Message, StringComparison.Ordinal);
        Assert.EndsWith("It is out of sight or covered; bring it into view first (its ScrollIntoView action).", error.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => driver.Scroll(far, 10));
        Assert.Empty(clicked);

        Assert.True(far.Perform(AccessibilityActions.ScrollIntoView));
        ui.Frames();
        driver.Click(far);
        Assert.Equal(["Item 12"], clicked);

        stack.RemoveAt(12);
        ui.Frames();
        Assert.EndsWith("is gone; find it again.", Assert.Throws<InvalidOperationException>(() => driver.Click(far)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_double_click_counts_its_second_press_and_a_click_that_closes_the_window_sends_no_release()
    {
        var counts = new List<int>();
        var target = new TestBox(40, 20) { AccessibilityLabel = "Target", AccessibilityRole = AccessibilityRole.Button };
        target.PointerDown += e => counts.Add(e.ClickCount);
        using var ui = new UIHarness(target);
        ui.Frames();

        ui.Driver.DoubleClick("Target");
        Assert.Equal([1, 2], counts);

        target.PointerDown += _ => ui.Window.Close();
        ui.Driver.Click(new Point(5, 5));
        Assert.False(ui.Window.IsOpen);
        Assert.Throws<InvalidOperationException>(() => ui.Driver.Click(new Point(5, 5)));
    }

    [Fact]
    public void Keys_say_whether_they_were_used_and_text_is_typed_and_retyped_into_the_focused_field()
    {
        var field = new TextBox("milk") { AccessibilityLabel = "Item" };
        using var ui = new UIHarness(new StackPanel { field }, new Size(200, 150));
        ui.Frames();
        ui.Driver.Click("Item", AccessibilityRole.TextField);
        ui.Frames();

        Assert.True(ui.Driver.Press(Key.End));
        ui.Driver.Type(" and eggs");
        ui.Frames();
        Assert.Equal("milk and eggs", field.Text);
        ui.Driver.Retype("bread");
        ui.Frames();
        Assert.Equal("bread", field.Text);
        Assert.False(ui.Driver.Press(Key.F5));
    }

    [Fact]
    public void Scrolling_over_a_node_scrolls_what_is_under_it()
    {
        var list = new VirtualList(_ => new TestBox(10, 20)) { Count = 100, RowHeight = 20, AccessibilityLabel = "Items" };
        using var ui = new UIHarness(list, new Size(200, 150));
        ui.Frames();

        ui.Driver.Scroll(ui.Driver.Find("Items"), 200);
        ui.Frames();
        Assert.Equal(200, list.Offset.Y);
    }

    [Fact]
    public void Waiting_for_what_the_window_shows_lets_it_lay_out_what_another_thread_posted_after_its_last_frame()
    {
        // A list makes its rows only when laid out, as a catalog's tiles are.
        var list = new VirtualList(index =>
        {
            var row = new Label();
            row.Bind(() => index.Value, i => row.Text = $"Item {i}");
            return row;
        })
        { RowHeight = 20 };
        using var ui = new UIHarness(list, new Size(200, 150));
        ui.Frames();
        Assert.False(ui.Driver.Has("Item 0"));

        // As a page of a catalog arriving does: posted from another thread once the window is idle, so only a frame
        // after the posted work runs shows what it changed.
        var dispatcher = ui.Window.Dispatcher;
        var thread = new Thread(() => dispatcher.Post(() => list.Count = 3));
        thread.Start();
        thread.Join();
        ui.Session.WaitUntil(() => ui.Driver.Has("Item 0"));
    }
}
