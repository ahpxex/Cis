using Cis.Platform;

namespace Cis.UI.Tests;

/// <summary>
/// The window's accessibility tree: which elements are nodes and how they read, what they do, and that nodes stand
/// for one thing for as long as they live. Every harness frame also checks that each change was told.
/// </summary>
public class AccessibilityTests
{
    private static List<IAccessibilityNode> Children(IAccessibilityTree tree)
    {
        var children = new List<IAccessibilityNode>();
        tree.GetChildren(children);
        return children;
    }

    private static List<IAccessibilityNode> Children(IAccessibilityNode node)
    {
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        return children;
    }

    private static string Describe(IEnumerable<IAccessibilityNode> nodes) => string.Join(", ", nodes.Select(n => $"{n.Role} '{n.Label}'"));

    [Fact]
    public void Elements_with_roles_are_nodes_panels_give_way_to_their_children_and_a_button_reads_its_content()
    {
        var decoration = new TestBox(10, 10) { IsAccessibilityHidden = true };
        var drawing = new TestBox(20, 20) { AccessibilityRole = AccessibilityRole.Image, AccessibilityLabel = "A chart" };
        var when = new Label("now");
        var ui = new UIHarness(new StackPanel
        {
            new Label("Name"),
            new Box { new StackPanel { new Label("Inner") } },
            new Button(new StackPanel { new Label("Save"), when }),
            new TextBox { Placeholder = "Email" },
            decoration,
            drawing,
            new Label("Gone") { IsVisible = false },
        }, new Size(200, 300));
        using var _ = ui;
        ui.Frames();
        var tree = ui.View.Accessibility!;
        var top = Children(tree);
        Assert.Equal("Text 'Name', Text 'Inner', Button 'Save now', TextField 'Email', Image 'A chart'", Describe(top));
        Assert.All(top, node => Assert.Null(node.Parent));
        // A button is a leaf: its labels are its label, not its children.
        Assert.Empty(Children(top[2]));
        Assert.Equal(drawing.BoundsInWindow, top[4].Bounds);
        // The same node each time it is read.
        Assert.Same(top[0], Children(tree)[0]);

        // What changes inside a button changes its label.
        when.Text = "later";
        ui.Frames();
        Assert.Equal("Save later", top[2].Label);

        // A label set wins over what the element reads as.
        ((Button)((StackPanel)ui.Window.Content!).GetChild(2)).AccessibilityLabel = "Store";
        ui.Frames();
        Assert.Equal("Store", top[2].Label);
    }

    [Fact]
    public void Nothing_is_made_or_told_until_the_platform_reads_the_tree()
    {
        var label = new Label("One");
        var button = new Button("Press");
        var ui = new UIHarness(new StackPanel { label, button }, checkFrames: false);
        using var _ = ui;
        var told = 0;
        ui.View.AccessibilityChanged += (_, _) => told++;
        ui.Frames();
        label.Text = "Two";
        button.IsEnabled = false;
        ui.Press(Key.Tab);
        ui.Window.Content = new StackPanel { new Label("Three") };
        ui.Frames();
        Assert.Equal(0, ui.Window.AccessibilityNodesMade);
        Assert.Equal(0, told);

        Assert.Single(Children(ui.View.Accessibility!));
        Assert.Equal(1, ui.Window.AccessibilityNodesMade);
    }

    [Fact]
    public void A_button_presses_focuses_and_shows_when_it_is_disabled_or_focused()
    {
        var clicks = 0;
        var button = new Button("Press");
        button.Click += () => clicks++;
        var ui = new UIHarness(new StackPanel { button, new Button("Other") });
        using var _ = ui;
        ui.Frames();
        var tree = ui.View.Accessibility!;
        var node = Children(tree)[0];
        Assert.Equal(AccessibilityActions.Press | AccessibilityActions.Focus, node.Actions);
        Assert.True(node.Perform(AccessibilityActions.Press));
        Assert.Equal(1, clicks);
        Assert.False(node.Perform(AccessibilityActions.ScrollIntoView));

        Assert.True(node.Perform(AccessibilityActions.Focus));
        ui.Frames();
        Assert.Same(node, tree.Focused);
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Focused, node.States);
        ui.Press(Key.Tab);
        ui.Frames();
        Assert.Equal("Other", tree.Focused?.Label);
        Assert.Equal(AccessibilityStates.Focusable, node.States);

        button.IsEnabled = false;
        ui.Frames();
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Disabled, node.States);
        Assert.False(node.Perform(AccessibilityActions.Press));
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void A_list_row_showing_another_item_is_another_node_and_paging_reaches_items_out_of_view()
    {
        var list = new VirtualList(index => new Box { new Label().With(() => $"Item {index.Value}", static (l, v) => l.Text = v) }) { Count = 1000, RowHeight = 20 };
        var ui = new UIHarness(list, new Size(200, 100));
        using var _ = ui;
        ui.Frames();
        var tree = ui.View.Accessibility!;
        var removed = new List<IAccessibilityNode>();
        ui.View.AccessibilityChanged += (node, changes) =>
        {
            if ((changes & AccessibilityChanges.Removed) != 0) removed.Add(node!);
        };
        var listNode = Children(tree).Single();
        Assert.Equal(AccessibilityRole.List, listNode.Role);
        Assert.Equal(1000, listNode.ItemCount);
        var rows = Children(listNode);
        Assert.Equal(5, rows.Count);
        Assert.Equal([0, 1, 2, 3, 4], rows.Select(r => r.ItemIndex));
        Assert.All(rows, row => Assert.Equal(AccessibilityRole.ListItem, row.Role));
        Assert.Equal("Text 'Item 0'", Describe(Children(rows[0])));
        var firstText = Children(rows[0])[0];

        Assert.True(listNode.Perform(AccessibilityActions.ScrollForward));
        ui.Frames();
        Assert.Equal(100, list.Offset.Y);
        Assert.False(rows[0].IsAlive);
        Assert.False(firstText.IsAlive);
        // One notice for each row that changed item, covering what was inside it.
        Assert.Equal(5, removed.Count);
        Assert.All(removed, node => Assert.Contains(node, rows));
        var after = Children(listNode);
        Assert.Equal([5, 6, 7, 8, 9], after.Select(r => r.ItemIndex).Order());
        Assert.DoesNotContain(after, rows.Contains);

        Assert.True(listNode.Perform(AccessibilityActions.ScrollBackward));
        ui.Frames();
        Assert.Equal(0, list.Offset.Y);
        Assert.False(listNode.Perform(AccessibilityActions.ScrollBackward));
        // More items, the same rows: the count is told all the same.
        list.Count = 2000;
        ui.Frames();
        Assert.Equal(2000, listNode.ItemCount);
        list.Count = 3;
        ui.Frames();
        Assert.Equal(3, listNode.ItemCount);
    }

    [Fact]
    public void A_label_with_no_text_is_left_out_until_it_has_some()
    {
        var message = new Label();
        var kept = new Label { AccessibilityRole = AccessibilityRole.Text, AccessibilityLabel = "Status" };
        var ui = new UIHarness(new StackPanel { new Label("Title"), message, kept }, new Size(200, 200));
        using var _ = ui;
        ui.Frames();
        Assert.Equal("Text 'Title', Text 'Status'", Describe(Children(ui.View.Accessibility!)));

        // The harness checks each step was told: the label joins, reads its new text, and leaves again.
        message.Text = "Couldn't be reached.";
        ui.Frames();
        Assert.Equal("Text 'Title', Text 'Couldn't be reached.', Text 'Status'", Describe(Children(ui.View.Accessibility!)));
        message.Text = "Still couldn't be reached.";
        ui.Frames();
        Assert.Equal("Text 'Title', Text 'Still couldn't be reached.', Text 'Status'", Describe(Children(ui.View.Accessibility!)));
        message.SetText("");
        ui.Frames();
        Assert.Equal("Text 'Title', Text 'Status'", Describe(Children(ui.View.Accessibility!)));
    }

    [Fact]
    public void Leaving_the_tree_ends_a_subtree_with_one_notice()
    {
        var group = new StackPanel { new Button("A"), new Button("B") };
        group.AccessibilityRole = AccessibilityRole.Group;
        group.AccessibilityLabel = "Pair";
        var panel = new StackPanel { group };
        var ui = new UIHarness(panel);
        using var _ = ui;
        ui.Frames();
        var groupNode = Children(ui.View.Accessibility!).Single();
        var buttons = Children(groupNode);
        Assert.Equal("Button 'A', Button 'B'", Describe(buttons));
        Assert.Same(groupNode, buttons[0].Parent);
        var removed = new List<IAccessibilityNode?>();
        ui.View.AccessibilityChanged += (node, changes) =>
        {
            if ((changes & AccessibilityChanges.Removed) != 0) removed.Add(node);
        };
        panel.Remove(group);
        ui.Frames();
        Assert.Equal([groupNode], removed);
        Assert.False(buttons[0].IsAlive);
        Assert.Null(buttons[0].Label);
        Assert.Empty(Children(ui.View.Accessibility!));

        // Back in the tree, it is a new node.
        panel.Add(group);
        ui.Frames();
        Assert.NotSame(groupNode, Children(ui.View.Accessibility!).Single());
    }

    /// <summary>
    /// Bounds are told once a frame, after its layout; a hidden view has no frames, yet scrolling still moves what it
    /// shows, and the platform can still read it (a covered window is hidden), so moves there are told at once, and so
    /// is a move not yet told when the view hides.
    /// </summary>
    [Fact]
    public void Scrolling_a_hidden_view_tells_the_bounds_that_moved()
    {
        var content = new StackPanel();
        for (var i = 0; i < 30; i++) content.Add(new Label($"Row {i}") { Height = 20 });
        var scroll = new ScrollView(content);
        var ui = new UIHarness(scroll, new Size(200, 100));
        using var _ = ui;
        ui.Frames();
        var layouts = 0;
        ui.View.AccessibilityChanged += (_, changes) =>
        {
            if ((changes & AccessibilityChanges.Layout) != 0) layouts++;
        };

        ui.View.SetVisible(false);
        scroll.ScrollBy(0, 60);
        Assert.Equal(1, layouts);
        ui.View.CheckAccessibility();

        scroll.ScrollBy(0, 60);
        ui.View.SetVisible(true);
        scroll.ScrollBy(0, 60);
        ui.View.SetVisible(false);
        Assert.Equal(3, layouts);
        ui.View.CheckAccessibility();

        // Shown, moves are told once, in the frame after them.
        ui.View.SetVisible(true);
        scroll.ScrollBy(0, 10);
        scroll.ScrollBy(0, 10);
        Assert.Equal(3, layouts);
        ui.Frames();
        Assert.Equal(4, layouts);
    }

    [Fact]
    public void A_text_box_reads_its_text_and_selection_and_a_password_only_bullets()
    {
        var box = new TextBox("hello world") { Placeholder = "Greeting" };
        var ui = new UIHarness(new StackPanel { box }, new Size(300, 100));
        using var _ = ui;
        ui.Frames();
        var node = Children(ui.View.Accessibility!).Single();
        Assert.Equal((AccessibilityRole.TextField, "Greeting", "hello world"), (node.Role, node.Label, node.Value));
        var text = node.Text!;
        Assert.Equal(11, text.Length);
        Assert.Equal("world", text.GetText(new TextRange(6, 11)));
        Assert.Equal(0, text.GetLineAt(5));
        Assert.Equal(new TextRange(0, 11), text.GetLine(0));
        text.SetSelection(new TextRange(0, 5));
        ui.Frames();
        Assert.Equal(new TextRange(0, 5), box.Selection);
        var bounds = text.GetBounds(new TextRange(0, 5));
        Assert.True(bounds.Width > 0 && box.BoundsInWindow.Contains(bounds.Center), $"{bounds} in {box.BoundsInWindow}");
        Assert.Equal(0, text.GetOffsetAt(new Point(bounds.X + 1, bounds.Center.Y)));

        // Typing changes the value; the platform is told (the harness checks every frame).
        box.Focus();
        ui.View.SendText("!");
        ui.Frames();
        Assert.Equal("! world", node.Value);

        box.IsPassword = true;
        box.IsReadOnly = true;
        ui.Frames();
        Assert.Equal(new string('•', 7), node.Value);
        Assert.Equal(new string('•', 5), text.GetText(new TextRange(2, 7)));
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Focused | AccessibilityStates.ReadOnly | AccessibilityStates.Protected, node.States);

        // A field that becomes an area is another node.
        box.IsMultiline = true;
        ui.Frames();
        Assert.False(node.IsAlive);
        Assert.Equal(AccessibilityRole.TextArea, Children(ui.View.Accessibility!).Single().Role);
    }

    [Fact]
    public void Assistive_technology_reads_a_text_box_by_words_and_sets_its_text_as_one_edit()
    {
        var box = new TextBox("hello, world");
        var ui = new UIHarness(new StackPanel { box }, new Size(300, 100));
        using var _ = ui;
        ui.Frames();
        var node = Children(ui.View.Accessibility!).Single();
        var text = node.Text!;
        // A word's letters, a mark of punctuation, a run of spaces; nothing at the end.
        Assert.Equal(new TextRange(0, 5), text.GetWord(0));
        Assert.Equal(new TextRange(0, 5), text.GetWord(4));
        Assert.Equal(new TextRange(5, 6), text.GetWord(5));
        Assert.Equal(new TextRange(6, 7), text.GetWord(6));
        Assert.Equal(new TextRange(7, 12), text.GetWord(11));
        Assert.Equal(TextRange.Caret(12), text.GetWord(12));

        // Set, the whole text is replaced as typing over it all would, one step to undo; a line folds its breaks.
        Assert.Equal(AccessibilityActions.SetValue, node.Actions & AccessibilityActions.SetValue);
        Assert.True(node.SetValue("good\nmorning"));
        ui.Frames();
        Assert.Equal("good morning", box.Text);
        Assert.Equal(TextRange.Caret(12), box.Selection);
        Assert.Equal("good morning", node.Value);
        Assert.True(box.CanUndo);
        box.Focus();
        ui.Driver.PressShortcut(Key.Z);
        ui.Frames();
        Assert.Equal("hello, world", box.Text);
        Assert.False(node.SetValue(1.0));

        // A password reads as one word, so its spaces stay unknown.
        box.Text = "open sesame";
        box.IsPassword = true;
        ui.Frames();
        Assert.Equal(new TextRange(0, 11), Children(ui.View.Accessibility!).Single().Text!.GetWord(2));

        // Read-only or disabled, it isn't set.
        box.IsReadOnly = true;
        ui.Frames();
        node = Children(ui.View.Accessibility!).Single();
        Assert.Equal(AccessibilityActions.None, node.Actions & AccessibilityActions.SetValue);
        Assert.False(node.SetValue("x"));
        box.IsReadOnly = false;
        box.IsEnabled = false;
        ui.Frames();
        Assert.False(Children(ui.View.Accessibility!).Single().SetValue("x"));
        Assert.Equal("open sesame", box.Text);
    }

    [Fact]
    public void A_composition_the_app_ends_tells_the_caret_it_leaves_at_its_end()
    {
        // Each way the app ends a composition without the selection otherwise changing: the caret, inside the
        // composition, moves to its end, and the harness checks every frame that assistive technology heard of it.
        var box = new TextBox("ab");
        var other = new Button(new Label("Other"));
        var ui = new UIHarness(new StackPanel { box, other }, new Size(300, 100));
        using var _ = ui;
        ui.Frames();
        var text = Children(ui.View.Accessibility!).First().Text!;

        Compose();
        other.Focus();
        ui.Frames();
        Assert.Equal(TextRange.Caret(4), text.Selection);

        Compose();
        box.IsReadOnly = true;
        ui.Frames();
        Assert.Equal(TextRange.Caret(6), text.Selection);
        box.IsReadOnly = false;

        // Deleting forward at the end of the text, where the composition ends, deletes nothing. (A composing input
        // method keeps the Delete key itself; the command comes from one that hands it on.)
        box.Selection = TextRange.Caret(box.Text.Length);
        Compose();
        Assert.True(ui.View.TextInput!.OnCommand(new TextInputCommand(TextCommandKind.DeleteForward)));
        ui.Frames();
        Assert.Equal(TextRange.Caret(8), text.Selection);

        void Compose()
        {
            box.Focus();
            ui.View.SendComposition("xy", TextRange.Caret(0));
            ui.Frames();
            Assert.Equal(box.Selection.Start, text.Selection.Start);
        }
    }

    [Fact]
    public void The_node_at_a_point_is_the_deepest_one_there_within_what_clips_it()
    {
        var button = new Button(new Label("Inside")) { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var inList = new Label("Row");
        var scroll = new ScrollView { Content = new StackPanel { inList, new TestBox(10, 400) }, Height = 60 };
        var ui = new UIHarness(new StackPanel { button, scroll }, new Size(200, 200));
        using var _ = ui;
        ui.Frames();
        var tree = ui.View.Accessibility!;
        var center = button.BoundsInWindow.Center;
        Assert.Equal("Button 'Inside'", Describe([tree.NodeAt(center)!]));
        Assert.Equal("Text 'Row'", Describe([tree.NodeAt(inList.BoundsInWindow.Center)!]));
        // Inside the scroll view but where nothing with a role is: the scroll view.
        var area = scroll.BoundsInWindow;
        Assert.Equal(AccessibilityRole.ScrollArea, tree.NodeAt(new Point(area.Right - 2, area.Bottom - 2))?.Role);
        Assert.Null(tree.NodeAt(new Point(199, 199)));

        // Scrolled out of the view, the label is clipped away there, though it is still a node to scroll to.
        scroll.ScrollBy(0, 100);
        ui.Frames();
        Assert.Equal(AccessibilityRole.ScrollArea, tree.NodeAt(new Point(area.X + 5, area.Y + 5))?.Role);
        Assert.NotEqual("Row", tree.NodeAt(inList.BoundsInWindow.Center)?.Label);
        var label = Children(Children(tree)[1]).Single();
        Assert.True(label.Perform(AccessibilityActions.ScrollIntoView));
        ui.Frames();
        Assert.Equal(0, scroll.Offset.Y);
    }

    /// <summary>
    /// Each property that changes how an element reads, changed alone after the tree was read: the harness checks the
    /// idle window's tree against what was told, so a property that asks for no frame is checked too.
    /// </summary>
    [Fact]
    public void Every_property_that_changes_how_an_element_reads_tells_it()
    {
        var inButton = new StackPanel { new Label("Save") };
        var button = new Button(inButton);
        var box = new TextBox { Placeholder = "Email" };
        var scroll = new ScrollView { Content = new TestBox(10, 400), Height = 40 };
        var drawing = new TestBox(20, 20);
        drawing.AccessibilityLabel = "A chart";
        var ui = new UIHarness(new StackPanel { button, box, scroll, drawing }, new Size(200, 300));
        using var _ = ui;
        ui.Frames();
        var tree = ui.View.Accessibility!;
        var top = Children(tree);
        Assert.Equal("Button 'Save', TextField 'Email', ScrollArea ''", Describe(top));
        var (buttonNode, boxNode, scrollNode) = (top[0], top[1], top[2]);

        box.Placeholder = "Mail";
        ui.Frames();
        Assert.Equal("Mail", boxNode.Label);

        box.IsReadOnly = true;
        ui.Frames();
        Assert.True((boxNode.States & AccessibilityStates.ReadOnly) != 0);

        button.Focusable = false;
        ui.Frames();
        Assert.False((buttonNode.States & AccessibilityStates.Focusable) != 0);

        // Chosen among its siblings, as the page a sidebar shows; and no longer.
        button.IsAccessibilitySelected = true;
        ui.Frames();
        Assert.True((buttonNode.States & AccessibilityStates.Selected) != 0);
        button.IsAccessibilitySelected = false;
        ui.Frames();
        Assert.Equal(AccessibilityStates.None, buttonNode.States & AccessibilityStates.Selected);

        scroll.VerticalScroll = false;
        ui.Frames();
        Assert.Equal(AccessibilityActions.None, scrollNode.Actions & AccessibilityActions.ScrollForward);

        // A role makes an element a node; hidden from accessibility, it is none.
        drawing.AccessibilityRole = AccessibilityRole.Image;
        ui.Frames();
        var image = Children(tree)[^1];
        Assert.Equal("Image 'A chart'", Describe([image]));
        drawing.IsAccessibilityHidden = true;
        ui.Frames();
        Assert.False(image.IsAlive);
        Assert.Equal(3, Children(tree).Count);

        // Disabling a panel disables the nodes inside it.
        ((StackPanel)ui.Window.Content!).IsEnabled = false;
        ui.Frames();
        Assert.True((buttonNode.States & AccessibilityStates.Disabled) != 0);
        Assert.True((boxNode.States & AccessibilityStates.Disabled) != 0);

        // A child added inside a leaf is read as the leaf's label.
        inButton.Add(new Label("all"));
        ui.Frames();
        Assert.Equal("Save all", buttonNode.Label);

        // New content is a new top level.
        ui.Window.Content = new StackPanel { new Label("Other") };
        ui.Frames();
        Assert.False(buttonNode.IsAlive);
        Assert.Equal("Text 'Other'", Describe(Children(tree)));
    }

    /// <summary>
    /// The active modal is read as the window's own child: when it reads as another kind of node (a progress bar that
    /// stops knowing how far along it is, a role set on it), the new node takes the old one's place at the top level.
    /// </summary>
    [Fact]
    public void A_modal_that_reads_as_another_kind_of_node_is_replaced_at_the_top_level()
    {
        var bar = new ProgressBar { Value = 0.5, AccessibilityLabel = "Copying", IsModal = true };
        var box = new TestBox(20, 20) { AccessibilityRole = AccessibilityRole.Group, AccessibilityLabel = "Panel" };
        var ui = new UIHarness(new StackPanel { new Label("Behind"), bar, box });
        using var _ = ui;
        ui.Frames();
        var tree = ui.View.Accessibility!;
        var before = Assert.Single(Children(tree));
        Assert.Equal(AccessibilityRole.ProgressIndicator, before.Role);

        // The harness checks the top level was told.
        bar.IsIndeterminate = true;
        ui.Platform.RenderFrames();
        ui.View.CheckAccessibility();
        Assert.False(before.IsAlive);
        Assert.Equal("BusyIndicator 'Copying'", Describe(Children(tree)));
        bar.IsIndeterminate = false;
        ui.Frames();

        bar.IsModal = false;
        box.IsModal = true;
        ui.Frames();
        Assert.Equal("Group 'Panel'", Describe(Children(tree)));
        box.AccessibilityRole = AccessibilityRole.Image;
        ui.Frames();
        Assert.Equal("Image 'Panel'", Describe(Children(tree)));
    }

    [Fact]
    public void A_window_announces_only_while_assistive_technology_reads_it()
    {
        using (var ui = new UIHarness(new Button("Save"), new Size(100, 50)))
        {
            ui.Frames();
            ui.Window.Announce("Saved");
            ui.Window.Announce("Connection lost", AnnouncementPriority.Assertive);
            Assert.Equal([("Saved", AnnouncementPriority.Polite), ("Connection lost", AnnouncementPriority.Assertive)], ui.View.Announcements);
        }

        // Nobody reads this one's tree: nothing goes to the platform.
        using var quiet = new UIHarness(new Button("Save"), new Size(100, 50), checkFrames: false);
        quiet.Frames();
        quiet.Window.Announce("Saved");
        Assert.Empty(quiet.View.Announcements);
    }
}
