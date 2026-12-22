namespace Cis.UI;

/// <summary>
/// An element shown over a window's content beside another (its anchor), as a menu drops from the control that opened
/// it, or on the window itself, as a notice at its foot: <see cref="Window.ShowPopup"/> shows one. It is laid out, drawn
/// and hit first, above the content and outside whatever clips the anchor, until it closes.
/// </summary>
/// <remarks>
/// <para>
/// It is a root of its own in the window, as the content is: its element has no parent, its events go no further than
/// it, and it is placed in the window's coordinates beside its anchor, or a part of it (below it, or above it where
/// there is more room; or beside it; lined up with it as asked, and moved along to stay inside the window, as native
/// menus are moved inside the screen). Where the platform has popup windows
/// (<see cref="Cis.Platform.IPlatform.SupportsPopupWindows"/>), one beside an element, but for one over it, shows on a
/// window of its own that the window moves over it (<see cref="IsOnOwnWindow"/>), or, where the system places popup
/// windows itself (Wayland), that the system puts beside the anchor: it may reach past the window's edges, as a native
/// menu does, inside the screen its anchor is on. Elsewhere it draws inside the window, and is kept inside
/// it. Either way its element is in the window's tree, with its focus, input and accessibility. It takes the theme and
/// the text color of its anchor, as though it were inside it.
/// </para>
/// <para>
/// One on the window itself (with no <see cref="Anchor"/>) is about the window, not about anything in it: it goes
/// inside the area the content is laid out in, against the edge its placement names, and stays there however the
/// content changes (another content, a hot reload), until it is closed or the window closes. It takes the window's
/// theme, and comes above the popups shown beside elements whenever they opened, but for those shown from inside it.
/// </para>
/// <para>
/// One that takes focus (<see cref="TakesFocus"/>) is modal while it is open (see <see cref="Element.IsModal"/>): Tab
/// stays inside it, assistive technology reads only it, and focus goes back where it was when it closes. One that is
/// dismissed lightly (<see cref="LightDismiss"/>) closes when the user presses or scrolls outside it (the press or the
/// scroll goes no further: it only closes the popup), presses Escape, or turns to another window.
/// </para>
/// <para>
/// It closes, too, when its anchor leaves the window, is hidden or disabled, when its element is disposed, and when the
/// window closes; <see cref="Closed"/> says why. Closing takes its element out of the window and leaves it to whoever
/// made it: to show again, or to dispose. Its members are for the UI thread, as the window's are.
/// </para>
/// <para>
/// What the tree does closes it at once but tells it later: closed because its anchor went or its element was disposed,
/// which may happen in the middle of a change to the tree or of laying it out, it raises <see cref="Closed"/> from work
/// posted to the window's dispatcher, once the work under way is done, as no app code runs while elements leave the
/// tree (an element losing focus on its way out isn't told either). Closed by the app, by the user, or with the window,
/// it raises it at once.
/// </para>
/// </remarks>
public sealed class Popup
{
    internal Popup(Window window, Element content, Element? anchor, PopupPlacement placement, bool takesFocus, bool lightDismiss, bool matchAnchorWidth,
        bool holdsAnchorFocus, PopupAlignment alignment, Rect? anchorRect, float gap, float offset)
    {
        Gap = gap;
        Offset = offset;
        Alignment = alignment;
        AnchorRect = anchorRect;
        Window = window;
        Content = content;
        Anchor = anchor;
        Placement = placement;
        TakesFocus = takesFocus;
        LightDismiss = lightDismiss;
        MatchAnchorWidth = matchAnchorWidth;
        HoldsAnchorFocus = holdsAnchorFocus;
        FocusKeeper = holdsAnchorFocus ? anchor : null;
    }

    /// <summary>The window it shows in.</summary>
    public Window Window { get; }

    /// <summary>What it shows: the root of its own tree in the window while it is open.</summary>
    public Element Content { get; }

    /// <summary>
    /// The element it is shown beside, whose theme and text color it takes; null for one on the window itself, which
    /// takes the window's (see <see cref="Popup"/>).
    /// </summary>
    public Element? Anchor { get; }

    /// <summary>Which side of the anchor it goes on, where there is room.</summary>
    public PopupPlacement Placement { get; }

    /// <summary>How it lines up with the anchor along the side it goes on (on the window, along the edge it goes against).</summary>
    public PopupAlignment Alignment { get; }

    /// <summary>The part of the anchor it goes beside, in the anchor's coordinates; null for the whole of it.</summary>
    public Rect? AnchorRect { get; }

    /// <summary>The space it leaves between itself and the anchor, on whichever side it goes (on the window, between itself and the edge).</summary>
    public float Gap { get; }

    /// <summary>How far it moves along the anchor's side from where its alignment puts it: right or down for more than zero.</summary>
    public float Offset { get; }

    /// <summary>Whether it takes focus and is modal while open.</summary>
    public bool TakesFocus { get; }

    /// <summary>Whether a press or scroll outside it, Escape, or turning to another window closes it.</summary>
    public bool LightDismiss { get; }

    /// <summary>Whether it is at least as wide as its anchor, room allowing.</summary>
    public bool MatchAnchorWidth { get; }

    /// <summary>
    /// Whether the popup is part of its anchor, as a combo box's list is part of the combo box: while focus is in it,
    /// the anchor keeps focus to the app. Focus going in from the anchor, moving in it and coming back, the anchor isn't
    /// told it lost focus or got it again (its <c>onLostFocus</c> doesn't run, its focus binding stays), as a native
    /// pop-up button keeps focus while its menu is open; it is told it lost focus once focus goes anywhere else. The
    /// elements in the popup have focus as usual, and assistive technology follows them.
    /// </summary>
    public bool HoldsAnchorFocus { get; }

    /// <summary>
    /// The element that keeps focus to the app while focus is in the popup, as if the popup were part of it: the anchor,
    /// where the popup holds its focus (<see cref="HoldsAnchorFocus"/>); or what had focus when a window's menu bar
    /// opened one of its menus, as Windows' menus leave focus where it is. It is told nothing of focus going in, moving
    /// in the popup and coming back to it, provided it had focus as focus went in; null for none.
    /// </summary>
    internal Element? FocusKeeper { get; set; }

    /// <summary>
    /// Whether input passes through it to what is under it, as through a tooltip: it isn't hit, a press on it is outside
    /// it (closing popups dismissed lightly), and assistive technology doesn't read it.
    /// </summary>
    internal bool PassesThrough { get; init; }

    /// <summary>
    /// Whether it covers only where something in it is hit, so input reaches what is under the rest of its bounds (the
    /// gaps between the toasts in a stack): a press there is outside it, and assistive technology finds what is under.
    /// </summary>
    internal bool CoversOnlyWhatIsHit { get; init; }

    /// <summary>
    /// For one that takes no focus, where focus was when it last came into it from elsewhere in the window: focus goes
    /// back there if it is in it when it closes. Null for none, or once that element has left the tree.
    /// </summary>
    internal Element? FocusBefore { get; set; }

    /// <summary>
    /// The window of its own it shows on, reaching past the window's edges (see <see cref="Window"/>); null for one shown
    /// in the window. Settled as it opens.
    /// </summary>
    internal PopupSurface? Surface { get; set; }

    /// <summary>Whether it is shown on a window of its own, which may reach past its window's edges, rather than in its window.</summary>
    public bool IsOnOwnWindow => Surface is not null;

    /// <summary>Whether it is still shown: it hasn't closed.</summary>
    public bool IsOpen { get; private set; } = true;

    /// <summary>
    /// Raised once, when it has closed, with what closed it: at once, or, when the tree closed it
    /// (<see cref="PopupCloseReason.AnchorGone"/>, <see cref="PopupCloseReason.ContentGone"/>), from posted work.
    /// </summary>
    public event Action<PopupCloseReason>? Closed;

    /// <summary>Closes it, if it is open.</summary>
    public void Close() => Window.ClosePopup(this, PopupCloseReason.Closed);

    /// <summary>Marks it closed; the window has taken its element out.</summary>
    internal void OnClosed() => IsOpen = false;

    internal void RaiseClosed(PopupCloseReason reason) => Closed?.Invoke(reason);

    public override string ToString() => Anchor is { } anchor
        ? $"Popup of {Content.GetType().Name} beside {anchor.GetType().Name}"
        : $"Popup of {Content.GetType().Name} on the window";
}

/// <summary>
/// Which side of its anchor a <see cref="Popup"/> goes on; for one on the window itself, which has no outside, which
/// edge of the window it goes against, inside it: <see cref="Below"/> at the foot, <see cref="Above"/> at the top,
/// <see cref="End"/> at the right, <see cref="Start"/> at the left, <see cref="Over"/> over all of it.
/// </summary>
public enum PopupPlacement
{
    /// <summary>Below the anchor; above it where there is more room there.</summary>
    Below,

    /// <summary>Above the anchor; below it where there is more room there.</summary>
    Above,

    /// <summary>Beside the anchor at its end (right) side, as a submenu beside its item; at the start side where there is more room there.</summary>
    End,

    /// <summary>Beside the anchor at its start (left) side; at the end side where there is more room there.</summary>
    Start,

    /// <summary>
    /// Over the anchor, covering all of it that is in the window at whatever size it asks for; over the window's content
    /// (<see cref="Window.Content"/>), all of the area the content is laid out in, however much of it the content took:
    /// a dialog's dimmed layer over the window. Alignment, gap and offset don't apply.
    /// </summary>
    Over,
}

/// <summary>How a <see cref="Popup"/> lines up with its anchor along the side it goes on (across for one above or below, down for one beside).</summary>
public enum PopupAlignment
{
    /// <summary>Their start edges (left, or top) in line, as a menu drops from its button.</summary>
    Start,

    /// <summary>Centered on each other, as a popover over the button that opened it.</summary>
    Center,

    /// <summary>Their end edges (right, or bottom) in line.</summary>
    End,
}

/// <summary>What closed a <see cref="Popup"/>.</summary>
public enum PopupCloseReason
{
    /// <summary>The app closed it (<see cref="Popup.Close"/>).</summary>
    Closed,

    /// <summary>The user pressed or scrolled outside it.</summary>
    PressedOutside,

    /// <summary>The user pressed Escape.</summary>
    Escape,

    /// <summary>The user turned to another window.</summary>
    WindowDeactivated,

    /// <summary>Its anchor left the window, was hidden or was disabled.</summary>
    AnchorGone,

    /// <summary>Its element was disposed.</summary>
    ContentGone,

    /// <summary>Its window closed.</summary>
    WindowClosed,

    /// <summary>
    /// The system took the window of its own it showed on off the screen (<see cref="Popup.IsOnOwnWindow"/>): on Wayland,
    /// the compositor dismissed it, as when the window it went beside went away.
    /// </summary>
    Dismissed,
}
