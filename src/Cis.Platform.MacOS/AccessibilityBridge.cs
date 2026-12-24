using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>The notifications the bridge posts, each one of AppKit's <c>NSAccessibility…Notification</c>s.</summary>
internal enum AccessibilityNotification
{
    /// <summary><c>NSAccessibilityUIElementDestroyedNotification</c>.</summary>
    Destroyed,

    /// <summary><c>NSAccessibilityValueChangedNotification</c>.</summary>
    ValueChanged,

    /// <summary><c>NSAccessibilityTitleChangedNotification</c>.</summary>
    TitleChanged,

    /// <summary><c>NSAccessibilitySelectedTextChangedNotification</c>.</summary>
    SelectedTextChanged,

    /// <summary><c>NSAccessibilityLayoutChangedNotification</c>.</summary>
    LayoutChanged,

    /// <summary><c>NSAccessibilityFocusedUIElementChangedNotification</c>.</summary>
    FocusChanged,

    /// <summary><c>NSAccessibilityRowCountChangedNotification</c>.</summary>
    RowCountChanged,

    /// <summary><c>NSAccessibilitySelectedChildrenChangedNotification</c>.</summary>
    SelectedChildrenChanged,

    /// <summary><c>NSAccessibilitySelectedRowsChangedNotification</c>.</summary>
    SelectedRowsChanged,

    /// <summary><c>NSAccessibilityRowExpandedNotification</c>.</summary>
    RowExpanded,

    /// <summary><c>NSAccessibilityRowCollapsedNotification</c>.</summary>
    RowCollapsed,
}

/// <summary>
/// What the <see cref="AccessibilityBridge"/> and its elements need of the view and AppKit: the tree, the screen's
/// coordinates, and making, releasing and announcing elements.
/// </summary>
internal interface IAccessibilityHost
{
    /// <summary>
    /// Whether the view is open and its application hasn't failed; once not, every element answers with nothing.
    /// </summary>
    bool IsOpen { get; }

    /// <summary>The handler's tree, or null.</summary>
    IAccessibilityTree? Tree { get; }

    /// <summary>The window, for <c>accessibilityWindow</c>.</summary>
    nint WindowElement { get; }

    /// <summary>What a top-level node's parent is: the view's nearest ancestor AppKit doesn't ignore.</summary>
    nint TopLevelParent { get; }

    /// <summary>A rectangle in the view (y down) on the screen (AppKit's, y up).</summary>
    CGRect ToScreen(Rect rect);

    /// <summary>A point on the screen in the view.</summary>
    Point FromScreen(CGPoint point);

    /// <summary>Makes the Objective-C element for <paramref name="peer"/>, retained once for the bridge.</summary>
    nint CreateElement(AccessibilityPeer peer);

    /// <summary>Unlinks an element from its peer (it answers with nothing from now on) and releases the bridge's retain.</summary>
    void ReleaseElement(nint element);

    /// <summary>Posts <paramref name="notification"/> for <paramref name="element"/> (the view when 0).</summary>
    void Post(nint element, AccessibilityNotification notification);
}

/// <summary>
/// The Objective-C object standing for one accessibility node, as long as the node lives. Once it dies the object stays
/// valid (assistive technology may keep it) but answers with nothing.
/// </summary>
internal sealed class AccessibilityPeer(AccessibilityBridge bridge, IAccessibilityNode node)
{
    public AccessibilityBridge Bridge { get; } = bridge;

    /// <summary>The node, or null once it died.</summary>
    public IAccessibilityNode? Node { get; private set; } = node;

    public nint Element { get; internal set; }

    /// <summary>Whether the node was selected when AppKit last heard: a change of it is told to its parent.</summary>
    public bool WasSelected { get; set; }

    /// <summary>Whether the node (an item of a tree) was expanded when AppKit last heard.</summary>
    public bool WasExpanded { get; set; }

    internal void Kill() => Node = null;
}

/// <summary>
/// Keeps an Objective-C element for each accessibility node AppKit has asked about, and turns the handler's notices into
/// AppKit's notifications.
/// </summary>
/// <remarks>
/// Elements are made when AppKit first meets a node (as a child, a parent, at a point, focused) and released when the
/// node dies: a removal notice sweeps every element whose node is no longer alive, which covers the removed node's whole
/// subtree. Notices about nodes AppKit never met are dropped, since it reads them afresh when it does.
/// </remarks>
internal sealed class AccessibilityBridge(IAccessibilityHost host)
{
    private readonly Dictionary<IAccessibilityNode, AccessibilityPeer> _peers = new(ReferenceEqualityComparer.Instance);
    private readonly List<IAccessibilityNode> _dead = new();

    public IAccessibilityHost Host => host;

    /// <summary>How many elements are alive.</summary>
    public int Count => _peers.Count;

    /// <summary>The element standing for <paramref name="node"/>, made on first use; 0 for none or a dead node.</summary>
    public nint ElementOf(IAccessibilityNode? node)
    {
        if (node is not { IsAlive: true }) return 0;
        if (_peers.TryGetValue(node, out var peer)) return peer.Element;
        peer = new AccessibilityPeer(this, node)
        {
            WasSelected = (node.States & AccessibilityStates.Selected) != 0,
            WasExpanded = (node.States & AccessibilityStates.Expanded) != 0,
        };
        peer.Element = host.CreateElement(peer);
        _peers.Add(node, peer);
        return peer.Element;
    }

    /// <summary>The element of the node's parent, or for a top-level node the view's nearest ancestor AppKit doesn't ignore.</summary>
    public nint ParentOf(IAccessibilityNode node) => node.Parent is { } parent ? ElementOf(parent) : host.TopLevelParent;

    /// <summary>
    /// The elements of the node's children (the top level's when null), or of those selected only, as an
    /// autoreleased array; 0 without a tree.
    /// </summary>
    public nint ChildrenOf(IAccessibilityNode? node, bool selectedOnly = false)
    {
        if (host.Tree is not { } tree) return 0;
        var nodes = new List<IAccessibilityNode>();
        if (node is null) tree.GetChildren(nodes);
        else node.GetChildren(nodes);
        var array = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("arrayWithCapacity:"), nodes.Count);
        foreach (var child in nodes)
        {
            if (selectedOnly && (child.States & AccessibilityStates.Selected) == 0) continue;
            if (ElementOf(child) is var element && element != 0) Msg.SendVoid(array, Sel.Get("addObject:"), element);
        }
        // A web page's own elements are WebKit's, below the view it draws in.
        if (!selectedOnly && PageOf(node) is var page && page != 0) Msg.SendVoid(array, Sel.Get("addObject:"), page);
        return array;
    }

    // The view of the web page a node shows, or 0.
    private static nint PageOf(IAccessibilityNode? node) => node?.WebView is MacWebView { IsShown: true } web ? web.NativeView : 0;

    /// <summary>
    /// The elements of a list's, tree's or table's rows, or of those selected only, as an autoreleased array; 0 without
    /// a tree. A list's and a tree's rows are all their children (a sidebar's headings among its items, as AppKit's
    /// source lists have their group rows); a table's are its children but its column headers.
    /// </summary>
    public nint RowsOf(IAccessibilityNode node, bool selectedOnly = false) =>
        ElementsOf(node, (node.Role == AccessibilityRole.Table, selectedOnly) switch
        {
            (true, false) => static child => child.Role != AccessibilityRole.ColumnHeader,
            (true, true) => static child => child.Role != AccessibilityRole.ColumnHeader && IsSelected(child),
            (false, false) => static _ => true,
            (false, true) => IsSelected,
        });

    /// <summary>The elements of a table's column headers, in column order, as an autoreleased array; 0 without a tree.</summary>
    public nint ColumnHeadersOf(IAccessibilityNode node) => ElementsOf(node, static child => child.Role == AccessibilityRole.ColumnHeader);

    /// <summary>The element of a table's cell in <paramref name="column"/> of the row at <paramref name="row"/>, or 0 when that row isn't made.</summary>
    public nint CellOf(IAccessibilityNode node, nint column, nint row) => host.Tree is null ? 0 : ElementOf(Cell(node, column, row));

    /// <summary>The cell among a table's rows made in <paramref name="column"/> of the row at <paramref name="row"/>, or null.</summary>
    public static IAccessibilityNode? Cell(IAccessibilityNode table, nint column, nint row)
    {
        var rows = new List<IAccessibilityNode>();
        table.GetChildren(rows);
        foreach (var each in rows)
        {
            if (each.Role != AccessibilityRole.TableRow || each.ItemIndex != row) continue;
            var cells = new List<IAccessibilityNode>();
            each.GetChildren(cells);
            foreach (var cell in cells)
            {
                if (cell.Role == AccessibilityRole.Cell && cell.ColumnIndex == column) return cell;
            }
            return null;
        }
        return null;
    }

    /// <summary>
    /// A table cell's place in its table as AppKit reads it (<c>accessibilityRowIndexRange</c>,
    /// <c>accessibilityColumnIndexRange</c>): one row, its row's index, and one column, its own; not found where unknown.
    /// </summary>
    public static (NSRange Row, NSRange Column) CellRanges(IAccessibilityNode cell)
    {
        var row = cell.Parent?.ItemIndex ?? -1;
        var column = cell.ColumnIndex;
        return (row < 0 ? NSRange.Empty : new NSRange((nuint)row, 1), column < 0 ? NSRange.Empty : new NSRange((nuint)column, 1));
    }

    /// <summary>
    /// A column header's sort direction as AppKit reads it (<c>NSAccessibilitySortDirection</c>): 1 ascending, 2
    /// descending, 0 (unknown) when the rows aren't sorted by its column.
    /// </summary>
    public static nint SortDirectionOf(IAccessibilityNode node) => node.SortDirection switch
    {
        AccessibilitySortDirection.Ascending => 1,
        AccessibilitySortDirection.Descending => 2,
        _ => 0,
    };

    private static bool IsSelected(IAccessibilityNode node) => (node.States & AccessibilityStates.Selected) != 0;

    private nint ElementsOf(IAccessibilityNode node, Func<IAccessibilityNode, bool> include)
    {
        if (host.Tree is null) return 0;
        var nodes = new List<IAccessibilityNode>();
        node.GetChildren(nodes);
        var array = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("arrayWithCapacity:"), nodes.Count);
        foreach (var child in nodes)
        {
            if (include(child) && ElementOf(child) is var element && element != 0) Msg.SendVoid(array, Sel.Get("addObject:"), element);
        }
        return array;
    }

    /// <summary>
    /// The elements of the items a tree's item shows under it, as an autoreleased array: those made, after it among its
    /// siblings, a level deeper, up to the next one at its level or above; 0 without a tree.
    /// </summary>
    public nint DisclosedRowsOf(IAccessibilityNode node)
    {
        if (host.Tree is null) return 0;
        var siblings = SiblingsOf(node);
        var rows = new List<IAccessibilityNode>();
        DisclosedRows(node, siblings, rows);
        var array = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("arrayWithCapacity:"), rows.Count);
        foreach (var row in rows)
        {
            if (ElementOf(row) is var element && element != 0) Msg.SendVoid(array, Sel.Get("addObject:"), element);
        }
        return array;
    }

    /// <summary>The element of the item a tree's item is under (the nearest made before it a level up), or 0 at the top.</summary>
    public nint DisclosedByRowOf(IAccessibilityNode node) => host.Tree is null ? 0 : ElementOf(DisclosingRow(node, SiblingsOf(node)));

    private static List<IAccessibilityNode> SiblingsOf(IAccessibilityNode node)
    {
        var siblings = new List<IAccessibilityNode>();
        node.Parent?.GetChildren(siblings);
        return siblings;
    }

    /// <summary>Adds the items among <paramref name="siblings"/> that <paramref name="node"/> shows under it, directly.</summary>
    public static void DisclosedRows(IAccessibilityNode node, List<IAccessibilityNode> siblings, List<IAccessibilityNode> rows)
    {
        var level = node.Level;
        var at = siblings.IndexOf(node);
        if (level < 0 || at < 0) return;
        for (var i = at + 1; i < siblings.Count; i++)
        {
            var sibling = siblings[i].Level;
            if (sibling <= level) break;
            if (sibling == level + 1) rows.Add(siblings[i]);
        }
    }

    /// <summary>The item among <paramref name="siblings"/> that <paramref name="node"/> is directly under, or null.</summary>
    public static IAccessibilityNode? DisclosingRow(IAccessibilityNode node, List<IAccessibilityNode> siblings)
    {
        var level = node.Level;
        var at = siblings.IndexOf(node);
        if (level <= 0 || at < 0) return null;
        for (var i = at - 1; i >= 0; i--)
        {
            var sibling = siblings[i].Level;
            if (sibling == level - 1) return siblings[i];
            if (sibling < level - 1) return null;
        }
        return null;
    }

    /// <summary>Shows or hides the items under a tree's item, as AppKit's setter of the disclosing attribute asks.</summary>
    public static void SetDisclosed(IAccessibilityNode node, bool disclosed)
    {
        var expanded = (node.States & AccessibilityStates.Expanded) != 0;
        if (expanded != disclosed) node.Perform(disclosed ? AccessibilityActions.Expand : AccessibilityActions.Collapse);
    }

    /// <summary>
    /// Sets an editable's text as AppKit's setter of the value asks (<c>setAccessibilityValue:</c> with a string), for a
    /// text field or area that offers it; other nodes ignore it.
    /// </summary>
    public static void SetText(IAccessibilityNode node, string text)
    {
        if (node.Role is AccessibilityRole.TextField or AccessibilityRole.TextArea) node.SetValue(text);
    }

    /// <summary>
    /// Sets a slider's or splitter's number as AppKit's setter of the value asks (<c>setAccessibilityValue:</c> with a
    /// number); other nodes, a progress indicator's included, ignore it.
    /// </summary>
    public static void SetNumber(IAccessibilityNode node, double number)
    {
        if (node.Role is AccessibilityRole.Slider or AccessibilityRole.Splitter) node.SetValue(number);
    }

    /// <summary>The element of the deepest node at a point on the screen, or 0.</summary>
    public nint HitTest(CGPoint screen)
    {
        if (host.Tree is not { } tree || tree.NodeAt(host.FromScreen(screen)) is not { } node) return 0;
        var page = PageOf(node);
        return page != 0 && Msg.Send(page, Sel.Get("accessibilityHitTest:"), screen) is var hit && hit != 0 ? hit : ElementOf(node);
    }

    /// <summary>The element of the node that has focus as AppKit is told it (<see cref="FocusNode"/>), or 0.</summary>
    public nint Focused() => ElementOf(FocusNode());

    /// <summary>Whether <paramref name="node"/> has focus as AppKit is told it.</summary>
    public bool HasFocus(IAccessibilityNode node) => ReferenceEquals(node, FocusNode());

    // The focused node told last, the item in it the keys acted on, and whether that item was told as having focus.
    private IAccessibilityNode? _toldFocus;
    private IAccessibilityNode? _toldFocusedItem;
    private bool _toldItem;

    /// <summary>
    /// The node that has focus: the focused one, or the item in it the keys act on
    /// (<see cref="IAccessibilityTree.FocusedItem"/>) where nothing else would say which that is. AppKit's lists,
    /// outlines and tables keep focus and tell the row by its being selected, and tabs are told alike; but a row the
    /// keys moved to without selecting it, a day of a calendar and a segment (whose radio buttons take focus in AppKit)
    /// are heard only as what has focus. Once an item in a control was told so, the next ones are too, selected or not,
    /// until focus leaves the control: going back to it would have it read again from its name.
    /// </summary>
    private IAccessibilityNode? FocusNode()
    {
        if (host.Tree is not { Focused: { } focused } tree) return null;
        if (tree.FocusedItem is not { IsAlive: true } item) return focused;
        var told = _toldItem && ReferenceEquals(focused, _toldFocus);
        var chosen = (item.States & AccessibilityStates.Selected) != 0 &&
            focused.Role is AccessibilityRole.List or AccessibilityRole.Tree or AccessibilityRole.Table or AccessibilityRole.TabGroup;
        return chosen && !told ? focused : item;
    }

    /// <summary>
    /// Focus moved to <paramref name="node"/>, or the keys to another item in it, which is told only where the item is
    /// what has focus (<see cref="FocusNode"/>): told as the control's, it would have the control read again.
    /// </summary>
    private void NotifyFocus(IAccessibilityNode? node)
    {
        var item = host.Tree?.FocusedItem;
        var within = node is not null && ReferenceEquals(node, _toldFocus) && !ReferenceEquals(item, _toldFocusedItem);
        // Asked before what was told last changes: it decides whether an item goes on being told.
        var focus = node is null ? null : FocusNode() ?? node;
        _toldFocus = node;
        _toldFocusedItem = item;
        _toldItem = focus is not null && !ReferenceEquals(focus, node);
        if (!within || _toldItem) host.Post(ElementOf(focus), AccessibilityNotification.FocusChanged);
    }

    /// <summary>Turns a handler's notice into AppKit's notifications.</summary>
    public void Notify(IAccessibilityNode? node, AccessibilityChanges changes)
    {
        if ((changes & AccessibilityChanges.Removed) != 0)
        {
            Sweep();
            return;
        }
        if ((changes & AccessibilityChanges.Focus) != 0) NotifyFocus(node);
        if (node is null)
        {
            if ((changes & (AccessibilityChanges.Children | AccessibilityChanges.Layout)) != 0) host.Post(0, AccessibilityNotification.LayoutChanged);
            return;
        }
        if (!_peers.TryGetValue(node, out var peer)) return;
        var element = peer.Element;
        // Static text reads its words as its value.
        var text = node.Role == AccessibilityRole.Text;
        if ((changes & AccessibilityChanges.Label) != 0) host.Post(element, text ? AccessibilityNotification.ValueChanged : AccessibilityNotification.TitleChanged);
        if ((changes & AccessibilityChanges.Value) != 0 && !text) host.Post(element, AccessibilityNotification.ValueChanged);
        // A check box's, radio button's or switch's value is whether it is ticked, chosen or on; a tab's whether it is
        // chosen, a disclosure triangle's whether it shows what is under it.
        if ((changes & AccessibilityChanges.States) != 0 && (IsToggle(node) || node.Role is AccessibilityRole.Tab or AccessibilityRole.Disclosure))
        {
            host.Post(element, AccessibilityNotification.ValueChanged);
        }
        // Which of its children is selected is the parent's to tell: a list's are its selected rows.
        if ((changes & AccessibilityChanges.States) != 0 && ((node.States & AccessibilityStates.Selected) != 0) != peer.WasSelected)
        {
            peer.WasSelected = !peer.WasSelected;
            var parent = ParentOf(node);
            host.Post(parent, AccessibilityNotification.SelectedChildrenChanged);
            if (node.Parent?.Role is AccessibilityRole.List or AccessibilityRole.Tree or AccessibilityRole.Table) host.Post(parent, AccessibilityNotification.SelectedRowsChanged);
        }
        // An item of a tree showing or hiding the items under it tells it of itself, as an outline view's rows do.
        if ((changes & AccessibilityChanges.States) != 0 && ((node.States & AccessibilityStates.Expanded) != 0) != peer.WasExpanded)
        {
            peer.WasExpanded = !peer.WasExpanded;
            if (node.Role == AccessibilityRole.TreeItem)
            {
                host.Post(element, peer.WasExpanded ? AccessibilityNotification.RowExpanded : AccessibilityNotification.RowCollapsed);
            }
        }
        if ((changes & AccessibilityChanges.Selection) != 0) host.Post(element, AccessibilityNotification.SelectedTextChanged);
        if ((changes & (AccessibilityChanges.Children | AccessibilityChanges.Layout)) != 0) host.Post(element, AccessibilityNotification.LayoutChanged);
        if ((changes & AccessibilityChanges.Children) != 0 && node.Role is AccessibilityRole.List or AccessibilityRole.Tree or AccessibilityRole.Table)
        {
            host.Post(element, AccessibilityNotification.RowCountChanged);
        }
    }

    /// <summary>Releases every element whose node died, telling AppKit each is gone.</summary>
    private void Sweep()
    {
        _dead.Clear();
        foreach (var (node, _) in _peers)
        {
            if (!node.IsAlive) _dead.Add(node);
        }
        foreach (var node in _dead)
        {
            _peers.Remove(node, out var peer);
            host.Post(peer!.Element, AccessibilityNotification.Destroyed);
            peer.Kill();
            host.ReleaseElement(peer.Element);
        }
        _dead.Clear();
    }

    /// <summary>The view is closing: every element answers with nothing from now on.</summary>
    public void Clear()
    {
        foreach (var (_, peer) in _peers)
        {
            peer.Kill();
            host.ReleaseElement(peer.Element);
        }
        _peers.Clear();
    }

    // ---- how nodes read to AppKit ----------------------------------------------------------------------------

    /// <summary>The name of the AppKit constant for <paramref name="role"/> (<c>NSAccessibilityButtonRole</c>).</summary>
    public static string RoleConstant(AccessibilityRole role) => role switch
    {
        AccessibilityRole.Text => "NSAccessibilityStaticTextRole",
        AccessibilityRole.Button => "NSAccessibilityButtonRole",
        AccessibilityRole.TextField => "NSAccessibilityTextFieldRole",
        AccessibilityRole.TextArea => "NSAccessibilityTextAreaRole",
        AccessibilityRole.Image => "NSAccessibilityImageRole",
        AccessibilityRole.ScrollArea => "NSAccessibilityScrollAreaRole",
        AccessibilityRole.List => "NSAccessibilityListRole",
        AccessibilityRole.ListItem => "NSAccessibilityRowRole",
        AccessibilityRole.Tree => "NSAccessibilityOutlineRole",
        AccessibilityRole.TreeItem => "NSAccessibilityRowRole",
        AccessibilityRole.CheckBox => "NSAccessibilityCheckBoxRole",
        AccessibilityRole.Slider => "NSAccessibilitySliderRole",
        AccessibilityRole.ProgressIndicator => "NSAccessibilityProgressIndicatorRole",
        AccessibilityRole.BusyIndicator => "NSAccessibilityBusyIndicatorRole",
        AccessibilityRole.Splitter => "NSAccessibilitySplitterRole",
        // An NSStepper reads so; its value here is the field's text for the part (a number, or "PM").
        AccessibilityRole.SpinButton => "NSAccessibilityIncrementorRole",
        AccessibilityRole.Link => "NSAccessibilityLinkRole",
        AccessibilityRole.RadioButton => "NSAccessibilityRadioButtonRole",
        AccessibilityRole.RadioGroup => "NSAccessibilityRadioGroupRole",
        AccessibilityRole.Toolbar => "NSAccessibilityToolbarRole",
        AccessibilityRole.TabGroup => "NSAccessibilityTabGroupRole",
        // AppKit's own tabs are radio buttons of the tab button subrole.
        AccessibilityRole.Tab => "NSAccessibilityRadioButtonRole",
        AccessibilityRole.Disclosure => "NSAccessibilityDisclosureTriangleRole",
        // NSSwitch reads so: a check box of the switch subrole.
        AccessibilityRole.Switch => "NSAccessibilityCheckBoxRole",
        // An NSButton that pushes on and off reads so: a check box of the toggle subrole.
        AccessibilityRole.ToggleButton => "NSAccessibilityCheckBoxRole",
        AccessibilityRole.PopUpButton => "NSAccessibilityPopUpButtonRole",
        // AppKit's pull-down button reads so: a menu's commands, no choice.
        AccessibilityRole.MenuButton => "NSAccessibilityMenuButtonRole",
        AccessibilityRole.MenuBar => "NSAccessibilityMenuBarRole",
        AccessibilityRole.Menu => "NSAccessibilityMenuRole",
        AccessibilityRole.MenuItem => "NSAccessibilityMenuItemRole",
        AccessibilityRole.Table => "NSAccessibilityTableRole",
        AccessibilityRole.TableRow => "NSAccessibilityRowRole",
        AccessibilityRole.Cell => "NSAccessibilityCellRole",
        // NSTableHeaderView's headers read so: buttons of the sort button subrole.
        AccessibilityRole.ColumnHeader => "NSAccessibilityButtonRole",
        _ => "NSAccessibilityGroupRole",
    };

    /// <summary>
    /// The name of the AppKit constant for the node's subrole, or null: a password field is a secure one, a dialog is a
    /// group that reads as one, and a switch or a toggle button is a check box that reads as one.
    /// </summary>
    public static string? SubroleConstant(IAccessibilityNode node) => node.Role switch
    {
        AccessibilityRole.TextField when (node.States & AccessibilityStates.Protected) != 0 => "NSAccessibilitySecureTextFieldSubrole",
        AccessibilityRole.Dialog => "NSAccessibilityDialogSubrole",
        AccessibilityRole.TreeItem => "NSAccessibilityOutlineRowSubrole",
        AccessibilityRole.Switch => "NSAccessibilitySwitchSubrole",
        AccessibilityRole.ToggleButton => "NSAccessibilityToggleSubrole",
        AccessibilityRole.Tab => "NSAccessibilityTabButtonSubrole",
        AccessibilityRole.TableRow => "NSAccessibilityTableRowSubrole",
        AccessibilityRole.ColumnHeader => "NSAccessibilitySortButtonSubrole",
        _ => null,
    };

    /// <summary>The names of the AppKit constants for the notifications.</summary>
    public static string NotificationConstant(AccessibilityNotification notification) => notification switch
    {
        AccessibilityNotification.Destroyed => "NSAccessibilityUIElementDestroyedNotification",
        AccessibilityNotification.ValueChanged => "NSAccessibilityValueChangedNotification",
        AccessibilityNotification.TitleChanged => "NSAccessibilityTitleChangedNotification",
        AccessibilityNotification.SelectedTextChanged => "NSAccessibilitySelectedTextChangedNotification",
        AccessibilityNotification.LayoutChanged => "NSAccessibilityLayoutChangedNotification",
        AccessibilityNotification.RowCountChanged => "NSAccessibilityRowCountChangedNotification",
        AccessibilityNotification.SelectedChildrenChanged => "NSAccessibilitySelectedChildrenChangedNotification",
        AccessibilityNotification.SelectedRowsChanged => "NSAccessibilitySelectedRowsChangedNotification",
        AccessibilityNotification.RowExpanded => "NSAccessibilityRowExpandedNotification",
        AccessibilityNotification.RowCollapsed => "NSAccessibilityRowCollapsedNotification",
        _ => "NSAccessibilityFocusedUIElementChangedNotification",
    };

    /// <summary>
    /// What AppKit reads as the node's label (<c>accessibilityLabel</c>): its label, except for static text, which
    /// AppKit reads by its value.
    /// </summary>
    public static string? LabelOf(IAccessibilityNode node) => node.Role == AccessibilityRole.Text ? null : node.Label;

    /// <summary>
    /// What AppKit reads as the node's value (<c>accessibilityValue</c>) when it is text: its value, or static text's
    /// words. A check box's, radio button's, switch's, tab's, disclosure triangle's and busy indicator's value is a boolean instead (<see cref="BooleanOf"/>), and a slider's,
    /// a progress indicator's and a splitter's a number (<see cref="NumberOf"/>), whose text is its description.
    /// </summary>
    public static string? ValueOf(IAccessibilityNode node) => node.Role switch
    {
        AccessibilityRole.Text => node.Label,
        AccessibilityRole.CheckBox or AccessibilityRole.RadioButton or AccessibilityRole.Switch or AccessibilityRole.ToggleButton or
            AccessibilityRole.Tab or AccessibilityRole.Disclosure or
            AccessibilityRole.Slider or AccessibilityRole.ProgressIndicator or AccessibilityRole.Splitter or AccessibilityRole.BusyIndicator => null,
        _ => node.Value,
    };

    /// <summary>Whether the node's value is whether it is checked: a check box, a radio button, a switch, a toggle button.</summary>
    private static bool IsToggle(IAccessibilityNode node) =>
        node.Role is AccessibilityRole.CheckBox or AccessibilityRole.RadioButton or AccessibilityRole.Switch or AccessibilityRole.ToggleButton;

    /// <summary>Whether AppKit reads the node's value as a number within bounds: a slider's, a progress indicator's, a splitter's.</summary>
    private static bool IsNumeric(IAccessibilityNode node) =>
        node.Role is AccessibilityRole.Slider or AccessibilityRole.ProgressIndicator or AccessibilityRole.Splitter;

    /// <summary>
    /// A slider's, progress indicator's or splitter's value as AppKit reads it, an <c>NSNumber</c> of its number
    /// (<see cref="IAccessibilityNode.Range"/>), as its own controls answer; null for other nodes.
    /// </summary>
    public static double? NumberOf(IAccessibilityNode node) =>
        IsNumeric(node) ? node.Range?.Value : null;

    /// <summary>
    /// What AppKit reads as the description of a numeric value (<c>accessibilityValueDescription</c>): a slider's,
    /// progress indicator's or splitter's number as read out ("16 pt", "40%"); null for other nodes, whose value is its
    /// own words.
    /// </summary>
    public static string? ValueDescriptionOf(IAccessibilityNode node) =>
        IsNumeric(node) ? node.Value : null;

    /// <summary>The bounds of a slider's, progress indicator's or splitter's number, for <c>accessibilityMinValue</c> and <c>accessibilityMaxValue</c>; null otherwise.</summary>
    public static AccessibilityRange? RangeOf(IAccessibilityNode node) =>
        IsNumeric(node) ? node.Range : null;

    /// <summary>The attribute AppKit's menu items mark a checked item with, in place of a value.</summary>
    public const string MenuItemMarkChar = "AXMenuItemMarkChar";

    /// <summary>
    /// The mark a menu item shows (<c>AXMenuItemMarkChar</c>), as AppKit's own menu items answer: a check while checked,
    /// none otherwise; null for nodes that aren't menu items, which have no such attribute.
    /// </summary>
    public static string? MarkCharOf(IAccessibilityNode node) =>
        node.Role != AccessibilityRole.MenuItem ? null : (node.States & AccessibilityStates.Checked) != 0 ? "✓" : "";

    /// <summary>
    /// The value AppKit reads as a boolean <c>NSNumber</c>, as its own controls answer: a check box's 1 ticked, 0 not
    /// (a radio button's chosen, a switch's on); a busy indicator's 1 (it is busy); null for other nodes.
    /// </summary>
    public static bool? BooleanOf(IAccessibilityNode node) => node.Role switch
    {
        AccessibilityRole.CheckBox or AccessibilityRole.RadioButton or AccessibilityRole.Switch or AccessibilityRole.ToggleButton =>
            (node.States & AccessibilityStates.Checked) != 0,
        // A tab's 1 chosen, as AppKit's tab buttons answer; a disclosure triangle's 1 showing what is under it.
        AccessibilityRole.Tab => (node.States & AccessibilityStates.Selected) != 0,
        AccessibilityRole.Disclosure => (node.States & AccessibilityStates.Expanded) != 0,
        AccessibilityRole.BusyIndicator => true,
        _ => null,
    };

    /// <summary>
    /// The action names an element lists (<c>accessibilityActionNames</c>) and performs (<c>accessibilityPerformAction:</c>)
    /// for the node's actions. <c>NSAccessibilityElement</c> implements neither method, so the element answers them all
    /// itself, pressing included, as AppKit's own elements do: scrolling into view and by pages have no method in the
    /// protocol. Focusing is the focused attribute's setter, not an action.
    /// </summary>
    public static readonly (string Name, AccessibilityActions Action)[] ActionNames =
    [
        ("AXPress", AccessibilityActions.Press),
        ("AXScrollToVisible", AccessibilityActions.ScrollIntoView),
        ("AXScrollDownByPage", AccessibilityActions.ScrollForward),
        ("AXScrollUpByPage", AccessibilityActions.ScrollBackward),
        ("AXIncrement", AccessibilityActions.Increment),
        ("AXDecrement", AccessibilityActions.Decrement),
        ("AXShowMenu", AccessibilityActions.ShowMenu),
    ];

    /// <summary>
    /// Whether AppKit may ask <paramref name="node"/> for what <paramref name="selector"/> reads or does
    /// (<c>isAccessibilitySelectorAllowed:</c>): text methods only for editable text, list methods only for lists and
    /// their items (a table's rows, columns and cells only for tables and their parts), numbers and their bounds only for sliders and progress, pressing, stepping and setting the value only
    /// where the node does them. Null for methods not named here: those are AppKit's to decide.
    /// </summary>
    public static bool? Allows(IAccessibilityNode node, string selector)
    {
        var role = node.Role;
        var text = role is AccessibilityRole.TextField or AccessibilityRole.TextArea;
        return selector switch
        {
            "accessibilityPerformPress" => (node.Actions & AccessibilityActions.Press) != 0,
            "accessibilityPerformIncrement" => (node.Actions & AccessibilityActions.Increment) != 0,
            "accessibilityPerformDecrement" => (node.Actions & AccessibilityActions.Decrement) != 0,
            "accessibilityPerformShowMenu" => (node.Actions & AccessibilityActions.ShowMenu) != 0,
            "accessibilityValue" => ValueOf(node) is not null || BooleanOf(node) is not null || NumberOf(node) is not null,
            "accessibilityValueDescription" => ValueDescriptionOf(node) is not null,
            "accessibilityHelp" => node.Help is not null,
            "accessibilityMinValue" or "accessibilityMaxValue" => RangeOf(node) is not null,
            "accessibilityRows" or "accessibilityVisibleRows" or "accessibilityRowCount" or "accessibilitySelectedRows" =>
                role is AccessibilityRole.List or AccessibilityRole.Tree or AccessibilityRole.Table,
            "accessibilityIndex" => role is AccessibilityRole.ListItem or AccessibilityRole.TreeItem or AccessibilityRole.TableRow,
            "accessibilityColumnCount" or "accessibilityColumnHeaderUIElements" or "accessibilityCellForColumn:row:" =>
                role == AccessibilityRole.Table,
            "accessibilityRowIndexRange" or "accessibilityColumnIndexRange" => role == AccessibilityRole.Cell,
            "accessibilitySortDirection" => role == AccessibilityRole.ColumnHeader,
            "accessibilityDisclosureLevel" or "isAccessibilityDisclosed" or "accessibilityDisclosedRows" or "accessibilityDisclosedByRow" =>
                role == AccessibilityRole.TreeItem,
            "setAccessibilityDisclosed:" => role == AccessibilityRole.TreeItem && (node.Actions & (AccessibilityActions.Expand | AccessibilityActions.Collapse)) != 0,
            "accessibilityNumberOfCharacters" or "accessibilitySelectedText" or "accessibilitySelectedTextRange" or
                "setAccessibilitySelectedTextRange:" or "accessibilityVisibleCharacterRange" or "accessibilityInsertionPointLineNumber" or
                "accessibilityStringForRange:" or "accessibilityLineForIndex:" or "accessibilityRangeForLine:" or
                "accessibilityFrameForRange:" or "accessibilityRangeForPosition:" => text,
            "isAccessibilityProtectedContent" => (node.States & AccessibilityStates.Protected) != 0,
            "setAccessibilityFocused:" => (node.Actions & AccessibilityActions.Focus) != 0,
            "setAccessibilityValue:" => (node.Actions & AccessibilityActions.SetValue) != 0 &&
                role is AccessibilityRole.TextField or AccessibilityRole.TextArea or AccessibilityRole.Slider or AccessibilityRole.Splitter,
            _ => null,
        };
    }

    /// <summary>The selected text range of a text node as AppKit's range; NSNotFound without text.</summary>
    public static NSRange SelectedRange(IAccessibilityNode node) => TextInputRouter.ToNSRange(node.Text?.Selection);
}
