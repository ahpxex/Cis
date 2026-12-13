using Cis.Platform;
using Cis.UI;

namespace Cis.DevTools.Tests;

/// <summary>
/// DevTools' window used as its user uses it: rows of the element tree clicked and hovered, the details read, picking,
/// the app's windows, the frames; each frame of it checked (damage, scene lifetime, accessibility, layout).
/// </summary>
public sealed class DevToolsWindowTests : IDisposable
{
    private readonly TargetApp _target = new();
    private DevToolsHarness _devTools;

    public DevToolsWindowTests() => _devTools = new DevToolsHarness(_target.SocketPath);

    public void Dispose()
    {
        _devTools.Dispose();
        _target.Dispose();
    }

    private Inspector Inspector => _devTools.Inspector;

    private WindowDriver Driver => _devTools.Driver;

    private ElementNode? Find(string type, string? name = null) =>
        Inspector.Tree.Peek() is { Root: { } root } ? Walk(root).FirstOrDefault(n => n.Type == type && (name is null || n.Name == name)) : null;

    private static IEnumerable<ElementNode> Walk(ElementNode node) => node.Children.SelectMany(Walk).Prepend(node);

    /// <summary>The tree's row of the element of <paramref name="type"/> named <paramref name="name"/>, as assistive technology finds it.</summary>
    private IAccessibilityNode Row(string type, string? name = null) =>
        Driver.Find(node => node.Role == AccessibilityRole.TreeItem && Texts(node) is var texts && texts.Contains(type) &&
            (name is null ? texts.Count == 1 : texts.Contains($"\"{name}\"")), $"the row of {type} \"{name}\"");

    private static List<string?> Texts(IAccessibilityNode node)
    {
        var texts = new List<string?>();
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        foreach (var child in children)
        {
            if (child.Label is { } label) texts.Add(label);
            texts.AddRange(Texts(child));
        }
        return texts;
    }

    /// <summary>The element tree's view, failing with what the inspector holds when none shows.</summary>
    private TreeView ShownTree() => Element<TreeView>() ?? throw new Xunit.Sdk.XunitException(
        $"No element tree shows. The inspector is {Inspector.Connection.Peek()}, inspecting window {Inspector.WindowId.Peek()?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"} " +
        $"of {Inspector.Windows.Peek().Count}, with {(Inspector.Tree.Peek() is { } tree ? $"a tree of window {tree.WindowId} rooted at {tree.Root?.Type ?? "nothing"}" : "no tree")}.");

    private T? Element<T>()
        where T : Element => Elements(_devTools.App.MainWindow!.Content!).OfType<T>().FirstOrDefault();

    private static IEnumerable<Element> Elements(Element element)
    {
        yield return element;
        for (var i = 0; i < element.ChildCount; i++)
        {
            foreach (var descendant in Elements(element.GetChild(i))) yield return descendant;
        }
    }

    [Fact]
    public void Its_theme_follows_the_system_between_light_and_dark()
    {
        // The tree shows once it is fetched.
        _devTools.Await(() => Find("Button", "Add") is not null);
        var content = _devTools.App.MainWindow!.Content!;
        Assert.Same(Palette.ThemeFor(ColorScheme.Light), content.Theme);

        _devTools.View.SetColorScheme(ColorScheme.Dark);
        _devTools.Session.Frames();
        Assert.Same(Palette.ThemeFor(ColorScheme.Dark), content.Theme);
        Assert.Same(Palette.ThemeFor(ColorScheme.Dark), ShownTree().Theme);

        _devTools.View.SetColorScheme(ColorScheme.Light);
        _devTools.Session.Frames();
        Assert.Same(Palette.ThemeFor(ColorScheme.Light), ShownTree().Theme);
    }

    [Fact]
    public void A_row_clicked_shows_its_elements_details_and_box_which_stay_in_place_as_the_details_are_fetched_again()
    {
        _devTools.Await(() => Find("Button", "Add") is not null);
        var add = Find("Button", "Add")!;
        Assert.True(Driver.Has("Select an element in the tree, or pick one in the app's window."));

        Driver.Click(Row("Button", "Add"));
        _devTools.Await(() => Inspector.Details.Peek()?.Id == add.Id);
        Assert.Equal(add.Id, Inspector.Selected.Peek());
        Assert.True(Driver.Has("Button \"Add\"", AccessibilityRole.Text));
        Assert.True(Driver.Has("margin top 6"));
        Assert.True(Driver.Has("margin right 8"));
        Assert.True(Driver.Has("margin bottom 10"));
        Assert.True(Driver.Has("margin left 4"));
        Assert.True(Driver.Has("Margin"));
        Assert.True(Driver.Has("Drawing"));

        // Scrolled down the details, then the app changes (the label says "1 added"): the tree and the details are
        // fetched again, and the pane keeps its rows and where it was scrolled to.
        var margin = Driver.Find("Margin");
        var scroll = Element<ScrollView>()!;
        scroll.ScrollBy(0, 60);
        _devTools.Session.Frames();
        var offset = scroll.Offset;
        Assert.True(offset.Y > 0);
        var fetched = Inspector.Details.Peek();
        _target.Send("""{"command": "click", "label": "Add", "settle": 0}""");
        _devTools.Await(() => Find("Label", "1 added") is not null && Inspector.Details.Peek() != fetched);
        Assert.True(margin.IsAlive);
        Assert.Equal(offset, scroll.Offset);

        // Copied, the details as text.
        Driver.Click("Copy", AccessibilityRole.Button);
        Assert.Contains("Button", _devTools.Platform.Clipboard.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Hovering_a_row_highlights_its_element_in_the_app_until_the_pointer_leaves_the_rows()
    {
        _devTools.Await(() => Find("Label", "0 added") is not null);
        var label = Find("Label", "0 added")!.Id;

        Driver.MoveTo(Driver.PointOn(Row("Label", "0 added")));
        _devTools.Await(() => Inspector.Highlighted.Peek() == label);

        Driver.MoveTo(Driver.PointOn(Driver.Find("Details", AccessibilityRole.Text)));
        _devTools.Await(() => Inspector.Highlighted.Peek() is null);
        Assert.Null(Inspector.Hovered.Peek());
    }

    [Fact]
    public void An_element_picked_in_the_app_is_selected_and_its_row_scrolled_into_view()
    {
        _devTools.Dispose();
        _devTools = new DevToolsHarness(_target.SocketPath, new Size(820, 460));
        _devTools.Await(() => Find("Label", "Item 6") is not null);

        Driver.Click("Pick Element", AccessibilityRole.ToggleButton);
        _devTools.Await(() => Inspector.Picking.Peek());
        Assert.True(Driver.Has("Cancel Pick", AccessibilityRole.ToggleButton));
        _target.Send("""{"command": "click", "label": "Item 6", "settle": 0}""");
        var item = Find("Label", "Item 6")!.Id;
        _devTools.Await(() => Inspector.Selected.Peek() == item);

        // The driver clicks only what is in view: the row was scrolled to.
        var row = Row("Label", "Item 6");
        Assert.True(row.States.HasFlag(AccessibilityStates.Selected));
        Driver.Click(row);
        Assert.Equal(item, Inspector.Selected.Peek());
        _devTools.Await(() => Inspector.Details.Peek()?.Id == item);
        Assert.True(Driver.Has("Pick Element", AccessibilityRole.ToggleButton));
    }

    [Fact]
    public void The_keys_move_the_selection_and_open_and_close_rows()
    {
        _devTools.Await(() => Find("Button", "Add") is not null);
        Driver.Click(Row("StackPanel"));
        var panel = Find("StackPanel")!.Id;
        _devTools.Await(() => Inspector.Details.Peek()?.Id == panel);

        Driver.Press(Key.ArrowLeft);
        _devTools.Session.Frames();
        Assert.False(Inspector.IsExpanded(panel));
        Assert.Single(Inspector.Rows.Peek());
        Driver.Press(Key.ArrowRight);
        Driver.Press(Key.ArrowRight);
        _devTools.Session.Frames();
        // Into its first child, the button.
        Assert.Equal(Find("Button", "Add")!.Id, Inspector.Selected.Peek());
    }

    [Fact]
    public void Each_window_of_the_app_has_a_button_and_the_one_clicked_is_inspected()
    {
        _devTools.Await(() => Find("Button", "Open another window") is not null);
        Assert.True(Driver.Find("Target", AccessibilityRole.RadioButton).States.HasFlag(AccessibilityStates.Checked));

        _target.Send("""{"command": "click", "label": "Open another window", "settle": 0}""");
        _devTools.Await(() => Inspector.Windows.Peek().Count == 2);
        Driver.Click("Another", AccessibilityRole.RadioButton);
        _devTools.Await(() => Inspector.Tree.Peek() is { Root.Type: "Label" });
        Assert.True(Driver.Find("Another", AccessibilityRole.RadioButton).States.HasFlag(AccessibilityStates.Checked));
        Assert.True(Driver.Has("\"Two\""));
        Assert.True(Driver.Has("1 element"));
    }

    [Fact]
    public void The_frames_tab_has_the_app_tell_of_its_frames_only_while_it_shows_and_says_what_asks_for_them()
    {
        _devTools.Await(() => Find("ProgressBar") is not null);
        Assert.False(Inspector.WatchingFrames.Peek());

        Driver.Click("Frames", AccessibilityRole.Tab);
        Assert.True(Inspector.WatchingFrames.Peek());
        _devTools.Await(() => Inspector.Frames.Count >= 10);
        Assert.True(Driver.Has("Timeline of the frames: how long each took, by its parts", AccessibilityRole.Image));
        Assert.Contains(Driver.Nodes(), node => node.Label?.EndsWith(" frames", StringComparison.Ordinal) == true);
        Assert.Contains(Driver.Nodes(), node => node.Label?.StartsWith("slowest ", StringComparison.Ordinal) == true);

        Driver.Click("Why Frames?", AccessibilityRole.Button);
        _devTools.Await(() => Inspector.FrameReasons.Peek() is not null);
        Assert.Contains(Driver.Nodes(), node => node.Label?.Contains("ProgressBar", StringComparison.Ordinal) == true);

        Driver.Click("Events", AccessibilityRole.Tab);
        Assert.False(Inspector.WatchingFrames.Peek());
        _devTools.Session.Frames();
        Assert.True(Driver.Has("Clear Log", AccessibilityRole.Button));
        Driver.Click("Clear Log", AccessibilityRole.Button);
        Assert.Empty(Inspector.Log.Peek());
    }

    [Fact]
    public void The_console_shows_what_the_app_wrote_filtered_by_words_or_to_standard_error_and_a_line_clicked_in_full()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        _devTools.Await(() => Inspector.Connection.Peek() == ConnectionState.Connected && Inspector.Console.Count > 0);
        Console.WriteLine($"apple {marker}");
        Console.Error.WriteLine($"pear {marker}");
        _devTools.Await(() => Inspector.Console.Errors > 0);
        Assert.True(Driver.Has($"pear {marker}"), Driver.DescribeTree());
        Assert.True(Driver.Has($"apple {marker}"));
        Assert.True(Driver.Has("standard error"));

        Driver.Click("Filter the console", AccessibilityRole.TextField);
        Driver.Type($"apple {marker}");
        _devTools.Session.Frames();
        Assert.True(Driver.Has($"apple {marker}"));
        Assert.False(Driver.Has($"pear {marker}"));
        Driver.Retype("");
        Driver.Click("Standard error only", AccessibilityRole.CheckBox);
        _devTools.Session.Frames();
        Assert.True(Driver.Has($"pear {marker}"));
        Assert.False(Driver.Has($"apple {marker}"));

        // Clicked, the line shows in full under the list, to copy.
        Driver.Click($"pear {marker}");
        _devTools.Session.Frames();
        Assert.True(Driver.Has("Copy Line", AccessibilityRole.Button));
        Assert.Contains(Driver.Nodes(), n => n.Label?.EndsWith($"  pear {marker}", StringComparison.Ordinal) == true);
        Driver.Click("Close", AccessibilityRole.Button);
        Driver.Click("Clear", AccessibilityRole.Button);
        Assert.Equal(0, Inspector.Console.Count);
    }

    [Fact]
    public void Each_part_of_the_details_closes_to_its_heading_and_opens_again_with_its_rows_as_they_were()
    {
        _devTools.Await(() => Find("Button", "Add") is not null);
        Driver.Click(Row("Button", "Add"));
        _devTools.Await(() => Inspector.Details.Peek() is not null);
        var margin = Elements(_devTools.App.MainWindow!.Content!).OfType<Label>().Single(label => label.Text == "Margin");
        Assert.True(Driver.Has("Margin"));
        Assert.True(Driver.Has("Drawing"));

        Driver.Click("Properties", AccessibilityRole.Disclosure);
        _devTools.Session.Frames();
        Assert.False(Driver.Has("Margin"));
        Assert.True(Driver.Has("Drawing"));
        Assert.False(_devTools.App.View!.PropertiesOpen.Peek());

        Driver.Click("Bindings", AccessibilityRole.Disclosure);
        Driver.Click("Box", AccessibilityRole.Disclosure);
        _devTools.Session.Frames();
        Assert.False(Driver.Has("Drawing"));
        Assert.False(Driver.Has("margin top 6"));

        // Opened again, the same rows: kept while closed, they followed the fetches.
        Driver.Click("Properties", AccessibilityRole.Disclosure);
        _devTools.Session.Frames();
        Assert.True(Driver.Has("Margin"));
        Assert.Same(margin, Elements(_devTools.App.MainWindow!.Content!).OfType<Label>().Single(label => label.Text == "Margin"));
    }

    [Fact]
    public void The_drawer_closes_to_its_tabs_giving_the_elements_the_window_and_a_tab_chosen_opens_it()
    {
        _devTools.Await(() => Find("Button", "Add") is not null);
        var tree = Driver.Find("Elements", AccessibilityRole.Tree);
        var open = tree.Bounds.Height;
        Driver.Click("Frames", AccessibilityRole.Tab);
        Assert.True(Inspector.WatchingFrames.Peek());

        // Closed, nothing of the tab shows and the frames aren't watched; the elements take the height.
        Driver.Click("Close Drawer", AccessibilityRole.Button);
        _devTools.Session.Frames();
        Assert.False(Inspector.WatchingFrames.Peek());
        Assert.False(Driver.Has("Timeline of the frames: how long each took, by its parts", AccessibilityRole.Image));
        Assert.False(Driver.Has("Why Frames?", AccessibilityRole.Button));
        Assert.True(Driver.Has("Open Drawer", AccessibilityRole.Button));
        Assert.True(tree.Bounds.Height > open + 150, $"{tree.Bounds.Height} against {open}");

        // Opened by its button, the tab it had; by a tab, that tab.
        Driver.Click("Open Drawer", AccessibilityRole.Button);
        _devTools.Session.Frames();
        Assert.True(Inspector.WatchingFrames.Peek());
        Assert.Equal(open, tree.Bounds.Height);
        Driver.Click("Close Drawer", AccessibilityRole.Button);
        Driver.Click("Events", AccessibilityRole.Tab);
        _devTools.Session.Frames();
        Assert.True(Driver.Has("Clear Log", AccessibilityRole.Button));
        Assert.Equal(open, tree.Bounds.Height);

        // Its divider dragged down to its tabs closes it, step by step as a hand drags; opened again, it is as tall as
        // it was before the drag, not the heights it passed through.
        var splitter = Driver.Find("Drawer", AccessibilityRole.Splitter);
        var from = Driver.PointOn(splitter);
        var bottom = _devTools.View.Metrics.Size.Height - 2;
        Driver.Drag(from, new Point(from.X, bottom), steps: 40);
        _devTools.Session.Frames();
        Assert.True(Driver.Has("Open Drawer", AccessibilityRole.Button));
        Driver.Click("Open Drawer", AccessibilityRole.Button);
        _devTools.Session.Frames();
        Assert.Equal(open, tree.Bounds.Height);

        // Dragged up from its tabs, it follows the pointer and stays where it is let go.
        Driver.Click("Close Drawer", AccessibilityRole.Button);
        _devTools.Session.Frames();
        from = Driver.PointOn(Driver.Find("Drawer", AccessibilityRole.Splitter));
        Driver.Drag(from, new Point(from.X, from.Y - 100), steps: 20);
        _devTools.Session.Frames();
        Assert.True(Driver.Has("Close Drawer", AccessibilityRole.Button));
        Assert.Equal(open + 250 - 100 - Palette.HeaderHeight, tree.Bounds.Height, 1);

        // The keys too: stepped down to its tabs it closes; a step up from there opens it to a height with room.
        Driver.Find("Drawer", AccessibilityRole.Splitter).Perform(AccessibilityActions.Focus);
        Driver.Press(Key.End);
        _devTools.Session.Frames();
        Assert.True(Driver.Has("Open Drawer", AccessibilityRole.Button));
        Driver.Press(Key.ArrowUp);
        _devTools.Session.Frames();
        Assert.True(Driver.Has("Close Drawer", AccessibilityRole.Button));
        Assert.True(_devTools.App.View!.DrawerHeight.Peek() >= ViewState.LeastOpenHeight);
    }

    [Fact]
    public void The_console_tab_counts_the_lines_to_standard_error_that_came_while_it_did_not_show()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        _devTools.Await(() => Inspector.Connection.Peek() == ConnectionState.Connected && Inspector.Console.Count > 0);
        // The tab reads its count after its name.
        static bool Badge(IAccessibilityNode node) => node.Label?.StartsWith("Console, ", StringComparison.Ordinal) == true;

        var written = Inspector.Console.ErrorsWritten;

        // Showing, what comes is seen.
        Console.Error.WriteLine($"seen {marker}");
        _devTools.Await(() => Inspector.Console.ErrorsWritten == written + 1);
        Assert.True(Driver.Has($"seen {marker}"));
        Assert.DoesNotContain(Driver.Nodes(), Badge);

        Driver.Click("Events", AccessibilityRole.Tab);
        Console.Error.WriteLine($"unseen {marker}");
        Console.WriteLine($"output {marker}");
        _devTools.Await(() => Inspector.Console.ErrorsWritten == written + 2 && Inspector.Console.Count > 0);
        _devTools.RunFor(TimeSpan.FromMilliseconds(200));
        Assert.True(Driver.Has("Console, 1 new line to standard error", AccessibilityRole.Tab), Driver.DescribeTree());

        Driver.Click("Console, 1 new line to standard error", AccessibilityRole.Tab);
        _devTools.Session.Frames();
        Assert.DoesNotContain(Driver.Nodes(), Badge);

        // The drawer closed hides the console as well.
        Driver.Click("Close Drawer", AccessibilityRole.Button);
        Console.Error.WriteLine($"one {marker}");
        Console.Error.WriteLine($"two {marker}");
        _devTools.Await(() => Inspector.Console.ErrorsWritten == written + 4);
        Assert.True(Driver.Has("Console, 2 new lines to standard error", AccessibilityRole.Tab), Driver.DescribeTree());
        Driver.Click("Open Drawer", AccessibilityRole.Button);
        _devTools.Session.Frames();
        Assert.DoesNotContain(Driver.Nodes(), Badge);
    }

    [Fact]
    public void The_performance_tab_charts_the_apps_process_and_the_toolbar_keeps_its_CPU_and_memory_in_view()
    {
        _devTools.Await(() => Inspector.Process.Count >= 2);
        Driver.Click("Performance", AccessibilityRole.Tab);
        _devTools.Session.Frames();
        Assert.True(Driver.Has("CPU", AccessibilityRole.Group), Driver.DescribeTree());
        Assert.True(Driver.Has("Memory", AccessibilityRole.Group));
        Assert.Contains(Driver.Nodes(), n => n.Label?.EndsWith(" %", StringComparison.Ordinal) == true);
        // The cards are tiles of a list: those out of view are scrolled to.
        Driver.Scroll(Driver.Find("Performance", AccessibilityRole.List), 1000);
        _devTools.Session.Frames();
        Assert.True(Driver.Has("Threads", AccessibilityRole.Group), Driver.DescribeTree());
        Assert.Contains(Driver.Nodes(), n => n.Label?.EndsWith(" fps", StringComparison.Ordinal) == true);
        Assert.Contains(Driver.Nodes(), n => n.Label?.StartsWith("The app uses ", StringComparison.Ordinal) == true);
        Driver.Click("Clear", AccessibilityRole.Button);
        Assert.Equal(0, Inspector.Process.Count);
    }

    [Fact]
    public void Finding_selects_the_first_element_whose_type_or_name_holds_the_words_and_Return_the_next()
    {
        _devTools.Await(() => Find("Label", "Item 0") is not null);
        Driver.Click("Find elements", AccessibilityRole.TextField);
        Driver.Type("item ");
        _devTools.Session.Frames();
        var first = Inspector.Selected.Peek();
        Assert.Equal("Item 0", Inspector.Tree.Peek()!.Find(first!.Value)!.Name);
        Assert.Contains(Driver.Nodes(), n => n.Label?.StartsWith("1 of ", StringComparison.Ordinal) == true);

        Driver.Press(Key.Enter);
        _devTools.Session.Frames();
        Assert.Equal("Item 1", Inspector.Tree.Peek()!.Find(Inspector.Selected.Peek()!.Value)!.Name);
        Assert.Contains(Driver.Nodes(), n => n.Label?.StartsWith("2 of ", StringComparison.Ordinal) == true);

        // By type too, and nothing for words no element has.
        Driver.Retype("progressbar");
        _devTools.Session.Frames();
        Assert.Equal("ProgressBar", Inspector.Tree.Peek()!.Find(Inspector.Selected.Peek()!.Value)!.Type);
        Driver.Retype("nothing has this");
        _devTools.Session.Frames();
        Assert.True(Driver.Has("no match"));
    }

    [Fact]
    public void A_password_in_the_app_shows_nowhere_in_DevTools()
    {
        _devTools.Await(() => Find("TextBox", "Password") is not null);
        var password = Find("TextBox", "Password")!.Id;
        Driver.Click(Row("TextBox", "Password"));
        _devTools.Await(() => Inspector.Details.Peek()?.Id == password);

        var window = _devTools.App.MainWindow!;
        Assert.DoesNotContain("hunter2", window.DescribeLayout(), StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", Driver.DescribeTree(), StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", Inspector.Details.Peek()!.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_control_has_a_name_and_a_small_window_holds_everything_without_overflowing()
    {
        _devTools.Dispose();
        _devTools = new DevToolsHarness(_target.SocketPath, new Size(640, 420));
        _devTools.Await(() => Find("Button", "Add") is not null);
        Driver.Click(Row("Button", "Add"));
        _devTools.Await(() => Inspector.Details.Peek() is not null);
        Driver.Click("Frames", AccessibilityRole.Tab);
        _devTools.Await(() => Inspector.Frames.Count > 0);

        AccessibilityRole[] named = [AccessibilityRole.Button, AccessibilityRole.ToggleButton, AccessibilityRole.CheckBox, AccessibilityRole.RadioButton,
            AccessibilityRole.RadioGroup, AccessibilityRole.Tab, AccessibilityRole.TabGroup, AccessibilityRole.Disclosure, AccessibilityRole.TextField,
            AccessibilityRole.Tree, AccessibilityRole.List, AccessibilityRole.Splitter, AccessibilityRole.Image];
        foreach (var node in Driver.Nodes().Where(node => named.Contains(node.Role)))
        {
            Assert.False(string.IsNullOrEmpty(node.Label), $"A {node.Role} without a name:\n{Driver.DescribeTree()}");
        }
        // The harness audits the layout of every frame; here, once more after all of it.
        _devTools.Session.CheckLayout();
    }
}
