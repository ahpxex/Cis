namespace Cis.UI;

/// <summary>Popups (<see cref="Popup"/>): the roots shown over the content, beside their anchors or on the window.</summary>
/// <remarks>
/// Each popup's element is a root of the window's, as the content is: laid out after the content (it is placed by
/// where its anchor ended up), drawn over it in the order they opened, and hit before it, the last opened first; those
/// on the window come after the others but for the popups shown from inside them. The window keeps them in that order;
/// there are only ever a few.
/// </remarks>
public partial class Window
{
    private readonly List<Popup> _popups = new();

    /// <summary>The popups open in the window, in the order they opened (the last drawn on top).</summary>
    public IReadOnlyList<Popup> Popups => _popups;

    /// <summary>
    /// Shows <paramref name="content"/> over the window's content beside <paramref name="anchor"/>, or on the window
    /// itself, until it closes (see <see cref="Popup"/>): a menu, a list to choose from, a tooltip; a notice at the
    /// window's foot.
    /// </summary>
    /// <param name="content">What to show: an element in no tree, which becomes a root of the window's while it is open.</param>
    /// <param name="anchor">
    /// The element in this window to show it beside; it takes the anchor's theme and text color. Null shows it on the
    /// window itself, inside the area the content is laid out in, with the window's theme; it stays whatever becomes of
    /// the content, until it is closed or the window closes.
    /// </param>
    /// <param name="placement">
    /// Which side of the anchor it goes on where there is room; the other side where there is more. On the window, which
    /// edge it goes against, inside it (see <see cref="PopupPlacement"/>).
    /// </param>
    /// <param name="takesFocus">Whether it is modal while open: focus moves into it, Tab stays in it, and goes back after.</param>
    /// <param name="lightDismiss">Whether a press or scroll outside it, Escape, or turning to another window closes it.</param>
    /// <param name="matchAnchorWidth">Whether it is at least as wide as its anchor (a list dropping from a field), room allowing.</param>
    /// <param name="holdsAnchorFocus">Whether it is part of its anchor, which keeps focus to the app while focus is in it (see <see cref="Popup.HoldsAnchorFocus"/>).</param>
    /// <param name="alignment">How it lines up with the anchor along the side it goes on: their start edges, centers or end edges.</param>
    /// <param name="anchorRect">
    /// Where in the anchor (in the anchor's coordinates) to show it beside, rather than the whole of it: a point (an empty
    /// rectangle) for a menu opened where the pointer is, an item's row for its submenu.
    /// </param>
    /// <param name="gap">The space to leave between it and the anchor, on whichever side it goes.</param>
    /// <param name="offset">
    /// How far it moves along the anchor's side from where <paramref name="alignment"/> puts it (right or down for more
    /// than zero): a submenu rises by its own top padding, so its first item is level with the item it hangs from.
    /// </param>
    /// <exception cref="InvalidOperationException">The window isn't open, the content is in a tree, or the anchor isn't in this window.</exception>
    /// <exception cref="ArgumentException">
    /// The anchor rectangle isn't finite, or has a negative size; the gap is negative or not finite; the offset isn't
    /// finite; or, with no anchor, an anchor rectangle is given, or the popup is to match the anchor's width or hold its
    /// focus.
    /// </exception>
    public Popup ShowPopup(Element content, Element? anchor, PopupPlacement placement = PopupPlacement.Below, bool takesFocus = true,
        bool lightDismiss = true, bool matchAnchorWidth = false, bool holdsAnchorFocus = false, PopupAlignment alignment = PopupAlignment.Start,
        Rect? anchorRect = null, float gap = 0, float offset = 0) =>
        ShowPopupCore(content, anchor, placement, takesFocus, lightDismiss, matchAnchorWidth, holdsAnchorFocus, alignment, anchorRect, gap, offset, passesThrough: false);

    /// <summary>Shows a popup as <see cref="ShowPopup"/> does; with <paramref name="passesThrough"/>, one input passes through (<see cref="Popup.PassesThrough"/>).</summary>
    internal Popup ShowPopupCore(Element content, Element? anchor, PopupPlacement placement, bool takesFocus, bool lightDismiss, bool matchAnchorWidth,
        bool holdsAnchorFocus, PopupAlignment alignment, Rect? anchorRect, float gap, float offset, bool passesThrough, bool coversOnlyWhatIsHit = false)
    {
        if (!(gap >= 0) || !float.IsFinite(gap)) throw new ArgumentException("A gap is zero or more, and finite.", nameof(gap));
        if (!float.IsFinite(offset)) throw new ArgumentException("An offset is finite.", nameof(offset));
        if (anchorRect is { } rect && !(float.IsFinite(rect.X) && float.IsFinite(rect.Y) && float.IsFinite(rect.Width) && float.IsFinite(rect.Height)
            && rect.Width >= 0 && rect.Height >= 0))
        {
            throw new ArgumentException("An anchor rectangle is finite, with a size of zero or more.", nameof(anchorRect));
        }
        if (anchor is null && (anchorRect is not null || matchAnchorWidth || holdsAnchorFocus))
        {
            throw new ArgumentException("A popup on the window has no anchor to show it beside a part of, match the width of, or hold the focus of.", nameof(anchor));
        }
        ArgumentNullException.ThrowIfNull(content);
        ObjectDisposedException.ThrowIf(content.IsDisposed, content);
        if (!IsOpen) throw new InvalidOperationException("The window isn't open, so it can't show a popup.");
        if (content.Parent is not null || content.Window is not null)
        {
            throw new InvalidOperationException("The popup's element is already in a tree; remove it from there first.");
        }
        if (anchor is not null && anchor.Window != this) throw new InvalidOperationException("A popup's anchor must be in the window that shows it.");
        var popup = new Popup(this, content, anchor, placement, takesFocus, lightDismiss, matchAnchorWidth, holdsAnchorFocus, alignment, anchorRect, gap, offset)
        {
            PassesThrough = passesThrough,
            CoversOnlyWhatIsHit = coversOnlyWhatIsHit,
        };
        // On a window of its own where the platform has them (settled now, for as long as it is open).
        if (OpensOnSurface(anchor, placement) && TakeSurface(passesThrough) is { } surface)
        {
            surface.Popup = popup;
            popup.Surface = surface;
            _surfaces.Add(surface);
        }
        _popups.Insert(PlaceFor(popup, anchor), popup);
        // Hosted before it joins, so one that takes focus joins as the modal in charge (Element.ActsModal; focus moves in
        // once the block showing it is built, as for any modal).
        content.HostPopup = popup;
        content.Attach(this);
        if (!passesThrough) OnAccessibilityStructureChanged(null);
        // It may have come under a still pointer.
        OnElementsMoved();
        Ask("a popup opened");
        return popup;
    }

    /// <summary>
    /// Where <paramref name="popup"/>, beside <paramref name="anchor"/>, goes among the open ones: on top, but under
    /// those on the window its anchor isn't in, which stay above the popups beside elements (a dialog opened after a
    /// notice comes under it); one on the window goes on top. Those on windows of their own come above all those in
    /// the window, as they are drawn there (see <see cref="Window"/>): so the order is the one they are hit and read in.
    /// </summary>
    private int PlaceFor(Popup popup, Element? anchor)
    {
        if (popup.Surface is not null) return _popups.Count;
        var inWindow = _popups.Count;
        while (inWindow > 0 && _popups[inWindow - 1].Surface is not null) inWindow--;
        if (anchor is null) return inWindow;
        for (var i = 0; i < inWindow; i++)
        {
            if (_popups[i].Anchor is null && !IsLogicallyWithin(anchor, _popups[i].Content)) return i;
        }
        return inWindow;
    }

    /// <summary>
    /// The height of an element's first line, under which a context menu opened from the keyboard goes: a control's
    /// height in <paramref name="element"/>'s theme (its padding and a line of its text, at the size the text shows at,
    /// with room to spare), so that the menu goes under a button or a field whole, and under the first line of something
    /// taller.
    /// </summary>
    private static float ContextMenuLine(Element element)
    {
        var theme = element.Theme;
        return theme.ControlPadding.Vertical + (2 * element.ScaleFontSize(theme.FontSize));
    }

    /// <summary>
    /// The element whose context menu shows for <paramref name="element"/>: the nearest of it and its ancestors that
    /// makes one (<see cref="Element.ContextMenu"/>), unless an element on the way has a menu of its own
    /// (<see cref="Element.BuiltInContextMenu"/>, a text box's) that comes first (it has focus), or nothing further up
    /// makes one; null when there is none.
    /// </summary>
    internal static Element? ContextMenuOwner(Element? element)
    {
        Element? builtIn = null;
        for (var each = element; each is not null; each = each.Parent)
        {
            if (each.ContextMenu is not null) return each;
            if (each.BuiltInContextMenu is not null)
            {
                if (each.BuiltInContextMenuFirst) return each;
                builtIn ??= each;
            }
        }
        return builtIn;
    }

    /// <summary>What makes the menu that shows for <paramref name="owner"/> (see <see cref="ContextMenuOwner"/>).</summary>
    private static Func<Menu>? ContextMenuOf(Element owner) => owner.ContextMenu ?? owner.BuiltInContextMenu;

    /// <summary>
    /// Shows the context menu for <paramref name="target"/> (its own, or its nearest ancestor's), at a point in it or
    /// below it, focus going into it and back after; disposed once it has closed.
    /// </summary>
    /// <returns>Whether there was one to show.</returns>
    internal bool ShowContextMenu(Element target, Point? at, bool highlightFirst)
    {
        if (!IsOpen || target.Window != this || !target.IsEffectivelyEnabled || ContextMenuOwner(target) is not { } owner) return false;
        // What it acts on gets ready first (a row selects itself), whichever way it was asked for.
        for (var each = target; each is not null; each = each.Parent)
        {
            each.OnContextMenuRequested();
            if (each == owner) break;
        }
        // That ran the app's code, which may have changed the tree, the menu, or closed the window.
        if (!IsOpen || target.Window != this || !target.IsEffectivelyEnabled || ContextMenuOwner(target) is not { } shown || ContextMenuOf(shown) is not { } make) return false;
        var menu = make();
        var dispatcher = Dispatcher;
        // Told before it opens: opening it moves focus, whose handlers may close it at once.
        menu.Closed += _ => dispatcher.Post(menu.Dispose);
        _ = menu.Open(target, PopupPlacement.Below, at, highlightFirst);
        return true;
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
        // Focus that came into one taking no focus goes back where it came from, if it is still in it.
        var focusReturns = !popup.TakesFocus && reason != PopupCloseReason.WindowClosed && popup.FocusBefore is not null
            && _focused is { } focused && IsWithin(focused, content);
        var focusVisible = _focusVisible;
        if (content.Window is not null) content.Detach();
        content.HostPopup = null;
        // Its window hides, kept for another, once what it drew there has been forgotten.
        ReleaseSurface(popup);
        // A tooltip closed from outside (its element went) waits for the mouse to rest again.
        if (popup == _toolTipPopup)
        {
            _toolTipPopup = null;
            _toolTipOwner = null;
        }
        if (!popup.PassesThrough) OnAccessibilityStructureChanged(null);
        Ask("a popup closed");
        popup.OnClosed();
        var before = focusReturns ? popup.FocusBefore : null;
        popup.FocusBefore = null;
        // Closed by the tree, maybe while it changes or is laid out: focus goes back and it is told once that is done (see Popup).
        if (reason is PopupCloseReason.AnchorGone or PopupCloseReason.ContentGone && _dispatcher is { } dispatcher)
        {
            if (before is not null) dispatcher.Post(() => ReturnFocus(before, focusVisible));
            dispatcher.Post(() => popup.RaiseClosed(reason));
        }
        else
        {
            if (before is not null) ReturnFocus(before, focusVisible);
            popup.RaiseClosed(reason);
        }
    }

    /// <summary>Gives focus back to <paramref name="before"/> after a popup it went into closed, if focus went nowhere since and it can take it.</summary>
    private void ReturnFocus(Element before, bool visible)
    {
        if (_focused is null && IsOpen && CanFocus(before)) SetFocus(before, visible);
    }

    /// <summary><paramref name="element"/>'s subtree is leaving the tree: no popup gives focus back to what is in it.</summary>
    private void ForgetFocusBeforeWithin(Element element)
    {
        foreach (var popup in _popups)
        {
            if (popup.FocusBefore is { } before && IsWithin(before, element)) popup.FocusBefore = null;
        }
    }

    /// <summary>
    /// Closes the popups anchored in <paramref name="element"/>'s subtree, the last opened first; with
    /// <paramref name="keepPassingThrough"/>, not those input passes through (a tooltip).
    /// </summary>
    private void ClosePopupsAnchoredIn(Element element, PopupCloseReason reason, bool keepPassingThrough = false)
    {
        // Closing one runs handlers, which may close or open others: each round looks again.
        for (var i = _popups.Count - 1; i >= 0; i--)
        {
            if (i >= _popups.Count) continue;
            var popup = _popups[i];
            if (popup.Anchor is { } anchor && IsWithin(anchor, element) && !(keepPassingThrough && popup.PassesThrough)) ClosePopup(popup, reason);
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
    /// in (all of them when it lands in none), from the top down. Landing in one on the window is outside those under
    /// it, as it is about the window and not about them: a menu open under a notice closes when the notice is pressed.
    /// </summary>
    /// <returns>Whether it closed any: then the press or scroll did that, and goes no further.</returns>
    internal bool DismissPopupsOutside(Point point)
    {
        var closed = false;
        for (var i = _popups.Count - 1; i >= 0; i--)
        {
            if (i >= _popups.Count) continue;
            var popup = _popups[i];
            if (popup.PassesThrough) continue;
            if (popup.Content.IsVisible && !AwaitsPlace(popup) && Covers(popup, point))
            {
                if (popup.Anchor is null) continue;
                break;
            }
            if (!popup.LightDismiss) continue;
            ClosePopup(popup, PopupCloseReason.PressedOutside);
            closed = true;
        }
        return closed;
    }

    /// <summary>Whether <paramref name="popup"/> covers <paramref name="point"/>: anywhere in its bounds, or where something in it is hit.</summary>
    private static bool Covers(Popup popup, Point point) =>
        popup.CoversOnlyWhatIsHit ? HitTest(popup.Content, point) is not null : popup.Content.Bounds.Contains(point);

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
            if (popup.Anchor is not { } anchor || !IsWithin(anchor, element)) continue;
            if (theme) popup.Content.InvalidateTheme();
            else popup.Content.InvalidateVisualTreeAndPopups();
        }
    }

    /// <summary>Whether any root of the window (the content, a popup's element) is still to be laid out.</summary>
    internal bool IsLayoutDirty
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
    /// Places each popup beside its anchor (or the part of it given), where the content's layout put it, inside
    /// <paramref name="area"/> (one on a window of its own, inside the work area of its anchor's screen; one on a window
    /// the system places, where the system put it): on its side if it fits there or there is no more room on the other, else on the other;
    /// lined up with the anchor as asked, and moved along to stay inside. One on the window goes against the edge of
    /// the area its placement names, so it follows the window's size as it changes.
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
            if (popup.Anchor is null)
            {
                content.Arrange(popup.Placement == PopupPlacement.Over ? Over(content, area, area) : Inside(popup, content, area));
                continue;
            }
            var bounds = popup.Anchor.BoundsInWindow;
            var anchor = popup.AnchorRect is { } part ? new Rect(bounds.X + part.X, bounds.Y + part.Y, part.Width, part.Height) : bounds;
            // On a window of its own that the system places, where the system put it (see Window.Surfaces).
            if (popup.Surface is { IsSystemPlaced: true } placed)
            {
                content.Arrange(PlacedBySystem(popup, placed, content, anchor));
                continue;
            }
            // On a window of its own, it goes anywhere on the screen its anchor is on.
            var room = popup.Surface is null ? area : ScreenAreaFor(anchor, area);
            content.Arrange(popup.Placement switch
            {
                PopupPlacement.End or PopupPlacement.Start => Beside(popup, content, anchor, room),
                // Over the window's content, all of the area it is laid out in, whatever of it the content took.
                PopupPlacement.Over => Over(content, ReferenceEquals(popup.Anchor, _content) && popup.AnchorRect is null ? area : anchor, area),
                _ => AboveOrBelow(popup, content, anchor, room),
            });
        }
    }

    /// <summary>Where a popup over its anchor goes: on all of the anchor that is in the area, whatever it asks for.</summary>
    private static Rect Over(Element content, Rect anchor, Rect area)
    {
        var left = MathF.Max(anchor.X, area.X);
        var top = MathF.Max(anchor.Y, area.Y);
        var covered = new Rect(left, top, MathF.Max(0, MathF.Min(anchor.Right, area.Right) - left), MathF.Max(0, MathF.Min(anchor.Bottom, area.Bottom) - top));
        content.Measure(covered.Size);
        return covered;
    }

    /// <summary>
    /// Where a popup on the window goes: inside the area against the edge its placement names, the gap away from it,
    /// lined up along it as asked, at the size it asks for within the area.
    /// </summary>
    private static Rect Inside(Popup popup, Element content, Rect area)
    {
        var gap = popup.Gap;
        var across = popup.Placement is PopupPlacement.Below or PopupPlacement.Above;
        var room = across ? new Size(area.Width, MathF.Max(0, area.Height - gap)) : new Size(MathF.Max(0, area.Width - gap), area.Height);
        content.Measure(room);
        var width = MathF.Min(content.DesiredSize.Width, room.Width);
        var height = MathF.Min(content.DesiredSize.Height, room.Height);
        if (across)
        {
            var x = Math.Clamp(Along(popup.Alignment, area.X, area.Width, width) + popup.Offset, area.X, MathF.Max(area.X, area.Right - width));
            var y = popup.Placement == PopupPlacement.Below ? area.Bottom - gap - height : area.Y + gap;
            return new Rect(x, y, width, height);
        }
        var top = Math.Clamp(Along(popup.Alignment, area.Y, area.Height, height) + popup.Offset, area.Y, MathF.Max(area.Y, area.Bottom - height));
        var left = popup.Placement == PopupPlacement.End ? area.Right - gap - width : area.X + gap;
        return new Rect(left, top, width, height);
    }

    /// <summary>Where a popup going below or above its anchor goes, lined up with it along the anchor's width.</summary>
    private static Rect AboveOrBelow(Popup popup, Element content, Rect anchor, Rect area)
    {
        var gap = popup.Gap;
        var below = MathF.Max(0, area.Bottom - anchor.Bottom - gap);
        var above = MathF.Max(0, anchor.Y - gap - area.Y);
        content.Measure(new Size(area.Width, MathF.Max(below, above)));
        var desired = content.DesiredSize;
        var downward = popup.Placement == PopupPlacement.Below
            ? desired.Height <= below || below >= above
            : !(desired.Height <= above || above >= below);
        var height = MathF.Min(desired.Height, downward ? below : above);
        var width = MathF.Min(popup.MatchAnchorWidth ? MathF.Max(desired.Width, anchor.Width) : desired.Width, area.Width);
        var x = Math.Clamp(Along(popup.Alignment, anchor.X, anchor.Width, width) + popup.Offset, area.X, area.Right - width);
        var y = Math.Clamp(downward ? anchor.Bottom + gap : anchor.Y - gap - height, area.Y, MathF.Max(area.Y, area.Bottom - height));
        return new Rect(x, y, width, height);
    }

    /// <summary>Where a popup going beside its anchor (a submenu beside its item) goes, lined up with it along the anchor's height.</summary>
    private static Rect Beside(Popup popup, Element content, Rect anchor, Rect area)
    {
        var gap = popup.Gap;
        var after = MathF.Max(0, area.Right - anchor.Right - gap);
        var before = MathF.Max(0, anchor.X - gap - area.X);
        content.Measure(new Size(MathF.Max(after, before), area.Height));
        var desired = content.DesiredSize;
        var forward = popup.Placement == PopupPlacement.End
            ? desired.Width <= after || after >= before
            : !(desired.Width <= before || before >= after);
        var width = MathF.Min(desired.Width, forward ? after : before);
        var height = MathF.Min(desired.Height, area.Height);
        var x = Math.Clamp(forward ? anchor.Right + gap : anchor.X - gap - width, area.X, MathF.Max(area.X, area.Right - width));
        var y = Math.Clamp(Along(popup.Alignment, anchor.Y, anchor.Height, height) + popup.Offset, area.Y, MathF.Max(area.Y, area.Bottom - height));
        return new Rect(x, y, width, height);
    }

    /// <summary>Where something <paramref name="length"/> long starts, lined up as <paramref name="alignment"/> says with a stretch at <paramref name="start"/>.</summary>
    private static float Along(PopupAlignment alignment, float start, float span, float length) => alignment switch
    {
        PopupAlignment.Center => start + ((span - length) / 2),
        PopupAlignment.End => start + span - length,
        _ => start,
    };

    /// <summary>The topmost element at <paramref name="point"/> in a popup, and whether a popup is there at all (covering the content).</summary>
    private (Element? Hit, bool Covered) HitTestPopups(Point point)
    {
        for (var i = _popups.Count - 1; i >= 0; i--)
        {
            var content = _popups[i].Content;
            if (!content.IsVisible || _popups[i].PassesThrough || AwaitsPlace(_popups[i])) continue;
            if (HitTest(content, point) is { } hit) return (hit, true);
            if (!_popups[i].CoversOnlyWhatIsHit && content.Bounds.Contains(point)) return (null, true);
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
