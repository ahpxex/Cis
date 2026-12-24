using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// Hosts an element tree in a platform view (a window on desktop, the app's screen on mobile): it lays the tree out,
/// draws it, and routes the view's input to it.
/// </summary>
/// <remarks>
/// <para>
/// Frames are produced only when something changed: invalidating an element (or a reactive value it read while
/// measuring or drawing) asks for one, and an idle window costs nothing. A frame runs <see cref="Rendering"/>, then
/// measures and arranges what was invalidated, records the display lists of the elements whose appearance changed,
/// and composes the frame from every visible element's list. It reports as damage only what changed on screen:
/// what an element drew before and draws now, where its list, position, clip, opacity or place in the drawing order
/// changed, and where an element stopped being drawn.
/// </para>
/// <para>
/// The content is laid out inside the view's safe area and above an on-screen keyboard; the theme's background fills
/// the whole view.
/// </para>
/// </remarks>
public partial class Window : IViewHandler
{
    /// <summary>How many times one frame lays the tree out while layout keeps invalidating it, before drawing it as it is.</summary>
    private const int MaxLayoutPasses = 8;

    // Composes the view's frames, recording elements' display lists with a recycler of its own (see FrameComposer).
    private readonly FrameComposer _main;
    // The number of the last frame composed, on any of the window's surfaces (see FrameComposer).
    private int _frameNumber;
    private Element? _content;
    // A signal so the control functions' theme context (UseTheme) follows it; the tree reads it without tracking.
    private readonly Signal<Theme> _theme = new(Theme.Light, ReferenceEqualityComparer.Instance);
    private readonly Signal<ColorScheme> _colorScheme = new(ColorScheme.Light);
    private ColorScheme? _appearance;
    private readonly Signal<ScrollBarStyle> _scrollBarStyle = new(ScrollBarStyle.Overlay);
    private readonly Signal<bool> _reducesMotion = new(false);
    private readonly Signal<bool> _hasEmojiPanel = new(false);
    private readonly Signal<ContrastPreference> _contrast = new(ContrastPreference.Standard);
    private readonly Signal<Thickness> _safeArea = new(Thickness.Zero);
    private readonly Signal<float> _scale = new(1);
    private readonly Signal<WindowPlacement?> _placement = new(null);
    private bool _extendsIntoSafeArea;
    private Dispatcher? _dispatcher;
    private SystemNames? _systemNames;
    // What waits for the window to open to know its dispatcher (data a block loads), in the order it came.
    private List<Action<Dispatcher>>? _whenOpened;
    private bool _themeFollowsSystem = true;
    private IPlatformView? _view;
    private IPlatform? _platform;
    private bool _isTopmost;
    private FontLibrary? _fonts;
    private ViewMetrics _metrics;

    private FramePhase _phase;
    private bool _frameRequested;
    // What Element.BringIntoView last asked to show, in the coming frame. Held weakly, so that asking keeps nothing
    // alive (a hidden window has no frame to clear it); it is shown if it is in this window by then, wherever it moved.
    // One reference, reused: asking allocates nothing.
    private readonly WeakReference<Element?> _bringIntoView = new(null);
    // The per-frame events' handlers: controls add and remove theirs as they start and stop animating, which these
    // arrays take without allocating, as a multicast delegate wouldn't.
    private readonly FrameHandlers<Action<FrameTiming>> _rendering = new();
    private readonly FrameHandlers<Action> _layoutUpdated = new();
    // The animations moving to a target (Animation<T>), each run every frame until it arrives: apart from the Rendering
    // handlers because they end by themselves, so the window isn't animating for good while they move (IsAnimating).
    private readonly FrameHandlers<Action<FrameTiming>> _transitions = new();
    private bool _nextFrameRequested;
    // Why the frame asked for since the last one began was asked for, the last reason given (see
    // DescribeFrameRequests): the window's own change, RequestFrame, or an element invalidated (_invalidatedBy).
    private string? _askedBecause;
    private Element? _invalidatedBy;
    // Whether the last frame's layout kept invalidating itself, so the frame after it lays out again.
    private bool _layoutUnsettled;

    // The elements that animate and were drawn in the last frame (see Element.IsAnimating): they are moved on at the
    // start of the next.
    private Element[] _animated = new Element[4];
    private int _animatedCount;
    // How many of them ask for every frame; the others move at times they know (Element.MovesAtTimes).
    private int _everyFrameCount;

    public Window()
    {
        _main = new FrameComposer(this);
    }

    public Window(Element content)
        : this()
    {
        Content = content;
    }

    private enum FramePhase : byte
    {
        None,
        Rendering,
        Layout,
        Composition,
    }

    /// <summary>The title of the window, given to the platform when it opens.</summary>
    public string Title { get; set; } = "";

    /// <summary>
    /// The UI thread's work queue on the window's platform: for work posted from other threads, and timers
    /// (<see cref="Dispatcher.PostDelayed"/>, <see cref="Dispatcher.StartTimer"/>), which a test platform runs on its
    /// own clock.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window hasn't opened.</exception>
    public Dispatcher Dispatcher => _dispatcher ?? throw new InvalidOperationException("The window hasn't opened: its dispatcher is its platform's.");

    /// <summary>
    /// Whose key conventions the window's platform follows, known once it opens: which modifier makes shortcuts
    /// (see <see cref="KeyEventArgs.IsShortcut"/>).
    /// </summary>
    public KeyBindingStyle KeyBindings { get; private set; }

    /// <summary>
    /// What the system the window's platform runs on, and the places in it, are called (<see cref="IPlatform.SystemNames"/>),
    /// for what the window tells its user about them: “Show in Finder”, “this Mac”. Known once the window opens, so it is
    /// read where it is said (a toast, a handler), not as the window's content is built before that; an app's own code
    /// that builds the content has it from its platform (<see cref="Application.Platform"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The window hasn't opened.</exception>
    public SystemNames SystemNames => _systemNames ?? throw new InvalidOperationException("The window hasn't opened: what the system is called is its platform's.");

    /// <summary>
    /// The size of the window's content in logical units, asked of the platform when it opens; across what
    /// <see cref="SizeToContent"/> fits, only the room the content is measured in.
    /// </summary>
    public Size InitialSize { get; set; } = new(800, 600);

    /// <summary>
    /// The smallest size of the window's content in logical units (<see cref="IPlatformView.TrySetMinSize"/>): the user
    /// can't resize it smaller, nor can <see cref="SizeToContent"/>, and an open window smaller grows to it. Given to the
    /// platform when the window opens, and whenever it changes while open. Zero across a side, as at first, for no
    /// minimum there. Platforms where the system alone sizes the window (a phone's app screen) ignore it.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A side is negative or not finite.</exception>
    public Size MinSize
    {
        get => _minSize;
        set
        {
            if (!(float.IsFinite(value.Width) && float.IsFinite(value.Height) && value.Width >= 0 && value.Height >= 0))
                throw new ArgumentOutOfRangeException(nameof(value), value, "A minimum size has finite sides, none negative.");
            if (_minSize == value) return;
            _minSize = value;
            _ = _view?.TrySetMinSize(WithChrome(value));
        }
    }

    private Size _minSize;

    /// <summary>
    /// The largest size of the window's content in logical units (<see cref="IPlatformView.TrySetMaxSize"/>), as
    /// <see cref="MinSize"/> is the smallest: the user can't resize it larger, nor can <see cref="SizeToContent"/>, and an
    /// open window larger shrinks to it. Infinite across a side, as at first, for no maximum there; where it is smaller
    /// than the minimum, the minimum wins.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A side is negative or not a number.</exception>
    public Size MaxSize
    {
        get => _maxSize;
        set
        {
            if (!(value.Width >= 0 && value.Height >= 0))
                throw new ArgumentOutOfRangeException(nameof(value), value, "A maximum size has sides that are numbers, none negative.");
            if (_maxSize == value) return;
            _maxSize = value;
            _ = _view?.TrySetMaxSize(WithChrome(value));
        }
    }

    private Size _maxSize = new(float.PositiveInfinity, float.PositiveInfinity);

    /// <summary>
    /// What the user may do with the window: resize, minimize, maximize, close it (<see cref="IPlatformView.TrySetAbilities"/>).
    /// What is taken away has its button disabled and its command doing nothing; the app can still do it all
    /// (<see cref="Close"/>, <see cref="Minimize"/>...). All of it, as at first.
    /// </summary>
    public WindowAbilities Abilities
    {
        get => _abilities;
        set
        {
            if (_abilities == value) return;
            _abilities = value;
            _ = _view?.TrySetAbilities(value);
            _chrome?.Buttons?.Update();
        }
    }

    private WindowAbilities _abilities = WindowAbilities.All;

    // What the window draws of itself (its buttons, where the system draws none): while it is open, where it draws any.
    private WindowChrome? _chrome;

    /// <summary>What the window draws of itself rather than the system, while it is open: a root of its own, over the content and the popups.</summary>
    internal WindowChrome? Chrome => _chrome;

    /// <summary>
    /// Whether the window draws its whole title bar (the title and its buttons across the top of the safe area, the
    /// content below), as the system draws none for its standard title bar (<see cref="IPlatformView.HandlerDrawsTitleBar"/>).
    /// </summary>
    internal bool DrawsTitleBar => _view is { HandlerDrawsTitleBar: true } && TitleBar == TitleBarStyle.Standard && !Borderless;

    /// <summary>The window's minimize, maximize and close buttons, where the window draws them rather than the system (<see cref="IPlatformView.HandlerDrawsWindowButtons"/>).</summary>
    internal WindowButtons? WindowButtons => _chrome?.Buttons;

    /// <summary>
    /// Whether the app hid the window (<see cref="IPlatformView.TrySetHidden"/>): off screen and out of the window list,
    /// keeping its state, until shown again. Set before the window opens, it opens hidden (<see cref="ViewOptions.Hidden"/>):
    /// for content not ready yet, shown drawn once it is.
    /// </summary>
    public bool IsHidden
    {
        get => _hidden;
        set
        {
            if (_hidden == value) return;
            _hidden = value;
            _ = _view?.TrySetHidden(value);
        }
    }

    private bool _hidden;

    /// <summary>
    /// Brings the window to the front and gives it the keyboard, the app coming forward with it, as clicking it does
    /// (<see cref="IPlatformView.TryActivate"/>); a hidden window is shown, a minimized one brought back. While the user
    /// works in another app, the system may keep that one in front.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window isn't open.</exception>
    public void Activate()
    {
        var view = _view ?? throw new InvalidOperationException("The window isn't open.");
        _hidden = false;
        _ = view.TryActivate();
    }

    /// <summary>
    /// The screen the window is on (the one with most of it), one of <see cref="Application.Screens"/>; null while it
    /// isn't open or isn't on screen (hidden, minimized). Reading it while tracking follows it as the window moves and
    /// the screens change.
    /// </summary>
    public Screen? Screen
    {
        get
        {
            _ = _placement.Value;
            if (Application is { } app)
            {
                _ = app.Screens;
                _ = app.IsHidden;
            }
            return _view?.Screen;
        }
    }

    /// <summary>Whether the window is minimized (<see cref="Placement"/>); reading it while tracking follows it.</summary>
    public bool IsMinimized => _placement.Value?.IsMinimized ?? false;

    /// <summary>Whether the window is maximized, on macOS zoomed (<see cref="Placement"/>); reading it while tracking follows it.</summary>
    public bool IsMaximized => _placement.Value?.IsMaximized ?? false;

    /// <summary>
    /// Minimizes the open window, as its button does (<see cref="IPlatformView.TrySetMinimized"/>); <see cref="IsMinimized"/>
    /// follows once the system's animation is done.
    /// </summary>
    /// <returns>False where windows can't be minimized (a phone's app screen), and while in full screen or going in or out.</returns>
    /// <exception cref="InvalidOperationException">The window isn't open.</exception>
    public bool Minimize() => (_view ?? throw new InvalidOperationException("The window isn't open.")).TrySetMinimized(true);

    /// <summary>
    /// Maximizes the open window, on macOS zooms it (<see cref="IPlatformView.TrySetMaximized"/>); <see cref="IsMaximized"/>
    /// follows.
    /// </summary>
    /// <returns>False where windows can't be maximized (a phone's app screen), and while in full screen or going in or out.</returns>
    /// <exception cref="InvalidOperationException">The window isn't open.</exception>
    public bool Maximize() => (_view ?? throw new InvalidOperationException("The window isn't open.")).TrySetMaximized(true);

    /// <summary>
    /// Brings the open window back: a minimized one to how it was before (maximized, if it was), a maximized one to its
    /// bounds before. Full screen is left with <see cref="SetFullScreen"/>.
    /// </summary>
    /// <returns>False where windows have no such states (a phone's app screen), and while in full screen or going in or out.</returns>
    /// <exception cref="InvalidOperationException">The window isn't open.</exception>
    public bool Restore()
    {
        var view = _view ?? throw new InvalidOperationException("The window isn't open.");
        if (IsMinimized) return view.TrySetMinimized(false);
        return !IsMaximized || view.TrySetMaximized(false);
    }

    /// <summary>
    /// The file the window shows, for the system to show with it (<see cref="IPlatformView.TrySetRepresentedFile"/>):
    /// on macOS its icon in the title bar, to drag, and its folders on Command-clicking the title. Null, as at first,
    /// for none. Given to the platform when the window opens, and whenever it changes while open.
    /// </summary>
    /// <exception cref="ArgumentException">The path isn't absolute.</exception>
    public string? RepresentedFile
    {
        get => _representedFile;
        set
        {
            if (value is not null && !System.IO.Path.IsPathFullyQualified(value))
                throw new ArgumentException("The path of a window's file is absolute.", nameof(value));
            if (_representedFile == value) return;
            _representedFile = value;
            _ = _view?.TrySetRepresentedFile(value);
        }
    }

    private string? _representedFile;

    /// <summary>
    /// Whether the window's document has changes not yet saved, for the system to mark (<see cref="IPlatformView.TrySetDocumentEdited"/>):
    /// on macOS a dot in the close button. Given to the platform when the window opens, and whenever it changes while open.
    /// </summary>
    public bool IsDocumentEdited
    {
        get => _documentEdited;
        set
        {
            if (_documentEdited == value) return;
            _documentEdited = value;
            _ = _view?.TrySetDocumentEdited(value);
        }
    }

    private bool _documentEdited;

    /// <summary>
    /// The buttons under the preview the system shows of the window from its icon, seven at most: on Windows, the thumbnail
    /// toolbar of its taskbar button (a player's Previous, Play and Next). Only there: what they do should be in the window
    /// as well. None at first; setting them, open or not, replaces those before, so an app whose buttons change sets them
    /// from an effect.
    /// </summary>
    /// <exception cref="ArgumentException">There are more than seven (<see cref="ViewThumbnailButton.Most"/>).</exception>
    public IReadOnlyList<ThumbnailButton> ThumbnailButtons
    {
        get => _thumbnailButtons;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Count > ViewThumbnailButton.Most) throw new ArgumentException($"A window has {ViewThumbnailButton.Most} thumbnail buttons at most.", nameof(value));
            _thumbnailButtons = [.. value];
            ShowThumbnailButtons();
        }
    }

    private IReadOnlyList<ThumbnailButton> _thumbnailButtons = [];

    private void ShowThumbnailButtons() => _ = _view?.TrySetThumbnailButtons([.. _thumbnailButtons.Select(button => button.ToPlatform())]);

    /// <summary>
    /// The group of windows the window may be shown as a tab of (<see cref="ViewOptions.TabGroup"/>): on macOS, windows of
    /// one group can be merged into one window with a tab each. Null, as at first, for a window never shown as a tab.
    /// Given to the platform when the window opens.
    /// </summary>
    public string? TabGroup { get; set; }

    /// <summary>
    /// Whether the window opens as a tab of its <see cref="TabGroup"/>'s frontmost window, whatever the user's setting for
    /// tabs (<see cref="ViewOptions.OpensAsTab"/>). Given to the platform when the window opens.
    /// </summary>
    public bool OpensAsTab { get; set; }

    /// <summary>
    /// What kind of window it is (<see cref="ViewOptions.Kind"/>): a standard one (as at first), a tool panel that floats
    /// over the app's windows, or a panel over other apps that a press doesn't bring the app forward for. Given to the
    /// platform when the window opens.
    /// </summary>
    public WindowKind Kind { get; set; }

    /// <summary>
    /// The window this one belongs to (<see cref="ViewOptions.Owner"/>): it stays above it, moves with it, hides and
    /// minimizes with it and closes before it. Open when this one opens. Null, as at first, for a window of its own.
    /// </summary>
    public Window? Owner { get; set; }

    /// <summary>
    /// Whether the window has no frame of the system's: no title bar, buttons, edge, rounded corners or shadow
    /// (<see cref="ViewOptions.Borderless"/>). It moves from the elements marked to (<see cref="Element.MovesWindow"/>).
    /// With <see cref="Transparent"/> it is the shape its content draws, the content's own shadow its shadow. Given to
    /// the platform when the window opens.
    /// </summary>
    public bool Borderless { get; set; }

    /// <summary>
    /// Whether what is behind the window shows where its content draws nothing or draws translucently
    /// (<see cref="ViewOptions.Transparent"/>): the theme's background isn't painted under the content. Given to the
    /// platform when the window opens; <see cref="IsSeeThrough"/> says whether it could.
    /// </summary>
    public bool Transparent { get; set; }

    /// <summary>
    /// A material of the system's under the content, frosted glass (<see cref="ViewOptions.Backdrop"/>): seen where the
    /// content draws nothing or draws translucently, the theme's background not painted. Given to the platform when the
    /// window opens; <see cref="IsSeeThrough"/> says whether it could.
    /// </summary>
    public WindowBackdrop Backdrop { get; set; }

    /// <summary>
    /// Whether the open window is see-through: the platform made it <see cref="Transparent"/> or put a
    /// <see cref="Backdrop"/> under it, so the content is drawn on nothing. False before it opens, and where it couldn't.
    /// </summary>
    public bool IsSeeThrough => _view is { } view && (view.IsTransparent || view.Backdrop != WindowBackdrop.None);

    /// <summary>
    /// Shows <paramref name="window"/> as a tab of this one, chosen (<see cref="IPlatformView.TryAddTab"/>): both open and
    /// of the same <see cref="TabGroup"/>.
    /// </summary>
    /// <returns>False where windows have no tabs (only macOS has them), or when the two aren't of one group.</returns>
    /// <exception cref="InvalidOperationException">Either window isn't open.</exception>
    public bool AddTab(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var view = _view ?? throw new InvalidOperationException("The window isn't open.");
        return view.TryAddTab(window._view ?? throw new InvalidOperationException("The window to add as a tab isn't open."));
    }

    /// <summary>
    /// Where the window opens and whether in full screen, as the app kept it from <see cref="Placement"/> (when the
    /// window closed, say) to open it as the user left it: its size takes the place of <see cref="InitialSize"/> and of
    /// fitting it to its content (<see cref="SizeToContent"/>), being the user's. Bounds on no screen now (a display
    /// since unplugged) open the window centered at that size. Null, as at first, to open it centered. See
    /// <see cref="ViewOptions.Placement"/>.
    /// </summary>
    public WindowPlacement? InitialPlacement { get; set; }

    /// <summary>
    /// Where the window is on the desktop and whether it fills a screen, as the platform says (null before it opens and
    /// where windows have no place, as on a phone). Reading it while tracking follows it, as the user moves and resizes
    /// the window, and as it goes into and out of full screen: save it to open the window there again
    /// (<see cref="InitialPlacement"/>). In full screen, its bounds are where the window goes back to. Once the window
    /// closed, where it last was.
    /// </summary>
    public WindowPlacement? Placement => _placement.Value;

    /// <summary>Whether the window fills a screen of its own (<see cref="Placement"/>); reading it while tracking follows it.</summary>
    public bool IsFullScreen => _placement.Value?.IsFullScreen ?? false;

    // Whether the window is to open in full screen (SetFullScreen before it opened, without an initial placement).
    private bool _opensFullScreen;

    /// <summary>
    /// Asks for the window to fill a screen of its own, or to leave it, as the user does with the window's button
    /// (<see cref="IPlatformView.TrySetFullScreen"/>): <see cref="IsFullScreen"/> changes once the system's transition
    /// is done, never before this returns. Before the window opens, it opens so. Platforms without such a thing (a
    /// phone's app screen) ignore it.
    /// </summary>
    public void SetFullScreen(bool fullScreen)
    {
        if (_view is null) _opensFullScreen = fullScreen;
        else _ = _view.TrySetFullScreen(fullScreen);
    }

    /// <summary>
    /// Moves the open window so that its content's top-left corner is at <paramref name="position"/> on the desktop
    /// (see <see cref="WindowPlacement.Bounds"/>); <see cref="Placement"/> follows. To open it somewhere, give
    /// <see cref="InitialPlacement"/>.
    /// </summary>
    /// <returns>False where windows have no place (a phone's app screen), and while in full screen or going in or out.</returns>
    /// <exception cref="InvalidOperationException">The window isn't open.</exception>
    public bool Move(Point position) =>
        _view?.TryMove(position) ?? throw new InvalidOperationException("The window isn't open: give it an InitialPlacement to open it somewhere.");

    /// <summary>
    /// Which of the window's sides are fitted to its content when it opens: the content is measured with unbounded room
    /// across them (and <see cref="InitialSize"/> across the others), and the window takes the size it asks for, its
    /// safe area added, before its first frame. Only when it opens: afterwards the window keeps its size as the content
    /// changes, and the user may resize it. A fixed size for a window whose content has one, such as a test's: the
    /// numbers then follow the content instead of being worked out and kept up by hand.
    /// </summary>
    public SizeToContent SizeToContent { get; set; }

    /// <summary>
    /// How the window's title bar looks, given to the platform when it opens. With <see cref="TitleBarStyle.Overlay"/>
    /// the window's buttons sit over the content, in the top of its <see cref="SafeArea"/>; a press there moves the
    /// window, unless it lands on an element that uses it (<see cref="Element.UsesPresses"/>), such as a button.
    /// </summary>
    public TitleBarStyle TitleBar { get; set; }

    /// <summary>
    /// Whether the content is laid out over the whole window, its safe area included, rather than inside it: for
    /// backgrounds that run under an overlaid title bar (or a phone's status bar) while the content pads itself by
    /// <see cref="SafeArea"/> where it has to. An on-screen keyboard is kept clear of either way.
    /// </summary>
    public bool ExtendsIntoSafeArea
    {
        get => _extendsIntoSafeArea;
        set
        {
            if (_extendsIntoSafeArea == value) return;
            _extendsIntoSafeArea = value;
            InvalidateRootsArrange();
            Ask("its safe area changed");
        }
    }

    /// <summary>
    /// The insets from the window's edges that its title bar's buttons, a display's cutouts or a phone's system bars
    /// cover. Reading it while tracking follows it, so content can pad itself by it.
    /// </summary>
    public Thickness SafeArea => _safeArea.Value;

    /// <summary>
    /// Device pixels per logical unit: the view's, or 1 before the window opens. It changes when the window moves to a
    /// display of another density; reading it while tracking follows it, so what is made for the display's pixels (an
    /// image scaled down ahead of drawing) can be made again.
    /// </summary>
    public float Scale => _scale.Value;

    /// <summary>
    /// Whether the window stays above the windows of every app, also while another app is active
    /// (<see cref="IPlatformView.TrySetTopmost"/>): given to the platform when the window opens, and whenever it
    /// changes while open. Platforms without such a thing (a phone's app screen) ignore it.
    /// </summary>
    public bool IsTopmost
    {
        get => _isTopmost;
        set
        {
            if (_isTopmost == value) return;
            _isTopmost = value;
            _ = _view?.TrySetTopmost(value);
        }
    }

    /// <summary>The root of the window's element tree.</summary>
    /// <exception cref="InvalidOperationException">The element is already in a tree.</exception>
    public Element? Content
    {
        get => _content;
        set
        {
            if (ReferenceEquals(value, _content)) return;
            if (value is not null)
            {
                ObjectDisposedException.ThrowIf(value.IsDisposed, value);
                if (value.Parent is not null || value.Window is not null)
                {
                    throw new InvalidOperationException("The element is already in a tree; remove it from there first.");
                }
            }
            // The content changes before the old one leaves, as a child leaves its parent's children first: a handler
            // run as it leaves (a press cut short) finds the new content, and may set another, which then stands, or
            // close the window, which then disposes the new content (see IViewHandler.OnClosed).
            var old = _content;
            _content = value;
            if (old is { Window: not null }) old.Detach();
            if (!ReferenceEquals(_content, value)) return;
            // A handler run as the old one left may have disposed the new one, or put it in a tree of its own: then
            // the window is left with none.
            if (value is not null && (value.IsDisposed || value.Parent is not null || value.Window is not null)) _content = value = null;
            value?.Attach(this);
            OnAccessibilityStructureChanged(null);
            Ask("its content changed");
        }
    }

    /// <summary>
    /// The theme of the window's elements, unless they are given their own. Until one is set, it follows the system's
    /// appearance (<see cref="ColorScheme"/>) and what the user asks of contrast (<see cref="Contrast"/>):
    /// <see cref="Theme.Light"/> or <see cref="Theme.Dark"/>, with more contrast while the user asks for it, or a high
    /// contrast theme in the system's colors while one is on (see <see cref="Theme.For(ColorScheme, ContrastPreference)"/>). Once one is set,
    /// the system draws its own parts of the window (the title bar and its buttons, the dialogs attached to it) as the
    /// theme is light or dark (<see cref="Theme.ColorScheme"/>), whatever the system's appearance.
    /// </summary>
    public Theme Theme
    {
        get => _theme.Peek();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _themeFollowsSystem = false;
            SetTheme(value);
            _view?.SetAppearance(SystemPartsAppearance);
        }
    }

    /// <summary>
    /// Whether <see cref="Theme"/> follows the system's appearance: true until a theme is set, and setting it true
    /// again goes back to following.
    /// </summary>
    public bool ThemeFollowsSystem
    {
        get => _themeFollowsSystem;
        set
        {
            _themeFollowsSystem = value;
            if (value) SetTheme(Theme.For(_colorScheme.Peek(), _contrast.Peek()));
            _view?.SetAppearance(SystemPartsAppearance);
        }
    }

    /// <summary>
    /// The appearance the system draws its own parts of the window in (its title bar and buttons, the dialogs attached
    /// to it), over what the theme says; null, as at first, for that: the system's own while the theme follows it, the
    /// theme's light or dark (<see cref="Theme.ColorScheme"/>) once the app set one. For content drawn otherwise than
    /// the window's theme where it meets them: a dark page running up under an overlaid title bar's buttons.
    /// </summary>
    public ColorScheme? Appearance
    {
        get => _appearance;
        set
        {
            if (_appearance == value) return;
            _appearance = value;
            _view?.SetAppearance(SystemPartsAppearance);
            _chrome?.FollowAppearance();
        }
    }

    /// <summary>What the system draws its own parts of the window in: <see cref="Appearance"/>, or the theme's, or (null) its own.</summary>
    private ColorScheme? SystemPartsAppearance => _appearance ?? (_themeFollowsSystem ? null : _theme.Peek().ColorScheme);

    /// <summary>
    /// Whether the system asks the window to look light or dark (light until it opens): the user's setting, also while
    /// the window's theme is one the app set. Reading it while tracking follows it, so a theme of the app's own can
    /// follow too: <c>Bind(() =&gt; window.ColorScheme == ColorScheme.Dark ? ...)</c>.
    /// </summary>
    public ColorScheme ColorScheme => _colorScheme.Value;

    private void SetTheme(Theme theme)
    {
        if (ReferenceEquals(_theme.Peek(), theme)) return;
        _theme.Value = theme;
        _content?.InvalidateTheme();
        _chrome?.InvalidateTheme();
        _chrome?.FollowAppearance();
        // The menu bar's row is as tall as the theme's text asks.
        UpdateMenuBarBand();
        // The popups on the window take its theme; the others follow their anchors.
        foreach (var popup in _popups)
        {
            if (popup.Anchor is null) popup.Content.InvalidateTheme();
        }
        Ask("its theme changed");
    }

    private void SetColorScheme(ColorScheme scheme)
    {
        _colorScheme.Value = scheme;
        if (_themeFollowsSystem) SetTheme(Theme.For(scheme, _contrast.Peek()));
    }

    void IViewHandler.OnColorSchemeChanged(ColorScheme scheme) =>
        Reactive.Reactive.Batch((this, scheme), static state => state.Item1.SetColorScheme(state.scheme));

    /// <summary>
    /// What the user asked the system of contrast (the standard look until the window opens), trackable: more contrast
    /// (macOS's Increase contrast), or a high contrast theme of the system's with the colors to draw in (a Windows
    /// contrast theme). The window's theme follows it while it follows the system (<see cref="ThemeFollowsSystem"/>);
    /// a theme of the app's own can follow it too, with <see cref="Theme.WithContrast"/>:
    /// <c>Window(..., theme: (scheme, contrast) =&gt; mine.For(scheme).WithContrast(contrast))</c>.
    /// </summary>
    public ContrastPreference Contrast => _contrast.Value;

    private void SetContrast(ContrastPreference contrast)
    {
        _contrast.Value = contrast;
        if (_themeFollowsSystem) SetTheme(Theme.For(_colorScheme.Peek(), contrast));
    }

    void IViewHandler.OnContrastChanged(in ContrastPreference contrast) =>
        Reactive.Reactive.Batch((this, contrast), static state => state.Item1.SetContrast(state.contrast));

    /// <summary>
    /// How the system shows scroll bars (overlaid until the window opens): scrollers lay out and draw theirs by it, and
    /// follow it when it changes.
    /// </summary>
    public ScrollBarStyle ScrollBarStyle => _scrollBarStyle.Value;

    void IViewHandler.OnScrollBarStyleChanged(ScrollBarStyle style)
    {
        _scrollBarStyle.Value = style;
        Ask("the system's scroll bar style changed");
    }

    /// <summary>
    /// Whether the user asked the system for less motion (false until the window opens), trackable: what moves across
    /// the window then goes straight to where it ends. Animations made to move something (<see cref="Animation{T}.IsMotion"/>,
    /// <c>Animate(..., motion: true)</c>) and the controls' own slides follow it; fades and color changes stay.
    /// </summary>
    public bool ReducesMotion => _reducesMotion.Value;

    void IViewHandler.OnReducesMotionChanged(bool reduces) => _reducesMotion.Value = reduces;

    /// <summary><see cref="ReducesMotion"/>, untracked: for animations deciding as they move.</summary>
    internal bool ReducesMotionNow => _reducesMotion.Peek();

    void IViewHandler.OnPlacementChanged(in WindowPlacement placement)
    {
        _placement.Value = placement;
        RememberPlacement(placement);
        // Maximize turns to restore, and back.
        _chrome?.Buttons?.Update();
    }

    // The window's own view is never a popup window: its popups' surfaces are told where the system put them.
    void IViewHandler.OnPopupPlaced(Rect? bounds)
    {
    }

    /// <summary><see cref="IsMaximized"/>, untracked.</summary>
    internal bool IsMaximizedNow => _placement.Peek()?.IsMaximized ?? false;

    /// <summary>Closes the window as the user does with its close button: if the app lets them (<see cref="OnCloseRequested"/>).</summary>
    internal void CloseAsUser()
    {
        if (_view is not null && OnCloseRequested()) Close();
    }

    /// <summary><see cref="Theme"/>, as a signal: what the content blocks built for this window read as their theme.</summary>
    internal IReadOnlySignal<Theme> ThemeSource => _theme;

    /// <summary>The platform view the window is shown in, while it is open.</summary>
    public IPlatformView? View => _view;

    /// <summary>Whether the window is open (between <see cref="Open(IPlatform, FontLibrary)"/> and its closing).</summary>
    public bool IsOpen => _view is not null;

    /// <summary>The view's size, scale and insets, as last reported.</summary>
    public ViewMetrics Metrics => _metrics;

    /// <summary>
    /// Whether the window's elements keep what they found for the spaces they were measured in, to answer from when
    /// measured in one again without having changed (see <see cref="Element.Measure"/>). Always, but for tests that lay
    /// a window out both ways to check that what was kept answers as measuring again would.
    /// </summary>
    internal bool KeepsMeasures { get; set; } = true;

    /// <summary>Device pixels per logical unit, which elements are placed on: the view's, or 1 before it opens.</summary>
    internal float LayoutScale => _metrics.Scale > 0 ? _metrics.Scale : 1;

    /// <summary>The fonts the window's text is set in.</summary>
    /// <exception cref="InvalidOperationException">The window isn't open.</exception>
    public FontLibrary Fonts => _fonts ?? throw new InvalidOperationException("The window isn't open, so it has no fonts.");

    /// <summary>
    /// Whether the window's elements set their text now, in <see cref="Fonts"/>: while it is open, or always for a window
    /// that lays out pages (which never opens; see <see cref="PrintPages"/>).
    /// </summary>
    internal bool SetsText => IsOpen || IsOffScreen;

    /// <summary>Whether the view can be seen (it isn't covered, minimized or on a sleeping display).</summary>
    public bool IsShown { get; private set; } = true;

    /// <summary>
    /// Raised when the view is hidden or shown again (see <see cref="IsShown"/>). No frames are produced while it is
    /// hidden: pause work whose only purpose is what the window shows.
    /// </summary>
    public event Action<bool>? ShownChanged;

    /// <summary>
    /// Raised at the start of every frame, before layout, with the frame's timing: advance animations here, and call
    /// <see cref="RequestFrame"/> to have another frame after this one.
    /// </summary>
    public event Action<FrameTiming>? Rendering
    {
        add => _rendering.Add(value);
        remove => _rendering.Remove(value);
    }

    /// <summary>
    /// Raised in every frame once layout is done, before drawing: for what needs to know where elements ended up (a
    /// text box scrolling its caret into view). What a handler changes is laid out in the same frame, and the event
    /// is raised again after it, so handlers must leave alone what is already as they want it.
    /// </summary>
    public event Action? LayoutUpdated
    {
        add => _layoutUpdated.Add(value);
        remove => _layoutUpdated.Remove(value);
    }

    /// <summary>Raised when the view is gone: the window closed (its content was disposed).</summary>
    public event Action? Closed;

    /// <summary>Raised when the user asks to close the window; set the argument's <c>Cancel</c> to keep it open.</summary>
    public event Action<CloseRequest>? Closing;

    /// <summary>Opens the window in a view of <paramref name="application"/>'s platform, setting its text in the application's fonts.</summary>
    public void Open(Application application)
    {
        ArgumentNullException.ThrowIfNull(application);
        OpenCore(application.Platform, application.Fonts, application);
        application.OnWindowOpened(this);
    }

    // Bumped once the window opened: content built before then, which is as an app's window is made, reads the app again.
    private readonly Signal<int> _applicationReads = new(0);
    private Application? _application;

    /// <summary>The app the window was opened in, while it is open; null for one opened on a platform directly. Tracked.</summary>
    public Application? Application
    {
        get
        {
            _ = _applicationReads.Value;
            return _application;
        }
    }

    /// <summary>Opens the window in a new view of <paramref name="platform"/>, setting its text in <paramref name="fonts"/>.</summary>
    /// <exception cref="InvalidOperationException">The window is already open.</exception>
    public void Open(IPlatform platform, FontLibrary fonts) => OpenCore(platform, fonts, null);

    /// <summary>Opens the window as <see cref="Open(IPlatform, FontLibrary)"/> does, in <paramref name="application"/> (known as it opens: its menu bar, the window shows) if given.</summary>
    private void OpenCore(IPlatform platform, FontLibrary fonts, Application? application)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(fonts);
        if (_view is not null) throw new InvalidOperationException("The window is already open.");
        if (IsOffScreen) throw new InvalidOperationException("A window that lays out pages never opens.");
        _fonts = fonts;
        _platform = platform;
        _application = application;
        Clipboard = platform.Clipboard;
        PrimarySelection = platform.PrimarySelection;
        KeyBindings = platform.KeyBindings;
        _systemNames = platform.SystemNames;
        _dispatcher = platform.Dispatcher;
        // A modal in the tree before the window opened is settled now that there is a dispatcher to settle it on.
        if (HasModals) OnModalsChanged();
        _main.FullDamage = true;
        // The view requests its first frame itself.
        _frameRequested = true;
        // The sizes asked are the content's: the menu bar's row, where the window has one, is added.
        _menuBarBand = CurrentMenuBarBand();
        FindOpeningPlacement(application);
        _view = platform.CreateView(new ViewOptions
        {
            Title = Title,
            Size = WithChrome(InitialSize),
            MinSize = WithChrome(_minSize),
            Placement = _opening,
            TitleBar = TitleBar,
            Appearance = SystemPartsAppearance,
            MaxSize = WithChrome(_maxSize),
            Abilities = _abilities,
            Hidden = _hidden,
            TabGroup = TabGroup,
            OpensAsTab = OpensAsTab,
            Kind = Kind,
            Owner = Owner is null ? null : Owner._view ?? throw new InvalidOperationException("The window's owner isn't open."),
            Borderless = Borderless,
            Transparent = Transparent,
            Backdrop = Backdrop,
        }, this);
        // Where the pointer's shape goes until it is over a popup's window.
        _cursorView = _view;
        if (_representedFile is not null) _ = _view.TrySetRepresentedFile(_representedFile);
        if (_documentEdited) _ = _view.TrySetDocumentEdited(true);
        if (_thumbnailButtons.Count > 0) ShowThumbnailButtons();
        _metrics = _view.Metrics;
        _placement.Value = _view.Placement;
        _menuBarApplication.Value = MayShowMenuBar ? application : null;
        _applicationReads.Value = _applicationReads.Peek() + 1;
        if (_view.HandlerDrawsWindowButtons || MayShowMenuBar)
        {
            _chrome = new WindowChrome(this, _view.HandlerDrawsWindowButtons, DrawsTitleBar, MayShowMenuBar);
            _chrome.Attach(this);
        }
        // Before full screen, which has no title bar to make room for, but keeps the size to come back to.
        MakeRoomForTitleBar();
        if (_opensFullScreen && _opening is null) _ = _view.TrySetFullScreen(true);
        _safeArea.Value = _metrics.SafeArea;
        _scale.Value = LayoutScale;
        // The contrast first, so the theme the appearance picks is made for it.
        _contrast.Value = _view.Contrast;
        SetColorScheme(_view.ColorScheme);
        _scrollBarStyle.Value = _view.ScrollBarStyle;
        _reducesMotion.Value = _view.ReducesMotion;
        _hasEmojiPanel.Value = _view.SupportsEmojiPanel;
        SetTextScale(_view.TextScale);
        if (_isTopmost) _ = _view.TrySetTopmost(true);
        ApplyTraits();
        if (_whenOpened is { } waiting)
        {
            _whenOpened = null;
            foreach (var start in waiting) start(_dispatcher);
        }
        // A placement kept is the user's size, not to be fitted again.
        if (SizeToContent != SizeToContent.None && !_opensAtKeptSize && _content is { } content) FitToContent(content);
        _content?.InvalidateMeasure();
    }

    /// <summary>
    /// Fits the open window to its content again across <see cref="SizeToContent"/>, as it was fitted as it opened: for
    /// a window of the framework's own whose content now needs another size (a drawn panel's picker with a slider more
    /// or fewer). Nothing while it isn't open or isn't fitted to its content.
    /// </summary>
    internal void FitToContentAgain()
    {
        if (_view is not null && SizeToContent != SizeToContent.None && _content is { } content) FitToContent(content);
    }

    /// <summary>Resizes the view, as it opens, to the size <paramref name="content"/> asks for across <see cref="SizeToContent"/>.</summary>
    private void FitToContent(Element content)
    {
        var width = SizeToContent is SizeToContent.Width or SizeToContent.WidthAndHeight;
        var height = SizeToContent is SizeToContent.Height or SizeToContent.WidthAndHeight;
        var area = ContentArea.Size;
        content.Measure(new Size(width ? float.PositiveInfinity : area.Width, height ? float.PositiveInfinity : area.Height));
        var insets = new Size(_metrics.Size.Width - area.Width, _metrics.Size.Height - area.Height);
        var scale = LayoutScale;
        // Whole device pixels, rounded up, so the content gets at least what it asked for.
        float Fit(float wanted) => MathF.Ceiling(wanted * scale) / scale;
        var size = new Size(
            width ? Fit(content.DesiredSize.Width + insets.Width) : _metrics.Size.Width,
            height ? Fit(content.DesiredSize.Height + insets.Height) : _metrics.Size.Height);
        if (size != _metrics.Size) _ = _view!.TryResize(size);
    }

    /// <summary>Arranges each root (the content, the popups' elements, what the window draws of itself) again: the area they are laid out in changed.</summary>
    private void InvalidateRootsArrange()
    {
        _content?.InvalidateArrange();
        _chrome?.InvalidateMeasure();
        foreach (var popup in _popups) popup.Content.InvalidateArrange();
    }

    /// <summary>
    /// Runs <paramref name="start"/> with the window's dispatcher: now if the window is open, else when it opens,
    /// before its first frame. For what a block starts that needs the UI thread's work queue, which a window built
    /// before it opens doesn't know yet.
    /// </summary>
    internal void WhenOpened(Action<Dispatcher> start)
    {
        if (_dispatcher is { } dispatcher) start(dispatcher);
        else (_whenOpened ??= []).Add(start);
    }

    /// <summary>The platform's clipboard, while the window is open.</summary>
    public IClipboard? Clipboard { get; private set; }

    /// <summary>
    /// The platform's primary selection, while the window is open, where the platform has one
    /// (<see cref="IPlatform.PrimarySelection"/>: a Linux desktop); null elsewhere. Text boxes set it to what the user
    /// selects in them and paste it where the middle button is pressed.
    /// </summary>
    public IClipboard? PrimarySelection { get; private set; }

    /// <summary>The platform's spell checker, while the window is open; null where it has none.</summary>
    internal ISpellChecker? SpellChecker => _view is null ? null : _platform?.SpellChecker;

    /// <summary>The window's text boxes that mark misspelled words now.</summary>
    internal HashSet<TextBox> MarkedTextBoxes { get; } = new();

    /// <summary>The user taught the spell checker <paramref name="word"/>: no text box of the window marks it any longer.</summary>
    internal void ForgetMisspelled(string word)
    {
        if (MarkedTextBoxes.Count == 0) return;
        foreach (var box in MarkedTextBoxes.ToArray()) box.DropMarks(word);
    }

    /// <summary>Whether the platform shows what it knows of words looked up in the window (<see cref="LookUp"/>).</summary>
    internal bool SupportsLookUp => _view?.SupportsLookUp == true;

    /// <summary>Shows what the system knows of a word the window shows (<see cref="IPlatformView.TryLookUp"/>); false where it can't.</summary>
    internal bool LookUp(LookUpText text) => _view?.TryLookUp(text) == true;

    /// <summary>
    /// Whether the system has a panel of emoji and symbols the app can open (<see cref="ShowEmojiPanel"/>): on macOS and
    /// Windows. Tracked: false until the window opens, which is after its content is built, so a button for it follows
    /// it (<c>visible: Bind(() => window.HasEmojiPanel)</c>).
    /// </summary>
    public bool HasEmojiPanel => _hasEmojiPanel.Value;

    /// <summary>
    /// Opens the system's panel of emoji and symbols for the text box with focus, which gets what the user picks as if
    /// they typed it. Call it from a command that leaves focus in the text: a button with <c>focusOnPress: false</c>, a
    /// menu; one that first gives a box focus posts it (<see cref="Dispatcher"/>), as focus moves once the handler is
    /// done. False, opening nothing, where there is none (<see cref="HasEmojiPanel"/>) or no text is being edited in the
    /// window.
    /// </summary>
    public bool ShowEmojiPanel() => _view?.TryShowEmojiPanel() == true;

    /// <summary>Closes the window without asking (<see cref="Closing"/> isn't raised).</summary>
    public void Close() => _view?.Dispose();

    /// <summary>
    /// Asks the user for files to open, with the system's dialog attached to the window: the files chosen, or none when
    /// the user cancelled or the window closed meanwhile.
    /// </summary>
    /// <remarks>
    /// The window takes no input while the dialog is up: it loses the keyboard, and gets it back, with the element that
    /// had focus, when the dialog closes. Code after an <c>await</c> of the task runs on the UI thread. See
    /// <see cref="IPlatformView.OpenFilesAsync"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The window isn't open, or a file dialog of it is up already.</exception>
    public Task<IReadOnlyList<PickedFile>> OpenFilesAsync(OpenFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var view = _view ?? throw new InvalidOperationException("The window isn't open, so it can't show a dialog.");
        ThrowIfAlertDrawn();
        return view.OpenFilesAsync(options);
    }

    /// <summary>
    /// Asks the user where to save a file, with the system's dialog attached to the window: where to save, or null when
    /// the user cancelled or the window closed meanwhile. The dialog asks before a file already there is chosen; nothing
    /// is written until the app writes it (<see cref="SaveDestination.OpenWrite"/>).
    /// </summary>
    /// <remarks>The window takes no input while the dialog is up, as for <see cref="OpenFilesAsync"/>.</remarks>
    /// <exception cref="InvalidOperationException">The window isn't open, or a file dialog of it is up already.</exception>
    public Task<SaveDestination?> SaveFileAsync(SaveFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var view = _view ?? throw new InvalidOperationException("The window isn't open, so it can't show a dialog.");
        ThrowIfAlertDrawn();
        return view.SaveFileAsync(options);
    }

    /// <summary>
    /// Asks the user for a folder, with the system's dialog attached to the window: the folder, or null when the user
    /// cancelled or the window closed meanwhile. One folder, whatever <see cref="OpenFolderOptions.AllowMultiple"/> says:
    /// <see cref="OpenFoldersAsync"/> gives several.
    /// </summary>
    /// <remarks>The window takes no input while the dialog is up, as for <see cref="OpenFilesAsync"/>.</remarks>
    /// <exception cref="InvalidOperationException">The window isn't open, or a file dialog of it is up already.</exception>
    public Task<PickedFolder?> OpenFolderAsync(OpenFolderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var folders = OpenFoldersAsync(options with { AllowMultiple = false });
        return First(folders);

        static async Task<PickedFolder?> First(Task<IReadOnlyList<PickedFolder>> folders) => await folders is [var folder, ..] ? folder : null;
    }

    /// <summary>
    /// Asks the user for folders, with the system's dialog attached to the window: those chosen (several where
    /// <see cref="OpenFolderOptions.AllowMultiple"/> says so), or none when the user cancelled or the window closed
    /// meanwhile.
    /// </summary>
    /// <remarks>The window takes no input while the dialog is up, as for <see cref="OpenFilesAsync"/>.</remarks>
    /// <exception cref="InvalidOperationException">The window isn't open, or a file dialog of it is up already.</exception>
    public Task<IReadOnlyList<PickedFolder>> OpenFoldersAsync(OpenFolderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var view = _view ?? throw new InvalidOperationException("The window isn't open, so it can't show a dialog.");
        ThrowIfAlertDrawn();
        return view.OpenFoldersAsync(options);
    }

    /// <summary>
    /// Asks the user with the system's alert attached to the window (a sheet on macOS): which button they pressed, and
    /// whether they checked the suppression check box (<see cref="AlertOptions.SuppressionText"/>); the button is -1
    /// when the window closed meanwhile. The window takes no input while it is up.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The alert has the system's look and order of buttons: the first is the default (Return presses it), a cancel
    /// button answers Escape. For a question styled as the app, use <c>Dialog</c> or <c>Confirm</c>; for one not about
    /// any window, <see cref="Application.ShowAlertAsync"/>.
    /// </para>
    /// <para>
    /// Where the system has no message box (<see cref="IPlatform.HasAlerts"/> false, as on Linux), the window draws the
    /// alert itself, over its dimmed content as a <c>Dialog</c> is, with the same answers: its buttons laid out as the
    /// app's dialogs lay theirs out (the default last), Return and Escape as above.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">The options say nothing, or have no button or two cancel buttons.</exception>
    /// <exception cref="InvalidOperationException">
    /// The window isn't open, a dialog of it is up already, or (where the alert is drawn) it has no content to draw it over.
    /// </exception>
    public Task<AlertResult> ShowAlertAsync(AlertOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var view = _view ?? throw new InvalidOperationException("The window isn't open, so it can't show an alert.");
        ThrowIfAlertDrawn();
        if (_platform!.HasAlerts) return view.ShowAlertAsync(options);
        options.Validate();
        if (view.IsDialogUp) throw new InvalidOperationException("A dialog of the window (a file dialog, an alert or the print panel) is up already.");
        return DrawAlert(options).Result;
    }

    /// <summary>
    /// Whether a dialog of the window (a file dialog, an alert) is up: it takes no input meanwhile, and can't show
    /// another until it is answered. False while it isn't open.
    /// </summary>
    public bool IsDialogUp => (_view?.IsDialogUp ?? false) || _drawnAlert is { IsOpen: true };

    /// <summary>The alert drawn over the window while it is up (<see cref="ShowAlertAsync"/> where the system has none).</summary>
    private DrawnAlert? _drawnAlert;

    /// <summary>Draws <paramref name="options"/> over the window's content: the window's alert, or the app's shown in it.</summary>
    internal DrawnAlert DrawAlert(AlertOptions options)
    {
        var alert = DrawnAlert.Show(this, options);
        _drawnAlert = alert;
        return alert;
    }

    private void ThrowIfAlertDrawn()
    {
        if (_drawnAlert is { IsOpen: true }) throw new InvalidOperationException("An alert of the window is up already.");
    }

    /// <summary>
    /// Opens <paramref name="url"/> in the app the system has for it, a browser for a web address
    /// (<see cref="IPlatform.OpenUrl"/>), whether or not the window was opened in an <see cref="Application"/>; false when
    /// the system has nothing to open it with.
    /// </summary>
    /// <exception cref="ArgumentException">The URL is relative.</exception>
    /// <exception cref="InvalidOperationException">The window isn't open.</exception>
    public bool OpenUrl(Uri url) => (_platform ?? throw new InvalidOperationException("The window isn't open, so it has no system to open a URL with.")).OpenUrl(url);

    /// <summary>
    /// Shows the file or folder at <paramref name="path"/> selected in the system's file manager
    /// (<see cref="IPlatform.RevealFile"/>), whether or not the window was opened in an <see cref="Application"/>; false
    /// when there is nothing at the path.
    /// </summary>
    /// <exception cref="ArgumentException">The path is not a full path.</exception>
    /// <exception cref="InvalidOperationException">The window isn't open.</exception>
    public bool RevealFile(string path) => (_platform ?? throw new InvalidOperationException("The window isn't open, so it has no system to show a file with.")).RevealFile(path);

    /// <summary>
    /// Opens the file at <paramref name="path"/> with the system's app for it (<see cref="IPlatform.OpenFile"/>); false
    /// when there is nothing at the path or nothing to open it with.
    /// </summary>
    /// <exception cref="ArgumentException">The path is not a full path.</exception>
    /// <exception cref="InvalidOperationException">The window isn't open.</exception>
    public bool OpenFile(string path) => (_platform ?? throw new InvalidOperationException("The window isn't open, so it has no system to open a file with.")).OpenFile(path);

    /// <summary>
    /// Moves the file or folder at <paramref name="path"/> to the trash (<see cref="IPlatform.MoveToTrashAsync"/>): where
    /// it is there now, once moved.
    /// </summary>
    /// <exception cref="ArgumentException">The path is not a full path.</exception>
    /// <exception cref="InvalidOperationException">The window isn't open.</exception>
    public Task<string?> MoveToTrashAsync(string path) =>
        (_platform ?? throw new InvalidOperationException("The window isn't open, so it has no trash to move a file to.")).MoveToTrashAsync(path);

    /// <summary>Whether the system has ways of sharing for <see cref="ShareAsync"/>; false while the window isn't open.</summary>
    public bool SupportsSharing => _view?.SupportsSharing ?? false;

    /// <summary>
    /// Offers <paramref name="content"/> to the system's ways of sharing (Mail, Messages, AirDrop on macOS), in its menu
    /// below <paramref name="anchor"/> (the button pressed): the service the user chose, by its name, or null when the
    /// menu was dismissed, the window closed meanwhile or there is no sharing (<see cref="IPlatformView.ShareAsync"/>).
    /// Call it in answer to the user.
    /// </summary>
    /// <exception cref="ArgumentException">The content is empty, or names a file that doesn't exist.</exception>
    /// <exception cref="InvalidOperationException">The window isn't open, the anchor isn't in it, or a share menu is up already.</exception>
    public Task<string?> ShareAsync(ShareContent content, Element anchor)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(anchor);
        var view = _view ?? throw new InvalidOperationException("The window isn't open, so it can't share.");
        if (anchor.Window != this) throw new InvalidOperationException("The anchor isn't in this window.");
        return view.ShareAsync(content, anchor.VisibleInWindow(anchor.BoundsInWindow));
    }

    /// <summary>The platform the window is open on; null while it isn't.</summary>
    internal IPlatform? Platform => _platform;

    /// <summary>
    /// Asks for a frame: the next one, or while one is being produced, another after it (call it from
    /// <see cref="Rendering"/> to keep an animation going). Invalidating an element asks for what it needs on its own.
    /// Requests coalesce.
    /// </summary>
    /// <summary>
    /// Whether the window asked its view for a frame it hasn't produced yet: something changed and isn't shown, or an
    /// animation runs. A frame asked for at a time (<see cref="RequestFrameAt"/>) doesn't count.
    /// </summary>
    internal bool IsFrameRequested => _frameRequested || _nextFrameRequested || (HasSurfaces && AreViewsBehind);

    /// <summary>
    /// Whether something in the window animates for as long as it runs (<see cref="Element.IsAnimating"/>, or a
    /// <see cref="Rendering"/> handler): it asks for every frame. An animation moving to a target isn't such a thing:
    /// it asks for frames until it arrives, so waiting for the window to settle waits for it.
    /// </summary>
    internal bool IsAnimating => _everyFrameCount > 0 || !_rendering.IsEmpty;

    /// <summary>Runs <paramref name="handler"/> at the start of every frame, with the <see cref="Rendering"/> handlers, until removed: for an <see cref="Animation{T}"/> while it moves.</summary>
    internal void AddTransition(Action<FrameTiming> handler) => _transitions.Add(handler);

    /// <summary>
    /// Whether an animation is moving to a target (a switch's knob, a fade, an <see cref="Animation{T}"/>): the window
    /// asks for frames until it arrives, whatever else animates. A test that runs the clock itself moves it on while
    /// this holds, as time passes for a user who waits.
    /// </summary>
    public bool IsTransitioning => !_transitions.IsEmpty;

    internal void RemoveTransition(Action<FrameTiming> handler) => _transitions.Remove(handler);

    /// <summary>
    /// Whether the window shows everything it was told: it asks for no frame, or asks only because something animates
    /// for as long as it runs (a spinner, a <see cref="Rendering"/> handler) while nothing moves to a target. What
    /// waits for a window to be still (automation's <c>settle</c>, a test session's steps) waits for this.
    /// </summary>
    public bool IsSettled => !IsFrameRequested || (IsAnimating && !IsTransitioning);

    public void RequestFrame() => Ask("RequestFrame was called");

    /// <summary>Asks for a frame as <see cref="RequestFrame"/> does, keeping why for <see cref="DescribeFrameRequests"/>.</summary>
    private void Ask(string reason)
    {
        _askedBecause = reason;
        // Named again by OnElementInvalidated when an element is the reason.
        _invalidatedBy = null;
        // A change asked for, not just the next frame of an animation: lay the window out again, on whichever view
        // draws next (see Window.Surfaces). Asked from Rendering, it is for the next refresh.
        if (_phase != FramePhase.Rendering) _askedSincePrepared = true;
        if (_phase != FramePhase.None)
        {
            _nextFrameRequested = true;
            return;
        }
        if (_frameRequested || _view is null) return;
        _frameRequested = true;
        RequestViewFrames();
    }

    /// <summary>
    /// An element must be laid out or drawn again: in the frame being produced if it hasn't got that far (an element
    /// changed from <see cref="Rendering"/>, or by layout), else in the next one.
    /// </summary>
    internal void OnElementInvalidated(Element element)
    {
        switch (_phase)
        {
            case FramePhase.Rendering:
            case FramePhase.Layout:
                return;
            default:
                Ask(ElementInvalidated);
                _invalidatedBy = element;
                return;
        }
    }

    /// <summary>
    /// Asks for a frame at the first display refresh at or after <paramref name="time"/>, on the clock of
    /// <see cref="FrameTiming.TargetTime"/>: for what changes at a known time (a caret blinking) without a frame every
    /// refresh meanwhile. Only the earliest time is kept, and the frame it brings uses it up: ask again from
    /// <see cref="Rendering"/> while it is still needed.
    /// </summary>
    public void RequestFrameAt(TimeSpan time) => _view?.RequestFrameAt(time);

    /// <summary>Whether the user may close the window (the close button, a shortcut); raises <see cref="Closing"/>.</summary>
    protected virtual bool OnCloseRequested()
    {
        if (Closing is not { } closing) return true;
        var request = new CloseRequest();
        closing(request);
        return !request.Cancel;
    }

    // ---- Platform view events ------------------------------------------------------------------------------

    void IViewHandler.OnMetricsChanged(in ViewMetrics metrics)
    {
        if (metrics.Size != _metrics.Size || metrics.Scale != _metrics.Scale) _main.FullDamage = true;
        var rescaled = metrics.Scale != _metrics.Scale;
        _metrics = metrics;
        Reactive.Reactive.Batch(this, static window =>
        {
            window._safeArea.Value = window._metrics.SafeArea;
            window._scale.Value = window.LayoutScale;
        });
        // In whole device pixels at the new scale; in the title bar's strip, or not, as the strip comes and goes (full screen).
        UpdateMenuBarBand();
        // The platform requests a frame itself; the content gets a new size to measure in, or new insets. Elements
        // are measured in whole device pixels and placed on them, so a new scale measures and places all of them again.
        if (rescaled)
        {
            _content?.InvalidateLayoutTree();
            _chrome?.InvalidateLayoutTree();
            foreach (var popup in _popups) popup.Content.InvalidateLayoutTree();
        }
        else
        {
            InvalidateRootsArrange();
        }
    }

    void IViewHandler.OnVisibilityChanged(bool visible)
    {
        if (IsShown == visible) return;
        IsShown = visible;
        if (!visible)
        {
            // What waits for the next frame is done now: none comes until the view shows again.
            FlushAccessibilityLayout();
            _main.ForgetDrawnThatLeft();
            // A finger's scroll coasting stops where it is: no frames move it on while hidden.
            StopFling(_frameTime);
        }
        ShownChanged?.Invoke(visible);
    }

    bool IViewHandler.OnCloseRequested() => OnCloseRequested();

    void IViewHandler.OnClosed()
    {
        _view = null;
        _platform = null;
        _phase = FramePhase.None;
        if (_overlay is { } overlay)
        {
            _overlay = null;
            overlay.EndPicking(null);
        }
        // The popups close first, told it was the window (their elements are their makers' to dispose), before the
        // input is forgotten: what they let go of as they leave (hover, captures) is then forgotten with the rest.
        while (_popups.Count > 0) ClosePopup(_popups[^1], PopupCloseReason.WindowClosed);
        CloseKeptSurfaces();
        ReleaseToolTips();
        ResetInput();
        if (_chrome is { } chrome)
        {
            _chrome = null;
            chrome.Detach();
            chrome.Dispose();
        }
        var content = _content;
        Content = null;
        content?.Dispose();
        // The elements the last frame drew are kept to compare with the next one, which never comes.
        _main.Clear();
        ClearAnimated();
        _menuBarApplication.Value = null;
        _application?.OnWindowClosed(this);
        _application = null;
        Closed?.Invoke();
        // Told last: what the content's block made is gone by then, rather than built again without an app in elements already disposed.
        _applicationReads.Value = _applicationReads.Peek() + 1;
    }

    // ---- Frames ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Changes whenever what a tool showing the window's elements lists changes (see <see cref="IAppWatcher"/>): an
    /// element joins or leaves, a label's text or an element's accessibility label changes (a list's recycled row
    /// showing another item), an element is shown, hidden, enabled or disabled. What changes with layout or animation
    /// (bounds, truncation, scrolling) doesn't count.
    /// </summary>
    internal int ListingVersion;

    /// <summary>
    /// Whether app code the frame ran (a handler, a layout's event) closed the window: the frame stops there, as the
    /// platform drops a frame of a view that closed while producing it, and going on would lay out, hover over and
    /// draw content the window was given after it closed, which, kept as what the frame drew, no frame would let go of.
    /// </summary>
    private bool IsClosedDuringFrame => _view is null;

    Rect? IViewHandler.OnFrame(Scene target, in FrameTiming timing)
    {
        // Timed only while a tool listens: otherwise nothing here costs a thing.
        var watcher = Application?.Watcher;
        var start = watcher is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        // Renderers are done with every scene but the last one produced (see IViewHandler.OnFrame): what elements
        // released while producing it is free now.
        _main.Recycler.NextFrame();
        _viewBehind = false;
        try
        {
            // With popups on surfaces, a surface's frame may have laid the window out for this refresh already.
            var layoutStart = 0L;
            if ((!HasSurfaces || ShouldPrepare(null, timing)) && !Prepare(timing, null, watcher is not null, out layoutStart)) return null;
            _phase = FramePhase.Composition;
            _hasDrawn = true;
            if (watcher is null) return Compose(target);
            var composeStart = System.Diagnostics.Stopwatch.GetTimestamp();
            if (layoutStart == 0) layoutStart = composeStart;
            var damage = Compose(target);
            watcher.OnFrame(this, new FrameReport(_main.Count, timing.TargetTime, start, layoutStart, composeStart, System.Diagnostics.Stopwatch.GetTimestamp(), damage, ListingVersion));
            return damage;
        }
        finally
        {
            EndFrame();
        }
    }

    /// <summary>
    /// Moves the window on to <paramref name="timing"/> and lays it out, for a frame of the window's view or of
    /// <paramref name="producer"/>'s, a surface's (see <see cref="Window"/>): runs its animations and
    /// <see cref="Rendering"/> handlers, lays it out, hovers again and places its surfaces. The window's other views
    /// are asked to draw it.
    /// </summary>
    /// <param name="timed">Whether to say when layout started (<paramref name="layoutStart"/>), for a tool timing frames.</param>
    /// <returns>False when app code it ran closed the window: the frame stops there.</returns>
    private bool Prepare(in FrameTiming timing, PopupSurface? producer, bool timed, out long layoutStart)
    {
        layoutStart = 0;
        _frameTime = timing.TargetTime;
        _preparedAt = timing.TargetTime;
        _askedSincePrepared = false;
        _frameRequested = false;
        _nextFrameRequested = false;
        _askedBecause = null;
        _invalidatedBy = null;
        _layoutUnsettled = false;
        if (_animatedCount > 0)
        {
            _phase = FramePhase.Rendering;
            Reactive.Reactive.Batch((this, timing), static state => state.Item1.RunAnimations(state.timing));
            if (IsClosedDuringFrame) return false;
        }
        if (!_transitions.IsEmpty)
        {
            _phase = FramePhase.Rendering;
            Reactive.Reactive.Batch((this, timing),
                static state => state.Item1._transitions.Raise(state.timing, static (handler, timing) => handler(timing)));
            if (IsClosedDuringFrame) return false;
        }
        if (!_rendering.IsEmpty)
        {
            _phase = FramePhase.Rendering;
            Reactive.Reactive.Batch((this, timing),
                static state => state.Item1._rendering.Raise(state.timing, static (handler, timing) => handler(timing)));
            if (IsClosedDuringFrame) return false;
        }
        _phase = FramePhase.Layout;
        if (timed) layoutStart = System.Diagnostics.Stopwatch.GetTimestamp();
        UpdateLayout();
        ShowAskedFor();
        if (IsClosedDuringFrame) return false;
        // What needs the new layout may scroll (to show a caret), which lays out again; it sees that layout too.
        for (var pass = 0; !_layoutUpdated.IsEmpty && pass < MaxLayoutPasses; pass++)
        {
            Reactive.Reactive.Batch(this, static window => window._layoutUpdated.Raise(0, static (handler, _) => handler()));
            ShowAskedFor();
            if (IsClosedDuringFrame) return false;
            if (!IsLayoutDirty) break;
            UpdateLayout();
            if (IsClosedDuringFrame) return false;
        }
        if (_elementsMoved)
        {
            // Layout or scrolling moved elements under pointers that stayed still: they hover over what is there
            // now. What that changes may lay out again.
            _elementsMoved = false;
            Reactive.Reactive.Batch(this, static window => window.HoverAgain());
            if (IsClosedDuringFrame) return false;
            UpdateLayout();
            if (IsClosedDuringFrame) return false;
        }
        if (_hoverChanges.Count > 0)
        {
            // Hover that changed with the tree (what was under the pointer left it), or just now: handlers are told
            // with the frame laid out, and what they change is laid out too.
            Reactive.Reactive.Batch(this, static window => window.RaiseHoverChanges());
            if (IsClosedDuringFrame) return false;
            UpdateLayout();
            if (IsClosedDuringFrame) return false;
        }
        FlushAccessibilityLayout();
        if (HasSurfaces)
        {
            // Laid out: the surfaces go over their popups, and draw them as laid out, as the window's view does.
            _phase = FramePhase.Composition;
            PlaceSurfaces();
            if (IsClosedDuringFrame) return false;
            RequestOtherViewFrames(producer);
        }
        return true;
    }

    /// <summary>A frame of any of the window's views is done: one asked for meanwhile is asked of all of them.</summary>
    private void EndFrame()
    {
        _phase = FramePhase.None;
        if (_nextFrameRequested && _view is not null)
        {
            _frameRequested = true;
            RequestViewFrames();
        }
    }

    /// <summary>
    /// The area the content is laid out in: the view inside its safe area (unless <see cref="ExtendsIntoSafeArea"/>),
    /// above an on-screen keyboard, and below the app's menu bar where the window shows it in a row of its own (on
    /// Windows, in a window whose title bar isn't overlaid).
    /// </summary>
    public Rect ContentArea
    {
        get
        {
            var safe = _extendsIntoSafeArea ? Thickness.Zero : _metrics.SafeArea;
            var keyboard = _metrics.Keyboard;
            // Under the menu bar's row, which is under the title bar's strip, extending into the safe area or not.
            // The title bar the window draws itself is never extended into.
            var top = _menuBarBand > 0 || DrawsTitleBar ? _metrics.SafeArea.Top + _menuBarBand : 0;
            var insets = new Thickness(
                MathF.Max(safe.Left, keyboard.Left), MathF.Max(MathF.Max(safe.Top, keyboard.Top), top),
                MathF.Max(safe.Right, keyboard.Right), MathF.Max(safe.Bottom, keyboard.Bottom));
            return new Rect(0, 0, _metrics.Size.Width, _metrics.Size.Height).Deflate(insets);
        }
    }

    /// <summary>From <see cref="Element.BringIntoView"/>: shows <paramref name="element"/> once the window is laid out.</summary>
    internal void BringIntoView(Element element)
    {
        _bringIntoView.SetTarget(element);
        Ask("an element asked to be brought into view");
    }

    /// <summary>Scrolls to show the element last asked for, if it is still here and shown, and lays out what that moved.</summary>
    private void ShowAskedFor()
    {
        if (!_bringIntoView.TryGetTarget(out var element) || element is null) return;
        _bringIntoView.SetTarget(null);
        if (element.Window != this || !IsShownInTree(element)) return;
        ShowInScrollers(element);
        UpdateLayout();
    }

    private void UpdateLayout()
    {
        if (_content is null && _popups.Count == 0 && _chrome is null) return;
        var area = ContentArea;
        for (var pass = 0; pass < MaxLayoutPasses; pass++)
        {
            if (_content is { } content)
            {
                content.Measure(area.Size);
                content.Arrange(area);
            }
            // The popups go where the content's layout put their anchors.
            if (_popups.Count > 0) LayOutPopups(area);
            // What the window draws of itself across the title bar's strip, whatever the content's area is, and the
            // menu bar's row under it where it has one.
            if (_chrome is { } chrome)
            {
                var strip = new Rect(0, 0, _metrics.Size.Width, _metrics.SafeArea.Top);
                var band = _menuBarBand > 0 ? new Rect(0, strip.Bottom, _metrics.Size.Width, _menuBarBand) : default;
                chrome.Place(strip, band);
                var size = new Size(_metrics.Size.Width, MathF.Max(strip.Bottom, band.Bottom));
                chrome.Measure(size);
                chrome.Arrange(new Rect(Point.Zero, size));
            }
            if (!IsLayoutDirty) return;
        }
        // Layout keeps invalidating itself: show it as it is, and carry on in the next frame.
        _nextFrameRequested = true;
        _askedSincePrepared = true;
        _layoutUnsettled = true;
    }

    /// <summary>Moves on the animated elements the last frame drew that still animate here; they ask again as they are drawn.</summary>
    private void RunAnimations(in FrameTiming timing)
    {
        var count = _animatedCount;
        _animatedCount = 0;
        _everyFrameCount = 0;
        for (var i = 0; i < count; i++)
        {
            var element = _animated[i];
            _animated[i] = null!;
            if (element.Window == this && (element.IsAnimating || element.MovesAtTimes)) element.RunAnimationFrame(timing);
        }
    }

    private Rect? Compose(Scene target)
    {
        // A see-through window is drawn on nothing: what is behind it shows where the content leaves it.
        var background = IsSeeThrough ? Color.Transparent : _theme.Peek().Background;
        _main.Begin(++_frameNumber, _metrics.Scale, background);
        var view = new Rect(0, 0, _metrics.Size.Width, _metrics.Size.Height);
        if (_content is { } content) _ = _main.Compose(content, 0, 0, view, 1);
        // The popups over it, the last opened on top; those in windows of their own are drawn there.
        for (var i = 0; i < _popups.Count; i++)
        {
            if (_popups[i].Surface is null) _ = _main.Compose(_popups[i].Content, 0, 0, view, 1);
        }
        // What the window draws of itself over everything, as the system's buttons are.
        if (_chrome is { } chrome) _ = _main.Compose(chrome, 0, 0, view, 1);
        _main.LeaveUndrawn();
        _main.SettleWebViews(_view);
        if (_overlay is { } overlay) ComposeOverlay(overlay, view);
        return _main.Finish(target, background);
    }

    /// <summary>
    /// An element that animates was drawn, on any of the window's surfaces: it is moved on at the start of the next
    /// frame, which is asked for; for one that moves at times it knows, at its next time.
    /// </summary>
    internal void OnAnimatedDrawn(Element element)
    {
        // Nothing moves on a page being printed, whose window has no view.
        if (_view is null) return;
        if (_animatedCount == _animated.Length) Array.Resize(ref _animated, _animated.Length * 2);
        _animated[_animatedCount++] = element;
        if (element.IsAnimating)
        {
            _everyFrameCount++;
            _nextFrameRequested = true;
        }
        else if (element.NextMoveAt(_frameTime) is { } time)
        {
            RequestFrameAt(time);
        }
    }

    private void ClearAnimated()
    {
        Array.Clear(_animated, 0, _animatedCount);
        _animatedCount = 0;
        _everyFrameCount = 0;
    }

    // ---- Tree changes ----------------------------------------------------------------------------------------

    /// <summary><paramref name="element"/> and its subtree are leaving the tree.</summary>
    internal void OnDetaching(Element element)
    {
        // The popups shown beside what leaves go first, while their anchors are still in the tree.
        if (_popups.Count > 0)
        {
            ClosePopupsAnchoredIn(element, PopupCloseReason.AnchorGone);
            ForgetFocusBeforeWithin(element);
        }
        ListingVersion++;
        ReleaseInput(element);
        RetireAccessibility(element);
        ForgetComposition(element);
        if (HoldsModalState) ForgetModalsWithin(element);
        if (!IsShown) _main.ForgetDrawnThatLeft();
        if (_surfaces.Count > 0) ForgetDrawnThatLeftOnHiddenSurfaces();
        if (_animatedCount > 0) ForgetAnimatedThatLeft();
        // The element named as asking for the next frame is let go of if it leaves: a hidden window has no frames to
        // clear it, and would keep it alive meanwhile.
        if (_invalidatedBy is not null && IsWithin(_invalidatedBy, element)) _invalidatedBy = null;
    }

    /// <summary>
    /// Drops the elements that left the tree from the animated ones the last frame drew: the next frame would skip
    /// them, but a window that shows no frames would keep them alive meanwhile.
    /// </summary>
    private void ForgetAnimatedThatLeft()
    {
        var kept = 0;
        _everyFrameCount = 0;
        for (var i = 0; i < _animatedCount; i++)
        {
            // Drawn in the last frame of whichever surface drew it, unless it left (its composition forgotten).
            if (_animated[i].Composition.Frame == 0) continue;
            if (_animated[i].IsAnimating) _everyFrameCount++;
            _animated[kept++] = _animated[i];
        }
        Array.Clear(_animated, kept, _animatedCount - kept);
        _animatedCount = kept;
    }

    /// <summary>
    /// What <paramref name="element"/>'s subtree drew in the last frame is repainted in the next, and the subtree is
    /// forgotten: wherever it is drawn next (here, elsewhere in the drawing order, or in another window), it is new
    /// there.
    /// </summary>
    private void ForgetComposition(Element element)
    {
        // Repainted on the surface that drew it.
        if (element.Composition.Frame != 0 && !_main.TakeDetached(element.Composition)) TakeDetachedOnSurfaces(element.Composition);
        element.Composition = default;
        foreach (var child in element.Children) ForgetComposition(child);
    }

    /// <summary>A root of the window's was disposed: the content leaves the window, a popup's element closes its popup.</summary>
    internal void OnContentDisposed(Element element)
    {
        if (element == _content) Content = null;
        else OnPopupContentDisposed(element);
    }

    /// <summary><paramref name="element"/> was enabled or disabled.</summary>
    internal void OnEnabledChanged(Element element)
    {
        if (!element.IsEnabled)
        {
            OnDisabled(element);
            // A tooltip stays: a disabled element shows one too (which may say why it is).
            if (_popups.Count > 0) ClosePopupsAnchoredIn(element, PopupCloseReason.AnchorGone, keepPassingThrough: true);
        }
        NotifyAccessibilityStatesWithin(element);
        // A disabled element's pointer shape doesn't count.
        UpdateCursor();
    }
}

/// <summary>A request to close a window: set <see cref="Cancel"/> to keep it open.</summary>
public sealed class CloseRequest
{
    public bool Cancel { get; set; }
}
