using Cis.Graphics;

namespace Cis.Platform;

/// <summary>The geometry of a view, in logical units.</summary>
/// <param name="Scale">Device pixels per logical unit.</param>
/// <param name="SafeArea">
/// Insets from each edge where content may be hidden or unusable: display cutouts, rounded corners, system bars, a
/// title bar drawn over the content. Lay out interactive content inside them.
/// </param>
/// <param name="Keyboard">Insets covered by an on-screen keyboard (usually only the bottom); zero when none is shown.</param>
public readonly record struct ViewMetrics(Size Size, float Scale, Thickness SafeArea, Thickness Keyboard);

/// <summary>Timing of the frame being produced, for animations.</summary>
/// <param name="TargetTime">When the frame is expected to reach the display, on the same clock as input timestamps.</param>
/// <param name="RefreshInterval">The display's current refresh interval.</param>
public readonly record struct FrameTiming(TimeSpan TargetTime, TimeSpan RefreshInterval);

/// <summary>Counters of a view's frames since it opened, for diagnostics, benchmarks and smoke tests.</summary>
/// <param name="Produced">Frames the handler produced (<see cref="IViewHandler.OnFrame"/> calls).</param>
/// <param name="Presented">Frames that reached the display.</param>
/// <param name="Skipped">
/// Frames drawn but not shown, because the display had no buffer free or the view was hidden; a later frame shows
/// them.
/// </param>
/// <param name="DeviceLosses">Times the GPU device was lost and the renderer recreated.</param>
/// <param name="Renderer">The renderer drawing the view now (e.g. "Metal", "Software").</param>
/// <param name="GpuMemory">
/// Bytes allocated on the GPU device the view renders with, as of its latest rendered frame: textures, buffers and
/// pipelines of every view and renderer sharing the device, so it also counts what other views hold. 0 when the view
/// renders without a GPU. For long runs that check memory stays bounded.
/// </param>
/// <param name="Caches">
/// What the caches of the renderer drawing the view held as of its latest rendered frame, in the managed heap and in
/// <paramref name="GpuMemory"/> (taken with it), and the most each may hold. For long runs that check memory stays
/// bounded: a cache grows until it is full, in steps that can come late (see <see cref="RendererCaches"/>), so they take
/// its bytes from the memory they measure and check the caches within their limits instead. A view whose frames are
/// drawn by more than one renderer (the headless backend's checks redraw them) reports all of theirs.
/// </param>
public readonly record struct ViewStatistics(long Produced, long Presented, long Skipped, int DeviceLosses, string Renderer, long GpuMemory, RendererCaches Caches);

/// <summary>Whether the system shows things light or dark: the user's appearance setting.</summary>
public enum ColorScheme : byte
{
    Light,
    Dark,
}

/// <summary>
/// How the system shows scroll bars: the user's setting (on macOS, "Show scroll bars" in Appearance settings, which
/// when automatic follows the pointing device: overlaid for a trackpad, always for a mouse).
/// </summary>
public enum ScrollBarStyle : byte
{
    /// <summary>Over the content, shown while it scrolls (or the pointer is on them) and faded out after.</summary>
    Overlay,

    /// <summary>Always shown where the content scrolls, in a track of their own beside it.</summary>
    Always,
}

/// <summary>A surface the platform shows and renders into: a window on desktop, the app's screen on mobile.</summary>
/// <remarks>Members must be called on the UI thread.</remarks>
public interface IPlatformView : IDisposable
{
    ViewMetrics Metrics { get; }

    /// <summary>
    /// Whether the system asks the app to look light or dark: the user's appearance setting (or one it switches to
    /// itself, at sunset). An appearance the view is given (<see cref="SetAppearance"/>) doesn't change it, so the app
    /// can follow the user's setting while showing another. Changes arrive through <see cref="IViewHandler.OnColorSchemeChanged"/>.
    /// </summary>
    ColorScheme ColorScheme { get; }

    /// <summary>
    /// Has the system draw its own parts of the view light or dark, to match what the app shows in it, or (null) as
    /// the user's setting asks, as it does at first: on desktop, the window's title bar and buttons, and the dialogs
    /// attached to it. <see cref="ColorScheme"/> stays the user's setting. Platforms that draw nothing of their own
    /// around the view ignore it.
    /// </summary>
    void SetAppearance(ColorScheme? appearance);

    /// <summary>How the system shows scroll bars. Changes arrive through <see cref="IViewHandler.OnScrollBarStyleChanged"/>.</summary>
    ScrollBarStyle ScrollBarStyle { get; }

    /// <summary>
    /// Whether the handler draws the window's minimize, maximize and close buttons, as the system draws none over a view
    /// whose title bar is overlaid (<see cref="TitleBarStyle.Overlay"/>) on Windows: they go at the trailing end of
    /// the strip the top safe-area inset covers, and the handler says where they are
    /// (<see cref="IViewHandler.HitTestWindow"/>), so the system treats them as its own buttons (on Windows 11, the
    /// maximize button shows the snap layouts when hovered). Presses on them are delivered as on content; doing what
    /// they do is the handler's (<see cref="TrySetMinimized"/>, <see cref="TrySetMaximized"/>, closing as the user
    /// does). False where the system draws them (macOS), or the window has no title bar to put them in. It doesn't
    /// change while the view is open.
    /// </summary>
    bool HandlerDrawsWindowButtons { get; }

    /// <summary>
    /// Whether the handler draws the window's whole title bar, as the system draws none at all: on Linux, where the
    /// compositor leaves windows' frames to their apps (GNOME's). The title bar of a
    /// <see cref="TitleBarStyle.Standard"/> view is then the strip its top safe-area inset covers, which the handler
    /// fills with the title bar's background, the window's title and its buttons
    /// (<see cref="HandlerDrawsWindowButtons"/> is true too), content kept inside the safe area laid out below it; an
    /// overlaid one (<see cref="TitleBarStyle.Overlay"/>) is as on Windows, only the buttons drawn over the content. A
    /// press where the handler says is the title bar (<see cref="IViewHandler.HitTestWindow"/>) moves the window, a
    /// double press maximizes or restores it, and the secondary button shows the system's window menu. The bar is in the
    /// view: the view's sizes (<see cref="ViewOptions.Size"/>, its limits, <see cref="TryResize"/>) include it, so a
    /// handler that gives its content a size grows them by it. False where the
    /// system draws the title bar (macOS, Windows, Linux compositors that draw frames). It doesn't change while the
    /// view is open.
    /// </summary>
    bool HandlerDrawsTitleBar { get; }

    /// <summary>
    /// Whether the user asked for less motion (on macOS, Reduce motion in the Accessibility settings): what moves across
    /// the screen (pages sliding in, a part flying to its place) goes straight to where it ends; a fade may stay.
    /// Changes arrive through <see cref="IViewHandler.OnReducesMotionChanged"/>.
    /// </summary>
    bool ReducesMotion { get; }

    /// <summary>
    /// What the user asked of contrast: the standard look, more contrast (on macOS, Increase contrast in the
    /// Accessibility settings), or a high contrast theme of the system's with the colors to draw in (on Windows, a
    /// contrast theme). Changes arrive through <see cref="IViewHandler.OnContrastChanged"/>.
    /// </summary>
    ContrastPreference Contrast { get; }

    /// <summary>
    /// How much larger than its standard size the user asked text to be (on Windows, Text size in the Accessibility
    /// settings, from 1 to 2.25): 1 for the standard size. It is about text alone, not what surrounds it: the handler
    /// sets its text larger and lays out around it, leaving padding, icons and the rest as they are. Positive and
    /// finite; 1 where the system has no such setting for apps to follow (each backend says what it reads). The same
    /// for every view of an app, as the systems that have it have one setting for all of them. Changes arrive through
    /// <see cref="IViewHandler.OnTextScaleChanged"/>.
    /// </summary>
    float TextScale { get; }

    /// <summary>
    /// Asks for <see cref="IViewHandler.OnFrame"/> at the next display refresh. Requests coalesce; frames are only
    /// produced when requested, so an idle UI costs nothing.
    /// </summary>
    void RequestFrame();

    /// <summary>
    /// Asks for <see cref="IViewHandler.OnFrame"/> at the first display refresh at or after <paramref name="time"/>, on
    /// the clock of <see cref="FrameTiming.TargetTime"/>: for what changes at a known time (a caret blinking, a delay
    /// running out) without a frame every refresh meanwhile. Only the earliest time asked for is kept, and the frame
    /// it brings uses it up: ask again from each frame while it is still needed.
    /// </summary>
    void RequestFrameAt(TimeSpan time);

    /// <summary>
    /// Asks for a new size, in logical units: a desktop window's content size. The change arrives through
    /// <see cref="IViewHandler.OnMetricsChanged"/>, possibly adjusted (to the screen, the minimum size of
    /// <see cref="TrySetMinSize"/>).
    /// </summary>
    /// <returns>False where the platform alone decides the size (a phone's app screen), and while in full screen or going in or out.</returns>
    bool TryResize(Size size);

    /// <summary>
    /// Where a desktop window is and whether it fills a screen, is maximized or minimized; null where views have no place
    /// (a phone's app screen). Changes arrive through <see cref="IViewHandler.OnPlacementChanged"/>.
    /// </summary>
    WindowPlacement? Placement { get; }

    /// <summary>
    /// Where a desktop window's content is on the desktop now, in logical units from the main screen's top-left corner
    /// (as <see cref="Screen.Bounds"/>): unlike <see cref="Placement"/>'s bounds, which are where the window goes back
    /// to, this is where it is, in full screen or maximized too, for placing what is shown beside its content (a
    /// <see cref="WindowKind.Popup"/> window over it). Null where views have no place (a phone's app screen), and while
    /// the window isn't on screen (hidden, minimized).
    /// </summary>
    Rect? DesktopBounds { get; }

    /// <summary>
    /// Moves a desktop window so that its content's top-left corner is at <paramref name="position"/> on the desktop
    /// (see <see cref="WindowPlacement.Bounds"/>). The change arrives through <see cref="IViewHandler.OnPlacementChanged"/>,
    /// possibly adjusted (the system keeps a title bar reachable).
    /// </summary>
    /// <returns>False where views have no place (a phone's app screen), and while in full screen or going in or out.</returns>
    bool TryMove(Point position);

    /// <summary>
    /// Asks the system to place a popup window (<see cref="WindowKind.Popup"/>) as <paramref name="position"/> says,
    /// where it places them itself (<see cref="IPlatform.PlacesPopupWindows"/>): beside a rectangle of its parent, kept on
    /// the screen as the position allows. The answer comes through <see cref="IViewHandler.OnPopupPlaced"/>, never
    /// before this returns, after the view's new size (the placed size and the outset) through
    /// <see cref="IViewHandler.OnMetricsChanged"/>, and before the first frame drawn there. Asked again while the
    /// popup is placed or being placed, it is moved (and only the last request is answered). A hidden popup window keeps
    /// the request and is placed as it is shown; hiding it takes it off the screen, so shown again it is placed anew.
    /// Its frames are produced and shown only while it is placed and not hidden.
    /// </summary>
    /// <returns>False where the system doesn't place popup windows, and for a view that isn't one.</returns>
    /// <exception cref="ArgumentException">
    /// The position isn't valid (<see cref="PopupPosition.Validate"/>), or its parent is neither the popup window's
    /// owner nor another popup window of the same owner, open.
    /// </exception>
    bool TryPlacePopup(PopupPosition position);

    /// <summary>
    /// Asks for a desktop window to fill a screen of its own, or to leave it, as the user does with the window's
    /// button. The change comes once the system's transition is done, through <see cref="IViewHandler.OnPlacementChanged"/>
    /// (and the new size through <see cref="IViewHandler.OnMetricsChanged"/>), never before this returns; asked
    /// again during a transition, the last request is the one kept.
    /// </summary>
    /// <returns>False where there is no such thing (a phone's app screen).</returns>
    bool TrySetFullScreen(bool fullScreen);

    /// <summary>
    /// Sets the smallest content size of a desktop window, in logical units: the user can't resize it smaller, nor
    /// can <see cref="TryResize"/>, and a window smaller now grows to it (its change arriving through
    /// <see cref="IViewHandler.OnMetricsChanged"/>). Zero across a side for no minimum there, as at first.
    /// </summary>
    /// <returns>False where the platform alone decides the size (a phone's app screen).</returns>
    /// <exception cref="ArgumentOutOfRangeException">A side is negative or not finite.</exception>
    bool TrySetMinSize(Size size);

    /// <summary>
    /// Keeps a desktop window above the ordinary windows of every app, also while another app is active, or lets it
    /// be ordered among them again. Windows of a full-screen app on its own desktop still hide it.
    /// </summary>
    /// <returns>False where the platform has no such thing (a phone's app screen).</returns>
    bool TrySetTopmost(bool topmost);

    /// <summary>
    /// Sets the largest content size of a desktop window, in logical units, as <see cref="TrySetMinSize"/> sets the
    /// smallest: the user can't resize it larger, nor can <see cref="TryResize"/>, and a window larger now shrinks to it.
    /// Infinite across a side for no maximum there, as at first. Full screen still fills the screen.
    /// </summary>
    /// <returns>False where the platform alone decides the size (a phone's app screen).</returns>
    /// <exception cref="ArgumentOutOfRangeException">A side is negative or not a number.</exception>
    bool TrySetMaxSize(Size size);

    /// <summary>
    /// Sets what the user may do with a desktop window: resize, minimize, maximize, close it. The window's buttons for
    /// what is taken away are disabled, and the system's commands for it do nothing; the app can still do all of it.
    /// </summary>
    /// <returns>False where views have no such controls (a phone's app screen).</returns>
    bool TrySetAbilities(WindowAbilities abilities);

    /// <summary>
    /// Minimizes a desktop window (into the Dock on macOS), or brings it back, as the user does with its button or by
    /// clicking it there. The change arrives through <see cref="IViewHandler.OnPlacementChanged"/>
    /// (<see cref="WindowPlacement.IsMinimized"/>) once the system's animation is done, never before this returns; a
    /// minimized window is hidden (<see cref="IViewHandler.OnVisibilityChanged"/>).
    /// </summary>
    /// <returns>False where views can't be minimized (a phone's app screen), and while in full screen or going in or out.</returns>
    bool TrySetMinimized(bool minimized);

    /// <summary>
    /// Maximizes a desktop window, as large as its screen allows (on macOS, zooms it), or restores it to its bounds
    /// before. The change arrives through <see cref="IViewHandler.OnPlacementChanged"/>
    /// (<see cref="WindowPlacement.IsMaximized"/>) and the new size through <see cref="IViewHandler.OnMetricsChanged"/>.
    /// Moving or resizing a maximized window leaves it no longer maximized.
    /// </summary>
    /// <returns>False where views can't be maximized (a phone's app screen), and while in full screen or going in or out.</returns>
    bool TrySetMaximized(bool maximized);

    /// <summary>
    /// Whether a desktop window is hidden by the app (<see cref="TrySetHidden"/>, <see cref="ViewOptions.Hidden"/>):
    /// not on screen, not in the window list, until shown again. Not whether it is covered or minimized.
    /// </summary>
    bool IsHidden { get; }

    /// <summary>
    /// Hides a desktop window or shows it again, where it was. A hidden window keeps its state and its content, and the
    /// handler hears it is hidden (<see cref="IViewHandler.OnVisibilityChanged"/>, which also stops its frames) and,
    /// if it had the keyboard, that it lost it. Shown, it comes to the front of the app's windows, a frame asked for
    /// meanwhile drawn before it appears; it doesn't take the keyboard (<see cref="TryActivate"/> does).
    /// </summary>
    /// <returns>False where views can't be hidden (a phone's app screen).</returns>
    bool TrySetHidden(bool hidden);

    /// <summary>
    /// Brings a desktop window to the front and gives it the keyboard, bringing the app forward with it: what clicking
    /// the window does. It is shown if hidden and brought back if minimized. While the user works in another app the
    /// system may keep that app in front (macOS 14 and later decides), the window then coming to the front of the app's
    /// own windows only; its <see cref="IViewHandler.OnFocusChanged"/> says whether it got the keyboard. On Linux the
    /// request carries an xdg-activation token made for the user's latest input: the compositor decides (GNOME and KDE
    /// bring it forward while the user is in the app, sway by default marks it urgent).
    /// </summary>
    /// <returns>
    /// False where there is nothing to bring forward (a phone's app screen), for a window that never takes the
    /// keyboard (<see cref="WindowKind.Popup"/>), and where the compositor has no xdg-activation.
    /// </returns>
    bool TryActivate();

    /// <summary>
    /// Names the file a desktop window shows, for the system to show it with the window: on macOS, the file's icon in the
    /// title bar, which the user can drag, and its folders on Command-clicking the title. Null, as at first, for none.
    /// </summary>
    /// <returns>False where the platform shows no such thing (only macOS does).</returns>
    /// <exception cref="ArgumentException">The path isn't absolute.</exception>
    bool TrySetRepresentedFile(string? path);

    /// <summary>
    /// Marks a desktop window's document as edited, with changes not yet saved, or no longer: on macOS a dot in its close
    /// button, and its file's icon dimmed. Unmarked at first.
    /// </summary>
    /// <returns>False where the platform shows no such mark (only macOS does).</returns>
    bool TrySetDocumentEdited(bool edited);

    /// <summary>
    /// The buttons under the preview the system shows of the window from its icon, <see cref="ViewThumbnailButton.Most"/> at
    /// most, in place of those before: on Windows, the thumbnail toolbar of its taskbar button. None at first.
    /// </summary>
    /// <returns>False where windows have no such preview (only Windows has).</returns>
    /// <exception cref="ArgumentException">There are more than <see cref="ViewThumbnailButton.Most"/>.</exception>
    bool TrySetThumbnailButtons(IReadOnlyList<ViewThumbnailButton> buttons);

    /// <summary>
    /// Shows <paramref name="view"/> as a tab of this desktop window, after this window's own tab, chosen; both must be of
    /// the same <see cref="ViewOptions.TabGroup"/>. Each view stays a view of its own: choosing a tab makes its window the
    /// active one, the others hidden behind it (their handlers told, as for a covered window).
    /// </summary>
    /// <returns>False where windows have no tabs (only macOS has them), or when the two aren't of one tab group.</returns>
    /// <exception cref="ArgumentException">The view is this one, or another platform's.</exception>
    bool TryAddTab(IPlatformView view);

    /// <summary>
    /// The screen the view is on (the one with most of a window that spans several), one of <see cref="IPlatform.Screens"/>;
    /// null while it is on none (a hidden window).
    /// </summary>
    Screen? Screen { get; }

    /// <summary>
    /// How the mouse pointer looks while it is over the view, from now until set again (<see cref="PointerCursor.Arrow"/>
    /// at first). The handler sets it as the pointer moves over what it shows; the platform shows it while the pointer
    /// is over the view, and its own (a window edge's resize arrows) elsewhere.
    /// </summary>
    void SetCursor(PointerCursor cursor);

    /// <summary>
    /// Draws the whole of a desktop window, its frame and shadow too, translucent: 1 as at first, 0 not seen at all
    /// (it still takes the pointer). For a window fading in or out, or one the user sees through to what is under it;
    /// content that is translucent in places asks for <see cref="ViewOptions.Transparent"/> instead.
    /// </summary>
    /// <returns>
    /// False where the platform has no such thing: a phone's app screen, and a Wayland compositor without alpha
    /// modifiers (<c>alpha-modifier-v1</c>).
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">The opacity isn't from 0 to 1.</exception>
    bool TrySetOpacity(float opacity);

    /// <summary>
    /// Keeps a desktop window out of what other apps capture of the screen (screenshots, recordings, a shared screen),
    /// or no longer: for content not to be passed on, such as a recovery key. What the user points a camera at isn't
    /// kept, so it is a courtesy, not a guarantee.
    /// </summary>
    /// <remarks>
    /// On Windows the window isn't in what is captured (before Windows 10 2004, it is a black rectangle). On macOS the
    /// window server keeps it out of what the older capture calls see; from macOS 15 apps that capture with ScreenCaptureKit,
    /// the system's own screenshots among them, may show it all the same, and nothing a window can ask changes that.
    /// </remarks>
    /// <returns>False where the platform has no such thing: Wayland, where the compositor alone captures, and a phone.</returns>
    bool TrySetContentProtected(bool isProtected);

    /// <summary>
    /// Keeps the content of a desktop window at a ratio of width to height while the user resizes it (a video's, a
    /// board's), or (null, as at first) at any. The size it has now, and those the app gives it, are left as they are.
    /// </summary>
    /// <param name="ratio">Width over height, as 16f / 9.</param>
    /// <param name="chrome">
    /// How much of the view isn't part of it, across and down, as the row of a menu bar the handler draws. macOS, where
    /// handlers draw none, takes only an empty one.
    /// </param>
    /// <returns>
    /// False where the platform alone decides the size (a phone's app screen). On Wayland the compositor offers a size and the
    /// window takes the largest of the ratio within it, so dragging one edge outward alone doesn't grow it; a corner does.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">The ratio isn't positive and finite.</exception>
    bool TrySetAspectRatio(float? ratio, Size chrome = default);

    /// <summary>
    /// Shows a desktop window on every one of the user's desktops (macOS's Spaces), or on the one it is on, as at first.
    /// </summary>
    /// <returns>
    /// False where the user alone decides it, from the window's menu or the task view, with nothing an app can ask:
    /// Windows and Wayland; and where there are no desktops (a phone).
    /// </returns>
    bool TrySetOnAllDesktops(bool onAllDesktops);

    /// <summary>
    /// Puts a desktop window into kiosk mode, or takes it out: it fills its screen, over everything, and the user can't
    /// take it out of full screen, for an exhibit, a till or an exam. The change comes as full screen's does
    /// (<see cref="TrySetFullScreen"/>, which is refused meanwhile), and leaving it, the window goes back to what it was.
    /// </summary>
    /// <remarks>
    /// What the system lets an app hold back differs. On macOS the Dock, the menu bar, switching apps, hiding, force
    /// quitting and logging out are off while the window is in front. Windows keeps its own keys (Alt+Tab, the Windows
    /// key, Ctrl+Alt+Del), and a Wayland compositor its own: a machine that must not leave the app is set up so in the
    /// system (Assigned Access, a compositor that runs the one app). Closing goes through
    /// <see cref="IViewHandler.OnCloseRequested"/> as ever, which such an app answers no.
    /// </remarks>
    /// <returns>False where there is no full screen: a phone's app screen, a panel, a window without a frame.</returns>
    bool TrySetKiosk(bool kiosk);

    /// <summary>
    /// Shows a desktop window where the system lists windows for the user to switch between, as at first, or leaves it
    /// out: on Windows the taskbar and Alt+Tab; on macOS the Window menu, the Command+` cycle and Mission Control.
    /// For a small window beside the user's work that is reached another way (a status item, a shortcut).
    /// </summary>
    /// <remarks>On Windows, a window with the system's title bar has a tool window's smaller one while it is left out.</remarks>
    /// <returns>False where an app can't ask (Wayland, a phone), and for a window never listed: a panel, a popup window, an owned one.</returns>
    bool TrySetListed(bool listed);

    /// <summary>
    /// Shows the buttons the system draws on a desktop window (close, minimize, maximize) or not, and where: for content
    /// that shows the window's commands itself, or whose own header is taller than the title bar. As at first, shown,
    /// where the system has them.
    /// </summary>
    /// <param name="visible">Whether they show; hidden, what they do is still the user's to do with the keys and menus the system has for it.</param>
    /// <param name="position">
    /// The top left corner of the row of buttons from the window's, over an overlaid title bar (<see cref="TitleBarStyle.Overlay"/>);
    /// null for the system's own place. Only macOS moves them.
    /// </param>
    /// <returns>
    /// False where they aren't the system's to change: buttons the handler draws (<see cref="HandlerDrawsWindowButtons"/>,
    /// which it leaves out itself), a Wayland compositor's title bar, a window without a title bar, and a position anywhere but
    /// over an overlaid title bar on macOS.
    /// </returns>
    bool TrySetWindowButtons(bool visible, Point? position = null);

    /// <summary>
    /// Keeps the mouse pointer inside the view, or where it is with only its motion told (<see cref="PointerLock"/>), or
    /// lets it go. A lock lasts until the handler lets go, or the platform does: when the view loses the keyboard (the
    /// user switched apps, a dialog came up), and when it closes; the handler is told then
    /// (<see cref="IViewHandler.OnPointerLockEnded"/>), and may lock again once it has the keyboard. While it is locked
    /// (<see cref="PointerLock.Locked"/>), presses and scrolls arrive as ever, at the place the pointer stays, and no
    /// moves do. Give the user a way out they know (Escape, usually), and say it: the pointer is theirs.
    /// </summary>
    /// <remarks>
    /// On Wayland the compositor takes the request and locks once the pointer is over the view, and may let go when it
    /// chooses. macOS has no way to confine the pointer, only to lock it. Touches and pens aren't held.
    /// </remarks>
    /// <returns>
    /// Whether the platform does as asked: false where it can't, for a view without the keyboard, and for one the pointer
    /// passes through. Letting go always succeeds.
    /// </returns>
    bool TrySetPointerLock(PointerLock mode);

    /// <summary>The view's frame counters. Rendering happens on another thread, so they may lag the latest frame.</summary>
    ViewStatistics Statistics { get; }

    /// <summary>
    /// Starts text input into <paramref name="client"/>, the editable that has focus, or ends it (null): the platform's
    /// input methods compose and commit text into the client, and on mobile the on-screen keyboard shows. Starting it
    /// for another client ends it for the one before, and ends any composition there.
    /// </summary>
    void SetTextInput(ITextInputClient? client, TextInputOptions options = default);

    /// <summary>
    /// Tells the platform's text input what the app changed in the active client without it (edits, caret moves,
    /// scrolling), so the input method doesn't act on stale text or place its candidates in the wrong place. Changes
    /// made by the input method itself (through the client) need no notice.
    /// </summary>
    void NotifyTextInputChanged(TextInputChanges changes);

    /// <summary>
    /// Tells assistive technology what changed in the handler's accessibility tree (<see cref="IViewHandler.Accessibility"/>):
    /// in <paramref name="node"/>, or at the top level when it is null (for <see cref="AccessibilityChanges.Children"/>,
    /// <see cref="AccessibilityChanges.Layout"/> and <see cref="AccessibilityChanges.Focus"/>). Only nodes the platform
    /// has pulled need notices.
    /// </summary>
    void NotifyAccessibilityChanged(IAccessibilityNode? node, AccessibilityChanges changes);

    /// <summary>
    /// Has assistive technology read <paramref name="message"/> out without moving its focus: a notice that appears and
    /// goes again (a toast), or what came of something the user did that shows nowhere near where they are. Only while
    /// assistive technology reads the view (it has read the handler's tree); otherwise, and for an empty message,
    /// nothing happens.
    /// </summary>
    void Announce(string message, AnnouncementPriority priority);

    /// <summary>
    /// Asks the user for files to open, with the system's dialog for it: on desktop, attached to the window, which takes
    /// no input until it is done (other windows still do).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The task completes with the files chosen, or none when the user cancelled or the view closed meanwhile. It
    /// completes in work posted to the UI dispatcher, never inside the system's call: code after an <c>await</c> of it
    /// runs on the UI thread as any posted work does.
    /// </para>
    /// <para>
    /// While the dialog is up it has the keyboard: a view that had focus loses it (<see cref="IViewHandler.OnFocusChanged"/>)
    /// when the dialog opens and gets it back when the dialog closes, if its window is still the active one.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">A dialog of this view is up already.</exception>
    /// <exception cref="ObjectDisposedException">The view is closed.</exception>
    Task<IReadOnlyList<PickedFile>> OpenFilesAsync(OpenFileOptions options);

    /// <summary>
    /// Asks the user where to save a file, with the system's dialog for it, as <see cref="OpenFilesAsync"/> asks for files
    /// to open: attached to the window, which takes no input until it is done. The dialog asks the user before a file
    /// already there is chosen; nothing is written until the app writes it.
    /// </summary>
    /// <remarks>
    /// The task completes with where to save, or null when the user cancelled or the view closed meanwhile, in work posted
    /// to the UI dispatcher. The view loses focus while the dialog is up, as for <see cref="OpenFilesAsync"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A dialog of this view is up already.</exception>
    /// <exception cref="ObjectDisposedException">The view is closed.</exception>
    Task<SaveDestination?> SaveFileAsync(SaveFileOptions options);

    /// <summary>
    /// Asks the user for a folder (or several, <see cref="OpenFolderOptions.AllowMultiple"/>), with the system's dialog for
    /// it, as <see cref="OpenFilesAsync"/> asks for files: the user may make a new folder in it.
    /// </summary>
    /// <remarks>
    /// The task completes with the folders chosen, none when the user cancelled or the view closed meanwhile, in work
    /// posted to the UI dispatcher. The view loses focus while the dialog is up, as for <see cref="OpenFilesAsync"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A dialog of this view is up already.</exception>
    /// <exception cref="ObjectDisposedException">The view is closed.</exception>
    Task<IReadOnlyList<PickedFolder>> OpenFoldersAsync(OpenFolderOptions options);

    /// <summary>
    /// Offers <paramref name="content"/> to the system's ways of sharing (Mail, Messages, AirDrop, Notes on macOS; the
    /// share sheet on Windows and phones), in its menu next to <paramref name="anchor"/>: the service the user chooses
    /// takes the content and goes on in its own window. Call it in answer to the user, as a press.
    /// </summary>
    /// <param name="anchor">The part of the view the menu points at, in logical units (the button pressed).</param>
    /// <returns>
    /// The name of the service the user chose, as the system shows it, or null when the menu was dismissed, the view
    /// closed meanwhile, or the platform has no sharing (<see cref="SupportsSharing"/>), in work posted to the UI dispatcher.
    /// </returns>
    /// <exception cref="ArgumentException">The content is empty.</exception>
    /// <exception cref="InvalidOperationException">A share menu of this view is up already.</exception>
    /// <exception cref="ObjectDisposedException">The view is closed.</exception>
    Task<string?> ShareAsync(ShareContent content, Rect anchor);

    /// <summary>Whether the system has ways of sharing for <see cref="ShareAsync"/>.</summary>
    bool SupportsSharing { get; }

    /// <summary>Whether the system shows what it knows of words for <see cref="TryLookUp"/>.</summary>
    bool SupportsLookUp { get; }

    /// <summary>
    /// Whether the system has a panel of emoji and symbols for <see cref="TryShowEmojiPanel"/>: macOS and Windows have;
    /// a Linux desktop's is its input method's, which gives apps no way to open it.
    /// </summary>
    bool SupportsEmojiPanel { get; }

    /// <summary>
    /// Opens the system's panel of emoji and symbols for the text being edited in the view (the Character Viewer on
    /// macOS, what Windows and period open on Windows): what the user picks comes to the text input as text typed does.
    /// False, opening nothing, where there is none (<see cref="SupportsEmojiPanel"/>), and while the view hasn't the
    /// keyboard or no text that can be changed is being edited in it (<see cref="SetTextInput"/>).
    /// </summary>
    bool TryShowEmojiPanel();

    /// <summary>
    /// Whether what is behind the window shows through the view's transparent and translucent pixels, as
    /// <see cref="ViewOptions.Transparent"/> asked: false where it wasn't asked or the platform can't. The handler then
    /// draws on nothing (<c>Color.Transparent</c>) rather than an opaque background.
    /// </summary>
    bool IsTransparent { get; }

    /// <summary>
    /// The material under the view, as <see cref="ViewOptions.Backdrop"/> asked: <see cref="WindowBackdrop.None"/>
    /// where it wasn't asked or the platform has no such material. With one, the view is see-through as with
    /// <see cref="IsTransparent"/>, the material where it draws nothing.
    /// </summary>
    WindowBackdrop Backdrop { get; }

    /// <summary>
    /// Shows what the system knows of <paramref name="text"/> (on macOS the dictionary's definition, beside the word,
    /// which it draws again highlighted where the view shows it); false where the platform has no such thing.
    /// </summary>
    bool TryLookUp(LookUpText text);

    /// <summary>
    /// Starts dragging what <paramref name="drag"/> says from the view, to other apps (as they read its content) and to
    /// this app's views (which see its <see cref="DragStart.LocalData"/> too); the system moves it with the pointer
    /// until it is dropped or given up.
    /// </summary>
    /// <remarks>
    /// Only while the primary button, pressed on the view, is held and moving: called from the handler's
    /// <see cref="PointerEventKind.Down"/> or <see cref="PointerEventKind.Move"/>. The system takes the pointer for the
    /// drag: once that event has been handled, the handler is told <see cref="PointerEventKind.Cancel"/> for it (the
    /// press does nothing), and hears no more of it until the drag ends.
    /// </remarks>
    /// <exception cref="ArgumentException">The drag isn't one (<see cref="DragStart.Validate"/>).</exception>
    /// <exception cref="InvalidOperationException">
    /// The primary button isn't held on the view, a drag is under way, or the platform can't drag out (<see cref="SupportsDragOut"/>).
    /// </exception>
    IDragSession StartDrag(DragStart drag);

    /// <summary>Whether the platform can start drags from views (<see cref="StartDrag"/>).</summary>
    bool SupportsDragOut { get; }

    /// <summary>
    /// Asks the user with the system's message box, attached to the window (a sheet on macOS): the window takes no input
    /// until it is answered, the app's other windows still do, and nothing waits in a nested event loop.
    /// </summary>
    /// <remarks>
    /// The task completes with the button pressed, or -1 when the view closed first, in work posted to the UI
    /// dispatcher. The view loses focus while the alert is up, as for <see cref="OpenFilesAsync"/>.
    /// </remarks>
    /// <exception cref="ArgumentException">The options aren't an alert (<see cref="AlertOptions.Validate"/>).</exception>
    /// <exception cref="InvalidOperationException">A dialog of this view (a file dialog or an alert) is up already.</exception>
    /// <exception cref="ObjectDisposedException">The view is closed.</exception>
    /// <exception cref="NotSupportedException">The system has no message box (<see cref="IPlatform.HasAlerts"/> is false).</exception>
    Task<AlertResult> ShowAlertAsync(AlertOptions options);

    /// <summary>
    /// Prints a PDF document with the system's print panel, attached to the window (a sheet on macOS) as the file dialogs
    /// are: the user picks the printer, the paper and the pages, and prints or cancels. Nothing is printed unless the user
    /// prints in the panel. Call it in answer to the user (a Print command).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The panel is one of the view's dialogs (<see cref="IsDialogUp"/>): the view loses focus while it is up, as for
    /// <see cref="OpenFilesAsync"/>. The task completes with what came of it in work posted to the UI dispatcher:
    /// <see cref="PrintOutcome.Printed"/> once the user printed, <see cref="PrintOutcome.Cancelled"/> when they cancelled
    /// or the view closed with the panel up, <see cref="PrintOutcome.Failed"/> when the system couldn't read the
    /// document or the platform can't print (<see cref="SupportsPrinting"/>).
    /// </para>
    /// <para>The pages are scaled to fit the paper; each page of the document is a page of paper.</para>
    /// </remarks>
    /// <exception cref="ArgumentException">The request isn't a document to print (<see cref="PrintRequest.Validate"/>).</exception>
    /// <exception cref="InvalidOperationException">A dialog of this view is up already.</exception>
    /// <exception cref="ObjectDisposedException">The view is closed.</exception>
    Task<PrintResult> PrintAsync(PrintRequest request);

    /// <summary>Whether the system can print from the view (<see cref="PrintAsync"/>).</summary>
    bool SupportsPrinting { get; }

    /// <summary>
    /// Whether a dialog of the view (a file dialog, an alert, the print panel) is up: the view takes no input meanwhile, and can't show
    /// another until it is answered.
    /// </summary>
    bool IsDialogUp { get; }
}

/// <summary>
/// What is shared (<see cref="IPlatformView.ShareAsync"/>): text, a link, files, any of them together. The services
/// offered are those that take all of it.
/// </summary>
public sealed record ShareContent
{
    /// <summary>Text, shared as it is (a note, a message's body).</summary>
    public string? Text { get; init; }

    /// <summary>A link: an absolute URL.</summary>
    public Uri? Url { get; init; }

    /// <summary>The full paths of files that exist, shared as the files (attached, sent with AirDrop).</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>Whether there is nothing to share.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(Text) && Url is null && Files.Count == 0;

    /// <summary>Throws unless the content is something to share, of what the contract allows.</summary>
    /// <exception cref="ArgumentException">Empty, a relative URL, or a file that isn't a full path of something that exists.</exception>
    public void Validate()
    {
        if (IsEmpty) throw new ArgumentException("There is nothing to share: give text, a URL or files.");
        if (Url is { IsAbsoluteUri: false }) throw new ArgumentException($"'{Url}' is not an absolute URL.");
        foreach (var file in Files)
        {
            if (!System.IO.Path.IsPathFullyQualified(file) || !(File.Exists(file) || Directory.Exists(file)))
                throw new ArgumentException($"\"{file}\" is not the full path of a file that exists.");
        }
    }
}

/// <summary>What a point of a view is to its window (<see cref="IViewHandler.HitTestWindow"/>).</summary>
public enum WindowRegion : byte
{
    /// <summary>The view's content: presses there are delivered.</summary>
    Content,

    /// <summary>The window's title bar, or where the app moves a window without one from: a press there moves the window.</summary>
    TitleBar,

    /// <summary>The window's minimize button, which the handler draws (<see cref="IPlatformView.HandlerDrawsWindowButtons"/>): presses there are delivered.</summary>
    MinimizeButton,

    /// <summary>
    /// The window's maximize (or, maximized, restore) button, which the handler draws
    /// (<see cref="IPlatformView.HandlerDrawsWindowButtons"/>): presses there are delivered, and on Windows 11 the snap
    /// layouts show while it is hovered.
    /// </summary>
    MaximizeButton,

    /// <summary>The window's close button, which the handler draws (<see cref="IPlatformView.HandlerDrawsWindowButtons"/>): presses there are delivered.</summary>
    CloseButton,
}

/// <summary>Receives a view's events. Implemented by the UI layer; every call arrives on the UI thread.</summary>
public interface IViewHandler
{
    /// <summary>The view's size, scale or insets changed. A frame is requested automatically.</summary>
    void OnMetricsChanged(in ViewMetrics metrics);

    /// <summary>
    /// The system now asks the app to look <paramref name="scheme"/> (<see cref="IPlatformView.ColorScheme"/>): the
    /// user switched appearance, or it switched itself at sunset. No frame is requested: request one if what is shown
    /// follows it.
    /// </summary>
    void OnColorSchemeChanged(ColorScheme scheme);

    /// <summary>
    /// The system now shows scroll bars as <paramref name="style"/> (<see cref="IPlatformView.ScrollBarStyle"/>): the
    /// user changed the setting, or (where it follows the pointing device) plugged in a mouse or took it away. No frame
    /// is requested: request one if what is shown follows it.
    /// </summary>
    void OnScrollBarStyleChanged(ScrollBarStyle style);

    /// <summary>
    /// The user now asks for less motion, or no longer does (<see cref="IPlatformView.ReducesMotion"/>). No frame is
    /// requested: request one if what is shown follows it.
    /// </summary>
    void OnReducesMotionChanged(bool reduces);

    /// <summary>
    /// The user now asks for <paramref name="contrast"/> (<see cref="IPlatformView.Contrast"/>): turned more contrast
    /// or a high contrast theme on or off, or chose another theme, whose colors then differ. No frame is requested:
    /// request one if what is shown follows it.
    /// </summary>
    void OnContrastChanged(in ContrastPreference contrast);

    /// <summary>
    /// The user asked for text <paramref name="scale"/> times its standard size (<see cref="IPlatformView.TextScale"/>),
    /// having asked for another. No frame is requested: request one if what is shown follows it.
    /// </summary>
    void OnTextScaleChanged(float scale);

    /// <summary>
    /// A desktop window moved, was resized outside full screen, went into or out of full screen, or was maximized,
    /// minimized or restored: its <see cref="IPlatformView.Placement"/> is now <paramref name="placement"/>. Told often while the user drags the
    /// window, so keep it cheap. No frame is requested (a resize requests its own through <see cref="OnMetricsChanged"/>).
    /// </summary>
    void OnPlacementChanged(in WindowPlacement placement);

    /// <summary>
    /// The system placed a popup window it places itself (<see cref="IPlatformView.TryPlacePopup"/>): the part asked for
    /// (without the outset) is at <paramref name="bounds"/> in the coordinates of its parent at the request, maybe flipped,
    /// slid or made smaller; the view's size, told first, is that size and the outset. Or it took the popup off the
    /// screen on its own (null: on Wayland the compositor dismissed it, as when its parent went): the view is hidden then
    /// (<see cref="IPlatformView.IsHidden"/>), until shown and placed again. Not told for a view the app hid itself. A
    /// frame is requested automatically.
    /// </summary>
    void OnPopupPlaced(Rect? bounds);

    void OnPointer(in PointerEvent e);

    /// <summary>The mouse moved while the view has the pointer locked (<see cref="PointerLock.Locked"/>): nothing for a handler that never locks it.</summary>
    void OnPointerMotion(in PointerMotion motion)
    {
    }

    /// <summary>
    /// The platform let go of the pointer the view had locked or confined (<see cref="IPlatformView.TrySetPointerLock"/>):
    /// the view lost the keyboard, or the system took the pointer back. Not told when the handler let go itself, or closed
    /// the view.
    /// </summary>
    void OnPointerLockEnded()
    {
    }

    /// <summary>
    /// What a press at <paramref name="position"/> lands on: the handler's content, or the window's title bar, which
    /// moves the window when dragged and, double clicked, does what the system does then (on macOS, zoom or minimize
    /// as the user chose; on Windows, maximize or restore). Asked only of a view whose title bar is overlaid
    /// (<see cref="TitleBarStyle.Overlay"/>), for a press in the strip of its buttons (the top safe-area inset), or not
    /// drawn at all (<see cref="TitleBarStyle.None"/>, <see cref="ViewOptions.Borderless"/>), for every press, before a
    /// press of the primary button is delivered; a press on the title bar isn't delivered, nor is its release. Return
    /// <see cref="WindowRegion.TitleBar"/> only where nothing of the content uses the press (and, where there is no
    /// title bar, where the app means the window to be moved from), and, where the handler draws the window's buttons
    /// (<see cref="IPlatformView.HandlerDrawsWindowButtons"/>), the button's region over each. Windows asks it as the
    /// pointer moves over those places too, not only when pressed, so it must be cheap and change nothing.
    /// </summary>
    WindowRegion HitTestWindow(Point position);

    void OnScroll(in ScrollEvent e);

    void OnGesture(in GestureEvent e);

    /// <summary>
    /// A drag over the view, from another app or this one: as it comes and moves (<see cref="DragEventKind.Over"/>),
    /// leaving, or dropped.
    /// Answers what a drop does there (for <see cref="DragEventKind.Over"/>, would do; for a drop, did): one of
    /// <see cref="DragEvent.Allowed"/>, or <see cref="DropEffects.None"/> to refuse it; ignored for a leave. Called
    /// over and over while the drag rests on the view, so keep it cheap.
    /// </summary>
    DropEffects OnDrag(in DragEvent e);

    /// <summary>A key went down or up while the view has keyboard focus.</summary>
    /// <remarks>
    /// While text input is active (<see cref="IPlatformView.SetTextInput"/>), the input method sees keys first: a key
    /// it turns into text or composition doesn't arrive here. A key it leaves arrives here, and if unused goes to the
    /// client as an editing command (<see cref="ITextInputClient.OnCommand"/>) before the system.
    /// </remarks>
    /// <returns>
    /// Whether the key was used. An unused key goes on to the system (menus, the platform's default behavior, such as
    /// the alert sound on macOS).
    /// </returns>
    bool OnKey(in KeyEvent e);

    /// <summary>
    /// A command of the Edit menu (Copy, Paste, Select All...), chosen or by its shortcut, while no text is being edited:
    /// text input, while active, takes them itself (<see cref="ITextInputClient.OnCommand"/>). Asked without
    /// <paramref name="perform"/> as the menu shows the item, so it is enabled only where something takes it, and with it
    /// to do it.
    /// </summary>
    /// <returns>Whether the content takes the command: would, when asked; did, when performing.</returns>
    bool OnEditCommand(EditCommand command, bool perform);

    /// <summary>
    /// The view gained or lost keyboard focus (on desktop: its window became or stopped being the active one). A view
    /// starts without focus and is told when it gets it (a new desktop window usually does right after opening).
    /// After losing it, no key ups arrive for keys still held: treat every key and modifier as released.
    /// </summary>
    void OnFocusChanged(bool focused);

    /// <summary>
    /// The view became hidden or visible again. Hidden means nothing of it can be seen: on desktop, a window fully
    /// covered, minimized, on another desktop, on a display that is asleep, or behind a locked screen. A view starts
    /// visible (and is told right away if it opens hidden). While it is hidden no frames are produced: a frame
    /// requested meanwhile is produced once it shows again. Pause work whose only purpose is what the view shows, such
    /// as animations or video.
    /// </summary>
    void OnVisibilityChanged(bool visible);

    /// <summary>
    /// Produces a frame: fill <paramref name="target"/> (e.g. with <see cref="DrawingContext.FinishScene"/>) and
    /// return the region, in logical units, that changed since the previous frame this handler produced, or null if
    /// everything may have changed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The platform renders the scene on its render thread after this returns. It owns the scenes and never passes
    /// one that is still being rendered, so the handler may fill <paramref name="target"/> freely and must not keep it.
    /// If the platform drops a produced scene without handing it to the renderer (e.g. a newer one replaced it), it
    /// merges that scene's damage into the next one it renders.
    /// </para>
    /// <para>
    /// When this is called, renderers are done with every scene produced before the previous call: at most the scene
    /// produced just before may still be rendering, and no scene is rendered again once a later one has been produced.
    /// What only older scenes hold (display lists and glyph runs the handler stopped drawing a frame ago) may be
    /// reused, as a <see cref="Recycler"/> does.
    /// </para>
    /// </remarks>
    Rect? OnFrame(Scene target, in FrameTiming timing);

    /// <summary>The user asked to close the view (desktop). Return false to keep it open.</summary>
    bool OnCloseRequested();

    /// <summary>The view is gone; no further calls follow.</summary>
    void OnClosed();

    /// <summary>
    /// The view's accessible content, which the platform pulls when assistive technology asks for it; null when the view
    /// shows nothing to it. Asked on the UI thread, possibly often: return the same tree each time.
    /// </summary>
    IAccessibilityTree? Accessibility { get; }
}
