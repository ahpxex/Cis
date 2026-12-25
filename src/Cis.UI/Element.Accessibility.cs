using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>How the element shows to assistive technology (see <see cref="IAccessibilityTree"/>).</summary>
/// <remarks>
/// <para>
/// An element with a role (its own, <see cref="DefaultAccessibilityRole"/>, or one set with
/// <see cref="AccessibilityRole"/>) is a node of the window's accessibility tree; one without is left out, and its
/// accessible descendants take its place among its parent's. Layout panels have no role, so a button inside two
/// panels is still a child of the list around them. A leaf role (text, button, field, image) ends the tree there:
/// what is inside a button is read as its label, not visited.
/// </para>
/// <para>
/// A node stands for the element only while it is exposed: in an open window, shown, not hidden from accessibility,
/// and not inside a leaf. Leaving the tree, being hidden, changing role, or (for a list's row) showing another item
/// ends it, and a new node stands for the element when it is next read. Nothing is made or told until the platform
/// first reads the window's tree.
/// </para>
/// </remarks>
public abstract partial class Element
{
    private string? _accessibilityLabel;
    private AccessibilityRole? _accessibilityRole;
    private bool _isAccessibilityHidden;
    private bool _isAccessibilitySelected;

    // The node standing for the element, from when the platform first read it until it is retired.
    internal ElementAccessibilityNode? AccessibilityNode;

    // For a row of a list (set by VirtualList): the index of the item it shows, and what it reads as (an item of a list
    // or of a tree).
    internal IReadOnlySignal<int>? ListItemIndex;
    internal AccessibilityRole ListItemRole = Platform.AccessibilityRole.ListItem;

    /// <summary>
    /// What assistive technology reads the element as, instead of what it would say itself (a label's text, a button's
    /// content); null for that. Give one to an element that shows no text: an icon-only button, a drawing.
    /// </summary>
    public string? AccessibilityLabel
    {
        get => _accessibilityLabel;
        set
        {
            if (_accessibilityLabel == value) return;
            _accessibilityLabel = value;
            if (Window is { } window) window.ListingVersion++;
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
            OnAccessibilityLabelChanged();
        }
    }

    /// <summary><see cref="AccessibilityLabel"/> changed: for an element whose label another node reads out.</summary>
    private protected virtual void OnAccessibilityLabelChanged()
    {
    }

    /// <summary>
    /// What the element is to assistive technology, instead of its own role (<see cref="DefaultAccessibilityRole"/>);
    /// null for that. Give a role to an element drawn by the app (an image, a group with a label) to make it a node.
    /// </summary>
    public AccessibilityRole? AccessibilityRole
    {
        get => _accessibilityRole;
        set
        {
            if (_accessibilityRole == value) return;
            _accessibilityRole = value;
            Window?.OnAccessibilityExposureChanged(this);
        }
    }

    /// <summary>Whether assistive technology skips the element and its subtree: for what only decorates.</summary>
    public bool IsAccessibilityHidden
    {
        get => _isAccessibilityHidden;
        set
        {
            if (_isAccessibilityHidden == value) return;
            _isAccessibilityHidden = value;
            Window?.OnAccessibilityExposureChanged(this);
        }
    }

    /// <summary>
    /// Whether assistive technology reads the element as the chosen one among its siblings
    /// (<see cref="AccessibilityStates.Selected"/>): the page shown of those a sidebar lists, the color picked, the row
    /// selected. Set it wherever the app shows the choice by look alone (a highlighted background).
    /// </summary>
    public bool IsAccessibilitySelected
    {
        get => _isAccessibilitySelected;
        set
        {
            if (_isAccessibilitySelected == value) return;
            _isAccessibilitySelected = value;
            NotifyAccessibilityChanged(AccessibilityChanges.States);
        }
    }

    /// <summary>The role the element has of itself; null (the default) leaves it out of the tree.</summary>
    protected internal virtual AccessibilityRole? DefaultAccessibilityRole => null;

    /// <summary>
    /// The label the element has of itself (a label's text, a field's placeholder), when <see cref="AccessibilityLabel"/>
    /// gives none. Null (the default) reads a button's or image's content as its label. Tell changes with
    /// <see cref="NotifyAccessibilityChanged"/>.
    /// </summary>
    protected internal virtual string? DefaultAccessibilityLabel => null;

    /// <summary>What the element holds, as read out (an editable's text); null for none. Tell changes with <see cref="NotifyAccessibilityChanged"/>.</summary>
    protected internal virtual string? AccessibilityValue => null;

    /// <summary>
    /// For a slider or progress indicator, its number and the bounds it lies within; null otherwise. Tell changes with
    /// <see cref="NotifyAccessibilityChanged"/> (<see cref="AccessibilityChanges.Value"/>).
    /// </summary>
    protected internal virtual AccessibilityRange? AccessibilityRange => null;

    /// <summary>The element's text, for an editable; null otherwise.</summary>
    protected internal virtual IAccessibilityText? AccessibilityText => null;

    /// <summary>States the element adds of itself (read-only, protected). Tell changes with <see cref="NotifyAccessibilityChanged"/>.</summary>
    protected internal virtual AccessibilityStates DefaultAccessibilityStates => AccessibilityStates.None;

    /// <summary>
    /// Actions the element carries out of itself (<see cref="OnAccessibilityAction"/>), beside focusing and scrolling into
    /// view, which every element offers where they apply.
    /// </summary>
    protected internal virtual AccessibilityActions DefaultAccessibilityActions => AccessibilityActions.None;

    /// <summary>For a list, how many items it has, made into rows or not; -1 otherwise.</summary>
    protected internal virtual int AccessibilityItemCount => -1;

    /// <summary>For an item of a tree, how deep its item lies (0 at the top); -1 otherwise.</summary>
    protected internal virtual int AccessibilityLevel => -1;

    /// <summary>
    /// For a cell or column header of a table, the index of its column (from 0); -1 otherwise. Tell changes with
    /// <see cref="NotifyAccessibilityChanged"/> (<see cref="AccessibilityChanges.States"/>).
    /// </summary>
    protected internal virtual int AccessibilityColumnIndex => -1;

    /// <summary>
    /// For a table, how many columns it has; -1 otherwise. Tell changes with <see cref="NotifyAccessibilityChanged"/>
    /// (<see cref="AccessibilityChanges.Children"/>).
    /// </summary>
    protected internal virtual int AccessibilityColumnCount => -1;

    /// <summary>
    /// For a column header, whether and how the table's rows are sorted by its column. Tell changes with
    /// <see cref="NotifyAccessibilityChanged"/> (<see cref="AccessibilityChanges.States"/>).
    /// </summary>
    protected internal virtual AccessibilitySortDirection AccessibilitySortDirection => AccessibilitySortDirection.None;

    /// <summary>
    /// For an element that is one stop for Tab and moves among what it holds with the keys (a list, a row of tabs, a
    /// calendar): the descendant they act on now, which assistive technology reads as the one with focus; null (the
    /// default) for none. It is read after each frame's layout, so a change needs no notice; one that isn't a node of
    /// the tree (not made yet, hidden) reads as none.
    /// </summary>
    protected internal virtual Element? AccessibilityFocusedItem => null;

    /// <summary>Carries out one of <see cref="DefaultAccessibilityActions"/>; returns whether it did.</summary>
    protected internal virtual bool OnAccessibilityAction(AccessibilityActions action) => false;

    /// <summary>
    /// Replaces an editable's whole text, for an element offering <see cref="AccessibilityActions.SetValue"/>
    /// (<see cref="IAccessibilityNode.SetValue(string)"/>); returns whether it did.
    /// </summary>
    protected internal virtual bool OnAccessibilitySetValue(string value) => false;

    /// <summary>
    /// Sets a slider's or splitter's number, for an element offering <see cref="AccessibilityActions.SetValue"/>
    /// (<see cref="IAccessibilityNode.SetValue(double)"/>); returns whether it did. Only finite numbers come here.
    /// </summary>
    protected internal virtual bool OnAccessibilitySetValue(double value) => false;

    /// <summary>
    /// Tells assistive technology what changed in how the element reads. Changes inside a leaf (a label in a button)
    /// are its label's. Free while nothing reads the window's tree.
    /// </summary>
    protected void NotifyAccessibilityChanged(AccessibilityChanges changes) => Window?.NotifyAccessibilityChanged(this, changes);

    /// <summary>The element's role as a node, or null when it has none (it is left out, or hidden).</summary>
    internal AccessibilityRole? EffectiveAccessibilityRole =>
        _isAccessibilityHidden ? null
        : _accessibilityRole ?? (ListItemIndex is not null ? ListItemRole : DefaultAccessibilityRole ?? (ActsModal && !HoldsDialog ? Platform.AccessibilityRole.Dialog : null));

    /// <summary>
    /// Whether the element, acting modal, only lies behind the dialog it holds (the dimmed window behind a
    /// <see cref="Dialog"/>): then that is the dialog read, not a nameless one around it.
    /// </summary>
    internal virtual bool HoldsDialog => false;

    /// <summary>Whether a role ends the tree: what is inside is read as the node's label, not visited.</summary>
    internal static bool IsLeaf(AccessibilityRole role) => role is Platform.AccessibilityRole.Text or Platform.AccessibilityRole.Button or
        Platform.AccessibilityRole.TextField or Platform.AccessibilityRole.TextArea or Platform.AccessibilityRole.Image or
        Platform.AccessibilityRole.CheckBox or Platform.AccessibilityRole.Slider or Platform.AccessibilityRole.ProgressIndicator or
        Platform.AccessibilityRole.BusyIndicator or Platform.AccessibilityRole.Splitter or Platform.AccessibilityRole.SpinButton or
        Platform.AccessibilityRole.RadioButton or
        Platform.AccessibilityRole.Switch or Platform.AccessibilityRole.ToggleButton or Platform.AccessibilityRole.PopUpButton or Platform.AccessibilityRole.MenuButton or
        Platform.AccessibilityRole.MenuItem or Platform.AccessibilityRole.Disclosure or Platform.AccessibilityRole.Link or
        Platform.AccessibilityRole.ColumnHeader;

    /// <summary>
    /// The label read out: the one set, the element's own, or (for a leaf such as a button) the text inside it; failing
    /// those, its tooltip (as the web names an element by its title), which names an icon-only button.
    /// </summary>
    internal string? ResolveAccessibilityLabel()
    {
        if (_accessibilityLabel is { } label) return label;
        if (DefaultAccessibilityLabel is { } own) return own;
        if (EffectiveAccessibilityRole is not { } role) return null;
        if (IsLeaf(role))
        {
            var text = new System.Text.StringBuilder();
            for (var i = 0; i < _childCount; i++) _children[i].AppendAccessibleText(text);
            if (text.Length > 0) return text.ToString();
        }
        return _toolTip is { Length: > 0 } tip ? tip : null;
    }

    /// <summary>The help of the element's node: its tooltip, unless that only repeats its label.</summary>
    internal string? ResolveAccessibilityHelp() => _toolTip is { Length: > 0 } help && help != ResolveAccessibilityLabel() ? help : null;

    private void AppendAccessibleText(System.Text.StringBuilder text)
    {
        if (!_isVisible || _isAccessibilityHidden || _isInert) return;
        var own = _accessibilityLabel ?? DefaultAccessibilityLabel;
        if (own is not null)
        {
            if (own.Length == 0) return;
            if (text.Length > 0) text.Append(' ');
            text.Append(own);
            return;
        }
        for (var i = 0; i < _childCount; i++) _children[i].AppendAccessibleText(text);
    }

    /// <summary>Adds the accessible nodes among the element's descendants, nearest first, in order.</summary>
    internal void CollectAccessibleChildren(List<IAccessibilityNode> nodes)
    {
        for (var i = 0; i < _childCount; i++) _children[i].CollectAccessible(nodes);
    }

    /// <summary>
    /// Adds the nodes the element makes itself inside its node, which has a leaf role, so its descendants are read as
    /// its label rather than visited: the links in a reader's text. None by default. They answer for themselves, end
    /// with the element's node (<see cref="OnAccessibilityNodeRetired"/>), and are told through
    /// <see cref="Window.NotifyOwnAccessibilityChanged"/>.
    /// </summary>
    internal virtual void CollectOwnAccessibilityNodes(List<IAccessibilityNode> nodes)
    {
    }

    /// <summary>The node the element made itself (see <see cref="CollectOwnAccessibilityNodes"/>) at <paramref name="point"/> in the window, or null.</summary>
    internal virtual IAccessibilityNode? OwnAccessibilityNodeAt(Point point) => null;

    /// <summary>Tells <paramref name="changes"/> of each node the element made itself, as when it is enabled or disabled.</summary>
    internal virtual void NotifyOwnAccessibilityNodes(AccessibilityChanges changes)
    {
    }

    /// <summary>
    /// The element's node ended (it left the tree, was hidden, changed role): the nodes it made itself end with it,
    /// their subtree's notice covering them.
    /// </summary>
    internal virtual void OnAccessibilityNodeRetired()
    {
    }

    /// <summary>Adds the element's node if it has one, or else its accessible descendants'.</summary>
    internal void CollectAccessible(List<IAccessibilityNode> nodes)
    {
        if (!_isVisible || _isAccessibilityHidden || _isInert) return;
        if (EffectiveAccessibilityRole is not null) nodes.Add(Window!.AccessibilityNodeOf(this));
        else CollectAccessibleChildren(nodes);
    }

    /// <summary>The states of the element's node.</summary>
    internal AccessibilityStates ResolveAccessibilityStates(bool focused)
    {
        var states = DefaultAccessibilityStates & ~AccessibilityStates.Focused;
        if (!IsEffectivelyEnabled) states |= AccessibilityStates.Disabled;
        if (_focusable) states |= AccessibilityStates.Focusable;
        if (focused) states |= AccessibilityStates.Focused;
        if (_isAccessibilitySelected) states |= AccessibilityStates.Selected;
        return states;
    }

    /// <summary>The actions of the element's node.</summary>
    internal AccessibilityActions ResolveAccessibilityActions()
    {
        var actions = DefaultAccessibilityActions & ~(AccessibilityActions.Focus | AccessibilityActions.ScrollIntoView);
        if (_focusable) actions |= AccessibilityActions.Focus;
        // The menu a secondary press on it would show: its own, or its nearest ancestor's.
        if (ContextMenu is not null || BuiltInContextMenu is not null) actions |= AccessibilityActions.ShowMenu;
        for (var ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor is Scroller) actions |= AccessibilityActions.ScrollIntoView;
            if (ancestor.ContextMenu is not null) actions |= AccessibilityActions.ShowMenu;
            if ((actions & (AccessibilityActions.ScrollIntoView | AccessibilityActions.ShowMenu)) == (AccessibilityActions.ScrollIntoView | AccessibilityActions.ShowMenu)) break;
        }
        return actions;
    }

    /// <summary>Carries out an action on the element's node.</summary>
    internal bool PerformAccessibilityAction(AccessibilityActions action)
    {
        var actions = ResolveAccessibilityActions();
        if (action == AccessibilityActions.None || (action & (action - 1)) != 0 || (actions & action) == 0) return false;
        switch (action)
        {
            case AccessibilityActions.Focus:
                return Focus();
            case AccessibilityActions.ScrollIntoView:
                Window.ShowInScrollers(this);
                return true;
            case AccessibilityActions.ShowMenu:
                return Window is { } window && window.ShowContextMenu(this, at: null, highlightFirst: true);
            case AccessibilityActions.SetValue:
                // A value comes with it: SetAccessibilityValue.
                return false;
            default:
                return IsEffectivelyEnabled && OnAccessibilityAction(action);
        }
    }

    /// <summary>Replaces the text of the element's node, if it offers to and takes input now.</summary>
    internal bool SetAccessibilityValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return (ResolveAccessibilityActions() & AccessibilityActions.SetValue) != 0 && IsEffectivelyEnabled && OnAccessibilitySetValue(value);
    }

    /// <summary>Sets the number of the element's node, if it offers to, takes input now and the number is finite.</summary>
    internal bool SetAccessibilityValue(double value) =>
        double.IsFinite(value) && (ResolveAccessibilityActions() & AccessibilityActions.SetValue) != 0 && IsEffectivelyEnabled && OnAccessibilitySetValue(value);
}

/// <summary>The node standing for an element while it is exposed (see <see cref="Element"/>'s accessibility remarks).</summary>
internal sealed class ElementAccessibilityNode(Element element) : IAccessibilityNode
{
    private Element? _element = element;

    /// <summary>The element, or null once the node was retired.</summary>
    public Element? Element => _element;

    public bool IsAlive => _element is not null;

    /// <summary>Ends the node: from now on it answers with nothing.</summary>
    public void Retire() => _element = null;

    public AccessibilityRole Role => _element?.EffectiveAccessibilityRole ?? AccessibilityRole.Group;

    public string? Label => _element?.ResolveAccessibilityLabel();

    public string? Value => _element?.AccessibilityValue;

    public string? Help => _element?.ResolveAccessibilityHelp();

    public AccessibilityStates States =>
        _element is { Window: { } window } e ? e.ResolveAccessibilityStates(ReferenceEquals(window.AccessibilityFocus(), this)) : AccessibilityStates.None;

    public AccessibilityActions Actions => _element?.ResolveAccessibilityActions() ?? AccessibilityActions.None;

    public Rect Bounds => _element?.BoundsInWindow ?? default;

    public IAccessibilityNode? Parent
    {
        get
        {
            if (_element is not { Window: { } window } e) return null;
            // The active modal is read as the window's own child.
            if (e == window.ActiveModal) return null;
            for (var ancestor = e.Parent; ancestor is not null; ancestor = ancestor.Parent)
            {
                if (ancestor.EffectiveAccessibilityRole is not null) return window.AccessibilityNodeOf(ancestor);
            }
            return null;
        }
    }

    public void GetChildren(List<IAccessibilityNode> children)
    {
        ArgumentNullException.ThrowIfNull(children);
        if (_element is not { EffectiveAccessibilityRole: { } role } e) return;
        if (Element.IsLeaf(role)) e.CollectOwnAccessibilityNodes(children);
        else e.CollectAccessibleChildren(children);
    }

    public int ItemIndex =>
        _element is { ListItemIndex: { } index, EffectiveAccessibilityRole: AccessibilityRole.ListItem or AccessibilityRole.TreeItem or AccessibilityRole.TableRow }
            ? index.Peek() : -1;

    public int ItemCount =>
        _element is { EffectiveAccessibilityRole: AccessibilityRole.List or AccessibilityRole.Tree or AccessibilityRole.Table } e ? e.AccessibilityItemCount : -1;

    public int Level => _element is { EffectiveAccessibilityRole: AccessibilityRole.TreeItem } e ? e.AccessibilityLevel : -1;

    public int ColumnIndex =>
        _element is { EffectiveAccessibilityRole: AccessibilityRole.Cell or AccessibilityRole.ColumnHeader } e ? e.AccessibilityColumnIndex : -1;

    public int ColumnCount => _element is { EffectiveAccessibilityRole: AccessibilityRole.Table } e ? e.AccessibilityColumnCount : -1;

    public AccessibilitySortDirection SortDirection =>
        _element is { EffectiveAccessibilityRole: AccessibilityRole.ColumnHeader } e ? e.AccessibilitySortDirection : AccessibilitySortDirection.None;

    public AccessibilityRange? Range => _element?.AccessibilityRange;

    public IAccessibilityText? Text => _element?.AccessibilityText;

    public IWebView? WebView => (_element as WebView)?.AccessibleView;

    public bool Perform(AccessibilityActions action) => _element?.PerformAccessibilityAction(action) ?? false;

    public bool SetValue(string value) => _element?.SetAccessibilityValue(value) ?? false;

    public bool SetValue(double value) => _element?.SetAccessibilityValue(value) ?? false;
}
