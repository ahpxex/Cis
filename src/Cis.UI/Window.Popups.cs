namespace Cis.UI;

/// <summary>Popups (<see cref="Popup"/>): the roots shown over the content, beside their anchors.</summary>
/// <remarks>
/// Each popup's element is a root of the window's, as the content is: laid out after the content (it is placed by
/// where its anchor ended up), drawn over it in the order they opened, and hit before it, the last opened first. The
/// window keeps them in that order; there are only ever a few.
/// </remarks>
public partial class Window
{
    private readonly List<Popup> _popups = new();

    /// <summary>The popups open in the window, in the order they opened (the last drawn on top).</summary>
    public IReadOnlyList<Popup> Popups => _popups;

    /// <summary>
    /// Shows <paramref name="content"/> over the window's content beside <paramref name="anchor"/>, until it closes (see
    /// <see cref="Popup"/>): a menu, a list to choose from, a tooltip.
    /// </summary>
    /// <param name="content">What to show: an element in no tree, which becomes a root of the window's while it is open.</param>
    /// <param name="anchor">The element in this window to show it beside; it takes the anchor's theme and text color.</param>
    /// <param name="placement">Which side of the anchor it goes on where there is room; the other side where there is more.</param>
    /// <param name="takesFocus">Whether it is modal while open: focus moves into it, Tab stays in it, and goes back after.</param>
    /// <param name="lightDismiss">Whether a press or scroll outside it, Escape, or turning to another window closes it.</param>
    /// <param name="matchAnchorWidth">Whether it is at least as wide as its anchor (a list dropping from a field), room allowing.</param>
    /// <param name="holdsAnchorFocus">Whether it is part of its anchor, which keeps focus to the app while focus is in it (see <see cref="Popup.HoldsAnchorFocus"/>).</param>
    /// <exception cref="InvalidOperationException">The window isn't open, the content is in a tree, or the anchor isn't in this window.</exception>
    public Popup ShowPopup(Element content, Element anchor, PopupPlacement placement = PopupPlacement.Below, bool takesFocus = true,
        bool lightDismiss = true, bool matchAnchorWidth = false, bool holdsAnchorFocus = false)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(anchor);
        ObjectDisposedException.ThrowIf(content.IsDisposed, content);
        if (!IsOpen) throw new InvalidOperationException("The window isn't open, so it can't show a popup.");
        if (content.Parent is not null || content.Window is not null)
        {
            throw new InvalidOperationException("The popup's element is already in a tree; remove it from there first.");
        }
        if (anchor.Window != this) throw new InvalidOperationException("A popup's anchor must be in the window that shows it.");
        var popup = new Popup(this, content, anchor, placement, takesFocus, lightDismiss, matchAnchorWidth, holdsAnchorFocus);
        _popups.Add(popup);
        content.HostPopup = popup;
        // Made modal before it joins, so it joins as the modal in charge (focus moves in once the block showing it is
        // built, as for any modal).
        if (takesFocus) content.IsModal = true;
        content.Attach(this);
        OnAccessibilityStructureChanged(null);
        // It may have come under a still pointer.
        OnElementsMoved();
        Ask("a popup opened");
        return popup;
    }

    /// <summary>Closes <paramref name="popup"/>, if it is still open, telling it why.</summary>
    internal void ClosePopup(Popup popup, PopupCloseReason reason)
    {
        var index = _popups.IndexOf(popup);
        if (index < 0) return;
        // Out of the list before its element leaves, as a child leaves its parent's children first: what runs as it
        // leaves (the popups anchored in it closing, a press cut short) sees it closed already.
        _popups.RemoveAt(index);
        var content = popup.Content;
        if (content.Window is not null) content.Detach();
        content.HostPopup = null;
        OnAccessibilityStructureChanged(null);
        Ask("a popup closed");
        popup.OnClosed();
        // Closed by the tree, maybe while it changes or is laid out: told once that is done (see Popup).
        if (reason is PopupCloseReason.AnchorGone or PopupCloseReason.ContentGone && _dispatcher is { } dispatcher)
        {
            dispatcher.Post(() => popup.RaiseClosed(reason));
        }
        else
        {
            popup.RaiseClosed(reason);
        }
    }

    /// <summary>Closes the popups anchored in <paramref name="element"/>'s subtree, the last opened first.</summary>
    private void ClosePopupsAnchoredIn(Element element, PopupCloseReason reason)
    {
        // Closing one runs handlers, which may close or open others: each round looks again.
        for (var i = _popups.Count - 1; i >= 0; i--)
        {
            if (i >= _popups.Count) continue;
            var popup = _popups[i];
            if (IsWithin(popup.Anchor, element)) ClosePopup(popup, reason);
        }
    }

    /// <summary>Closes the popups dismissed lightly (<see cref="Popup.LightDismiss"/>), the last opened first.</summary>
    private void CloseLightPopups(PopupCloseReason reason)
    {
        for (var i = _popups.Count - 1; i >= 0; i--)
        {
            if (i < _popups.Count && _popups[i].LightDismiss) ClosePopup(_popups[i], reason);
        }
    }

    /// <summary>
    /// A press or scroll at <paramref name="point"/>: closes the popups dismissed lightly above the topmost one it lands
    /// in (all of them when it lands in none), from the top down.
    /// </summary>
    /// <returns>Whether it closed any: then the press or scroll did that, and goes no further.</returns>
    private bool DismissPopupsOutside(Point point)
    {
        var closed = false;
        for (var i = _popups.Count - 1; i >= 0; i--)
        {
            if (i >= _popups.Count) continue;
            var popup = _popups[i];
            if (popup.Content.IsVisible && popup.Content.Bounds.Contains(point)) break;
            if (!popup.LightDismiss) continue;
            ClosePopup(popup, PopupCloseReason.PressedOutside);
            closed = true;
        }
        return closed;
    }

    /// <summary><paramref name="root"/>, a root of the window's that isn't its content, was disposed: its popup closes.</summary>
    internal void OnPopupContentDisposed(Element root)
    {
        if (root.HostPopup is { } popup) ClosePopup(popup, PopupCloseReason.ContentGone);
    }

    /// <summary>
    /// <paramref name="element"/>'s subtree was given a new theme, or its text color may have changed: the popups anchored
    /// in it take theirs from it, so they follow.
    /// </summary>
    internal void OnSubtreeRestyled(Element element, bool theme)
    {
        if (_popups.Count == 0) return;
        for (var i = 0; i < _popups.Count; i++)
        {
            var popup = _popups[i];
            if (!IsWithin(popup.Anchor, element)) continue;
            if (theme) popup.Content.InvalidateTheme();
            else popup.Content.InvalidateVisualTreeAndPopups();
        }
    }

    /// <summary>Whether any root of the window (the content, a popup's element) is still to be laid out.</summary>
    private bool IsLayoutDirty
    {
        get
        {
            if (_content is { IsLayoutDirty: true }) return true;
            foreach (var popup in _popups)
            {
                if (popup.Content.IsLayoutDirty) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Places each popup beside its anchor, where the content's layout put it, inside <paramref name="area"/>: on its
    /// side if it fits there or there is no more room on the other, else on the other; moved along to stay inside.
    /// </summary>
    /// <remarks>
    /// Measured once in the room of the roomier side, so a popup is measured again only when that room changes, not as
    /// it changes sides; it gets the room of the side it goes on.
    /// </remarks>
    private void LayOutPopups(Rect area)
    {
        for (var i = 0; i < _popups.Count; i++)
        {
            var popup = _popups[i];
            var content = popup.Content;
            var anchor = popup.Anchor.BoundsInWindow;
            var below = MathF.Max(0, area.Bottom - anchor.Bottom);
            var above = MathF.Max(0, anchor.Y - area.Y);
            content.Measure(new Size(area.Width, MathF.Max(below, above)));
            var desired = content.DesiredSize;
            var downward = popup.Placement == PopupPlacement.Below
                ? desired.Height <= below || below >= above
                : !(desired.Height <= above || above >= below);
            var height = MathF.Min(desired.Height, downward ? below : above);
            var width = MathF.Min(popup.MatchAnchorWidth ? MathF.Max(desired.Width, anchor.Width) : desired.Width, area.Width);
            var x = Math.Clamp(anchor.X, area.X, area.Right - width);
            var y = Math.Clamp(downward ? anchor.Bottom : anchor.Y - height, area.Y, MathF.Max(area.Y, area.Bottom - height));
            content.Arrange(new Rect(x, y, width, height));
        }
    }

    /// <summary>The topmost element at <paramref name="point"/> in a popup, and whether a popup is there at all (covering the content).</summary>
    private (Element? Hit, bool Covered) HitTestPopups(Point point)
    {
        for (var i = _popups.Count - 1; i >= 0; i--)
        {
            var content = _popups[i].Content;
            if (!content.IsVisible) continue;
            if (HitTest(content, point) is { } hit) return (hit, true);
            if (content.Bounds.Contains(point)) return (null, true);
        }
        return (null, false);
    }

    /// <summary>
    /// Whether <paramref name="element"/> is <paramref name="ancestor"/> or inside it, counting a popup as inside its
    /// anchor: for what a modal holds, so a popup opened from inside a modal is part of it.
    /// </summary>
    internal static bool IsLogicallyWithin(Element element, Element ancestor)
    {
        for (var e = element; e is not null; e = e.Parent ?? e.HostPopup?.Anchor)
        {
            if (e == ancestor) return true;
        }
        return false;
    }

    /// <summary>Where <paramref name="root"/> comes among the window's roots: the content first, then the popups as they opened.</summary>
    private int RootOrder(Element root)
    {
        if (root == _content) return 0;
        for (var i = 0; i < _popups.Count; i++)
        {
            if (_popups[i].Content == root) return i + 1;
        }
        return int.MaxValue;
    }
}
