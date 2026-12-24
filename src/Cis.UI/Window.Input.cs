using Cis.Platform;

namespace Cis.UI;

public partial class Window
{
    private readonly Dictionary<long, PointerCapture> _captures = new();
    private readonly Dictionary<long, Element> _hovered = new();

    /// <summary>Elements whose hover changed since their handlers were last told, in the order it changed.</summary>
    private readonly List<Element> _hoverChanges = new();

    /// <summary>The changes being raised (reused).</summary>
    private readonly List<Element> _hoverRaising = new();
    // Where each pointer in the view (not lifted, not gone) is, to hover again where it is when elements move under it.
    private readonly Dictionary<long, Point> _pointers = new();
    // The pointers whose press did one thing only, closing popups (see Popup.LightDismiss) or a Control-click showing a
    // context menu: their events reach nothing until they go up.
    private readonly HashSet<long> _dismissingPointers = new();
    private bool _elementsMoved;
    // The mouse or pen whose position shapes the pointer (the last that moved over the view; touch has no pointer to
    // shape), and the shape last given to the view.
    private long? _cursorPointer;
    private PointerCursor _cursor = PointerCursor.Arrow;
    private readonly PointerEventArgs _pointerArgs = new();
    private readonly KeyEventArgs _keyArgs = new();
    private readonly EditCommandEventArgs _editArgs = new();
    private readonly ScrollEventArgs _scrollArgs = new();
    private readonly GestureEventArgs _gestureArgs = new();
    private int _dispatchDepth;
    private Element? _focused;
    // The anchor of a popup that holds its focus (Popup.HoldsAnchorFocus) while focus is in that popup: to the app it
    // keeps focus, so it is told it lost it only once focus goes elsewhere. Also kept while the popup closes, focus
    // nowhere for a moment on its way back to it.
    private Element? _focusHolder;
    // Counts the moves of focus, to tell when what a move told moved it again.
    private int _focusMoves;
    private bool _viewFocused;
    private bool _focusVisible;
    private bool _lastInputWasKeyboard;
    private bool _keyHandled;
    private bool _editHandled;
    // The element whose text input is active, the client and options it was started with.
    private Element? _textInputElement;
    private ITextInputClient? _textInputClient;
    private TextInputOptions _textInputOptions;

    /// <summary>The element that receives key events, if any; it has visible focus only while the view has the platform's.</summary>
    public Element? FocusedElement => _focused;

    /// <summary>The anchor holding focus to the app while focus is in its popup (see <see cref="Popup.HoldsAnchorFocus"/>); null for none.</summary>
    internal Element? FocusHolder => _focusHolder;

    /// <summary>Whether the view has the platform's keyboard focus (its window is the active one).</summary>
    public bool HasFocus => _viewFocused;

    /// <summary>The user turned to another window: the view lost the platform's keyboard focus (not told as it closes).</summary>
    internal event Action? LostKeyboard;

    /// <summary>Whether text typed now goes somewhere: an element that takes text has focus in a window that has the keyboard.</summary>
    internal bool IsTextInputActive => _textInputClient is not null;

    /// <summary>Whether a pointer is over <paramref name="element"/> or something in it, as hover last found it.</summary>
    internal bool IsUnderPointer(Element element)
    {
        foreach (var hit in _hovered.Values)
        {
            for (var at = hit; at is not null; at = at.Parent)
            {
                if (ReferenceEquals(at, element)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The element a pointer at <paramref name="point"/> (in window coordinates) would hit: the topmost shown element
    /// that hit-tests there, as last arranged; null for none.
    /// </summary>
    public Element? HitTest(Point point)
    {
        // What the window draws of itself is over everything; the popups over the content: where one is, the content isn't hit.
        if (_chrome is { } chrome && HitTest(chrome, point) is { } own) return own;
        if (_popups.Count > 0 && HitTestPopups(point) is { Covered: true } popup) return popup.Hit;
        return _content is { } content ? HitTest(content, point) : null;
    }

    private static Element? HitTest(Element element, Point point)
    {
        if (!element.IsVisible || !element.IsHitTestVisible || element.IsInert) return null;
        var bounds = element.Bounds;
        var local = new Point(point.X - bounds.X, point.Y - bounds.Y);
        var inside = local.X >= 0 && local.Y >= 0 && local.X < bounds.Width && local.Y < bounds.Height;
        if (element.ClipToBounds && !inside) return null;
        var children = element.Children;
        var offset = element.ChildOffset;
        var childPoint = new Point(local.X + offset.X, local.Y + offset.Y);
        for (var i = children.Length - 1; i >= 0; i--)
        {
            if (HitTest(children[i], childPoint) is { } hit) return hit;
        }
        return inside && element.HitTestCore(local) ? element : null;
    }

    // ---- Pointers --------------------------------------------------------------------------------------------

    /// <summary>
    /// The overlaid title bar, and the one the window draws itself, is the top of the safe area, where it shows what doesn't use presses
    /// (<see cref="Element.UsesPresses"/>): a background, a label, nothing at all. Elsewhere, and in a window without a
    /// title bar, the window moves from what is marked to (<see cref="Element.MovesWindow"/>), where nothing between it
    /// and the pointer uses the press.
    /// </summary>
    WindowRegion IViewHandler.HitTestWindow(Point position)
    {
        if (_chrome?.Buttons?.RegionAt(position) is { } button) return button;
        var titleBarStrip = (TitleBar == TitleBarStyle.Overlay || DrawsTitleBar) && !Borderless && position.Y < _metrics.SafeArea.Top;
        for (var element = HitTest(position); element is not null; element = element.Parent)
        {
            if (element.UsesPresses && element.IsEffectivelyEnabled) return WindowRegion.Content;
            if (element.MovesWindow) return WindowRegion.TitleBar;
        }
        return titleBarStrip ? WindowRegion.TitleBar : WindowRegion.Content;
    }

    void IViewHandler.OnPointer(in PointerEvent e) => OnPointerFrom(null, e);

    /// <summary>A pointer event from <paramref name="surface"/>'s view (null for the window's), in the window's coordinates.</summary>
    private void OnPointerFrom(PopupSurface? surface, in PointerEvent e)
    {
        if (!TrackPointerView(surface, e)) return;
        if (e.Type != PointerType.Touch)
        {
            if (e.Kind is not (PointerEventKind.Leave or PointerEventKind.Cancel)) _cursorPointer = e.PointerId;
            else if (_cursorPointer == e.PointerId) _cursorPointer = null;
            if (_cursorPointer == e.PointerId) _cursorPressed = e.Buttons != PointerButtons.None;
            else if (_cursorPointer is null) _cursorPressed = false;
        }
        if (_overlay is not { IsPicking: true } overlay || !PickWithPointer(overlay, e))
        {
            Reactive.Reactive.Batch((this, e), static state => state.Item1.DispatchInput(state.e));
        }
        UpdateCursor();
        // A press puts the tooltip away: once dispatched, so hover has found what it pressed even with no move before.
        if (e.Kind == PointerEventKind.Down) DismissToolTip();
        UpdateToolTip();
    }

    /// <summary>
    /// Gives the view the pointer's shape where the mouse is: that of the element holding its capture, else of the one it
    /// is over, else of the nearest enabled ancestor with one (<see cref="Element.CursorAt"/>); the arrow while picking
    /// for developer tools, or with none.
    /// </summary>
    internal void UpdateCursor()
    {
        if (!IsOpen || CursorView(_cursorPointer) is not { } view) return;
        var cursor = PointerCursor.Arrow;
        if (_overlay is not { IsPicking: true } && _cursorPointer is { } id && _pointers.TryGetValue(id, out var position))
        {
            var element = _captures.TryGetValue(id, out var capture) ? capture.Element : _hovered.GetValueOrDefault(id);
            for (var at = element; at is not null; at = at.Parent)
            {
                if (at.Window != this || !at.IsEffectivelyEnabled) continue;
                var bounds = at.BoundsInWindow;
                if (at.CursorAt(new Point(position.X - bounds.X, position.Y - bounds.Y)) is { } shape)
                {
                    cursor = shape;
                    break;
                }
            }
        }
        if (cursor == _cursor && view == _cursorView) return;
        _cursor = cursor;
        _cursorView = view;
        view.SetCursor(cursor);
    }

    /// <summary>
    /// A pointer event from the platform: a finger's goes through the window's touch gestures first (see
    /// <see cref="DispatchTouch"/>), which deliver what is the elements'; a press of another pointer stops a finger's
    /// scroll still coasting.
    /// </summary>
    private void DispatchInput(in PointerEvent e)
    {
        if (e.Type == PointerType.Touch)
        {
            DispatchTouch(e);
            return;
        }
        if (e.Kind == PointerEventKind.Down) StopFling(e.Timestamp);
        DispatchPointer(e);
    }

    private void DispatchPointer(in PointerEvent e)
    {
        _lastInputWasKeyboard = false;
        var id = e.PointerId;
        if (e.Kind is PointerEventKind.Leave or PointerEventKind.Cancel || (e.Kind == PointerEventKind.Up && e.Type == PointerType.Touch))
        {
            _pointers.Remove(id);
        }
        else
        {
            _pointers[id] = e.Position;
        }
        if (_dismissingPointers.Count > 0 && _dismissingPointers.Contains(id) && DispatchDismissingPointer(e)) return;
        Element? captured = null;
        if (_captures.TryGetValue(id, out var capture))
        {
            captured = capture.Element;
            _captures[id] = capture with { Event = e };
        }
        switch (e.Kind)
        {
            case PointerEventKind.Enter:
                SetHovered(id, HitTest(e.Position));
                RaiseHoverChanges();
                break;
            case PointerEventKind.Move:
                {
                    // Far enough from a press on what drags: the system drags it, and the press does nothing more.
                    if (_dragPress is { } press && press.PointerId == id && StartDragFrom(press, e)) break;
                    var hit = HitTest(e.Position);
                    SetHovered(id, hit);
                    RaiseHoverChanges();
                    Route(captured ?? hit, e);
                    break;
                }
            case PointerEventKind.Down:
                {
                    // A press on another of a menu bar's titles while one of its menus is open opens that one at once,
                    // rather than only closing the one open.
                    if (HasMenuBars && MenuBarsTakePress(HitTest(e.Position), switches: captured is null && e.ChangedButton == PointerButtons.Primary))
                    {
                        _dismissingPointers.Add(id);
                        SetHovered(id, HitTest(e.Position));
                        RaiseHoverChanges();
                        break;
                    }
                    // A press outside popups dismissed lightly closes them, and does nothing else.
                    if (captured is null && _popups.Count > 0 && DismissPopupsOutside(e.Position))
                    {
                        _dismissingPointers.Add(id);
                        SetHovered(id, HitTest(e.Position));
                        RaiseHoverChanges();
                        break;
                    }
                    var hit = HitTest(e.Position);
                    SetHovered(id, hit);
                    RaiseHoverChanges();
                    // A hover handler may have taken what was hit out of the tree, or closed the window: then the press
                    // reaches nothing, and nothing takes the pointer (a closed window would hold it for good).
                    if (hit is not null && hit.Window != this) hit = null;
                    // A Control-click on Apple platforms is a secondary press where there is a context menu for it,
                    // and does only what one does: the elements see it as one (a row selects itself), neither taking
                    // the pointer nor focus, and the menu shows unless they handle it.
                    if (captured is null && hit is not null && e.ChangedButton == PointerButtons.Primary && e.Modifiers == KeyModifiers.Control
                        && KeyBindings == KeyBindingStyle.Apple && ContextMenuOwner(hit) is not null)
                    {
                        var secondary = e with { Buttons = (e.Buttons & ~PointerButtons.Primary) | PointerButtons.Secondary, ChangedButton = PointerButtons.Secondary, Modifiers = KeyModifiers.None };
                        // The rest of the press (its moves, its release) reaches nothing, as for one that closed popups.
                        _dismissingPointers.Add(id);
                        if (!Route(hit, secondary) && hit.Window == this) _ = ShowContextMenu(hit, e.Position - hit.BoundsInWindow.TopLeft, highlightFirst: false);
                        break;
                    }
                    if (captured is null && hit is not null) _captures[id] = new PointerCapture(hit, e);
                    if (e.ChangedButton == PointerButtons.Primary) FocusFromPointer(hit);
                    if (captured is null && e.ChangedButton == PointerButtons.Primary) PressedOnDragSource(hit, e);
                    var handled = Route(captured ?? hit, e);
                    // A secondary press the elements left alone shows the context menu where it pressed.
                    if (!handled && captured is null && hit is { } pressed && pressed.Window == this && e.ChangedButton == PointerButtons.Secondary)
                    {
                        _ = ShowContextMenu(pressed, e.Position - pressed.BoundsInWindow.TopLeft, highlightFirst: false);
                    }
                    break;
                }
            case PointerEventKind.Up:
                {
                    if (_dragPress?.PointerId == id) _dragPress = null;
                    Route(captured ?? HitTest(e.Position), e);
                    if (e.Buttons == PointerButtons.None) _captures.Remove(id);
                    // A finger that lifts hovers nowhere; a mouse or pen still hovers where it is, over the tree as
                    // the handlers left it: a click may have removed what was under the pointer, or closed the window.
                    SetHovered(id, e.Type == PointerType.Touch ? null : HitTest(e.Position));
                    RaiseHoverChanges();
                    break;
                }
            case PointerEventKind.Cancel:
                if (_dragPress?.PointerId == id) _dragPress = null;
                _captures.Remove(id);
                if (captured is not null) Cancel(captured, e);
                SetHovered(id, null);
                RaiseHoverChanges();
                break;
            case PointerEventKind.Leave:
                SetHovered(id, null);
                RaiseHoverChanges();
                break;
        }
    }

    /// <summary>
    /// An event of a pointer whose press closed popups: it still hovers, but reaches nothing until it goes up.
    /// </summary>
    /// <returns>Whether that took care of it; false when it is the pointer's next press, dispatched as any.</returns>
    private bool DispatchDismissingPointer(in PointerEvent e)
    {
        var id = e.PointerId;
        switch (e.Kind)
        {
            case PointerEventKind.Move:
                SetHovered(id, HitTest(e.Position));
                RaiseHoverChanges();
                return true;
            case PointerEventKind.Up:
                if (e.Buttons == PointerButtons.None) _dismissingPointers.Remove(id);
                SetHovered(id, e.Type == PointerType.Touch ? null : HitTest(e.Position));
                RaiseHoverChanges();
                return true;
            case PointerEventKind.Down:
                // Another button of the same press.
                if (e.Buttons != e.ChangedButton) return true;
                _dismissingPointers.Remove(id);
                return false;
            default:
                _dismissingPointers.Remove(id);
                return false;
        }
    }

    /// <returns>Whether an element handled it.</returns>
    private bool Route(Element? target, in PointerEvent e)
    {
        // The target may have left the tree before its event: moving focus away on a press runs handlers.
        if (target is null || target.Window != this || !target.IsEffectivelyEnabled) return false;
        var args = _dispatchDepth == 0 ? _pointerArgs : new PointerEventArgs();
        args.Window = this;
        args.Event = e;
        args.Source = target;
        args.Handled = false;
        _dispatchDepth++;
        try
        {
            for (var element = target; element is not null && !args.Handled; element = element.Parent)
            {
                switch (e.Kind)
                {
                    case PointerEventKind.Down:
                        element.OnPointerDown(args);
                        break;
                    case PointerEventKind.Move:
                        element.OnPointerMove(args);
                        break;
                    case PointerEventKind.Up:
                        element.OnPointerUp(args);
                        break;
                }
                // An element may leave the tree in its handler.
                if (element.Window != this) break;
            }
        }
        finally
        {
            _dispatchDepth--;
            args.Source = null!;
        }
        return args.Handled;
    }

    /// <summary>
    /// Sends the events of <paramref name="e"/>'s pointer to <paramref name="element"/> until it goes up; an element
    /// that held its capture before is told it lost the pointer.
    /// </summary>
    internal void Capture(in PointerEvent e, Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element.Window != this) throw new InvalidOperationException("Only an element in the window can capture its pointers.");
        _captures.TryGetValue(e.PointerId, out var old);
        _captures[e.PointerId] = new PointerCapture(element, e, Explicit: true);
        if (old.Element is { } previous && previous != element) Cancel(previous, e);
    }

    /// <summary>The element holding pointer <paramref name="pointerId"/>'s capture, if any.</summary>
    public Element? GetCapture(long pointerId) => _captures.TryGetValue(pointerId, out var capture) ? capture.Element : null;

    /// <summary>
    /// Tells <paramref name="element"/>, which held the capture of <paramref name="last"/>'s pointer, that it lost the
    /// pointer without it going up. Only the element is told (a cancel doesn't bubble), and even a disabled one is,
    /// so a control can always let go of its pressed state.
    /// </summary>
    private void Cancel(Element element, in PointerEvent last)
    {
        var args = _dispatchDepth == 0 ? _pointerArgs : new PointerEventArgs();
        args.Window = this;
        args.Event = last with { Kind = PointerEventKind.Cancel, Buttons = PointerButtons.None, ChangedButton = PointerButtons.None, ClickCount = 0 };
        args.Source = element;
        args.Handled = false;
        _dispatchDepth++;
        try
        {
            element.OnPointerCancel(args);
        }
        finally
        {
            _dispatchDepth--;
            args.Source = null!;
        }
    }

    /// <summary>
    /// The element holding a pointer's capture, and the pointer's last event; <paramref name="Explicit"/> when an
    /// element took it (a button, a slider, a text box selecting), not only the one pressed holding it.
    /// </summary>
    private readonly record struct PointerCapture(Element Element, PointerEvent Event, bool Explicit = false);

    /// <summary>Moves pointer <paramref name="pointerId"/>'s hover to <paramref name="hit"/> and its ancestors.</summary>
    private void SetHovered(long pointerId, Element? hit)
    {
        _hovered.TryGetValue(pointerId, out var old);
        if (old == hit) return;
        if (hit is null) _hovered.Remove(pointerId);
        else _hovered[pointerId] = hit;
        // Count the new path first, so ancestors both paths share never flicker out.
        for (var element = hit; element is not null; element = element.Parent)
        {
            if (element.HoverCount++ != 0) continue;
            element.SetState(InteractionStates.PointerOver, true);
            if (element.TracksHover) _hoverChanges.Add(element);
        }
        for (var element = old; element is not null; element = element.Parent)
        {
            if (--element.HoverCount != 0) continue;
            element.SetState(InteractionStates.PointerOver, false);
            if (element.TracksHover) _hoverChanges.Add(element);
        }
    }

    /// <summary>
    /// Raises <see cref="Element.PointerEnter"/> and <see cref="Element.PointerLeave"/> for what hover changed since
    /// last time: once the bookkeeping is done, so handlers never run with it half done or the tree half changed.
    /// Leaves come first, from the innermost element out, then enters from the outermost in, as on the web; an element
    /// whose hover came and went again since is told nothing, and one that left the window is told nothing either.
    /// </summary>
    private void RaiseHoverChanges()
    {
        // Handlers may move the hover again (by changing the tree under the pointer): what that changes is raised too.
        for (var round = 0; _hoverChanges.Count > 0; round++)
        {
            if (round == MaxHoverRounds) throw new InvalidOperationException("Pointer enter and leave handlers kept changing what the pointer is over.");
            // Taken out first: handlers may add changes, or close the window, which forgets them.
            _hoverRaising.AddRange(_hoverChanges);
            _hoverChanges.Clear();
            try
            {
                foreach (var element in _hoverRaising)
                {
                    if (element.Window != this || !IsOpen)
                    {
                        if (element.HoverCount == 0 || element.Window != this) element.HoverRaised = false;
                    }
                    else if (element.HoverRaised && element.HoverCount == 0)
                    {
                        element.HoverRaised = false;
                        element.RaisePointerLeave();
                    }
                }
                for (var i = _hoverRaising.Count - 1; i >= 0; i--)
                {
                    var element = _hoverRaising[i];
                    if (IsOpen && element.Window == this && !element.HoverRaised && element.HoverCount > 0)
                    {
                        element.HoverRaised = true;
                        element.RaisePointerEnter();
                    }
                }
            }
            finally
            {
                _hoverRaising.Clear();
            }
        }
    }

    private const int MaxHoverRounds = 8;

    /// <summary>Elements moved (laid out again, or scrolled): what a still pointer is over may have changed.</summary>
    internal void OnElementsMoved()
    {
        _elementsMoved = true;
        OnAccessibilityLayoutChanged();
    }

    /// <summary>Hovers each pointer in the view over what is where it is now.</summary>
    private void HoverAgain()
    {
        foreach (var (id, position) in _pointers) SetHovered(id, HitTest(position));
        UpdateCursor();
        UpdateToolTip();
    }

    // ---- Scrolling and gestures --------------------------------------------------------------------------------

    void IViewHandler.OnScroll(in ScrollEvent e) =>
        Reactive.Reactive.Batch((this, e), static state => state.Item1.DispatchScroll(state.e));

    private void DispatchScroll(in ScrollEvent e)
    {
        DismissToolTip();
        // Another device's scroll stops a finger's coasting, as a new scroll stops the system's momentum.
        StopFling(e.Timestamp);
        // Scrolling outside popups dismissed lightly closes them, and scrolls nothing.
        if (_popups.Count > 0 && DismissPopupsOutside(e.Position)) return;
        _ = RouteScroll(HitTest(e.Position), e);
    }

    /// <summary>Sends a scroll to <paramref name="target"/> and up through its ancestors until one takes it; returns whether one did.</summary>
    private bool RouteScroll(Element? target, in ScrollEvent e)
    {
        if (target is null || target.Window != this || !target.IsEffectivelyEnabled) return false;
        var args = _dispatchDepth == 0 ? _scrollArgs : new ScrollEventArgs();
        args.Event = e;
        args.Source = target;
        args.Handled = false;
        _dispatchDepth++;
        try
        {
            for (var element = target; element is not null && !args.Handled; element = element.Parent)
            {
                element.OnScroll(args);
                if (element.Window != this) break;
            }
            return args.Handled;
        }
        finally
        {
            _dispatchDepth--;
            args.Source = null!;
        }
    }

    void IViewHandler.OnGesture(in GestureEvent e) =>
        Reactive.Reactive.Batch((this, e), static state => state.Item1.DispatchGesture(state.e));

    private void DispatchGesture(in GestureEvent e)
    {
        DismissToolTip();
        if (_popups.Count > 0 && DismissPopupsOutside(e.Position)) return;
        _ = RouteGesture(HitTest(e.Position), e);
    }

    /// <summary>Sends a gesture to <paramref name="target"/> and up through its ancestors until one takes it; returns whether one did.</summary>
    private bool RouteGesture(Element? target, in GestureEvent e)
    {
        if (target is null || target.Window != this || !target.IsEffectivelyEnabled) return false;
        var args = _dispatchDepth == 0 ? _gestureArgs : new GestureEventArgs();
        args.Event = e;
        args.Source = target;
        args.Handled = false;
        _dispatchDepth++;
        try
        {
            for (var element = target; element is not null && !args.Handled; element = element.Parent)
            {
                element.OnGesture(args);
                if (element.Window != this) break;
            }
            return args.Handled;
        }
        finally
        {
            _dispatchDepth--;
            args.Source = null!;
        }
    }

    // ---- Keyboard and focus ------------------------------------------------------------------------------------

    bool IViewHandler.OnKey(in KeyEvent e)
    {
        // Escape ends picking an element without one, as in browser developer tools.
        if (_overlay is { IsPicking: true } overlay && e.Kind == KeyEventKind.Down && e.Key == Key.Escape)
        {
            overlay.EndPicking(null);
            if (!DropOverlayIfEmpty()) Ask("picking an element ended");
            return true;
        }
        // The developer tools' shortcut, before the elements: an app's own key handling can't keep them from opening.
        if (Application?.DeveloperTools is { } tools && DeveloperToolsShortcut.Matches(e, KeyBindings))
        {
            if (!e.IsRepeat) tools.Open(this);
            return true;
        }
        // A key puts the tooltip away.
        if (e.Kind == KeyEventKind.Down) DismissToolTip();
        Reactive.Reactive.Batch((this, e), static state => state.Item1._keyHandled = state.Item1.DispatchKey(state.e));
        return _keyHandled;
    }

    private bool DispatchKey(in KeyEvent e)
    {
        _lastInputWasKeyboard = true;
        // The menu bar the keyboard reaches sees Alt go up alone, and has the keys while the keyboard is at it.
        var menuBar = HasMenuBars ? KeyboardMenuBar : null;
        if (menuBar is not null && menuBar.OnKeyBeforeElements(e)) return true;
        var target = _focused ?? _content;
        var handled = false;
        if (target is not null && target.IsEffectivelyEnabled)
        {
            var args = _dispatchDepth == 0 ? _keyArgs : new KeyEventArgs();
            args.Event = e;
            args.Source = target;
            args.KeyBindings = KeyBindings;
            args.IsTextInputActive = _textInputClient is not null;
            args.Handled = false;
            _dispatchDepth++;
            try
            {
                for (var element = target; element is not null && !args.Handled; element = element.Parent)
                {
                    if (e.Kind == KeyEventKind.Down) element.OnKeyDown(args);
                    else element.OnKeyUp(args);
                    if (element.Window != this) break;
                }
            }
            finally
            {
                _dispatchDepth--;
                args.Source = null!;
            }
            handled = args.Handled;
        }
        // A key the elements left may be a menu bar command's shortcut, which the window offers the app's commands
        // where the platform shows no menu bar to take it (as it does before text input sees it).
        if (!handled && Application is { } app) handled = app.PerformMenuShortcut(e);
        // Alt and a menu's access key, or F10, nothing took: the menu bar the keyboard reaches.
        if (!handled && menuBar is not null && menuBar.Window == this) handled = menuBar.OnKeyAfterElements(e);
        // Shift+F10 or the Menu key nothing took shows the context menu for where focus is, under its first line.
        if (!handled && e.Kind == KeyEventKind.Down && !e.IsRepeat && _focused is { } focused
            && ((e.Key == Key.ContextMenu && e.Modifiers == KeyModifiers.None) || (e.Key == Key.F10 && e.Modifiers == KeyModifiers.Shift)))
        {
            var under = focused.ContextMenuFocusArea is { } area ? new Point(area.X, area.Bottom) : new Point(0, MathF.Min(focused.Bounds.Height, ContextMenuLine(focused)));
            handled = ShowContextMenu(focused, under, highlightFirst: true);
        }
        if (!handled && e.Kind == KeyEventKind.Down && e.Key == Key.Tab && (e.Modifiers & ~KeyModifiers.Shift) == 0)
        {
            MoveFocus(forward: (e.Modifiers & KeyModifiers.Shift) == 0);
            handled = true;
        }
        // Escape nothing took closes the topmost popup dismissed lightly.
        if (!handled && e.Kind == KeyEventKind.Down && e.Key == Key.Escape && e.Modifiers == KeyModifiers.None)
        {
            for (var i = _popups.Count - 1; i >= 0; i--)
            {
                if (!_popups[i].LightDismiss) continue;
                ClosePopup(_popups[i], PopupCloseReason.Escape);
                handled = true;
                break;
            }
        }
        return handled;
    }

    /// <summary>
    /// Whether the Edit menu's <paramref name="command"/> does something for what has focus now, for an Edit menu the
    /// window draws (<see cref="WindowMenuBar"/>): the text being edited, as its options allow and as it is (Cut and Copy
    /// with a selection, Paste with a clipboard, Select All with text); else the focused element, asked as the system's
    /// Edit menu asks it (<see cref="Element.OnEditCommand"/>).
    /// </summary>
    internal bool CanPerformEditCommand(EditCommand command)
    {
        if (_textInputClient is not { } client) return DispatchEditCommand(command, perform: false);
        if (!_textInputOptions.Allows(EditCommands.ToTextCommand(command))) return false;
        return command switch
        {
            EditCommand.Cut or EditCommand.Copy => !client.Selection.IsEmpty,
            EditCommand.Paste => Clipboard is not null,
            EditCommand.SelectAll => client.Length > 0,
            _ => true,
        };
    }

    /// <summary>Does the Edit menu's <paramref name="command"/> for what has focus now, where it does something (<see cref="CanPerformEditCommand"/>).</summary>
    internal void PerformEditCommand(EditCommand command)
    {
        if (!CanPerformEditCommand(command)) return;
        if (_textInputClient is { } client) _ = client.OnCommand(new TextInputCommand(EditCommands.ToTextCommand(command)));
        else _ = DispatchEditCommand(command, perform: true);
    }

    bool IViewHandler.OnEditCommand(EditCommand command, bool perform)
    {
        // Choosing one is input, as a key is: the tooltip goes. Asking, as the menu shows, changes nothing.
        if (perform) DismissToolTip();
        Reactive.Reactive.Batch((this, command, perform), static state => state.Item1._editHandled = state.Item1.DispatchEditCommand(state.command, state.perform));
        return _editHandled;
    }

    /// <summary>
    /// Offers an Edit menu command to the focused element (or the content, with none) and up through its ancestors until
    /// one takes it (<see cref="Element.OnEditCommand"/>), as keys go.
    /// </summary>
    private bool DispatchEditCommand(EditCommand command, bool perform)
    {
        var target = _focused ?? _content;
        if (target is null || !target.IsEffectivelyEnabled) return false;
        var args = _dispatchDepth == 0 ? _editArgs : new EditCommandEventArgs();
        args.Command = command;
        args.Performs = perform;
        args.Source = target;
        args.Handled = false;
        _dispatchDepth++;
        try
        {
            for (var element = target; element is not null && !args.Handled; element = element.Parent)
            {
                element.OnEditCommand(args);
                if (element.Window != this) break;
            }
            return args.Handled;
        }
        finally
        {
            _dispatchDepth--;
            args.Source = null!;
        }
    }

    void IViewHandler.OnFocusChanged(bool focused) =>
        Reactive.Reactive.Batch((this, focused), static state => state.Item1.SetViewFocus(state.focused));

    private void SetViewFocus(bool focused)
    {
        if (_viewFocused == focused) return;
        // Turning to another window closes the popups dismissed lightly, as it does menus, and puts the tooltip away.
        if (!focused)
        {
            DismissToolTip();
            if (_popups.Count > 0) CloseLightPopups(PopupCloseReason.WindowDeactivated);
            // The keyboard leaves the menu bar with the window (Alt+Tab away doesn't come back to it).
            ForEachMenuBar(0, static (bar, _) => bar.OnWindowDeactivated());
        }
        _viewFocused = focused;
        if (!focused) LostKeyboard?.Invoke();
        _chrome?.UpdateActive();
        UpdateToastTimers();
        // The anchor holding focus has it, to the app, as much as the element in its popup does.
        if (_focusHolder is { } holder)
        {
            if (focused) holder.RaiseGotFocus();
            else holder.RaiseLostFocus();
        }
        if (_focused is not { } element) return;
        element.SetState(InteractionStates.Focused, focused);
        element.SetState(InteractionStates.FocusVisible, focused && _focusVisible);
        if (focused)
        {
            element.OnGotFocus();
            element.RaiseGotFocus();
        }
        else
        {
            element.OnLostFocus();
            element.RaiseLostFocus();
        }
        SyncTextInput();
    }

    /// <summary>
    /// Gives <paramref name="element"/> focus, shown if the last input was from the keyboard, and shows it in its
    /// scrollers once laid out (it may be just built), as <see cref="MoveFocus"/> does at once.
    /// </summary>
    internal bool Focus(Element element)
    {
        if (!CanFocus(element)) return false;
        var moves = _focused != element;
        SetFocus(element, _lastInputWasKeyboard);
        // Unless it had focus already, or what focus moving ran moved it on.
        if (moves && _focused == element) BringIntoView(element);
        return true;
    }

    /// <summary>
    /// Gives <paramref name="element"/> focus as the keyboard does (as Tab reaching it would): shown, as its focus ring,
    /// and brought into view. What automation's focus does, so that what it shows is what a keyboard user sees.
    /// </summary>
    /// <returns>Whether the element has focus after it (what focus moving ran may move it on).</returns>
    internal bool FocusAsKeyboard(Element element)
    {
        if (!CanFocus(element)) return false;
        _lastInputWasKeyboard = true;
        var moves = _focused != element;
        SetFocus(element, visible: true);
        if (moves && _focused == element) BringIntoView(element);
        return _focused == element;
    }

    /// <summary>Whether <paramref name="element"/> can take focus now: in this window, focusable, enabled, shown, and inside the modal shown if there is one.</summary>
    internal bool CanFocus(Element element)
    {
        if (element.Window != this || !element.Focusable || !element.IsEffectivelyEnabled) return false;
        // While a modal is shown, nothing outside it takes focus.
        if (_modals.Count > 0 && ActiveModal is { } modal && !IsLogicallyWithin(element, modal)) return false;
        for (var e = element; e is not null; e = e.Parent)
        {
            if (!e.IsVisible || e.IsInert) return false;
        }
        return true;
    }

    /// <summary>Moves focus to <paramref name="element"/> (or none).</summary>
    /// <param name="tell">
    /// Whether to raise <see cref="Element.LostFocus"/> on the element losing focus; not when it loses it on its way
    /// out of the tree (its virtual is still called).
    /// </param>
    /// <remarks>
    /// <para>
    /// What is told may run code that moves focus again or changes the tree. The element losing focus is told while
    /// no element has it; if its handlers move focus, their move wins and this one ends there, so an element is only
    /// ever told it lost focus after it was told it got it. The element getting focus is checked again afterwards, as
    /// they may have removed, hidden or disabled it.
    /// </para>
    /// <para>
    /// Focus going from an anchor into its popup that holds its focus (<see cref="Popup.HoldsAnchorFocus"/>), moving
    /// in it, and coming back, the anchor isn't told it lost focus or got it again, nor does its focus binding follow:
    /// only the element's own virtuals and state follow where the keyboard really is. Once focus goes anywhere else,
    /// the anchor is told it lost focus, after the element in the popup.
    /// </para>
    /// </remarks>
    private void SetFocus(Element? element, bool visible, bool tell = true)
    {
        if (_focused == element)
        {
            _focusVisible = element is not null && visible;
            element?.SetState(InteractionStates.FocusVisible, _viewFocused && _focusVisible);
            return;
        }
        var move = ++_focusMoves;
        var previous = _focused;
        var holder = _focusHolder;
        var heldBy = element is null ? null : FocusHolderOf(element);
        // The holder keeps focus while it goes to the holder's popup, back to the holder, or nowhere as the popup
        // closes on the way back.
        var keepsHolder = holder is not null && (element == holder || heldBy == holder || (element is null && !tell));
        if (_focused is { } old)
        {
            _focused = null;
            old.SetState(InteractionStates.Focused | InteractionStates.FocusVisible, false);
            // Into its own popup: it holds focus.
            var holds = heldBy == old;
            if (holds)
            {
                // A holder before it, whose popup it is in, is let go of below.
                _focusHolder = old;
            }
            else
            {
                old.OnFocusReleased();
            }
            if (_viewFocused)
            {
                old.OnLostFocus();
                if (tell && !holds) old.RaiseLostFocus();
            }
            if (_focusMoves != move) return;
            if (element is not null && !CanFocus(element)) element = null;
            // Its popup can't take focus after all: focus goes nowhere, and it did lose it.
            if (holds && element is null)
            {
                _focusHolder = null;
                old.OnFocusReleased();
                if (_viewFocused && tell) old.RaiseLostFocus();
                if (_focusMoves != move) return;
            }
        }
        if (holder is not null && !keepsHolder)
        {
            if (_focusHolder == holder) _focusHolder = null;
            holder.OnFocusReleased();
            if (_viewFocused) holder.RaiseLostFocus();
            if (_focusMoves != move) return;
            if (element is not null && !CanFocus(element)) element = null;
        }
        // Back at the holder: it had focus all along, to the app.
        var returning = element is not null && element == holder && keepsHolder;
        if (returning) _focusHolder = null;
        _focusVisible = element is not null && visible;
        _focused = element;
        if (element is not null && previous is not null && _popups.Count > 0) NoteFocusEntering(previous, element);
        if (element is not null)
        {
            element.SetState(InteractionStates.Focused, _viewFocused);
            element.SetState(InteractionStates.FocusVisible, _viewFocused && _focusVisible);
            if (!returning) element.OnFocusAssigned();
            if (_focusMoves != move) return;
            if (_viewFocused)
            {
                element.OnGotFocus();
                if (!returning) element.RaiseGotFocus();
                // Its handlers moved focus on, and that move finished the work.
                if (_focusMoves != move) return;
            }
        }
        SyncTextInput();
        NotifyAccessibilityFocus();
        Application?.Watcher?.OnFocusChanged(this);
    }

    /// <summary>
    /// Focus went from <paramref name="previous"/> to <paramref name="element"/>: if that took it into a popup that
    /// takes no focus from elsewhere, the popup remembers where it was, to give it back there when it closes (from
    /// another such popup, where focus was before that one).
    /// </summary>
    private void NoteFocusEntering(Element previous, Element element)
    {
        var to = element;
        while (to.Parent is { } parent) to = parent;
        if (to.HostPopup is not { TakesFocus: false } popup || previous.Window != this) return;
        var from = previous;
        while (from.Parent is { } parent) from = parent;
        if (from == to) return;
        popup.FocusBefore = from.HostPopup is { TakesFocus: false, FocusBefore: { } earlier } ? earlier : previous;
    }

    /// <summary>The element that holds focus for <paramref name="element"/>, in an open popup that keeps another's focus (<see cref="Popup.FocusKeeper"/>); null if none does.</summary>
    private static Element? FocusHolderOf(Element element)
    {
        var root = element;
        while (root.Parent is { } parent) root = parent;
        return root.HostPopup is { IsOpen: true, FocusKeeper: { } keeper } ? keeper : null;
    }

    /// <summary>
    /// Starts the platform's text input for the focused element's client, or ends it, so that it is active exactly
    /// while an element that takes text has focus in a window that has the platform's.
    /// </summary>
    internal void SyncTextInput()
    {
        var element = _viewFocused && _view is not null ? _focused : null;
        var client = element?.TextInputClient;
        var options = client is null ? default : element!.TextInputOptions;
        _textInputElement = client is null ? null : element;
        if (ReferenceEquals(client, _textInputClient) && options == _textInputOptions) return;
        _textInputClient = client;
        _textInputOptions = options;
        _view?.SetTextInput(client, options);
    }

    internal void NotifyTextInputChanged(Element element, TextInputChanges changes)
    {
        if (element == _textInputElement && changes != TextInputChanges.None) _view?.NotifyTextInputChanged(changes);
    }

    /// <summary>Takes focus from <paramref name="element"/>, if it has it, leaving none.</summary>
    internal void Unfocus(Element element)
    {
        if (_focused == element) SetFocus(null, visible: false);
    }

    /// <summary>
    /// A press focuses the nearest focusable element at or above what it hit, or takes focus away; unless an element on
    /// the way says a press leaves focus be (<see cref="Element.FocusOnPress"/>).
    /// </summary>
    private void FocusFromPointer(Element? hit)
    {
        // Outside the modal shown, a press leaves focus where it is.
        if (_modals.Count > 0 && ActiveModal is { } modal && (hit is null || !IsLogicallyWithin(hit, modal))) return;
        for (var element = hit; element is not null; element = element.Parent)
        {
            if (!element.FocusOnPress) return;
            if (CanFocus(element))
            {
                SetFocus(element, visible: false);
                return;
            }
        }
        SetFocus(null, visible: false);
    }

    /// <summary>
    /// Moves focus to the next (or previous) focusable element in tree order that is a stop for Tab
    /// (<see cref="Element.IsTabStop"/>), wrapping around, and shows it. With only the focused element focusable, focus
    /// stays there and shows.
    /// </summary>
    /// <remarks>
    /// While a modal is shown, Tab goes round what is in it. Else it goes through the window's roots in turn: the
    /// content, then the popups (but those input passes through) as they opened, so a notice on the window that takes
    /// no focus is reached after the content's last stop, and the content's first after it.
    /// </remarks>
    /// <returns>Whether an element has focus now.</returns>
    public bool MoveFocus(bool forward)
    {
        var modal = _modals.Count > 0 ? ActiveModal : null;
        var start = _focused is { } focused && TabRootOf(focused, modal) is not null ? focused : null;
        var element = start;
        Element? first = null;
        // Once around the roots: back at the focused element, or at the first one visited when none had focus.
        while (true)
        {
            element = forward ? NextTabElement(element, modal) : PreviousTabElement(element, modal);
            if (element is not null && element == start)
            {
                SetFocus(start, visible: true);
                return true;
            }
            if (element is null || element == first) return false;
            first ??= element;
            if (CanFocus(element) && element.IsTabStop)
            {
                TabDirection = forward ? 1 : -1;
                SetFocus(element, visible: true);
                TabDirection = 0;
                // Unless what focus moving away ran moved it again.
                if (_focused != element) return _focused is not null;
                ShowInScrollers(element);
                return true;
            }
        }
    }

    /// <summary>
    /// While Tab moves focus, which way: 1 forward, -1 back; 0 otherwise. Focus moving into an element with stops of its
    /// own (a web page's) goes to the first or the last of them by it.
    /// </summary>
    internal int TabDirection { get; private set; }

    /// <summary>The element after <paramref name="element"/> for Tab: the next in its root, else the first of the next root; the first root's after null.</summary>
    private Element? NextTabElement(Element? element, Element? modal)
    {
        if (element is null || TabRootOf(element, modal) is not { } root) return AdjacentTabRoot(null, forward: true, modal);
        var next = NextInOrder(root, element);
        return next == root ? AdjacentTabRoot(root, forward: true, modal) : next;
    }

    /// <summary>The element before <paramref name="element"/> for Tab: the previous in its root, else the last of the root before; the last root's last after null.</summary>
    private Element? PreviousTabElement(Element? element, Element? modal)
    {
        if (element is null || TabRootOf(element, modal) is not { } root)
        {
            return AdjacentTabRoot(null, forward: false, modal) is { } last ? LastInOrder(last) : null;
        }
        if (element != root) return PreviousInOrder(root, element);
        return AdjacentTabRoot(root, forward: false, modal) is { } before ? LastInOrder(before) : null;
    }

    /// <summary>
    /// The root Tab goes through that <paramref name="element"/> is in: the modal shown, if there is one; else the
    /// content or a popup's element. Null when it is in none (outside the modal shown, in a popup input passes through).
    /// </summary>
    private Element? TabRootOf(Element element, Element? modal)
    {
        if (modal is not null) return IsWithin(element, modal) ? modal : null;
        var root = element;
        while (root.Parent is { } parent) root = parent;
        if (root == _content) return root;
        return root.HostPopup is { PassesThrough: false } popup && _popups.Contains(popup) ? root : null;
    }

    /// <summary>
    /// The root Tab goes to after (or before) <paramref name="root"/>, round the roots and back to it when it is the
    /// only one: the modal shown, alone; else the content, then the popups' elements but those input passes through.
    /// The first (or last) after null; null when there are none.
    /// </summary>
    private Element? AdjacentTabRoot(Element? root, bool forward, Element? modal)
    {
        if (modal is not null) return modal;
        // The content is root 0, each popup the one after it.
        var count = _popups.Count + 1;
        var at = forward ? -1 : count;
        if (root is not null)
        {
            at = root == _content ? 0 : root.HostPopup is { } host ? _popups.IndexOf(host) + 1 : -1;
            if (at < 0) at = forward ? -1 : count;
        }
        for (var step = 0; step < count; step++)
        {
            at = forward ? (at + 1) % count : (at - 1 + count) % count;
            var candidate = at == 0 ? _content : _popups[at - 1] is { PassesThrough: false } popup ? popup.Content : null;
            if (candidate is not null) return candidate;
        }
        return null;
    }

    /// <summary>
    /// Scrolls each scroller around <paramref name="element"/>, innermost first, to show it, or the part of it
    /// <paramref name="area"/> covers (in its coordinates).
    /// </summary>
    internal static void ShowInScrollers(Element element, Rect? area = null)
    {
        for (var ancestor = element.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor is Scroller scroller) scroller.ShowDescendant(element, area);
        }
    }

    /// <summary>The element after <paramref name="element"/> in pre-order, skipping hidden and disabled subtrees, wrapping to the root; the root after null.</summary>
    private static Element? NextInOrder(Element root, Element? element)
    {
        if (element is null) return root;
        if (element.IsVisible && element.IsEnabled && element.ChildCount > 0) return element.GetChild(0);
        while (element != root)
        {
            var parent = element.Parent!;
            var index = parent.IndexOfChild(element);
            if (index + 1 < parent.ChildCount) return parent.GetChild(index + 1);
            element = parent;
        }
        return root;
    }

    /// <summary>The element before <paramref name="element"/> in pre-order, skipping hidden and disabled subtrees, wrapping to the last one.</summary>
    private static Element? PreviousInOrder(Element root, Element? element)
    {
        if (element is null || element == root) return LastInOrder(root);
        var parent = element.Parent!;
        var index = parent.IndexOfChild(element);
        return index > 0 ? LastInOrder(parent.GetChild(index - 1)) : parent;
    }

    private static Element LastInOrder(Element element)
    {
        while (element.IsVisible && element.IsEnabled && element.ChildCount > 0) element = element.GetChild(element.ChildCount - 1);
        return element;
    }

    // ---- Elements leaving ----------------------------------------------------------------------------------------

    /// <summary><paramref name="element"/> was hidden: it and its subtree let go of focus, captures and hover.</summary>
    internal void OnHidden(Element element)
    {
        ReleaseInput(element);
        if (_popups.Count > 0) ClosePopupsAnchoredIn(element, PopupCloseReason.AnchorGone);
    }

    /// <summary><paramref name="element"/> can't keep focus any more (it stopped being focusable).</summary>
    internal void OnFocusLost(Element element)
    {
        // An anchor holding focus is let go of as the focused element would be: its binding follows, it isn't told.
        if (_focusHolder is { } holder && IsWithin(holder, element))
        {
            _focusHolder = null;
            holder.OnFocusReleased();
        }
        if (_focused is not { } focused || !IsWithin(focused, element)) return;
        SetFocus(null, visible: false, tell: false);
        // Within a modal, focus goes back into it.
        if (_modals.Count > 0) OnModalFocusLost();
    }

    /// <summary>
    /// Lets go of <paramref name="element"/>'s subtree, which left the tree or was hidden: it no longer has focus,
    /// captures (their holders get a cancel) or hover.
    /// </summary>
    /// <remarks>
    /// What is told may run code that changes input again, even release more of it, so each pointer is looked up
    /// afresh rather than from a list made before. There are only ever a few pointers.
    /// </remarks>
    private void ReleaseInput(Element element)
    {
        ReleaseFocusAndCaptures(element);
        // The pointers hover again where they are, over the tree as it is, once the frame is laid out.
        while (FindHover(element) is { } id)
        {
            SetHovered(id, null);
            _elementsMoved = true;
        }
    }

    private void ReleaseFocusAndCaptures(Element element)
    {
        OnFocusLost(element);
        if (_pointerLockElement is { } locked && IsWithin(locked, element)) ReleasePointer();
        while (FindCapture(element) is { } id)
        {
            var capture = _captures[id];
            _captures.Remove(id);
            Cancel(capture.Element, capture.Event);
        }
    }

    private long? FindCapture(Element subtree)
    {
        foreach (var (id, capture) in _captures)
        {
            if (IsWithin(capture.Element, subtree)) return id;
        }
        return null;
    }

    private long? FindHover(Element subtree)
    {
        foreach (var (id, hovered) in _hovered)
        {
            if (IsWithin(hovered, subtree)) return id;
        }
        return null;
    }

    /// <summary>
    /// <paramref name="element"/>'s subtree was disabled: it gives up focus and captures. Pointers still hover over it
    /// (a disabled control can still show a tooltip), though they reach it with no events.
    /// </summary>
    internal void OnDisabled(Element element) => ReleaseFocusAndCaptures(element);

    /// <summary>Forgets every pointer and the focus (the view closed).</summary>
    private void ResetInput()
    {
        if (_content is { } content) ReleaseInput(content);
        ForgetPointerLock();
        _captures.Clear();
        _pointers.Clear();
        _dismissingPointers.Clear();
        ForgetTouches();
        // A closed view hovers nowhere, and tells no one.
        foreach (var element in _hoverChanges)
        {
            if (element.HoverCount == 0) element.HoverRaised = false;
        }
        _hoverChanges.Clear();
        ForgetDrag();
        _focused = null;
        _focusHolder = null;
        _viewFocused = false;
        SyncTextInput();
    }

    private static bool IsWithin(Element element, Element ancestor)
    {
        for (var e = element; e is not null; e = e.Parent)
        {
            if (e == ancestor) return true;
        }
        return false;
    }
}
