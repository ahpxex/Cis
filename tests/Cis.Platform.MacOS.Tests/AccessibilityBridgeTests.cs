using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The accessibility bridge: an element per node AppKit has met, released when the node dies; the handler's notices as
/// AppKit's notifications; and how roles, subroles and allowed selectors read. AppKit is played by a fake host, except
/// where the element class itself is checked.
/// </summary>
public class AccessibilityBridgeTests
{
    static AccessibilityBridgeTests() => Frameworks.EnsureAppKitLoaded();

    private sealed class Node(AccessibilityRole role = AccessibilityRole.Button) : IAccessibilityNode
    {
        public bool IsAlive { get; set; } = true;
        public AccessibilityRole Role { get; set; } = role;
        public string? Label { get; set; }
        public string? Help { get; set; }
        public string? Value { get; set; }
        public AccessibilityStates States { get; set; }
        public AccessibilityActions Actions { get; set; }
        public Rect Bounds { get; set; }
        public IAccessibilityNode? Parent { get; private set; }
        public List<Node> Children { get; } = [];
        public int ItemIndex { get; set; } = -1;
        public int ItemCount { get; set; } = -1;

        public int Level { get; set; } = -1;
        public int ColumnIndex { get; set; } = -1;
        public int ColumnCount { get; set; } = -1;
        public AccessibilitySortDirection SortDirection { get; set; }
        public AccessibilityRange? Range { get; set; }
        public IAccessibilityText? Text { get; set; }
        public List<AccessibilityActions> Performed { get; } = [];

        /// <summary>The values set (strings and numbers), in order.</summary>
        public List<object> Set { get; } = [];

        public Node Add(Node child)
        {
            child.Parent = this;
            Children.Add(child);
            return child;
        }

        public void GetChildren(List<IAccessibilityNode> children) => children.AddRange(Children);

        public bool Perform(AccessibilityActions action)
        {
            if ((Actions & action) == 0) return false;
            Performed.Add(action);
            return true;
        }

        public bool SetValue(string value) => Record(value);

        public bool SetValue(double value) => Record(value);

        private bool Record(object value)
        {
            if ((Actions & AccessibilityActions.SetValue) == 0) return false;
            Set.Add(value);
            return true;
        }
    }

    /// <summary>Text laid out on lines split at '\n', each character 10 wide and each line 20 tall.</summary>
    private sealed class Text(string text) : IAccessibilityText
    {
        public int Length => text.Length;
        public TextRange Selection { get; set; }

        public string GetText(TextRange range) => text[range.Start..range.End];

        public Rect GetBounds(TextRange range)
        {
            var line = GetLineAt(range.Start);
            var column = range.Start - GetLine(line).Start;
            return new Rect(column * 10, line * 20, range.Length * 10, 20);
        }

        public int GetLineAt(int offset) => text[..offset].Count(c => c == '\n');

        public TextRange GetLine(int line)
        {
            var start = 0;
            for (var i = 0; i < line; i++) start = text.IndexOf('\n', start) + 1;
            var end = text.IndexOf('\n', start);
            return new TextRange(start, end < 0 ? text.Length : end + 1);
        }

        /// <summary>Words are runs of letters, or of spaces, or a character of anything else.</summary>
        public TextRange GetWord(int offset)
        {
            if (offset >= text.Length) return new TextRange(text.Length, text.Length);
            static int Kind(char c) => char.IsLetterOrDigit(c) ? 0 : char.IsWhiteSpace(c) ? 1 : 2;
            var kind = Kind(text[offset]);
            if (kind == 2) return new TextRange(offset, offset + 1);
            var start = offset;
            while (start > 0 && Kind(text[start - 1]) == kind) start--;
            var end = offset + 1;
            while (end < text.Length && Kind(text[end]) == kind) end++;
            return new TextRange(start, end);
        }

        public int? GetOffsetAt(Point point)
        {
            var line = GetLine((int)(point.Y / 20));
            return Math.Min(line.Start + (int)(point.X / 10), line.End);
        }

        public void SetSelection(TextRange selection) => Selection = selection;
    }

    private sealed class Tree : IAccessibilityTree
    {
        public List<Node> Top { get; } = [];
        public Func<Point, Node?> At { get; set; } = _ => null;
        public Node? FocusedNode { get; set; }
        public Node? FocusedItemNode { get; set; }

        public void GetChildren(List<IAccessibilityNode> children) => children.AddRange(Top);

        public IAccessibilityNode? NodeAt(Point point) => At(point);

        public IAccessibilityNode? Focused => FocusedNode;

        public IAccessibilityNode? FocusedItem => FocusedItemNode;
    }

    /// <summary>
    /// AppKit as the bridge sees it. Elements are numbers unless <see cref="RealElements"/>, when they are real
    /// <c>CisAccessibilityElement</c> objects. The view sits at (1000, 500) on a screen 2000 tall.
    /// </summary>
    private sealed class Host(bool realElements = false) : IAccessibilityHost, IDisposable
    {
        private nint _next = 100;

        public List<AccessibilityPeer> Made { get; } = [];
        public List<nint> Released { get; } = [];
        public List<(nint Element, AccessibilityNotification Notification)> Posted { get; } = [];
        public bool RealElements => realElements;

        public bool IsOpen { get; set; } = true;
        public IAccessibilityTree? Tree { get; set; }
        public nint WindowElement { get; } = realElements ? NewObject() : 1;
        public nint TopLevelParent { get; } = realElements ? NewObject() : 2;

        private static nint NewObject() => Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSObject"), Sel.Get("alloc")), Sel.Get("init"));

        public CGRect ToScreen(Rect rect) => new(1000 + rect.X, 2000 - 500 - rect.Y - rect.Height, rect.Width, rect.Height);

        public Point FromScreen(CGPoint point) => new((float)(point.X - 1000), (float)(2000 - 500 - point.Y));

        public nint CreateElement(AccessibilityPeer peer)
        {
            Made.Add(peer);
            return realElements ? AccessibilityElements.Class.CreateInstance(peer) : _next++;
        }

        public void ReleaseElement(nint element)
        {
            Released.Add(element);
            if (!realElements) return;
            AccessibilityElements.Class.ClearPeer(element);
            ObjCRuntime.objc_release(element);
        }

        public void Post(nint element, AccessibilityNotification notification) => Posted.Add((element, notification));

        public void Dispose()
        {
            if (!realElements) return;
            ObjCRuntime.objc_release(WindowElement);
            ObjCRuntime.objc_release(TopLevelParent);
        }
    }

    [Fact]
    public void An_element_is_made_once_per_live_node_and_released_when_a_removal_finds_it_dead()
    {
        var host = new Host();
        var bridge = new AccessibilityBridge(host);
        var group = new Node(AccessibilityRole.Group);
        var button = new Node();
        var other = new Node();
        var element = bridge.ElementOf(group);
        Assert.Equal(element, bridge.ElementOf(group));
        var buttonElement = bridge.ElementOf(button);
        bridge.ElementOf(other);
        Assert.Equal(3, host.Made.Count);
        Assert.Equal(0, bridge.ElementOf(null));

        // The group and the button inside it die; one removal notice covers both.
        group.IsAlive = button.IsAlive = false;
        // Dead, a node has no element even before the sweep releases it.
        Assert.Equal(0, bridge.ElementOf(button));
        bridge.Notify(group, AccessibilityChanges.Removed);
        Assert.Equal([element, buttonElement], host.Released.Order());
        Assert.Equal(2, host.Posted.Count(p => p.Notification == AccessibilityNotification.Destroyed));
        Assert.All(host.Made.Take(2), peer => Assert.Null(peer.Node));
        Assert.Equal(1, bridge.Count);
        // A dead node never gets an element again.
        Assert.Equal(0, bridge.ElementOf(group));

        bridge.Clear();
        Assert.Equal(3, host.Released.Count);
        Assert.Null(host.Made[2].Node);
    }

    /// <summary>AppKit's lists keep the focus while the keys select in them: only the focus itself moving is told as that.</summary>
    [Theory]
    [InlineData(AccessibilityRole.List, AccessibilityRole.ListItem)]
    [InlineData(AccessibilityRole.Tree, AccessibilityRole.TreeItem)]
    [InlineData(AccessibilityRole.Table, AccessibilityRole.TableRow)]
    [InlineData(AccessibilityRole.TabGroup, AccessibilityRole.Tab)]
    public void Another_item_selected_in_the_focused_node_is_not_told_as_focus_moving(AccessibilityRole role, AccessibilityRole itemRole)
    {
        var host = new Host();
        var bridge = new AccessibilityBridge(host);
        var tree = new Tree();
        host.Tree = tree;
        var list = new Node(role);
        var other = new Node();
        tree.FocusedNode = list;
        tree.FocusedItemNode = new Node(itemRole) { States = AccessibilityStates.Selected };
        bridge.Notify(list, AccessibilityChanges.Focus);
        tree.FocusedItemNode = new Node(itemRole) { States = AccessibilityStates.Selected };
        bridge.Notify(list, AccessibilityChanges.Focus);
        Assert.Equal([(bridge.ElementOf(list), AccessibilityNotification.FocusChanged)], host.Posted);
        Assert.Equal(bridge.ElementOf(list), bridge.Focused());
        Assert.True(bridge.HasFocus(list));
        Assert.False(bridge.HasFocus(tree.FocusedItemNode));

        tree.FocusedNode = other;
        tree.FocusedItemNode = null;
        bridge.Notify(other, AccessibilityChanges.Focus);
        Assert.Equal((bridge.ElementOf(other), AccessibilityNotification.FocusChanged), host.Posted[^1]);
    }

    /// <summary>A row the keys are on without its being selected has nothing else to say so: it is told as what has focus.</summary>
    [Fact]
    public void An_item_the_keys_moved_to_without_selecting_it_is_told_as_focus_moving_until_focus_leaves_the_list()
    {
        var host = new Host();
        var bridge = new AccessibilityBridge(host);
        var tree = new Tree();
        host.Tree = tree;
        var list = new Node(AccessibilityRole.List);
        var chosen = new Node(AccessibilityRole.ListItem) { States = AccessibilityStates.Selected };
        var next = new Node(AccessibilityRole.ListItem);
        tree.FocusedNode = list;
        Move(chosen);
        Move(next);
        Assert.True(bridge.HasFocus(next));
        Assert.False(bridge.HasFocus(list));
        // Selected where it is, and back at the row that was: the list isn't read again.
        next.States = AccessibilityStates.Selected;
        Assert.Equal(bridge.ElementOf(next), bridge.Focused());
        Move(chosen);
        Assert.Equal([Told(list), Told(next), Told(chosen)], host.Posted);

        // Scrolled out of sight, the row has no node: the list has focus. Back from elsewhere, the list does too.
        Move(null);
        Assert.Equal(bridge.ElementOf(list), bridge.Focused());
        tree.FocusedNode = new Node();
        bridge.Notify(tree.FocusedNode, AccessibilityChanges.Focus);
        host.Posted.Clear();
        tree.FocusedNode = list;
        Move(chosen);
        Assert.Equal([Told(list)], host.Posted);

        void Move(Node? item)
        {
            tree.FocusedItemNode = item;
            bridge.Notify(list, AccessibilityChanges.Focus);
        }

        (nint, AccessibilityNotification) Told(Node node) => (bridge.ElementOf(node), AccessibilityNotification.FocusChanged);
    }

    /// <summary>A calendar's days and a control's segments aren't told by what is selected: each is told as what has focus.</summary>
    [Theory]
    [InlineData(AccessibilityRole.Group, AccessibilityRole.Button, AccessibilityStates.None)]
    [InlineData(AccessibilityRole.Group, AccessibilityRole.Button, AccessibilityStates.Selected)]
    [InlineData(AccessibilityRole.RadioGroup, AccessibilityRole.RadioButton, AccessibilityStates.Checked)]
    public void A_day_or_a_segment_the_keys_move_to_is_told_as_focus_moving(AccessibilityRole role, AccessibilityRole itemRole, AccessibilityStates states)
    {
        var host = new Host();
        var bridge = new AccessibilityBridge(host);
        var tree = new Tree();
        host.Tree = tree;
        var control = new Node(role);
        var (first, second) = (new Node(itemRole) { States = states }, new Node(itemRole) { States = states });
        tree.FocusedNode = control;
        foreach (var item in new[] { first, second })
        {
            tree.FocusedItemNode = item;
            bridge.Notify(control, AccessibilityChanges.Focus);
            Assert.Equal(bridge.ElementOf(item), bridge.Focused());
            Assert.False(bridge.HasFocus(control));
        }
        Assert.Equal([(bridge.ElementOf(first), AccessibilityNotification.FocusChanged), (bridge.ElementOf(second), AccessibilityNotification.FocusChanged)], host.Posted);
    }

    [Fact]
    public void Notices_become_notifications_only_for_nodes_appkit_has_met_and_focus_meets_the_node()
    {
        var host = new Host();
        var bridge = new AccessibilityBridge(host);
        var met = new Node();
        var unmet = new Node();
        var element = bridge.ElementOf(met);
        bridge.Notify(met, AccessibilityChanges.Label | AccessibilityChanges.Value | AccessibilityChanges.Selection | AccessibilityChanges.Children);
        Assert.Equal([
            (element, AccessibilityNotification.TitleChanged),
            (element, AccessibilityNotification.ValueChanged),
            (element, AccessibilityNotification.SelectedTextChanged),
            (element, AccessibilityNotification.LayoutChanged),
        ], host.Posted);
        host.Posted.Clear();

        bridge.Notify(unmet, AccessibilityChanges.Label);
        Assert.Empty(host.Posted);
        // Focus is told even for a node AppKit hasn't met: it meets it now.
        bridge.Notify(unmet, AccessibilityChanges.Focus);
        Assert.Equal([(bridge.ElementOf(unmet), AccessibilityNotification.FocusChanged)], host.Posted);
        host.Posted.Clear();
        // Tree-wide changes go to the view (0).
        bridge.Notify(null, AccessibilityChanges.Layout);
        bridge.Notify(null, AccessibilityChanges.Focus);
        Assert.Equal([(0, AccessibilityNotification.LayoutChanged), (0, AccessibilityNotification.FocusChanged)], host.Posted);
        host.Posted.Clear();

        // Static text reads its words as its value, so a new label is a new value; a list's children are its rows.
        var text = new Node(AccessibilityRole.Text);
        var textElement = bridge.ElementOf(text);
        bridge.Notify(text, AccessibilityChanges.Label | AccessibilityChanges.Value);
        var list = new Node(AccessibilityRole.List);
        var listElement = bridge.ElementOf(list);
        bridge.Notify(list, AccessibilityChanges.Children);
        Assert.Equal([
            (textElement, AccessibilityNotification.ValueChanged),
            (listElement, AccessibilityNotification.LayoutChanged),
            (listElement, AccessibilityNotification.RowCountChanged),
        ], host.Posted);
        host.Posted.Clear();

        // A check box's value is whether it is ticked (a radio button's chosen, a switch's on), so a change of its
        // states is a new value; other nodes' states are read when asked.
        var box = new Node(AccessibilityRole.CheckBox);
        var boxElement = bridge.ElementOf(box);
        var radio = new Node(AccessibilityRole.RadioButton);
        var radioElement = bridge.ElementOf(radio);
        var toggle = new Node(AccessibilityRole.Switch);
        var toggleElement = bridge.ElementOf(toggle);
        bridge.Notify(box, AccessibilityChanges.States);
        bridge.Notify(radio, AccessibilityChanges.States);
        bridge.Notify(toggle, AccessibilityChanges.States);
        bridge.Notify(met, AccessibilityChanges.States);
        Assert.Equal([
            (boxElement, AccessibilityNotification.ValueChanged),
            (radioElement, AccessibilityNotification.ValueChanged),
            (toggleElement, AccessibilityNotification.ValueChanged),
        ], host.Posted);
        host.Posted.Clear();

        // A node becoming selected, or no longer, is told to its parent: a list's as its selected rows too, and the
        // top level's to the view's ancestor. Other changes of states aren't.
        var rows = new Node(AccessibilityRole.List);
        var rowsElement = bridge.ElementOf(rows);
        var item = rows.Add(new Node(AccessibilityRole.ListItem));
        _ = bridge.ElementOf(item);
        var tab = new Node();
        _ = bridge.ElementOf(tab);
        item.States = AccessibilityStates.Selected;
        bridge.Notify(item, AccessibilityChanges.States);
        bridge.Notify(item, AccessibilityChanges.States);
        tab.States = AccessibilityStates.Selected;
        bridge.Notify(tab, AccessibilityChanges.States);
        tab.States = AccessibilityStates.Selected | AccessibilityStates.Focused;
        bridge.Notify(tab, AccessibilityChanges.States);
        item.States = AccessibilityStates.None;
        bridge.Notify(item, AccessibilityChanges.States);
        Assert.Equal([
            (rowsElement, AccessibilityNotification.SelectedChildrenChanged),
            (rowsElement, AccessibilityNotification.SelectedRowsChanged),
            (host.TopLevelParent, AccessibilityNotification.SelectedChildrenChanged),
            (rowsElement, AccessibilityNotification.SelectedChildrenChanged),
            (rowsElement, AccessibilityNotification.SelectedRowsChanged),
        ], host.Posted);
    }

    [Fact]
    public void Roles_subroles_and_notifications_name_constants_appkit_exports()
    {
        foreach (var role in Enum.GetValues<AccessibilityRole>())
        {
            Assert.True(NativeLibrary.TryGetExport(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(role), out _), $"{role}");
        }
        foreach (var notification in Enum.GetValues<AccessibilityNotification>())
        {
            Assert.True(NativeLibrary.TryGetExport(Frameworks.AppKitHandle, AccessibilityBridge.NotificationConstant(notification), out _), $"{notification}");
        }
        var password = new Node(AccessibilityRole.TextField) { States = AccessibilityStates.Protected };
        Assert.True(NativeLibrary.TryGetExport(Frameworks.AppKitHandle, AccessibilityBridge.SubroleConstant(password)!, out _));
        Assert.Null(AccessibilityBridge.SubroleConstant(new Node(AccessibilityRole.TextField)));
        // A dialog is a group that reads as one.
        var dialog = new Node(AccessibilityRole.Dialog);
        Assert.Equal("AXGroup", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.Dialog))));
        Assert.Equal("AXDialog", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.SubroleConstant(dialog)!)));
        Assert.Equal("AXButton", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.Button))));
        // A switch is a check box of the switch subrole, as NSSwitch reads.
        var toggle = new Node(AccessibilityRole.Switch);
        Assert.Equal("AXCheckBox", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.Switch))));
        Assert.Equal("AXSwitch", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.SubroleConstant(toggle)!)));
        // A toggle button is a check box of the toggle subrole, as an NSButton that pushes on and off reads.
        var held = new Node(AccessibilityRole.ToggleButton);
        Assert.Equal("AXCheckBox", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.ToggleButton))));
        Assert.Equal("AXToggle", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.SubroleConstant(held)!)));
        Assert.Equal("AXRadioButton", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.RadioButton))));
        Assert.Equal("AXRadioGroup", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.RadioGroup))));
        Assert.Equal("AXToolbar", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.Toolbar))));
        // Tabs are radio buttons of the tab button subrole in a tab group, as NSTabView's read.
        Assert.Equal("AXTabGroup", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.TabGroup))));
        Assert.Equal("AXRadioButton", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.Tab))));
        Assert.Equal("AXTabButton", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.SubroleConstant(new Node(AccessibilityRole.Tab))!)));
        Assert.Equal("AXDisclosureTriangle", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.Disclosure))));
        // A table's rows are rows of the table row subrole, its column headers buttons of the sort button subrole, as
        // NSTableView's read.
        Assert.Equal("AXTable", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.Table))));
        Assert.Equal("AXTableRow", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.SubroleConstant(new Node(AccessibilityRole.TableRow))!)));
        Assert.Equal("AXCell", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.Cell))));
        Assert.Equal("AXSortButton", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.SubroleConstant(new Node(AccessibilityRole.ColumnHeader))!)));
        Assert.Equal("AXPopUpButton", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.PopUpButton))));
        Assert.Equal("AXMenuButton", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.MenuButton))));
        Assert.Equal("AXMenuBar", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.MenuBar))));
        Assert.Equal("AXMenu", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.Menu))));
        Assert.Equal("AXMenuItem", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.MenuItem))));
    }

    [Fact]
    public void A_tab_reads_whether_it_is_chosen_and_a_disclosure_triangle_whether_it_shows_as_their_values()
    {
        var tab = new Node(AccessibilityRole.Tab) { Label = "Console", Actions = AccessibilityActions.Press };
        Assert.Equal("Console", AccessibilityBridge.LabelOf(tab));
        Assert.False(AccessibilityBridge.BooleanOf(tab));
        tab.States = AccessibilityStates.Selected;
        Assert.True(AccessibilityBridge.BooleanOf(tab));
        Assert.Null(AccessibilityBridge.ValueOf(tab));
        Assert.True(AccessibilityBridge.Allows(tab, "accessibilityValue"));
        var disclosure = new Node(AccessibilityRole.Disclosure)
        {
            Label = "Advanced",
            States = AccessibilityStates.Expandable,
            Actions = AccessibilityActions.Press | AccessibilityActions.Expand,
        };
        Assert.False(AccessibilityBridge.BooleanOf(disclosure));
        disclosure.States |= AccessibilityStates.Expanded;
        Assert.True(AccessibilityBridge.BooleanOf(disclosure));
        Assert.True(AccessibilityBridge.Allows(disclosure, "accessibilityPerformPress"));
    }

    [Fact]
    public void A_pop_up_button_reads_its_choice_as_its_value_apart_from_its_label_and_is_pressed_to_open()
    {
        var button = new Node(AccessibilityRole.PopUpButton) { Label = "Country", Value = "Norway", Actions = AccessibilityActions.Press };
        Assert.Equal("Country", AccessibilityBridge.LabelOf(button));
        Assert.Equal("Norway", AccessibilityBridge.ValueOf(button));
        Assert.True(AccessibilityBridge.Allows(button, "accessibilityValue"));
        Assert.True(AccessibilityBridge.Allows(button, "accessibilityPerformPress"));
        Assert.Null(AccessibilityBridge.BooleanOf(button));
        // An item is pressed to choose it, and reads its words as its label, with no value of its own.
        var item = new Node(AccessibilityRole.MenuItem) { Label = "Norway", States = AccessibilityStates.Checked, Actions = AccessibilityActions.Press };
        Assert.Equal("Norway", AccessibilityBridge.LabelOf(item));
        Assert.Null(AccessibilityBridge.ValueOf(item));
        Assert.False(AccessibilityBridge.Allows(item, "accessibilityValue"));
        Assert.True(AccessibilityBridge.Allows(item, "accessibilityPerformPress"));
    }

    [Fact]
    public void Selectors_are_allowed_by_what_the_node_is_and_does()
    {
        var button = new Node { Actions = AccessibilityActions.Press };
        var text = new Node(AccessibilityRole.Text) { Label = "Hello" };
        var field = new Node(AccessibilityRole.TextField) { Value = "", Actions = AccessibilityActions.Focus };
        Assert.True(AccessibilityBridge.Allows(button, "accessibilityPerformPress"));
        Assert.False(AccessibilityBridge.Allows(text, "accessibilityPerformPress"));
        Assert.False(AccessibilityBridge.Allows(button, "accessibilityValue"));
        Assert.True(AccessibilityBridge.Allows(field, "accessibilityValue"));
        Assert.True(AccessibilityBridge.Allows(field, "accessibilityStringForRange:"));
        Assert.False(AccessibilityBridge.Allows(text, "accessibilitySelectedTextRange"));
        Assert.True(AccessibilityBridge.Allows(field, "setAccessibilityFocused:"));
        Assert.False(AccessibilityBridge.Allows(text, "setAccessibilityFocused:"));
        // A value is set only where the node offers it, and only an editable's text or a slider's or splitter's number.
        Assert.False(AccessibilityBridge.Allows(field, "setAccessibilityValue:"));
        var editable = new Node(AccessibilityRole.TextField) { Value = "", Actions = AccessibilityActions.SetValue };
        Assert.True(AccessibilityBridge.Allows(editable, "setAccessibilityValue:"));
        Assert.False(AccessibilityBridge.Allows(new Node(AccessibilityRole.Button) { Actions = AccessibilityActions.SetValue }, "setAccessibilityValue:"));
        AccessibilityBridge.SetText(editable, "typed");
        AccessibilityBridge.SetNumber(editable, 3);
        AccessibilityBridge.SetText(field, "refused");
        Assert.Equal(["typed"], editable.Set);
        Assert.Empty(field.Set);
        Assert.False(AccessibilityBridge.Allows(new Node(AccessibilityRole.Group), "accessibilityRows"));
        Assert.True(AccessibilityBridge.Allows(new Node(AccessibilityRole.List), "accessibilityRows"));
        Assert.Null(AccessibilityBridge.Allows(text, "accessibilityLabel"));
        // Static text's words are its value.
        Assert.True(AccessibilityBridge.Allows(text, "accessibilityValue"));
        Assert.False(AccessibilityBridge.Allows(new Node(AccessibilityRole.Text), "accessibilityValue"));
        Assert.True(AccessibilityBridge.Allows(new Node(AccessibilityRole.List), "accessibilityRowCount"));
        Assert.False(AccessibilityBridge.Allows(new Node(AccessibilityRole.ListItem), "accessibilityRowCount"));
        Assert.True(AccessibilityBridge.Allows(new Node(AccessibilityRole.ListItem), "accessibilityIndex"));
        Assert.False(AccessibilityBridge.Allows(button, "isAccessibilityProtectedContent"));
        Assert.True(AccessibilityBridge.Allows(new Node(AccessibilityRole.TextField) { States = AccessibilityStates.Protected }, "isAccessibilityProtectedContent"));
        // A check box always has a value, ticked or not.
        Assert.True(AccessibilityBridge.Allows(new Node(AccessibilityRole.CheckBox), "accessibilityValue"));
        Assert.True(AccessibilityBridge.Allows(new Node(AccessibilityRole.CheckBox) { States = AccessibilityStates.Checked }, "accessibilityValue"));
        // Numbers, their bounds and description only for sliders and progress; stepping only where the node steps.
        var slider = new Node(AccessibilityRole.Slider) { Value = "3", Range = new AccessibilityRange(3, 0, 10), Actions = AccessibilityActions.Increment };
        Assert.True(AccessibilityBridge.Allows(slider, "accessibilityValue"));
        Assert.True(AccessibilityBridge.Allows(slider, "accessibilityMinValue"));
        Assert.True(AccessibilityBridge.Allows(slider, "accessibilityValueDescription"));
        Assert.True(AccessibilityBridge.Allows(slider, "accessibilityPerformIncrement"));
        Assert.False(AccessibilityBridge.Allows(slider, "accessibilityPerformDecrement"));
        Assert.False(AccessibilityBridge.Allows(field, "accessibilityMaxValue"));
        Assert.False(AccessibilityBridge.Allows(field, "accessibilityValueDescription"));
        Assert.False(AccessibilityBridge.Allows(button, "accessibilityPerformIncrement"));
        Assert.True(AccessibilityBridge.Allows(new Node(AccessibilityRole.BusyIndicator), "accessibilityValue"));
        Assert.False(AccessibilityBridge.Allows(new Node(AccessibilityRole.BusyIndicator), "accessibilityMinValue"));
    }

    [Fact]
    public void A_check_box_reads_whether_it_is_ticked_as_its_value()
    {
        Assert.False(AccessibilityBridge.BooleanOf(new Node(AccessibilityRole.CheckBox)));
        Assert.True(AccessibilityBridge.BooleanOf(new Node(AccessibilityRole.CheckBox) { States = AccessibilityStates.Checked | AccessibilityStates.Focused }));
        Assert.Null(AccessibilityBridge.BooleanOf(new Node { States = AccessibilityStates.Checked }));
        // So do a radio button, chosen or not, and a switch, on or off.
        Assert.False(AccessibilityBridge.BooleanOf(new Node(AccessibilityRole.RadioButton)));
        Assert.True(AccessibilityBridge.BooleanOf(new Node(AccessibilityRole.RadioButton) { States = AccessibilityStates.Checked }));
        Assert.False(AccessibilityBridge.BooleanOf(new Node(AccessibilityRole.Switch)));
        Assert.True(AccessibilityBridge.BooleanOf(new Node(AccessibilityRole.Switch) { States = AccessibilityStates.Checked }));
        Assert.False(AccessibilityBridge.BooleanOf(new Node(AccessibilityRole.ToggleButton)));
        Assert.True(AccessibilityBridge.BooleanOf(new Node(AccessibilityRole.ToggleButton) { States = AccessibilityStates.Checked }));
        Assert.Null(AccessibilityBridge.ValueOf(new Node(AccessibilityRole.ToggleButton) { Label = "Bold", Value = "on" }));
        Assert.True(AccessibilityBridge.Allows(new Node(AccessibilityRole.RadioButton), "accessibilityValue"));
        Assert.Null(AccessibilityBridge.ValueOf(new Node(AccessibilityRole.Switch) { Label = "Wi-Fi", Value = "on" }));
        // Its label is its own, not its value.
        var box = new Node(AccessibilityRole.CheckBox) { Label = "Done" };
        Assert.Equal("Done", AccessibilityBridge.LabelOf(box));
        Assert.Null(AccessibilityBridge.ValueOf(box));
    }

    /// <summary>
    /// A link in a text area is a real element of AppKit's link role, a child of the text area's, read by its words and
    /// pressed or scrolled to by method and by name.
    /// </summary>
    [Fact]
    public void A_link_in_text_is_a_child_of_its_text_area_pressed_as_a_button_is()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var area = new Node(AccessibilityRole.TextArea) { Label = "Chapter", Text = new Text("Read on to what the lamps were made of.") };
        var link = area.Add(new Node(AccessibilityRole.Link)
        {
            Label = "what the lamps were made of",
            Actions = AccessibilityActions.Press | AccessibilityActions.ScrollIntoView,
            Bounds = new Rect(110, 0, 270, 20),
        });
        tree.Top.Add(area);
        try
        {
            var areaElement = Assert.Single(Items(bridge.ChildrenOf(null)));
            var linkElement = Assert.Single(Items(Msg.Send(areaElement, Sel.Get("accessibilityChildren"))));
            Assert.Equal("AXLink", Read(Msg.Send(linkElement, Sel.Get("accessibilityRole"))));
            Assert.Equal("what the lamps were made of", Read(Msg.Send(linkElement, Sel.Get("accessibilityLabel"))));
            Assert.Equal(areaElement, Msg.Send(linkElement, Sel.Get("accessibilityParent")));
            // Not text: no characters of its own.
            Assert.False(Allowed(linkElement, "accessibilityNumberOfCharacters"));
            Assert.True(Allowed(linkElement, "accessibilityPerformPress"));
            Assert.True(Msg.SendBool(linkElement, Sel.Get("accessibilityPerformPress")));
            Assert.Equal(["AXPress", "AXScrollToVisible"], Items(Msg.Send(linkElement, Sel.Get("accessibilityActionNames"))).Select(Read));
            Msg.SendVoid(linkElement, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXScrollToVisible"));
            Assert.Equal([AccessibilityActions.Press, AccessibilityActions.ScrollIntoView], link.Performed);
        }
        finally
        {
            bridge.Clear();
        }
    }

    /// <summary>A real element of a check box answers AppKit with its role, label and an <c>NSNumber</c> value.</summary>
    [Fact]
    public void A_check_box_element_answers_its_role_and_a_number_for_its_value()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var box = new Node(AccessibilityRole.CheckBox) { Label = "Done", Actions = AccessibilityActions.Press };
        tree.Top.Add(box);
        try
        {
            var element = Assert.Single(Items(bridge.ChildrenOf(null)));
            Assert.Equal("AXCheckBox", Read(Msg.Send(element, Sel.Get("accessibilityRole"))));
            Assert.Equal("Done", Read(Msg.Send(element, Sel.Get("accessibilityLabel"))));
            Assert.True(Allowed(element, "accessibilityValue"));
            var value = Msg.Send(element, Sel.Get("accessibilityValue"));
            Assert.True(Msg.SendBool(value, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSNumber")));
            Assert.False(Msg.SendBool(value, Sel.Get("boolValue")));
            box.States = AccessibilityStates.Checked;
            Assert.True(Msg.SendBool(Msg.Send(element, Sel.Get("accessibilityValue")), Sel.Get("boolValue")));
            Assert.True(Msg.SendBool(element, Sel.Get("accessibilityPerformPress")));
            Assert.Equal([AccessibilityActions.Press], box.Performed);
        }
        finally
        {
            bridge.Clear();
        }
    }

    /// <summary>
    /// A menu item's element marks it checked as AppKit's own do, by <c>AXMenuItemMarkChar</c> (listed among its
    /// attributes, beside those AppKit lists), and has no mark unchecked; other elements have no mark.
    /// </summary>
    [Fact]
    public void A_checked_menu_items_element_is_marked_with_a_check()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var wrap = new Node(AccessibilityRole.MenuItem) { Label = "Wrap Lines", States = AccessibilityStates.Checked, Actions = AccessibilityActions.Press };
        var undo = new Node(AccessibilityRole.MenuItem) { Label = "Undo", Actions = AccessibilityActions.Press };
        var done = new Node(AccessibilityRole.Button) { Label = "Done", Actions = AccessibilityActions.Press };
        tree.Top.Add(wrap);
        tree.Top.Add(undo);
        tree.Top.Add(done);
        try
        {
            var elements = Items(bridge.ChildrenOf(null));
            nint Value(nint element, string attribute) => Msg.Send(element, Sel.Get("accessibilityAttributeValue:"), NSString.Create(attribute));
            List<string?> Names(nint element) => [.. Items(Msg.Send(element, Sel.Get("accessibilityAttributeNames"))).Select(Read)];
            Assert.Equal("✓", Read(Value(elements[0], "AXMenuItemMarkChar")));
            Assert.Contains("AXMenuItemMarkChar", Names(elements[0]));
            Assert.Equal(0, Value(elements[1], "AXMenuItemMarkChar"));
            // The attributes AppKit lists stay listed.
            Assert.Contains("AXRole", Names(elements[0]));
            Assert.DoesNotContain("AXMenuItemMarkChar", Names(elements[2]));
            Assert.Equal(0, Value(elements[2], "AXMenuItemMarkChar"));
        }
        finally
        {
            bridge.Clear();
        }
    }

    /// <summary>
    /// A node with a context menu lists showing it among its actions (AXShowMenu), shows it by method and by name, and
    /// allows the method; a node without one doesn't.
    /// </summary>
    [Fact]
    public void An_element_with_a_context_menu_shows_it_by_method_and_by_name()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var row = new Node(AccessibilityRole.Button) { Label = "Chapter 1", Actions = AccessibilityActions.Press | AccessibilityActions.ShowMenu };
        var plain = new Node(AccessibilityRole.Button) { Label = "Done", Actions = AccessibilityActions.Press };
        tree.Top.Add(row);
        tree.Top.Add(plain);
        try
        {
            var elements = Items(bridge.ChildrenOf(null));
            var (rowElement, plainElement) = (elements[0], elements[1]);
            Assert.Equal(["AXPress", "AXShowMenu"], Items(Msg.Send(rowElement, Sel.Get("accessibilityActionNames"))).Select(Read));
            Assert.True(Msg.SendBool(rowElement, Sel.Get("isAccessibilitySelectorAllowed:"), Sel.Get("accessibilityPerformShowMenu")));
            Assert.True(Msg.SendBool(rowElement, Sel.Get("accessibilityPerformShowMenu")));
            Msg.SendVoid(rowElement, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXShowMenu"));
            Assert.Equal([AccessibilityActions.ShowMenu, AccessibilityActions.ShowMenu], row.Performed);
            Assert.False(Msg.SendBool(plainElement, Sel.Get("isAccessibilitySelectorAllowed:"), Sel.Get("accessibilityPerformShowMenu")));
            Assert.Equal(["AXPress"], Items(Msg.Send(plainElement, Sel.Get("accessibilityActionNames"))).Select(Read));
        }
        finally
        {
            bridge.Clear();
        }
    }

    /// <summary>A node's help (what its tooltip says) is its element's help, allowed only where there is some.</summary>
    [Fact]
    public void An_elements_help_is_its_nodes()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var described = new Node(AccessibilityRole.Button) { Label = "Sidebar", Help = "Show or hide the sidebar", Actions = AccessibilityActions.Press };
        var plain = new Node(AccessibilityRole.Button) { Label = "Done", Actions = AccessibilityActions.Press };
        tree.Top.Add(described);
        tree.Top.Add(plain);
        try
        {
            var elements = Items(bridge.ChildrenOf(null));
            var (describedElement, plainElement) = (elements[0], elements[1]);
            Assert.True(Msg.SendBool(describedElement, Sel.Get("isAccessibilitySelectorAllowed:"), Sel.Get("accessibilityHelp")));
            Assert.Equal("Show or hide the sidebar", Read(Msg.Send(describedElement, Sel.Get("accessibilityHelp"))));
            Assert.False(Msg.SendBool(plainElement, Sel.Get("isAccessibilitySelectorAllowed:"), Sel.Get("accessibilityHelp")));
            Assert.Equal(0, Msg.Send(plainElement, Sel.Get("accessibilityHelp")));
            described.Help = "Changed";
            Assert.Equal("Changed", Read(Msg.Send(describedElement, Sel.Get("accessibilityHelp"))));
        }
        finally
        {
            bridge.Clear();
        }
    }

    /// <summary>
    /// A real element of a splitter answers as an AppKit split view's divider does: its position as a number within its
    /// bounds, read out by its description, moved by its actions.
    /// </summary>
    [Fact]
    public void A_splitter_element_answers_its_position_bounds_and_steps()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var splitter = new Node(AccessibilityRole.Splitter)
        {
            Label = "Sidebar width",
            Value = "240",
            Range = new AccessibilityRange(240, 120, 600),
            Actions = AccessibilityActions.Increment | AccessibilityActions.Decrement | AccessibilityActions.Focus,
        };
        tree.Top.Add(splitter);
        try
        {
            var element = Assert.Single(Items(bridge.ChildrenOf(null)));
            Assert.Equal("AXSplitter", Read(Msg.Send(element, Sel.Get("accessibilityRole"))));
            Assert.Equal("Sidebar width", Read(Msg.Send(element, Sel.Get("accessibilityLabel"))));
            Assert.Equal(240, Number(element, "accessibilityValue"));
            Assert.Equal(120, Number(element, "accessibilityMinValue"));
            Assert.Equal(600, Number(element, "accessibilityMaxValue"));
            Assert.Equal("240", Read(Msg.Send(element, Sel.Get("accessibilityValueDescription"))));
            Assert.True(Msg.SendBool(element, Sel.Get("accessibilityPerformIncrement")));
            Msg.SendVoid(element, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXDecrement"));
            Assert.Equal([AccessibilityActions.Increment, AccessibilityActions.Decrement], splitter.Performed);
        }
        finally
        {
            bridge.Clear();
        }
    }

    /// <summary>
    /// A real element of a spin button (a part of a time) answers as an incrementor whose value is the part's text,
    /// stepped by its actions, by method and by name.
    /// </summary>
    [Fact]
    public void A_link_on_its_own_answers_as_a_link_named_by_its_words_and_is_pressed()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var link = new Node(AccessibilityRole.Link) { Label = "Read the guide", Actions = AccessibilityActions.Press | AccessibilityActions.Focus };
        tree.Top.Add(link);
        try
        {
            var element = Assert.Single(Items(bridge.ChildrenOf(null)));
            Assert.Equal("AXLink", Read(Msg.Send(element, Sel.Get("accessibilityRole"))));
            Assert.Equal("Read the guide", Read(Msg.Send(element, Sel.Get("accessibilityLabel"))));
            Assert.True(Msg.SendBool(element, Sel.Get("accessibilityPerformPress")));
            Assert.Equal([AccessibilityActions.Press], link.Performed);
        }
        finally
        {
            bridge.Clear();
        }
    }

    [Fact]
    public void A_spin_button_element_answers_as_an_incrementor_with_its_text_and_steps()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var hour = new Node(AccessibilityRole.SpinButton)
        {
            Label = "Hour",
            Value = "9",
            Actions = AccessibilityActions.Increment | AccessibilityActions.Decrement | AccessibilityActions.Focus,
        };
        tree.Top.Add(hour);
        try
        {
            var element = Assert.Single(Items(bridge.ChildrenOf(null)));
            Assert.Equal("AXIncrementor", Read(Msg.Send(element, Sel.Get("accessibilityRole"))));
            Assert.Equal("Hour", Read(Msg.Send(element, Sel.Get("accessibilityLabel"))));
            Assert.Equal("9", Read(Msg.Send(element, Sel.Get("accessibilityValue"))));
            Assert.True(Msg.SendBool(element, Sel.Get("accessibilityPerformIncrement")));
            Msg.SendVoid(element, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXDecrement"));
            Assert.Equal([AccessibilityActions.Increment, AccessibilityActions.Decrement], hour.Performed);
        }
        finally
        {
            bridge.Clear();
        }
    }

    /// <summary>
    /// Real elements of a slider, a progress indicator and a busy indicator answer as AppKit's own controls do: the
    /// number as an <c>NSNumber</c> within its bounds, read out by its description, stepped by the slider's actions
    /// (by method and by name); a busy indicator's value is a boolean, and it has no bounds. Every method the element
    /// has is allowed or not by the node, and once a node dies its element answers nothing.
    /// </summary>
    [Fact]
    public void Slider_and_progress_elements_answer_their_number_bounds_and_steps()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var slider = new Node(AccessibilityRole.Slider)
        {
            Label = "Text size",
            Value = "16 pt",
            Range = new AccessibilityRange(16, 10, 30),
            Actions = AccessibilityActions.Increment | AccessibilityActions.Decrement | AccessibilityActions.SetValue | AccessibilityActions.Focus,
        };
        var progress = new Node(AccessibilityRole.ProgressIndicator) { Label = "Download", Value = "40%", Range = new AccessibilityRange(0.4, 0, 1) };
        var busy = new Node(AccessibilityRole.BusyIndicator) { Label = "Download" };
        tree.Top.AddRange([slider, progress, busy]);
        try
        {
            var elements = Items(bridge.ChildrenOf(null));
            Assert.Equal(3, elements.Count);
            var (sliderElement, progressElement, busyElement) = (elements[0], elements[1], elements[2]);
            Assert.Equal("AXSlider", Read(Msg.Send(sliderElement, Sel.Get("accessibilityRole"))));
            Assert.Equal("AXProgressIndicator", Read(Msg.Send(progressElement, Sel.Get("accessibilityRole"))));
            Assert.Equal("AXBusyIndicator", Read(Msg.Send(busyElement, Sel.Get("accessibilityRole"))));
            Assert.Equal("Text size", Read(Msg.Send(sliderElement, Sel.Get("accessibilityLabel"))));

            Assert.Equal(16, Number(sliderElement, "accessibilityValue"));
            Assert.Equal(10, Number(sliderElement, "accessibilityMinValue"));
            Assert.Equal(30, Number(sliderElement, "accessibilityMaxValue"));
            Assert.Equal("16 pt", Read(Msg.Send(sliderElement, Sel.Get("accessibilityValueDescription"))));
            Assert.Equal(0.4, Number(progressElement, "accessibilityValue"));
            Assert.Equal(0, Number(progressElement, "accessibilityMinValue"));
            Assert.Equal(1, Number(progressElement, "accessibilityMaxValue"));
            Assert.Equal("40%", Read(Msg.Send(progressElement, Sel.Get("accessibilityValueDescription"))));
            // Busy: a boolean value, as an indeterminate NSProgressIndicator that runs answers, and no bounds.
            var busyValue = Msg.Send(busyElement, Sel.Get("accessibilityValue"));
            Assert.True(Msg.SendBool(busyValue, Sel.Get("boolValue")));
            Assert.Equal(0, Msg.Send(busyElement, Sel.Get("accessibilityMinValue")));
            Assert.Null(Read(Msg.Send(busyElement, Sel.Get("accessibilityValueDescription"))));
            // The number is read again each time.
            progress.Range = new AccessibilityRange(0.5, 0, 1);
            Assert.Equal(0.5, Number(progressElement, "accessibilityValue"));

            // Stepping, by method and by name; a progress indicator doesn't step.
            Assert.True(Msg.SendBool(sliderElement, Sel.Get("accessibilityPerformIncrement")));
            Assert.True(Msg.SendBool(sliderElement, Sel.Get("accessibilityPerformDecrement")));
            Msg.SendVoid(sliderElement, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXIncrement"));
            Msg.SendVoid(sliderElement, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXDecrement"));
            Assert.Equal([AccessibilityActions.Increment, AccessibilityActions.Decrement, AccessibilityActions.Increment, AccessibilityActions.Decrement], slider.Performed);
            Assert.False(Msg.SendBool(progressElement, Sel.Get("accessibilityPerformIncrement")));
            Assert.Empty(progress.Performed);
            Assert.Equal(["AXIncrement", "AXDecrement"], Items(Msg.Send(sliderElement, Sel.Get("accessibilityActionNames"))).Select(Read));
            Assert.Empty(Items(Msg.Send(progressElement, Sel.Get("accessibilityActionNames"))));

            // Setting the value sets a slider's number; a string, or a progress indicator, sets nothing.
            Msg.SendVoid(sliderElement, Sel.Get("setAccessibilityValue:"), Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithDouble:"), 21.5));
            Msg.SendVoid(sliderElement, Sel.Get("setAccessibilityValue:"), NSString.Create("12"));
            Msg.SendVoid(progressElement, Sel.Get("setAccessibilityValue:"), Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithDouble:"), 0.9));
            Assert.Equal([21.5], slider.Set);
            Assert.Empty(progress.Set);

            // A value change is told as one.
            bridge.Notify(slider, AccessibilityChanges.Value);
            bridge.Notify(progress, AccessibilityChanges.Value);
            Assert.Equal([(sliderElement, AccessibilityNotification.ValueChanged), (progressElement, AccessibilityNotification.ValueChanged)], host.Posted);

            var methods = ObjCRuntime.GetMethodNames(AccessibilityElements.Class.Handle);
            Assert.Contains("accessibilityMinValue", methods);
            foreach (var (element, node) in new (nint, IAccessibilityNode)[] { (sliderElement, slider), (progressElement, progress), (busyElement, busy) })
            {
                foreach (var method in methods)
                {
                    Assert.True(Allowed(element, method) == (AccessibilityBridge.Allows(node, method) ?? true), $"{node.Role} {method}");
                }
            }

            slider.IsAlive = false;
            Assert.Equal(0, Msg.Send(sliderElement, Sel.Get("accessibilityValue")));
            Assert.Equal(0, Msg.Send(sliderElement, Sel.Get("accessibilityMinValue")));
            Assert.Equal(0, Msg.Send(sliderElement, Sel.Get("accessibilityMaxValue")));
            Assert.Equal(0, Msg.Send(sliderElement, Sel.Get("accessibilityValueDescription")));
            Assert.False(Msg.SendBool(sliderElement, Sel.Get("accessibilityPerformIncrement")));
            Assert.False(Msg.SendBool(sliderElement, Sel.Get("accessibilityPerformDecrement")));
            Assert.Equal(4, slider.Performed.Count);
        }
        finally
        {
            bridge.Clear();
        }
    }

    /// <summary>
    /// A tree reads as an outline and its items as outline rows: each its level, whether it shows the items under it
    /// (which setting the disclosing attribute switches, as VoiceOver does), the made rows it shows directly and the
    /// row it is under; expanding and collapsing are told by the row, and the rows showing by the outline. Every method
    /// is allowed only where the node has what it reads, and a dead row answers nothing.
    /// </summary>
    [Fact]
    public void Tree_elements_read_as_an_outline_of_rows_that_disclose_the_rows_under_them()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var outline = new Node(AccessibilityRole.Tree) { Label = "Elements", ItemCount = 4 };
        const AccessibilityActions Toggle = AccessibilityActions.Expand | AccessibilityActions.Collapse;
        var window = outline.Add(new Node(AccessibilityRole.TreeItem)
        {
            Label = "Window",
            ItemIndex = 0,
            Level = 0,
            States = AccessibilityStates.Expandable | AccessibilityStates.Expanded,
            Actions = Toggle,
        });
        var panel = outline.Add(new Node(AccessibilityRole.TreeItem)
        {
            Label = "Panel",
            ItemIndex = 1,
            Level = 1,
            States = AccessibilityStates.Expandable,
            Actions = Toggle,
        });
        var label = outline.Add(new Node(AccessibilityRole.TreeItem) { Label = "Label", ItemIndex = 2, Level = 1 });
        var other = outline.Add(new Node(AccessibilityRole.TreeItem) { Label = "Other", ItemIndex = 3, Level = 0 });
        tree.Top.Add(outline);
        try
        {
            var outlineElement = Assert.Single(Items(bridge.ChildrenOf(null)));
            Assert.Equal("AXOutline", Read(Msg.Send(outlineElement, Sel.Get("accessibilityRole"))));
            var rows = Items(Msg.Send(outlineElement, Sel.Get("accessibilityRows")));
            Assert.Equal(4, rows.Count);
            Assert.Equal(4, Msg.Send(outlineElement, Sel.Get("accessibilityRowCount")));
            var (windowRow, panelRow, labelRow, otherRow) = (rows[0], rows[1], rows[2], rows[3]);
            Assert.Equal("AXRow", Read(Msg.Send(panelRow, Sel.Get("accessibilityRole"))));
            Assert.Equal("AXOutlineRow", Read(Msg.Send(panelRow, Sel.Get("accessibilitySubrole"))));
            Assert.Equal(1, Msg.Send(panelRow, Sel.Get("accessibilityIndex")));
            Assert.Equal(0, Msg.Send(windowRow, Sel.Get("accessibilityDisclosureLevel")));
            Assert.Equal(1, Msg.Send(labelRow, Sel.Get("accessibilityDisclosureLevel")));
            Assert.True(Msg.SendBool(windowRow, Sel.Get("isAccessibilityDisclosed")));
            Assert.False(Msg.SendBool(panelRow, Sel.Get("isAccessibilityDisclosed")));
            Assert.Equal([panelRow, labelRow], Items(Msg.Send(windowRow, Sel.Get("accessibilityDisclosedRows"))));
            Assert.Empty(Items(Msg.Send(otherRow, Sel.Get("accessibilityDisclosedRows"))));
            Assert.Equal(windowRow, Msg.Send(labelRow, Sel.Get("accessibilityDisclosedByRow")));
            Assert.Equal(0, Msg.Send(otherRow, Sel.Get("accessibilityDisclosedByRow")));

            // Disclosing: only a change is asked of the node.
            Msg.SendVoid(panelRow, Sel.Get("setAccessibilityDisclosed:"), true);
            Msg.SendVoid(windowRow, Sel.Get("setAccessibilityDisclosed:"), true);
            Msg.SendVoid(windowRow, Sel.Get("setAccessibilityDisclosed:"), false);
            Assert.Equal([AccessibilityActions.Expand], panel.Performed);
            Assert.Equal([AccessibilityActions.Collapse], window.Performed);

            // The row tells of its expanding and collapsing; the outline of its rows.
            panel.States |= AccessibilityStates.Expanded;
            bridge.Notify(panel, AccessibilityChanges.States);
            window.States &= ~AccessibilityStates.Expanded;
            bridge.Notify(window, AccessibilityChanges.States);
            bridge.Notify(window, AccessibilityChanges.States);
            bridge.Notify(outline, AccessibilityChanges.Children);
            Assert.Equal(
                [
                    (panelRow, AccessibilityNotification.RowExpanded),
                    (windowRow, AccessibilityNotification.RowCollapsed),
                    (outlineElement, AccessibilityNotification.LayoutChanged),
                    (outlineElement, AccessibilityNotification.RowCountChanged),
                ],
                host.Posted);
            // A row selected is the outline's selected rows changing.
            host.Posted.Clear();
            label.States |= AccessibilityStates.Selected;
            bridge.Notify(label, AccessibilityChanges.States);
            Assert.Equal([(outlineElement, AccessibilityNotification.SelectedChildrenChanged), (outlineElement, AccessibilityNotification.SelectedRowsChanged)], host.Posted);
            Assert.Equal([labelRow], Items(Msg.Send(outlineElement, Sel.Get("accessibilitySelectedRows"))));

            var methods = ObjCRuntime.GetMethodNames(AccessibilityElements.Class.Handle);
            Assert.Contains("accessibilityDisclosedByRow", methods);
            foreach (var (element, node) in new (nint, IAccessibilityNode)[] { (outlineElement, outline), (panelRow, panel), (labelRow, label) })
            {
                foreach (var method in methods)
                {
                    Assert.True(Allowed(element, method) == (AccessibilityBridge.Allows(node, method) ?? true), $"{node.Role} {method}");
                }
            }
            Assert.True(Allowed(panelRow, "setAccessibilityDisclosed:"));
            Assert.False(Allowed(labelRow, "setAccessibilityDisclosed:"));
            Assert.False(Allowed(outlineElement, "accessibilityDisclosureLevel"));

            panel.IsAlive = false;
            Assert.Equal(0, Msg.Send(panelRow, Sel.Get("accessibilityDisclosureLevel")));
            Assert.False(Msg.SendBool(panelRow, Sel.Get("isAccessibilityDisclosed")));
            Assert.Equal(0, Msg.Send(panelRow, Sel.Get("accessibilityDisclosedRows")));
            Assert.Equal(0, Msg.Send(panelRow, Sel.Get("accessibilityDisclosedByRow")));
            Msg.SendVoid(panelRow, Sel.Get("setAccessibilityDisclosed:"), false);
            Assert.Single(panel.Performed);
        }
        finally
        {
            bridge.Clear();
        }
    }

    /// <summary>
    /// A table reads as NSTableView's does: its rows apart from its column headers (sort buttons that say which way the
    /// rows are sorted), its row and column counts, a cell found by its column and row, and each cell's row and column;
    /// selecting a row and changing its rows are told by the table. Every method is allowed only where the node has what
    /// it reads, and a dead part answers nothing.
    /// </summary>
    [Fact]
    public unsafe void Table_elements_read_as_rows_of_cells_under_sort_button_headers()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var table = new Node(AccessibilityRole.Table) { Label = "Files", ItemCount = 50, ColumnCount = 2 };
        var name = table.Add(new Node(AccessibilityRole.ColumnHeader)
        {
            Label = "Name",
            ColumnIndex = 0,
            SortDirection = AccessibilitySortDirection.Descending,
            Actions = AccessibilityActions.Press,
        });
        var size = table.Add(new Node(AccessibilityRole.ColumnHeader) { Label = "Size", ColumnIndex = 1, Actions = AccessibilityActions.Press });
        var first = table.Add(new Node(AccessibilityRole.TableRow) { ItemIndex = 7 });
        var second = table.Add(new Node(AccessibilityRole.TableRow) { ItemIndex = 8 });
        var cells = new List<Node>();
        foreach (var row in new[] { first, second })
        {
            for (var column = 0; column < 2; column++)
            {
                var cell = row.Add(new Node(AccessibilityRole.Cell) { ColumnIndex = column });
                cell.Add(new Node(AccessibilityRole.Text) { Label = $"{row.ItemIndex}:{column}" });
                cells.Add(cell);
            }
        }
        tree.Top.Add(table);
        try
        {
            var tableElement = Assert.Single(Items(bridge.ChildrenOf(null)));
            Assert.Equal("AXTable", Read(Msg.Send(tableElement, Sel.Get("accessibilityRole"))));
            var children = Items(Msg.Send(tableElement, Sel.Get("accessibilityChildren")));
            Assert.Equal(4, children.Count);
            var (nameElement, sizeElement, firstRow, secondRow) = (children[0], children[1], children[2], children[3]);
            Assert.Equal([firstRow, secondRow], Items(Msg.Send(tableElement, Sel.Get("accessibilityRows"))));
            Assert.Equal([firstRow, secondRow], Items(Msg.Send(tableElement, Sel.Get("accessibilityVisibleRows"))));
            Assert.Equal([nameElement, sizeElement], Items(Msg.Send(tableElement, Sel.Get("accessibilityColumnHeaderUIElements"))));
            Assert.Equal(50, Msg.Send(tableElement, Sel.Get("accessibilityRowCount")));
            Assert.Equal(2, Msg.Send(tableElement, Sel.Get("accessibilityColumnCount")));

            // The column headers: sort buttons by their labels, the one the rows are sorted by saying which way.
            Assert.Equal("AXButton", Read(Msg.Send(nameElement, Sel.Get("accessibilityRole"))));
            Assert.Equal("AXSortButton", Read(Msg.Send(nameElement, Sel.Get("accessibilitySubrole"))));
            Assert.Equal("Name", Read(Msg.Send(nameElement, Sel.Get("accessibilityLabel"))));
            Assert.Equal(2, Msg.Send(nameElement, Sel.Get("accessibilitySortDirection")));
            Assert.Equal(0, Msg.Send(sizeElement, Sel.Get("accessibilitySortDirection")));
            name.SortDirection = AccessibilitySortDirection.Ascending;
            Assert.Equal(1, Msg.Send(nameElement, Sel.Get("accessibilitySortDirection")));
            Assert.True(Msg.SendBool(sizeElement, Sel.Get("accessibilityPerformPress")));
            Assert.Equal([AccessibilityActions.Press], size.Performed);

            // The rows: table rows at their index among all, each of cells that know their row and column.
            Assert.Equal("AXRow", Read(Msg.Send(secondRow, Sel.Get("accessibilityRole"))));
            Assert.Equal("AXTableRow", Read(Msg.Send(secondRow, Sel.Get("accessibilitySubrole"))));
            Assert.Equal(8, Msg.Send(secondRow, Sel.Get("accessibilityIndex")));
            var secondCells = Items(Msg.Send(secondRow, Sel.Get("accessibilityChildren")));
            Assert.Equal(2, secondCells.Count);
            Assert.Equal("AXCell", Read(Msg.Send(secondCells[1], Sel.Get("accessibilityRole"))));
            Assert.Equal("{8, 1}", Msg.SendRange(secondCells[1], Sel.Get("accessibilityRowIndexRange")).ToString());
            Assert.Equal("{1, 1}", Msg.SendRange(secondCells[1], Sel.Get("accessibilityColumnIndexRange")).ToString());
            var words = Assert.Single(Items(Msg.Send(secondCells[1], Sel.Get("accessibilityChildren"))));
            Assert.Equal("8:1", Read(Msg.Send(words, Sel.Get("accessibilityValue"))));
            Assert.Equal(secondCells[1], ((delegate* unmanaged<nint, nint, nint, nint, nint>)Msg.Handle)(tableElement, Sel.Get("accessibilityCellForColumn:row:"), 1, 8));
            Assert.Equal(0, ((delegate* unmanaged<nint, nint, nint, nint, nint>)Msg.Handle)(tableElement, Sel.Get("accessibilityCellForColumn:row:"), 1, 9));
            Assert.Equal(0, ((delegate* unmanaged<nint, nint, nint, nint, nint>)Msg.Handle)(tableElement, Sel.Get("accessibilityCellForColumn:row:"), 2, 8));

            // A row selected is the table's selected rows changing; its rows changing is its row count's.
            second.States |= AccessibilityStates.Selected;
            bridge.Notify(second, AccessibilityChanges.States);
            bridge.Notify(table, AccessibilityChanges.Children);
            Assert.Equal(
                [
                    (tableElement, AccessibilityNotification.SelectedChildrenChanged),
                    (tableElement, AccessibilityNotification.SelectedRowsChanged),
                    (tableElement, AccessibilityNotification.LayoutChanged),
                    (tableElement, AccessibilityNotification.RowCountChanged),
                ],
                host.Posted);
            Assert.Equal([secondRow], Items(Msg.Send(tableElement, Sel.Get("accessibilitySelectedRows"))));

            var methods = ObjCRuntime.GetMethodNames(AccessibilityElements.Class.Handle);
            Assert.Contains("accessibilityCellForColumn:row:", methods);
            foreach (var (element, node) in new (nint, IAccessibilityNode)[]
            {
                (tableElement, table), (nameElement, name), (secondRow, second), (secondCells[1], cells[3]), (words, cells[3].Children[0]),
            })
            {
                foreach (var method in methods)
                {
                    Assert.True(Allowed(element, method) == (AccessibilityBridge.Allows(node, method) ?? true), $"{node.Role} {method}");
                }
            }
            Assert.True(Allowed(tableElement, "accessibilityColumnHeaderUIElements"));
            Assert.False(Allowed(secondRow, "accessibilityColumnCount"));
            Assert.True(Allowed(secondCells[1], "accessibilityColumnIndexRange"));
            Assert.False(Allowed(secondRow, "accessibilityColumnIndexRange"));
            Assert.True(Allowed(nameElement, "accessibilitySortDirection"));
            Assert.False(Allowed(secondCells[1], "accessibilitySortDirection"));

            cells[3].IsAlive = false;
            Assert.True(Msg.SendRange(secondCells[1], Sel.Get("accessibilityRowIndexRange")).IsNotFound);
            Assert.True(Msg.SendRange(secondCells[1], Sel.Get("accessibilityColumnIndexRange")).IsNotFound);
            name.IsAlive = false;
            Assert.Equal(0, Msg.Send(nameElement, Sel.Get("accessibilitySortDirection")));
            table.IsAlive = false;
            Assert.Equal(0, Msg.Send(tableElement, Sel.Get("accessibilityColumnCount")));
            Assert.Equal(0, Msg.Send(tableElement, Sel.Get("accessibilityColumnHeaderUIElements")));
        }
        finally
        {
            bridge.Clear();
        }
    }

    /// <summary>A list's rows are all its children, a sidebar's headings among its items, as AppKit's source lists have group rows.</summary>
    [Fact]
    public void A_lists_rows_are_all_its_children_headings_included()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var list = new Node(AccessibilityRole.List) { ItemCount = 2 };
        list.Add(new Node(AccessibilityRole.Text) { Label = "Library" });
        list.Add(new Node(AccessibilityRole.ListItem) { Label = "Books", ItemIndex = 0, States = AccessibilityStates.Selected });
        tree.Top.Add(list);
        try
        {
            var listElement = Assert.Single(Items(bridge.ChildrenOf(null)));
            var children = Items(Msg.Send(listElement, Sel.Get("accessibilityChildren")));
            Assert.Equal(children, Items(Msg.Send(listElement, Sel.Get("accessibilityRows"))));
            Assert.Equal([children[1]], Items(Msg.Send(listElement, Sel.Get("accessibilitySelectedRows"))));
        }
        finally
        {
            bridge.Clear();
        }
    }

    private static double Number(nint element, string selector)
    {
        var number = Msg.Send(element, Sel.Get(selector));
        Assert.True(Msg.SendBool(number, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSNumber")), selector);
        return Msg.SendDouble(number, Sel.Get("doubleValue"));
    }

    [Fact]
    public void Static_text_reads_its_words_as_its_value_and_has_no_label_to_read_twice()
    {
        var text = new Node(AccessibilityRole.Text) { Label = "Hello" };
        Assert.Null(AccessibilityBridge.LabelOf(text));
        Assert.Equal("Hello", AccessibilityBridge.ValueOf(text));
        var field = new Node(AccessibilityRole.TextField) { Label = "Name", Value = "Ada" };
        Assert.Equal("Name", AccessibilityBridge.LabelOf(field));
        Assert.Equal("Ada", AccessibilityBridge.ValueOf(field));
    }

    [Fact]
    public unsafe void An_element_whose_view_closed_or_node_died_answers_with_nothing()
    {
        using var pool = AutoreleasePool.Push();
        var peer = new AccessibilityPeer(new AccessibilityBridge(new Host { IsOpen = false }), new Node { Label = "Gone" });
        var element = AccessibilityElements.Class.CreateInstance(peer);
        try
        {
            // Its view closed: the node is alive, but nothing is read from a closed view.
            Assert.Equal(0, Msg.Send(element, Sel.Get("accessibilityLabel")));
            Assert.Equal(0, Msg.Send(element, Sel.Get("accessibilityRole")));
            Assert.False(Msg.SendBool(element, Sel.Get("isAccessibilityElement")));
            Assert.False(Msg.SendBool(element, Sel.Get("accessibilityPerformPress")));
            Assert.Equal(0, Msg.Send(element, Sel.Get("accessibilityChildren")));
            Assert.True(Msg.SendRange(element, Sel.Get("accessibilitySelectedTextRange")).IsNotFound);
            // NSAccessibilityElement has no action methods: the element answers them alone, never calling up into an
            // Objective-C exception that would end the process.
            Assert.Equal(0, Msg.Send(Msg.Send(element, Sel.Get("accessibilityActionNames")), Sel.Get("count")));
            Msg.SendVoid(element, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXPress"));
            Assert.False(string.IsNullOrEmpty(NSString.ToManaged(Msg.Send(element, Sel.Get("accessibilityActionDescription:"), NSString.Create("AXPress")))));
            var frame = ((delegate* unmanaged<nint, nint, CGRect>)Msg.Handle)(element, Sel.Get("accessibilityFrame"));
            Assert.Equal(0, frame.Width);
            // Open again, it answers; once the node dies it doesn't.
            ((Host)peer.Bridge.Host).IsOpen = true;
            Assert.True(Msg.SendBool(element, Sel.Get("isAccessibilityElement")));
            ((Node)peer.Node!).IsAlive = false;
            Assert.False(Msg.SendBool(element, Sel.Get("isAccessibilityElement")));
            Assert.Equal(0, Msg.Send(element, Sel.Get("accessibilityLabel")));
            ((Node)peer.Node!).IsAlive = true;
            AccessibilityElements.Class.ClearPeer(element);
            Assert.False(Msg.SendBool(element, Sel.Get("isAccessibilityElement")));
        }
        finally
        {
            AccessibilityElements.Class.ClearPeer(element);
            ObjCRuntime.objc_release(element);
        }
    }

    private static string? Read(nint nsString) => nsString == 0 ? null : NSString.ToManaged(nsString);

    private static List<nint> Items(nint array)
    {
        var items = new List<nint>();
        if (array == 0) return items;
        var count = (int)Msg.Send(array, Sel.Get("count"));
        for (var i = 0; i < count; i++) items.Add(Msg.Send(array, Sel.Get("objectAtIndex:"), i));
        return items;
    }

    private static unsafe CGRect RectOf(nint element, string selector) =>
        ((delegate* unmanaged<nint, nint, CGRect>)Msg.Handle)(element, Sel.Get(selector));

    private static unsafe NSRange RangeOf(nint element, string selector, nint argument) =>
        ((delegate* unmanaged<nint, nint, nint, NSRange>)Msg.Handle)(element, Sel.Get(selector), argument);

    private static bool Allowed(nint element, string selector) => Msg.SendBool(element, Sel.Get("isAccessibilitySelectorAllowed:"), Sel.Get(selector));

    /// <summary>
    /// Every method of <c>CisAccessibilityElement</c>, called as AppKit calls it on real elements of live nodes: a list
    /// of rows holding static text, a button, a multi-line text area and a password field.
    /// </summary>
    [Fact]
    public unsafe void Elements_answer_every_method_from_their_live_nodes()
    {
        using var pool = AutoreleasePool.Push();
        using var host = new Host(realElements: true);
        var tree = new Tree();
        host.Tree = tree;
        var bridge = new AccessibilityBridge(host);
        var list = new Node(AccessibilityRole.List)
        {
            Label = "Items",
            ItemCount = 10_000,
            Actions = AccessibilityActions.ScrollForward | AccessibilityActions.ScrollBackward,
            Bounds = new Rect(0, 0, 200, 100),
        };
        var row = list.Add(new Node(AccessibilityRole.ListItem) { ItemIndex = 4, Bounds = new Rect(0, 40, 200, 20), Actions = AccessibilityActions.ScrollIntoView });
        row.Add(new Node(AccessibilityRole.Text) { Label = "Row 4", Bounds = new Rect(4, 40, 50, 20) });
        list.Add(new Node(AccessibilityRole.ListItem) { ItemIndex = 5, Bounds = new Rect(0, 60, 200, 20), States = AccessibilityStates.Selected });
        var button = new Node { Label = "Apply", Actions = AccessibilityActions.Press | AccessibilityActions.Focus, States = AccessibilityStates.Focusable, Bounds = new Rect(210, 0, 60, 24) };
        var notes = new Text("one\ntwo") { Selection = new TextRange(4, 7) };
        var area = new Node(AccessibilityRole.TextArea)
        {
            Label = "Notes",
            Value = "one\ntwo",
            Text = notes,
            Actions = AccessibilityActions.Focus,
            States = AccessibilityStates.Focusable | AccessibilityStates.Focused,
            Bounds = new Rect(0, 110, 200, 40),
        };
        var password = new Node(AccessibilityRole.TextField) { Value = "••", Text = new Text("••"), States = AccessibilityStates.Protected | AccessibilityStates.Disabled };
        tree.Top.AddRange([list, button, area, password]);
        tree.FocusedNode = area;
        try
        {
            // The view's questions: its children, what is at a point, what has focus.
            var top = Items(bridge.ChildrenOf(null));
            Assert.Equal(4, top.Count);
            var (listElement, buttonElement, areaElement, passwordElement) = (top[0], top[1], top[2], top[3]);
            Assert.Equal(areaElement, bridge.Focused());
            tree.At = point => point.X >= 210 ? button : null;
            Assert.Equal(buttonElement, bridge.HitTest(new CGPoint(1220, 1490)));
            Assert.Equal(0, bridge.HitTest(new CGPoint(1010, 1490)));

            // Roles, subroles, labels and values.
            Assert.Equal("AXList", Read(Msg.Send(listElement, Sel.Get("accessibilityRole"))));
            Assert.Equal("AXButton", Read(Msg.Send(buttonElement, Sel.Get("accessibilityRole"))));
            Assert.Equal("AXTextArea", Read(Msg.Send(areaElement, Sel.Get("accessibilityRole"))));
            Assert.Equal("AXTextField", Read(Msg.Send(passwordElement, Sel.Get("accessibilityRole"))));
            Assert.Equal("AXSecureTextField", Read(Msg.Send(passwordElement, Sel.Get("accessibilitySubrole"))));
            Assert.Null(Read(Msg.Send(buttonElement, Sel.Get("accessibilitySubrole"))));
            Assert.Equal("Apply", Read(Msg.Send(buttonElement, Sel.Get("accessibilityLabel"))));
            Assert.Null(Read(Msg.Send(buttonElement, Sel.Get("accessibilityValue"))));
            Assert.Equal("Notes", Read(Msg.Send(areaElement, Sel.Get("accessibilityLabel"))));
            Assert.Equal("one\ntwo", Read(Msg.Send(areaElement, Sel.Get("accessibilityValue"))));

            // The list: its rows, their indices among all items, and their static text.
            Assert.Equal(10_000, Msg.Send(listElement, Sel.Get("accessibilityRowCount")));
            var rows = Items(Msg.Send(listElement, Sel.Get("accessibilityChildren")));
            Assert.Equal(rows, Items(Msg.Send(listElement, Sel.Get("accessibilityRows"))));
            Assert.Equal(rows, Items(Msg.Send(listElement, Sel.Get("accessibilityVisibleRows"))));
            Assert.Equal(2, rows.Count);
            Assert.Equal("AXRow", Read(Msg.Send(rows[0], Sel.Get("accessibilityRole"))));
            Assert.Equal(4, Msg.Send(rows[0], Sel.Get("accessibilityIndex")));
            Assert.Equal(5, Msg.Send(rows[1], Sel.Get("accessibilityIndex")));
            Assert.Equal(-1, Msg.Send(buttonElement, Sel.Get("accessibilityIndex")));
            var words = Assert.Single(Items(Msg.Send(rows[0], Sel.Get("accessibilityChildren"))));
            Assert.Equal("AXStaticText", Read(Msg.Send(words, Sel.Get("accessibilityRole"))));
            Assert.Equal("Row 4", Read(Msg.Send(words, Sel.Get("accessibilityValue"))));
            Assert.Null(Read(Msg.Send(words, Sel.Get("accessibilityLabel"))));
            Assert.Empty(Items(Msg.Send(rows[1], Sel.Get("accessibilityChildren"))));

            // Selection: the row selected reads so, and the list answers it as its selected rows and children.
            Assert.False(Msg.SendBool(rows[0], Sel.Get("isAccessibilitySelected")));
            Assert.True(Msg.SendBool(rows[1], Sel.Get("isAccessibilitySelected")));
            Assert.Equal([rows[1]], Items(Msg.Send(listElement, Sel.Get("accessibilitySelectedRows"))));
            Assert.Equal([rows[1]], Items(Msg.Send(listElement, Sel.Get("accessibilitySelectedChildren"))));
            Assert.Empty(Items(Msg.Send(rows[0], Sel.Get("accessibilitySelectedChildren"))));
            Assert.True(Allowed(listElement, "accessibilitySelectedRows"));
            Assert.False(Allowed(buttonElement, "accessibilitySelectedRows"));

            // Parents: a node's parent's element, and for the top level the view's unignored ancestor.
            Assert.Equal(rows[0], Msg.Send(words, Sel.Get("accessibilityParent")));
            Assert.Equal(listElement, Msg.Send(rows[0], Sel.Get("accessibilityParent")));
            Assert.Equal(host.TopLevelParent, Msg.Send(listElement, Sel.Get("accessibilityParent")));
            Assert.Equal(host.WindowElement, Msg.Send(words, Sel.Get("accessibilityWindow")));
            Assert.Equal(host.WindowElement, Msg.Send(words, Sel.Get("accessibilityTopLevelUIElement")));

            // Frames are on the screen, y up.
            Assert.Equal(new CGRect(1210, 1476, 60, 24), RectOf(buttonElement, "accessibilityFrame"));
            Assert.Equal(new CGRect(1000, 1440, 200, 20), RectOf(rows[0], "accessibilityFrame"));
            // Hit testing an element asks the tree; where no node is, the element answers itself.
            Assert.Equal(buttonElement, Msg.Send(listElement, Sel.Get("accessibilityHitTest:"), new CGPoint(1220, 1490)));
            Assert.Equal(listElement, Msg.Send(listElement, Sel.Get("accessibilityHitTest:"), new CGPoint(1010, 1490)));

            // States.
            Assert.True(Msg.SendBool(buttonElement, Sel.Get("isAccessibilityElement")));
            Assert.True(Msg.SendBool(buttonElement, Sel.Get("isAccessibilityEnabled")));
            Assert.False(Msg.SendBool(passwordElement, Sel.Get("isAccessibilityEnabled")));
            Assert.True(Msg.SendBool(areaElement, Sel.Get("isAccessibilityFocused")));
            Assert.False(Msg.SendBool(buttonElement, Sel.Get("isAccessibilityFocused")));
            Assert.True(Msg.SendBool(passwordElement, Sel.Get("isAccessibilityProtectedContent")));
            Assert.False(Msg.SendBool(areaElement, Sel.Get("isAccessibilityProtectedContent")));

            // Actions: pressing, focusing, and the scrolling the protocol has no method for.
            Assert.True(Msg.SendBool(buttonElement, Sel.Get("accessibilityPerformPress")));
            Assert.False(Msg.SendBool(listElement, Sel.Get("accessibilityPerformPress")));
            Msg.SendVoid(buttonElement, Sel.Get("setAccessibilityFocused:"), true);
            Msg.SendVoid(buttonElement, Sel.Get("setAccessibilityFocused:"), false);
            Assert.Equal([AccessibilityActions.Press, AccessibilityActions.Focus], button.Performed);
            var listActions = Items(Msg.Send(listElement, Sel.Get("accessibilityActionNames"))).Select(Read).ToList();
            Assert.Contains("AXScrollDownByPage", listActions);
            Assert.Contains("AXScrollUpByPage", listActions);
            Assert.DoesNotContain("AXScrollToVisible", listActions);
            Assert.DoesNotContain("AXPress", listActions);
            Assert.Contains("AXScrollToVisible", Items(Msg.Send(rows[0], Sel.Get("accessibilityActionNames"))).Select(Read));
            Assert.Contains("AXPress", Items(Msg.Send(buttonElement, Sel.Get("accessibilityActionNames"))).Select(Read));
            Msg.SendVoid(listElement, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXScrollDownByPage"));
            Msg.SendVoid(listElement, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXScrollUpByPage"));
            Msg.SendVoid(rows[0], Sel.Get("accessibilityPerformAction:"), NSString.Create("AXScrollToVisible"));
            Assert.Equal([AccessibilityActions.ScrollForward, AccessibilityActions.ScrollBackward], list.Performed);
            Assert.Equal([AccessibilityActions.ScrollIntoView], row.Performed);
            // Pressing by name presses; a name the node doesn't do, or nobody knows, does nothing.
            Msg.SendVoid(buttonElement, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXPress"));
            Msg.SendVoid(buttonElement, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXScrollDownByPage"));
            Msg.SendVoid(buttonElement, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXRaise"));
            Assert.Equal([AccessibilityActions.Press, AccessibilityActions.Focus, AccessibilityActions.Press], button.Performed);
            foreach (var (name, _) in AccessibilityBridge.ActionNames)
            {
                Assert.False(string.IsNullOrEmpty(Read(Msg.Send(listElement, Sel.Get("accessibilityActionDescription:"), NSString.Create(name)))), name);
            }

            // What AppKit may ask, by the node.
            Assert.True(Allowed(buttonElement, "accessibilityPerformPress"));
            Assert.False(Allowed(listElement, "accessibilityPerformPress"));
            Assert.True(Allowed(listElement, "accessibilityRowCount"));
            Assert.False(Allowed(buttonElement, "accessibilityRowCount"));
            Assert.True(Allowed(words, "accessibilityValue"));
            Assert.True(Allowed(areaElement, "accessibilityStringForRange:"));
            Assert.False(Allowed(buttonElement, "accessibilityStringForRange:"));
            // What the bridge doesn't decide, AppKit does, and it allows every other method the element has on every node.
            Assert.True(Allowed(buttonElement, "accessibilityLabel"));
            var nodes = new (nint Element, IAccessibilityNode Node)[]
            {
                (listElement, list), (rows[0], row), (words, row.Children[0]), (buttonElement, button), (areaElement, area), (passwordElement, password),
            };
            var methods = ObjCRuntime.GetMethodNames(AccessibilityElements.Class.Handle);
            Assert.Contains("accessibilityRowCount", methods);
            foreach (var (element, node) in nodes)
            {
                foreach (var method in methods)
                {
                    Assert.True(Allowed(element, method) == (AccessibilityBridge.Allows(node, method) ?? true), $"{node.Role} {method}");
                }
            }

            // Text: length, selection, lines, strings, frames and positions.
            Assert.Equal(7, Msg.Send(areaElement, Sel.Get("accessibilityNumberOfCharacters")));
            Assert.Equal("two", Read(Msg.Send(areaElement, Sel.Get("accessibilitySelectedText"))));
            Assert.Equal("{4, 3}", Msg.SendRange(areaElement, Sel.Get("accessibilitySelectedTextRange")).ToString());
            Assert.Equal("{0, 7}", Msg.SendRange(areaElement, Sel.Get("accessibilityVisibleCharacterRange")).ToString());
            Assert.Equal(1, Msg.Send(areaElement, Sel.Get("accessibilityInsertionPointLineNumber")));
            ((delegate* unmanaged<nint, nint, NSRange, void>)Msg.Handle)(areaElement, Sel.Get("setAccessibilitySelectedTextRange:"), new NSRange(1, 2));
            Assert.Equal(new TextRange(1, 3), notes.Selection);
            // A range past the end is cut to the text.
            ((delegate* unmanaged<nint, nint, NSRange, void>)Msg.Handle)(areaElement, Sel.Get("setAccessibilitySelectedTextRange:"), new NSRange(5, 100));
            Assert.Equal(new TextRange(5, 7), notes.Selection);
            Assert.Equal("ne", Read(((delegate* unmanaged<nint, nint, NSRange, nint>)Msg.Handle)(areaElement, Sel.Get("accessibilityStringForRange:"), new NSRange(1, 2))));
            Assert.Equal(0, Msg.Send(areaElement, Sel.Get("accessibilityLineForIndex:"), 2));
            Assert.Equal(1, Msg.Send(areaElement, Sel.Get("accessibilityLineForIndex:"), 5));
            Assert.Equal(1, Msg.Send(areaElement, Sel.Get("accessibilityLineForIndex:"), 99));
            Assert.Equal("{0, 4}", RangeOf(areaElement, "accessibilityRangeForLine:", 0).ToString());
            Assert.Equal("{4, 3}", RangeOf(areaElement, "accessibilityRangeForLine:", 1).ToString());
            Assert.True(RangeOf(areaElement, "accessibilityRangeForLine:", 2).IsNotFound);
            Assert.True(RangeOf(areaElement, "accessibilityRangeForLine:", -1).IsNotFound);
            var frame = ((delegate* unmanaged<nint, nint, NSRange, CGRect>)Msg.Handle)(areaElement, Sel.Get("accessibilityFrameForRange:"), new NSRange(5, 2));
            Assert.Equal(new CGRect(1010, 1460, 20, 20), frame);
            var atPoint = ((delegate* unmanaged<nint, nint, CGPoint, NSRange>)Msg.Handle)(areaElement, Sel.Get("accessibilityRangeForPosition:"), new CGPoint(1015, 1465));
            Assert.Equal("{5, 1}", atPoint.ToString());
            var atEnd = ((delegate* unmanaged<nint, nint, CGPoint, NSRange>)Msg.Handle)(areaElement, Sel.Get("accessibilityRangeForPosition:"), new CGPoint(1095, 1465));
            Assert.Equal("{7, 0}", atEnd.ToString());
            // Text methods on an element without text answer with nothing.
            Assert.Equal(0, Msg.Send(buttonElement, Sel.Get("accessibilityNumberOfCharacters")));
            Assert.True(Msg.SendRange(buttonElement, Sel.Get("accessibilitySelectedTextRange")).IsNotFound);

            // A row that ends is gone for good: its element answers nothing, and the removal releases it.
            row.IsAlive = false;
            ((Node)row.Children[0]).IsAlive = false;
            Assert.False(Msg.SendBool(rows[0], Sel.Get("isAccessibilityElement")));
            Assert.Equal(0, Msg.Send(words, Sel.Get("accessibilityParent")));
            list.Children.RemoveAt(0);
            bridge.Notify(row, AccessibilityChanges.Removed);
            Assert.Contains(rows[0], host.Released);
            Assert.Contains(words, host.Released);
            Assert.Equal([rows[1]], Items(Msg.Send(listElement, Sel.Get("accessibilityChildren"))));

            // Once the view closes, nothing answers.
            host.IsOpen = false;
            Assert.Equal(0, Msg.Send(buttonElement, Sel.Get("accessibilityLabel")));
            Assert.Equal(0, Msg.Send(listElement, Sel.Get("accessibilityChildren")));
        }
        finally
        {
            bridge.Clear();
        }
    }
}
