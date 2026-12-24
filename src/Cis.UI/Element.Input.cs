using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

public abstract partial class Element
{
    private InteractionStates _states;
    private Signal<InteractionStates>? _statesSignal;
    private bool _focusable;
    private PointerCursor? _cursor;
    private Func<Menu>? _contextMenu;
    private string? _toolTip;
    private bool? _focusOnPress;
    private TouchDrags? _touchDrags;
    private bool _isModal;
    private bool _isHitTestVisible = true;

    /// <summary>How many pointers hover over the element or one of its descendants.</summary>
    internal int HoverCount;

    /// <summary>Whether a pointer is over the element or one of its descendants.</summary>
    /// <remarks>Reactive: reading it while drawing redraws the element when it changes.</remarks>
    public bool IsPointerOver => (States & InteractionStates.PointerOver) != 0;

    /// <summary>Whether the element has keyboard focus (and its window has the platform's).</summary>
    /// <remarks>Reactive, like <see cref="IsPointerOver"/>.</remarks>
    public bool IsFocused => (States & InteractionStates.Focused) != 0;

    /// <summary>
    /// Whether the element has focus that the user should see: it was given with the keyboard (Tab) rather than by a
    /// click. Draw a focus ring when this is set.
    /// </summary>
    /// <remarks>Reactive, like <see cref="IsPointerOver"/>.</remarks>
    public bool IsFocusVisible => (States & InteractionStates.FocusVisible) != 0;

    private InteractionStates States
    {
        get
        {
            // The signal only exists once something tracks these states.
            if (_statesSignal is null && Reactive.Reactive.IsTracking) _statesSignal = new Signal<InteractionStates>(_states);
            return _statesSignal?.Value ?? _states;
        }
    }

    internal void SetState(InteractionStates state, bool on)
    {
        var states = on ? _states | state : _states & ~state;
        if (states == _states) return;
        _states = states;
        _statesSignal?.Set(states);
    }

    /// <summary>
    /// Makes the menu of commands for the element and what is in it that has none of its own (a row's: open, rename,
    /// delete), each time the user asks for it: a secondary press (a right click, or a Control-click on Apple
    /// platforms) the element's handlers leave alone shows it where the pointer pressed; Shift+F10 or the Menu key,
    /// while focus is in the element, under its first line; assistive technology's Show Menu (offered on the element
    /// and on what is in it, as the pointer reaches it from there), below the node it was asked on. It is disposed
    /// once it has closed. Null (the default) for its parent's.
    /// </summary>
    public Func<Menu>? ContextMenu
    {
        get => _contextMenu;
        set
        {
            if (_contextMenu == value) return;
            var had = _contextMenu is not null;
            _contextMenu = value;
            // Showing it is among the actions of its node and of the nodes in it, when it comes or goes.
            if (had != value is not null) Window?.NotifyAccessibilityStatesWithin(this);
        }
    }

    /// <summary>
    /// The menu the element makes of its own, for itself alone (a text box's: spelling, Look Up, Cut, Copy, Paste),
    /// shown where neither it nor anything around it makes one (<see cref="ContextMenu"/>), or where it comes first
    /// (<see cref="BuiltInContextMenuFirst"/>). Null (the default) for none.
    /// </summary>
    internal virtual Func<Menu>? BuiltInContextMenu => null;

    /// <summary>
    /// Whether the element's own menu (<see cref="BuiltInContextMenu"/>) shows rather than the menu of an element
    /// around it: a text box being typed in.
    /// </summary>
    internal virtual bool BuiltInContextMenuFirst => false;

    /// <summary>
    /// A context menu is about to show for this element or one in it, the element whose menu it is being this one or
    /// one of its ancestors, by whichever means it was asked for: what the menu acts on gets ready, as a list's row
    /// pressed selects itself. Called from the element asked about outward, before the menu is made. Nothing by default.
    /// </summary>
    internal virtual void OnContextMenuRequested()
    {
    }

    /// <summary>
    /// Where, in the element's coordinates, a context menu asked for from the keyboard goes while the element has
    /// focus: below the part of it focus is on (a list's current row); null for below its first line.
    /// </summary>
    internal virtual Rect? ContextMenuFocusArea => null;

    /// <summary>
    /// A few words on what the element does, shown beside the mouse pointer once it has rested on the element, or on
    /// what is in it that has none of its own (a toolbar button's "Show the sidebar"); null (the default) for none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It shows once the pointer has rested on the element as long as the user's setting says
    /// (<see cref="InputSettings.ToolTipDelay"/>), below the pointer (above it where there is no room), and at once on
    /// moving to another element with one while one shows or just after. It goes when the pointer leaves the
    /// element, presses, scrolls, or a key is pressed, and doesn't come back until the pointer has left the element;
    /// nor does it show while a button is held, for touch, or outside a modal that is shown. It shows for a disabled
    /// element too, which may say why it is. Shown, it draws over the content but takes no input: the pointer reaches
    /// what is under it, and nothing it is over is told the pointer left.
    /// </para>
    /// <para>
    /// The keyboard doesn't show it, as on macOS and Windows: assistive technology reads it as the help of the
    /// element's own node (where it doesn't only repeat the element's label), so give it to the element that is read
    /// (the button, not the icon in it). An element with nothing else to name it (an icon-only button) is named by it.
    /// </para>
    /// </remarks>
    public string? ToolTip
    {
        get => _toolTip;
        set
        {
            if (_toolTip == value) return;
            _toolTip = value;
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
            Window?.OnToolTipChanged(this);
            OnToolTipChanged();
        }
    }

    /// <summary>The element's own tooltip changed: a menu's item tells the menu the system draws for it.</summary>
    private protected virtual void OnToolTipChanged()
    {
    }

    /// <summary>
    /// How the mouse pointer looks over the element and what is in it that has no cursor of its own; null (the
    /// default) for its parent's. While an element holds the pointer's capture (a drag), its shape stays wherever the
    /// pointer goes. A disabled element's shape doesn't count. A text box's is <see cref="PointerCursor.Text"/>.
    /// </summary>
    public PointerCursor? Cursor
    {
        get => _cursor;
        set
        {
            if (_cursor == value) return;
            _cursor = value;
            Window?.UpdateCursor();
        }
    }

    /// <summary>
    /// The pointer's shape at <paramref name="point"/> (in the element's coordinates), for an element whose parts differ:
    /// a reader's links. <see cref="Cursor"/> unless overridden; null for its parent's.
    /// </summary>
    protected internal virtual PointerCursor? CursorAt(Point point) => _cursor;

    /// <summary>Whether the element can take keyboard focus (by a click or by Tab).</summary>
    public bool Focusable
    {
        get => _focusable;
        set
        {
            if (_focusable == value) return;
            _focusable = value;
            if (!value) Window?.OnFocusLost(this);
            NotifyAccessibilityChanged(AccessibilityChanges.States);
        }
    }

    /// <summary>
    /// Whether Tab stops at the element when it can take focus: true unless the element is one of a group that is one
    /// stop, as a set of radio buttons is (the chosen one is the stop, and the arrow keys move within the set). A click
    /// or the app still focuses it.
    /// </summary>
    protected internal virtual bool IsTabStop => true;

    /// <summary>
    /// Whether a press moves keyboard focus when this is the nearest element, at or above what the press hit, that can
    /// take focus or says not to: true focuses it if it can take focus, else takes focus away; false leaves focus where
    /// it is. The Mac's toolbars work so: a click on one of their buttons, or between them, leaves the keyboard with the
    /// document. Tab still reaches a focusable element either way, and a text box inside still takes focus when pressed.
    /// Unless set, it is true but for a <see cref="Toolbar"/> and a button (anything pressed) in one.
    /// </summary>
    public bool FocusOnPress
    {
        get => _focusOnPress ?? DefaultFocusOnPress;
        set => _focusOnPress = value;
    }

    /// <summary>What <see cref="FocusOnPress"/> is unless set: true but for a toolbar and a button in one.</summary>
    private protected virtual bool DefaultFocusOnPress => true;

    /// <summary>
    /// Which drags of a finger on a touch screen the element takes for itself, on it or on what is in it, rather than
    /// letting them scroll what is around it. A slider takes drags across, a divider drags along it, a text box and a
    /// reader drags after a hold (selecting text); unless set, an element takes none, but one that moves its window
    /// (<see cref="MovesWindow"/>) takes all. Mouse and pen drags are the elements' whatever this says.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A touch on what can scroll (an element on its way up the tree that scrolls with touch, <see cref="TakesTouchPan"/>,
    /// or zooms with two fingers, <see cref="TakesTouchGesture"/>) is held back from the elements for a moment
    /// (<see cref="Window.TouchPressDelay"/>), as phones do: lifted before that, it is a tap, delivered as a press and
    /// its release; held still, its press is delivered then. Once it moves past the drag threshold
    /// (<see cref="InputSettings.DragThreshold"/>), the window decides whose it is from what it touched up: the first
    /// element that takes drags the way it moved (mostly across or mostly down) keeps it, and so does one that takes
    /// drags after a hold if it was held that long (<see cref="Window.TouchHoldTime"/>); else the first that scrolls
    /// that way gets it, as scroll events (with phases, then momentum after the finger lifts), and the press it made,
    /// if delivered, is cancelled (<see cref="OnPointerCancel"/>), so a button dragged off doesn't click. A touch with
    /// nothing to scroll is the elements' from the start, delivered at once, as a mouse press is.
    /// </para>
    /// <para>
    /// The same as CSS's <c>touch-action</c> turned around: it names what the element does with a finger, not what the
    /// browser may.
    /// </para>
    /// </remarks>
    public TouchDrags TouchDrags
    {
        get => _touchDrags ?? DefaultTouchDrags;
        set => _touchDrags = value;
    }

    /// <summary>What <see cref="TouchDrags"/> is unless set: none, but all for an element that moves its window.</summary>
    private protected virtual TouchDrags DefaultTouchDrags => MovesWindow ? TouchDrags.Any : TouchDrags.None;

    /// <summary>
    /// Whether a finger dragged on a touch screen along <paramref name="axis"/>, on the element or on what is in it,
    /// scrolls the element, now: the window then sends the drag to it as scroll events
    /// (<see cref="OnScroll"/>: logical units, <see cref="GesturePhase.Began"/>, Changed and Ended as a trackpad's
    /// two-finger scroll, then the momentum after the finger lifts, <see cref="ScrollEventArgs.IsMomentum"/>), from what
    /// the finger touched up, so what handles a trackpad's scrolling handles touch the same. A scroller answers whether
    /// it scrolls that way and has somewhere to scroll; nothing else does, unless overridden (an element of an app's
    /// that pans what it shows in its <see cref="OnScroll"/>). See <see cref="TouchDrags"/> for how a touch is decided.
    /// </summary>
    protected internal virtual bool TakesTouchPan(Orientation axis) => false;

    /// <summary>
    /// Whether two fingers on a touch screen pinching (<see cref="GestureKind.Magnify"/>) or turning
    /// (<see cref="GestureKind.Rotate"/>) on the element, or on what is in it, act on it: the window then also sends
    /// what they do as gesture events (<see cref="OnGesture"/>), as a trackpad's pinch and rotation are sent. False
    /// unless overridden (an element of an app's that zooms what it shows). Two fingers on what scrolls are recognized
    /// whatever this says: their pinch and rotation are sent along with the scrolling of their middle.
    /// </summary>
    protected internal virtual bool TakesTouchGesture(GestureKind kind) => false;

    /// <summary>
    /// Whether the element is modal: while it is shown, it is all of its window that takes part. Tab moves among what
    /// is in it, nothing outside it takes focus (a press outside it leaves focus where it is), and assistive
    /// technology reads only it, as a dialog unless it has a role of its own. Focus moves into it when it shows (to
    /// the element it asks to focus, or the first that takes focus) and goes back where it was when it goes.
    /// </summary>
    /// <remarks>
    /// The pointer still reaches what is outside it, to be covered as the app sees fit (a dimmed backdrop that puts it
    /// away when pressed). With several shown, the last in tree order (or one inside another) is the one; see
    /// <see cref="Window.ActiveModal"/>.
    /// <para>
    /// This is the app's own setting. A popup that takes focus is modal while it is open whatever this says, and leaves
    /// it as it was: the popup doesn't write it, so a value the app sets (or binds) while the popup is open stands.
    /// </para>
    /// </remarks>
    public bool IsModal
    {
        get => _isModal;
        set
        {
            if (_isModal == value) return;
            var was = ActsModal;
            _isModal = value;
            if (ActsModal != was) OnActsModalChanged();
        }
    }

    /// <summary>
    /// Whether the window treats the element as modal: set so (<see cref="IsModal"/>), or the content of an open popup
    /// that takes focus.
    /// </summary>
    internal bool ActsModal => _isModal || HostPopup is { TakesFocus: true };

    /// <summary>Tells the window the element became modal to it, or stopped being.</summary>
    private void OnActsModalChanged()
    {
        if (Window is not { } window) return;
        if (ActsModal) window.AddModal(this);
        else window.RemoveModal(this);
        window.OnAccessibilityExposureChanged(this);
    }

    /// <summary>
    /// Whether the pointer can hit the element and its subtree. When false, pointers fall through to what is under
    /// it.
    /// </summary>
    public bool IsHitTestVisible
    {
        get => _isHitTestVisible;
        set => _isHitTestVisible = value;
    }

    /// <summary>The binding of the element's <c>focused:</c> parameter, told as the element takes and loses its window's focus.</summary>
    internal FocusBinding? FocusBinding { get; set; }

    /// <summary>
    /// Called when the element becomes its window's focused element (by a click, Tab or the app), whether or not the
    /// window has the platform's focus; <see cref="OnGotFocus"/> follows when it has. Not called when the window
    /// comes back.
    /// </summary>
    internal virtual void OnFocusAssigned() => FocusBinding?.OnAssigned();

    /// <summary>
    /// Called when the element stops being its window's focused element: focus moved, or the element was hidden,
    /// disabled or left the tree. Not called when the window stops being the one the user works in.
    /// </summary>
    internal virtual void OnFocusReleased() => FocusBinding?.OnReleased();

    /// <summary>
    /// Scrolls each scroller around the element, innermost first, as little as needed to show it, once the window is
    /// laid out: in the coming frame, so an element just built, not yet laid out, can be shown so. Of the elements asked
    /// for before a frame, the last is shown; one that has left the window or is hidden by then isn't. Does nothing if
    /// the element is not in a window.
    /// </summary>
    public void BringIntoView() => Window?.BringIntoView(this);

    /// <summary>
    /// Gives the element keyboard focus, if it is focusable, shown, enabled and in a window, and brings it into view
    /// (<see cref="BringIntoView"/>), as Tab does: focus the user can't see is lost to them.
    /// </summary>
    /// <returns>Whether it has focus now.</returns>
    public bool Focus() => Window?.Focus(this) ?? false;

    /// <summary>
    /// Whether a pointer at <paramref name="point"/> (in the element's coordinates, within its bounds) hits the element
    /// itself rather than passing through to what is under it. Children are tested first. The default hits where the
    /// element has a background, someone handles its pointer events or files dropped on it, or it has a context menu or a
    /// tooltip to show there.
    /// </summary>
    protected internal virtual bool HitTestCore(Point point) =>
        _background is not null || PointerDown is not null || PointerMove is not null || PointerUp is not null ||
        PointerEnter is not null || PointerLeave is not null || DragOver is not null || Drop is not null ||
        _contextMenu is not null || _toolTip is not null;

    /// <summary>
    /// Whether the element uses a press that reaches it: it takes focus, or handles pointer presses or their release.
    /// Where neither the element hit nor its ancestors do, a press in a window's overlaid title bar moves the window
    /// (<see cref="Window.TitleBar"/>). Following the pointer as it moves (<see cref="PointerMove"/>, <see cref="PointerEnter"/>)
    /// is hover, not a press: an element that drags captures the pointer when it is pressed, so it handles
    /// <see cref="PointerDown"/> too. Controls that handle presses themselves override it.
    /// </summary>
    /// <summary>
    /// Whether a press on the element, or on what is in it that doesn't use presses itself (<see cref="UsesPresses"/>),
    /// moves its window, as a title bar does: where the user moves a window without one from
    /// (<see cref="TitleBarStyle.None"/>, <see cref="Window.Borderless"/>). In an overlaid title bar's strip
    /// (<see cref="TitleBarStyle.Overlay"/>) presses move the window wherever nothing uses them, marked or not.
    /// </summary>
    public bool MovesWindow { get; set; }

    protected internal virtual bool UsesPresses => Focusable || PointerDown is not null || PointerUp is not null;

    /// <summary>A pointer went down on the element or a descendant (bubbling up from the element hit).</summary>
    public event Action<PointerEventArgs>? PointerDown;

    /// <summary>A pointer moved over the element or a descendant, or anywhere while the element holds its capture.</summary>
    public event Action<PointerEventArgs>? PointerMove;

    /// <summary>Raised as the mouse moves while the pointer is locked for the element or a descendant (<see cref="Window.LockPointer"/>).</summary>
    public event Action<PointerMotionEventArgs>? PointerMotion;

    /// <summary>A pointer went up over the element or a descendant, or anywhere while the element holds its capture.</summary>
    public event Action<PointerEventArgs>? PointerUp;

    /// <summary>
    /// A pointer came over the element or a descendant, where none was. Raised once the event that moved it is
    /// handled (or, when the tree moved under a still pointer, once the frame is laid out), and only for an element in
    /// a window; <see cref="PointerLeave"/> follows before it is raised again.
    /// </summary>
    /// <remarks>Listening makes the element hit-testable, so the pointer is over it anywhere in its bounds.</remarks>
    public event Action? PointerEnter;

    /// <summary>
    /// The last pointer over the element and its descendants left them. Raised after <see cref="PointerEnter"/>, as it
    /// is; an element that leaves the tree is told nothing, as with focus.
    /// </summary>
    public event Action? PointerLeave;

    /// <summary>Whether <see cref="PointerEnter"/> was raised and <see cref="PointerLeave"/> hasn't been since.</summary>
    internal bool HoverRaised;

    /// <summary>Whether anything listens for the pointer coming and going, or was told it came.</summary>
    internal bool TracksHover => PointerEnter is not null || PointerLeave is not null || HoverRaised;

    internal void RaisePointerEnter() => PointerEnter?.Invoke();

    internal void RaisePointerLeave() => PointerLeave?.Invoke();

    /// <summary>A key went down while the element or a descendant has focus.</summary>
    public event Action<KeyEventArgs>? KeyDown;

    /// <summary>A key went up while the element or a descendant has focus.</summary>
    public event Action<KeyEventArgs>? KeyUp;

    /// <summary>The user scrolled over the element or a descendant.</summary>
    public event Action<ScrollEventArgs>? Scroll;

    /// <summary>
    /// The element got keyboard focus: it became the window's focused element (from a click, Tab or
    /// <see cref="Focus"/>) while the window has the platform's focus, or its window got the platform's back.
    /// </summary>
    public event Action? GotFocus;

    /// <summary>
    /// The element lost keyboard focus: focus moved to another element or to none (a click elsewhere, Tab), or its
    /// window lost the platform's (the user switched to another window).
    /// </summary>
    /// <remarks>
    /// Not raised when the element loses focus because it leaves the tree or is hidden, disabled or made unfocusable:
    /// as on the web, an element on its way out runs no handlers, so they never run in the middle of a change to the
    /// tree. <see cref="OnLostFocus"/> is still called then.
    /// </remarks>
    public event Action? LostFocus;

    /// <summary>
    /// A pointer went down on the element or a descendant. The pointer is captured by the element hit: until it goes
    /// up, its events go there (and bubble up from there), wherever it moves.
    /// </summary>
    /// <remarks>
    /// An element that tracks the press (a button showing itself pressed until the pointer goes up) should take the
    /// capture here with <see cref="PointerEventArgs.Capture"/>, even when a descendant was hit: only the holder of
    /// the capture is told, by <see cref="OnPointerCancel"/>, when the pointer is lost without going up.
    /// </remarks>
    protected internal virtual void OnPointerDown(PointerEventArgs e) => PointerDown?.Invoke(e);

    protected internal virtual void OnPointerMove(PointerEventArgs e) => PointerMove?.Invoke(e);

    protected internal virtual void OnPointerMotion(PointerMotionEventArgs e) => PointerMotion?.Invoke(e);

    protected internal virtual void OnPointerUp(PointerEventArgs e) => PointerUp?.Invoke(e);

    /// <summary>
    /// The element lost the capture of a pointer without it going up: the system took the pointer away, another
    /// element took the capture, or the element was hidden, disabled or removed. Forget the pointer without acting as
    /// if it went up. Only the element holding the capture is told; the event doesn't bubble.
    /// </summary>
    protected internal virtual void OnPointerCancel(PointerEventArgs e)
    {
    }

    protected internal virtual void OnKeyDown(KeyEventArgs e) => KeyDown?.Invoke(e);

    /// <summary>
    /// A drag (of files, text, a link, the app's own kinds, from another app or this one) came or moved over the
    /// element or a descendant, and nothing nearer took it: setting <see cref="DragEventArgs.Effect"/> says a drop here
    /// does that (and the pointer shows it), else the elements further up are asked. Raised as long as the drag is
    /// over, so keep it cheap: its kinds are known (<see cref="DragEventArgs.Formats"/>,
    /// <see cref="DragEventArgs.HasData"/>, <see cref="DragEventArgs.LocalData"/>), what it carries only at the drop.
    /// </summary>
    public event Action<DragEventArgs>? DragOver;

    /// <summary>
    /// The drag the element was last told of (<see cref="DragOver"/>) moved where it isn't asked, left the window, was
    /// dropped, or was given up: what shows it as a place to drop goes. Not raised for an element that left the tree.
    /// </summary>
    public event Action? DragLeave;

    /// <summary>
    /// A drag was dropped on the element or a descendant, and nothing nearer took it: setting
    /// <see cref="DragEventArgs.Effect"/> takes what it carries (<see cref="DragEventArgs.Content"/>,
    /// <see cref="DragEventArgs.Files"/>), else the elements further up are asked. <see cref="DragLeave"/> follows, as
    /// the drag is over.
    /// </summary>
    public event Action<DragEventArgs>? Drop;

    protected internal virtual void OnDragOver(DragEventArgs e) => DragOver?.Invoke(e);

    protected internal virtual void OnDragLeave() => DragLeave?.Invoke();

    protected internal virtual void OnDrop(DragEventArgs e) => Drop?.Invoke(e);

    /// <summary>
    /// Makes what the element drags, when the user presses on it (or on what is in it that doesn't take the pointer
    /// itself, as a button or a text box does) and moves the pointer a few points with the button held: then the
    /// system drags it, to this app's elements and to other apps, with a picture of the element; the press does
    /// nothing else. Null from it drags nothing this time; null (the default) for none. On a platform that can't drag
    /// out of windows (<see cref="IPlatformView.SupportsDragOut"/>) it is never asked.
    /// </summary>
    public Func<DragData?>? DragSource { get; set; }

    /// <summary>
    /// A command of the Edit menu (Copy, Paste, Select All...), chosen or by its shortcut while the element or a
    /// descendant that didn't take it has focus and no text is being edited (text being edited takes them itself). An
    /// element that takes it sets <see cref="RoutedEventArgs.Handled"/>, so the menu enables the item, and does it when
    /// <see cref="EditCommandEventArgs.Performs"/>; the elements further up are asked otherwise.
    /// </summary>
    public event Action<EditCommandEventArgs>? EditCommandRequested;

    protected internal virtual void OnEditCommand(EditCommandEventArgs e) => EditCommandRequested?.Invoke(e);

    protected internal virtual void OnKeyUp(KeyEventArgs e) => KeyUp?.Invoke(e);

    protected internal virtual void OnScroll(ScrollEventArgs e) => Scroll?.Invoke(e);

    protected internal virtual void OnGesture(GestureEventArgs e)
    {
    }

    /// <summary>The element got keyboard focus (or its window got the platform's back while it had it).</summary>
    protected internal virtual void OnGotFocus()
    {
    }

    /// <summary>
    /// The element lost keyboard focus (or its window lost the platform's). Keys held down won't send their key ups:
    /// treat them as released.
    /// </summary>
    protected internal virtual void OnLostFocus()
    {
    }

    internal void RaiseGotFocus() => GotFocus?.Invoke();

    internal void RaiseLostFocus() => LostFocus?.Invoke();

    /// <summary>
    /// The editable the platform's text input goes into while this element has focus (in a window that has the
    /// platform's), or null for an element that takes no text. Read when the element gets focus, and again after
    /// <see cref="InvalidateTextInput"/>.
    /// </summary>
    protected internal virtual ITextInputClient? TextInputClient => null;

    /// <summary>How the element wants its text input (read with <see cref="TextInputClient"/>).</summary>
    protected internal virtual TextInputOptions TextInputOptions => default;

    /// <summary>
    /// Tells the window that <see cref="TextInputClient"/> or <see cref="TextInputOptions"/> changed (the editable became
    /// read-only, a password field shows its text), so text input starts again with them if it is the element's.
    /// </summary>
    protected void InvalidateTextInput() => Window?.SyncTextInput();

    /// <summary>
    /// Tells the platform's text input what the element changed in its text without it (see
    /// <see cref="IPlatformView.NotifyTextInputChanged"/>); nothing while its text input isn't active.
    /// </summary>
    protected void NotifyTextInputChanged(TextInputChanges changes) => Window?.NotifyTextInputChanged(this, changes);
}

/// <summary>States of an element that input changes and that it may draw.</summary>
[Flags]
internal enum InteractionStates : byte
{
    None = 0,
    PointerOver = 1 << 0,
    Focused = 1 << 1,
    FocusVisible = 1 << 2,
}
