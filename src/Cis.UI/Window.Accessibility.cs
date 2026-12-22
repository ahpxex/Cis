using Cis.Platform;

namespace Cis.UI;

/// <summary>The window's accessibility tree, which the platform reads for assistive technology.</summary>
/// <remarks>
/// The tree is the elements that have a role (see <see cref="Element.AccessibilityRole"/>), made into nodes as the
/// platform reads them. Until it first reads them the window makes and tells nothing: every hook below returns at
/// once, so a window nobody reads with assistive technology pays one test per change.
/// </remarks>
public partial class Window
{
    private Tree? _accessibilityTree;
    // Whether the platform has read the tree: from then on, nodes are made and changes told.
    private bool _accessibilityActive;
    // Whether elements moved since the last layout notice.
    private bool _accessibilityLayoutChanged;
    // The nodes a retirement ends at the top of their subtrees, each told once (reused).
    private readonly List<ElementAccessibilityNode> _retiredNodes = new();

    IAccessibilityTree? IViewHandler.Accessibility => _accessibilityTree ??= new Tree(this);

    /// <summary>How many accessibility nodes the window has made: none until the platform reads its tree.</summary>
    internal int AccessibilityNodesMade { get; private set; }

    /// <summary>The node standing for <paramref name="element"/>, which must be exposed; made on first use.</summary>
    internal ElementAccessibilityNode AccessibilityNodeOf(Element element)
    {
        if (element.AccessibilityNode is { } node) return node;
        AccessibilityNodesMade++;
        return element.AccessibilityNode = new ElementAccessibilityNode(element);
    }

    /// <summary>The node keyboard focus is on: the focused element's, or the leaf's it is inside of; null for none.</summary>
    internal ElementAccessibilityNode? AccessibilityFocus() =>
        Exposure(_focused) is { Self: { } self } ? AccessibilityNodeOf(self) : null;

    // The item told last as the one the keys act on (AccessibilityFocusedItem).
    private ElementAccessibilityNode? _toldAccessibilityItem;

    /// <summary>The node of the item the focused element's keys act on (<see cref="Element.AccessibilityFocusedItem"/>); null for none.</summary>
    private ElementAccessibilityNode? AccessibilityFocusedItem() =>
        _focused is { AccessibilityFocusedItem: { } item } focused && ReferenceEquals(Exposure(focused).Self, focused) && ReferenceEquals(Exposure(item).Self, item)
            ? AccessibilityNodeOf(item) : null;

    /// <summary>
    /// How <paramref name="element"/> shows in the tree: whether it is in it at all (it and every ancestor shown and not
    /// hidden), the outermost leaf it is inside of (or is), and the nearest element with a role at or above it.
    /// </summary>
    private (bool Shown, Element? Leaf, Element? Nearest, Element? Self) Exposure(Element? element)
    {
        if (element is null) return (false, null, null, null);
        // While a modal is shown, only what is in it is read, and what the window draws of itself (its buttons, the
        // menu bar while one of its own menus is the modal; under another, the menu bar is inert).
        var modal = _modals.Count > 0 ? ActiveModal : null;
        if (modal is not null && !IsLogicallyWithin(element, modal) && !(_chrome is { } chrome && IsWithin(element, chrome))) return (false, null, null, null);
        Element? leaf = null;
        Element? nearest = null;
        for (var each = element; each is not null; each = each.Parent)
        {
            if (!each.IsVisible || each.IsAccessibilityHidden || each.IsInert) return (false, null, null, null);
            if (each.EffectiveAccessibilityRole is { } role)
            {
                nearest ??= each;
                if (Element.IsLeaf(role)) leaf = each;
            }
            if (each == modal) break;
        }
        var self = leaf ?? (element.EffectiveAccessibilityRole is not null ? element : null);
        return (true, leaf, nearest, self);
    }

    /// <summary>Whether assistive technology has read the window's accessibility tree, so its changes are told.</summary>
    internal bool IsAccessibilityActive => _accessibilityActive;

    /// <summary>
    /// Has assistive technology read <paramref name="message"/> out without moving its focus
    /// (<see cref="IPlatformView.Announce"/>): a notice that appears and goes again, or what came of something the user
    /// did that shows nowhere near where they are. Nothing while no assistive technology reads the window.
    /// </summary>
    public void Announce(string message, AnnouncementPriority priority = AnnouncementPriority.Polite)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_accessibilityActive || _view is null) return;
        _view.Announce(message, priority);
    }

    /// <summary>Tells what changed in how <paramref name="element"/> reads (see <see cref="Element.NotifyAccessibilityChanged"/>).</summary>
    internal void NotifyAccessibilityChanged(Element element, AccessibilityChanges changes)
    {
        if (!_accessibilityActive || _view is null) return;
        var exposure = Exposure(element);
        if (exposure.Self is not { AccessibilityNode: { } node } self) return;
        // What changes inside a leaf is what the leaf reads as.
        _view.NotifyAccessibilityChanged(node, ReferenceEquals(self, element) ? changes : AccessibilityChanges.Label);
        // Another item became the selected one: with no frame coming, the item the keys act on is told now.
        if (!IsShown && _phase == FramePhase.None) TellAccessibilityItem();
    }

    /// <summary>
    /// Tells what changed in a node an element made itself (see <see cref="Element.CollectOwnAccessibilityNodes"/>):
    /// one that ended, told <see cref="AccessibilityChanges.Removed"/>.
    /// </summary>
    internal void NotifyOwnAccessibilityChanged(IAccessibilityNode node, AccessibilityChanges changes)
    {
        if (_accessibilityActive) _view?.NotifyAccessibilityChanged(node, changes);
    }

    /// <summary>Which elements are children of <paramref name="parent"/> (the window's when null) changed.</summary>
    internal void OnAccessibilityStructureChanged(Element? parent)
    {
        if (!_accessibilityActive || _view is null) return;
        if (parent is null)
        {
            _view.NotifyAccessibilityChanged(null, AccessibilityChanges.Children);
            return;
        }
        var exposure = Exposure(parent);
        if (!exposure.Shown) return;
        if (exposure.Leaf is { } leaf)
        {
            // Inside a leaf, children are read as its label.
            if (leaf.AccessibilityNode is { } leafNode) _view.NotifyAccessibilityChanged(leafNode, AccessibilityChanges.Label);
        }
        else if (exposure.Nearest is { } nearest)
        {
            if (nearest.AccessibilityNode is { } node) _view.NotifyAccessibilityChanged(node, AccessibilityChanges.Children);
        }
        else
        {
            _view.NotifyAccessibilityChanged(null, AccessibilityChanges.Children);
        }
    }

    /// <summary>
    /// Whether <paramref name="element"/> is a node changed (shown or hidden, its role, hidden from accessibility): what
    /// stood for its subtree ends, and its parent's children change: the top level's for the active modal, which is read
    /// as the window's own child.
    /// </summary>
    internal void OnAccessibilityExposureChanged(Element element)
    {
        if (!_accessibilityActive) return;
        // Above the active modal nothing is read, the modal being the window's own child: an element around it reading
        // differently changes nothing assistive technology has, and the modal's nodes stand as they are.
        if (_modals.Count > 0 && ActiveModal is { } modal && modal != element && IsLogicallyWithin(modal, element)) return;
        RetireAccessibility(element);
        OnAccessibilityStructureChanged(_modals.Count > 0 && element == ActiveModal ? null : element.Parent);
    }

    /// <summary>
    /// A list's row shows another item: the nodes that stood for the item before end, so that assistive technology
    /// resting on them doesn't silently find itself on the new one.
    /// </summary>
    /// <remarks>
    /// A row with no node now has nothing to end: its nodes were ended already (since the platform last read it, by an
    /// earlier change of the same batch) or never made. So a burst of changes tells each row once.
    /// </remarks>
    internal void OnAccessibilityItemChanged(Element row)
    {
        if (row.AccessibilityNode is not null) OnAccessibilityExposureChanged(row);
    }

    /// <summary>Ends the nodes standing for <paramref name="element"/>'s subtree, telling each subtree once.</summary>
    private void RetireAccessibility(Element element)
    {
        if (!_accessibilityActive) return;
        _retiredNodes.Clear();
        Retire(element, covered: false);
        foreach (var node in _retiredNodes) _view?.NotifyAccessibilityChanged(node, AccessibilityChanges.Removed);
        _retiredNodes.Clear();
        // Focus inside it now rests on another node.
        if (_focused is { } focused && IsWithin(focused, element)) NotifyAccessibilityFocus();

        void Retire(Element each, bool covered)
        {
            if (each.AccessibilityNode is { } node)
            {
                node.Retire();
                each.AccessibilityNode = null;
                each.OnAccessibilityNodeRetired();
                if (!covered) _retiredNodes.Add(node);
                covered = true;
            }
            foreach (var child in each.Children) Retire(child, covered);
        }
    }

    /// <summary>Keyboard focus moved: tells the node it is on now.</summary>
    private void NotifyAccessibilityFocus()
    {
        if (!_accessibilityActive) return;
        _toldAccessibilityItem = AccessibilityFocusedItem();
        _view?.NotifyAccessibilityChanged(AccessibilityFocus(), AccessibilityChanges.Focus);
    }

    /// <summary>
    /// Tells the item the focused element's keys act on when it is another than told last. Asked once a frame, after
    /// layout, rather than told by each control as it moves: a row far down a list is made only by that layout, and
    /// what stood for the row before ends in it.
    /// </summary>
    private void TellAccessibilityItem()
    {
        if (_accessibilityActive && !ReferenceEquals(_toldAccessibilityItem, AccessibilityFocusedItem())) NotifyAccessibilityFocus();
    }

    /// <summary>
    /// The states or actions of the nodes in <paramref name="element"/>'s subtree changed: it was enabled or disabled,
    /// or what it offers them (its context menu) came or went.
    /// </summary>
    internal void NotifyAccessibilityStatesWithin(Element element)
    {
        if (!_accessibilityActive || _view is null) return;
        if (element.AccessibilityNode is { } node)
        {
            _view.NotifyAccessibilityChanged(node, AccessibilityChanges.States);
            element.NotifyOwnAccessibilityNodes(AccessibilityChanges.States);
        }
        foreach (var child in element.Children) NotifyAccessibilityStatesWithin(child);
    }

    /// <summary>
    /// Elements moved: their nodes' bounds are told once, after the frame's layout. A hidden view has no frames, yet
    /// scrolling still moves elements and the platform may still read the tree (a covered window is hidden), so moves
    /// there are told at once.
    /// </summary>
    private void OnAccessibilityLayoutChanged()
    {
        if (!_accessibilityActive) return;
        _accessibilityLayoutChanged = true;
        if (!IsShown && _phase == FramePhase.None) FlushAccessibilityLayout();
    }

    /// <summary>Tells that bounds changed, and what the focused element's keys act on, once a frame at most.</summary>
    private void FlushAccessibilityLayout()
    {
        if (_accessibilityLayoutChanged)
        {
            _accessibilityLayoutChanged = false;
            _view?.NotifyAccessibilityChanged(null, AccessibilityChanges.Layout);
        }
        TellAccessibilityItem();
    }

    /// <summary>The deepest element with a role at <paramref name="point"/>, within what clips it.</summary>
    private static Element? AccessibleAt(Element element, Point point, Rect clip)
    {
        if (!element.IsVisible || element.IsAccessibilityHidden || element.IsInert) return null;
        var bounds = element.BoundsInWindow;
        var role = element.EffectiveAccessibilityRole;
        var hit = clip.Intersect(bounds).Contains(point);
        if (role is { } leaf && Element.IsLeaf(leaf)) return hit ? element : null;
        var childClip = element.ClipToBounds ? clip.Intersect(bounds) : clip;
        var children = element.Children;
        for (var i = children.Length - 1; i >= 0; i--)
        {
            if (AccessibleAt(children[i], point, childClip) is { } found) return found;
        }
        return role is not null && hit ? element : null;
    }

    private sealed class Tree(Window window) : IAccessibilityTree
    {
        public void GetChildren(List<IAccessibilityNode> children)
        {
            ArgumentNullException.ThrowIfNull(children);
            window._accessibilityActive = true;
            var modal = window._modals.Count > 0 ? window.ActiveModal : null;
            var root = modal ?? window._content;
            root?.CollectAccessible(children);
            // Then the popups that are part of what is read, as they opened.
            foreach (var popup in window._popups)
            {
                if (popup.Content != root && IsRead(popup, modal)) popup.Content.CollectAccessible(children);
            }
            // What the window draws of itself last: its buttons are read with a modal shown too, as the system's are.
            window._chrome?.CollectAccessible(children);
        }

        /// <summary>
        /// Whether <paramref name="popup"/> is read: not one input passes through; while a modal is shown, one shown
        /// from inside it; else any, those on the window too.
        /// </summary>
        private static bool IsRead(Popup popup, Element? modal) =>
            !popup.PassesThrough && (modal is null || IsLogicallyWithin(popup.Content, modal));

        public IAccessibilityNode? NodeAt(Point point)
        {
            window._accessibilityActive = true;
            var modal = window._modals.Count > 0 ? window.ActiveModal : null;
            var root = modal ?? window._content;
            // What the window draws of itself is over everything.
            var element = window._chrome is { } chrome ? AccessibleAt(chrome, point, Rect.Infinite) : null;
            var covered = false;
            // The popups are over the content, the last opened on top.
            for (var i = window._popups.Count - 1; i >= 0 && element is null && !covered; i--)
            {
                var popup = window._popups[i];
                var content = popup.Content;
                if (!content.IsVisible || (content != root && !IsRead(popup, modal))) continue;
                element = AccessibleAt(content, point, Rect.Infinite);
                covered = popup.CoversOnlyWhatIsHit ? HitTest(content, point) is not null : content.Bounds.Contains(point);
            }
            if (element is null && !covered && root is not null) element = AccessibleAt(root, point, Rect.Infinite);
            // Within a leaf, a node it made itself there (a link in a reader's text).
            return element is null ? null : element.OwnAccessibilityNodeAt(point) ?? window.AccessibilityNodeOf(element);
        }

        public IAccessibilityNode? Focused
        {
            get
            {
                window._accessibilityActive = true;
                return window.AccessibilityFocus();
            }
        }

        public IAccessibilityNode? FocusedItem
        {
            get
            {
                window._accessibilityActive = true;
                return window.AccessibilityFocusedItem();
            }
        }
    }
}
