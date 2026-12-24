using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// A window: an <c>NSWindow</c> whose content view (a <c>CisView</c>) hosts the layer the frames are drawn into.
/// </summary>
/// <remarks>
/// <para>
/// Frames are paced by the view's <c>CADisplayLink</c>, which follows the window to whichever display it is on and
/// fires on the main run loop in the common modes, so frames keep coming during live resize and menu tracking. The
/// link is paused while no frame is requested or the window is hidden, so an idle window costs nothing.
/// </para>
/// <para>
/// On a tick the handler fills a scene, which the view's <see cref="RenderLoop"/> renders on its thread. The UI thread
/// only waits for the render thread while the window changes size: then every frame is synchronous (the layer
/// presents with the window's Core Animation transaction), so the content always matches the window's new size, with
/// no stretched or blank frames.
/// </para>
/// <para>
/// The view's layer is <em>hosted</em> (set by the backend, not created by AppKit), so it can be a
/// <c>CAMetalLayer</c> when Metal is available and a plain layer showing CPU-rendered images otherwise.
/// </para>
/// </remarks>
internal sealed partial class MacView : IPlatformView
{
    private readonly MacPlatform _platform;
    private readonly IViewHandler _handler;
    private readonly nint _window;
    private readonly nint _view;
    private readonly nint _layer;
    private readonly bool _metalLayer;
    private readonly RenderLoop _loop;
    private readonly PointerTracker _pointer;
    private readonly Action _requestAfterSkip;
    private nint _displayLink;
    private nint _trackingArea;

    private ViewMetrics _metrics;
    // Whether the window's title bar is overlaid, whether presses anywhere may move the window (no title bar), and
    // whether the primary button last went down where it moves the window.
    private readonly bool _overlaidTitleBar;
    private readonly bool _movesFromAnywhere;
    // What kind of window it is, whether it has the system's frame, and what shows through it (ViewOptions).
    private readonly WindowKind _kind;
    private readonly bool _borderless;
    private readonly bool _ignoresPointer;
    private readonly bool _transparent;
    private readonly WindowBackdrop _backdrop;
    // The NSVisualEffectView under the view, with a backdrop.
    private readonly nint _effectView;
    // The view that owns this one, and those this one owns (ViewOptions.Owner); the owned ones the owner hid with it.
    private readonly MacView? _owner;
    private readonly List<MacView> _owned = new();
    private bool _hiddenWithOwner;
    private bool _pressMovesWindow;
    private ColorScheme _colorScheme;
    private ColorScheme? _appearance;
    private bool _ready;
    private bool _closed;
    private bool _frameRequested;
    private bool _visible = true;
    private bool _occluded;
    // Whether the handler was told the view has the keyboard (see UpdateFocus).
    private bool _focused;
    private bool _reportedVisible = true;
    private bool _liveResize;
    private bool _presentsWithTransaction;
    private bool _producing;
    private bool _resizedWhileProducing;
    private long _produced;
    private TimeSpan _refreshInterval = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60);

    public MacView(MacPlatform platform, ViewOptions options, IViewHandler handler, bool useMetal)
    {
        _platform = platform;
        _handler = handler;
        _pointer = new PointerTracker(handler);
        _requestAfterSkip = () =>
        {
            if (!_closed) RequestFrame();
        };

        using var pool = AutoreleasePool.Push();
        _abilities = options.Abilities;
        _kind = options.Kind;
        // A popup window has no frame of the system's, whatever was asked.
        _borderless = options.Borderless || _kind == WindowKind.Popup;
        _transparent = options.Transparent;
        _backdrop = options.Backdrop;
        if (options.Owner is { } owner)
        {
            if (owner is not MacView ownerView || ownerView._platform != platform) throw new ArgumentException("A view's owner is a view of the same platform.", nameof(options));
            ObjectDisposedException.ThrowIf(ownerView._closed, ownerView);
            _owner = ownerView;
        }
        else if (_kind == WindowKind.Popup)
        {
            throw new ArgumentException("A popup window is shown over its owner: give one.", nameof(options));
        }
        // A popup window isn't resized or closed by the user: nothing of what the user may do is in its mask.
        var style = _kind == WindowKind.Popup ? NS.WindowStyleBorderless : (_borderless ? NS.WindowStyleBorderless : NS.WindowStyleTitled) | StyleFor(_abilities);
        // An overlaid title bar, or none: the content view takes the whole window, the title bar draws nothing but its
        // buttons, if those.
        if (!_borderless && options.TitleBar != TitleBarStyle.Standard) style |= NS.WindowStyleFullSizeContentView;
        if (_kind == WindowKind.Utility) style |= NS.WindowStyleUtility;
        // A press on a popup window doesn't bring the app forward either.
        if (_kind is WindowKind.NonActivating or WindowKind.Popup) style |= NS.WindowStyleNonactivatingPanel;
        CheckMinSize(options.MinSize, nameof(options));
        CheckMaxSize(options.MaxSize, nameof(options));
        _minSize = options.MinSize;
        _maxSize = options.MaxSize;
        var size = KeepToLimits(options.Placement?.Bounds.Size ?? options.Size);
        // Subclasses that take the keyboard as the view says: a borderless NSWindow otherwise never does.
        var windowClass = _kind == WindowKind.Standard ? CocoaClasses.Window : CocoaClasses.Panel;
        _window = Msg.Send(Msg.Send(windowClass.Handle, Sel.Get("alloc")),
            Sel.Get("initWithContentRect:styleMask:backing:defer:"),
            new CGRect(0, 0, Math.Max(1, size.Width), Math.Max(1, size.Height)), style, NS.BackingStoreBuffered, false);
        windowClass.SetPeer(_window, this);
        // The view owns the window: it is released after closing, once AppKit is done with it.
        Msg.SendVoid(_window, Sel.Get("setReleasedWhenClosed:"), false);
        // Not restored by AppKit: the app makes its own windows when it starts. Left restorable, AppKit saves their
        // state, and after the app quits abnormally (a crash, a kill) its next launch stops on a modal alert asking
        // whether to reopen windows it can't reopen, before the app is told it launched.
        Msg.SendVoid(_window, Sel.Get("setRestorable:"), false);
        Msg.SendVoid(_window, Sel.Get("setTitle:"), NSString.Create(options.Title));
        Msg.SendVoid(_window, Sel.Get("setContentMinSize:"), new CGSize(_minSize.Width, _minSize.Height));
        SetContentMaxSize();
        if (!_borderless && options.TitleBar != TitleBarStyle.Standard)
        {
            _overlaidTitleBar = options.TitleBar == TitleBarStyle.Overlay;
            // The title still names the window (the Window menu, Mission Control); it just isn't drawn.
            Msg.SendVoid(_window, Sel.Get("setTitlebarAppearsTransparent:"), true);
            Msg.SendVoid(_window, Sel.Get("setTitleVisibility:"), NS.WindowTitleHidden);
            if (options.TitleBar == TitleBarStyle.None)
            {
                ShowWindowButtons(false);
            }
        }
        // A popup window goes where the app puts it: no press moves it.
        _movesFromAnywhere = (_borderless || options.TitleBar == TitleBarStyle.None) && _kind != WindowKind.Popup;
        // Without a frame there is no shadow of the system's either: the window is the view's rectangle.
        if (_borderless) Msg.SendVoid(_window, Sel.Get("setHasShadow:"), false);
        if (_kind == WindowKind.Popup)
        {
            // Just above its owner, at its level (a child window is kept above its parent): not floating over the
            // app's other windows, nor over other apps'.
            Msg.SendVoid(_window, Sel.Get("setLevel:"), Msg.Send(_owner!._window, Sel.Get("level")));
            // It never takes the keyboard (canBecomeKeyWindow answers no): a press on it leaves the owner key.
            Msg.SendVoid(_window, Sel.Get("setBecomesKeyOnlyIfNeeded:"), true);
            Msg.SendVoid(_window, Sel.Get("setHidesOnDeactivate:"), false);
            // In no window list, switching or Mission Control, and shown with its owner in full screen.
            Msg.SendVoid(_window, Sel.Get("setCollectionBehavior:"),
                NS.WindowCollectionTransient | NS.WindowCollectionIgnoresCycle | NS.WindowCollectionFullScreenAuxiliary);
            Msg.SendVoid(_window, Sel.Get("setExcludedFromWindowsMenu:"), true);
            // There at once, as a menu is: no fading in or out.
            Msg.SendVoid(_window, Sel.Get("setAnimationBehavior:"), NS.WindowAnimationBehaviorNone);
        }
        else if (_kind != WindowKind.Standard)
        {
            Msg.SendVoid(_window, Sel.Get("setFloatingPanel:"), true);
            Msg.SendVoid(_window, Sel.Get("setBecomesKeyOnlyIfNeeded:"), false);
            // A utility panel goes with the app into the background; one over other apps stays, on every desktop and in
            // front of an app in full screen.
            Msg.SendVoid(_window, Sel.Get("setHidesOnDeactivate:"), _kind == WindowKind.Utility);
            if (_kind == WindowKind.NonActivating)
            {
                _onAllDesktops = true;
                var behavior = Msg.Send(_window, Sel.Get("collectionBehavior"));
                Msg.SendVoid(_window, Sel.Get("setCollectionBehavior:"),
                    behavior | NS.WindowCollectionCanJoinAllSpaces | NS.WindowCollectionFullScreenAuxiliary);
            }
        }
        // Said either way: left to AppKit, the pointer passes through only where a see-through window's pixels are clear.
        _ignoresPointer = options.IgnoresPointer;
        Msg.SendVoid(_window, Sel.Get("setIgnoresMouseEvents:"), _ignoresPointer);
        if (IsSeeThrough)
        {
            Msg.SendVoid(_window, Sel.Get("setOpaque:"), false);
            Msg.SendVoid(_window, Sel.Get("setBackgroundColor:"), Msg.Send(ObjCRuntime.GetClass("NSColor"), Sel.Get("clearColor")));
        }
        // Before the window is shown, so its title bar never shows in another appearance first.
        SetAppearance(options.Appearance);

        _view = CocoaClasses.View.CreateInstance(this);
        _metalLayer = useMetal;
        _layer = CreateLayer(useMetal);
        // Setting the layer before wantsLayer makes the view layer-hosting: AppKit sizes the layer but leaves its
        // contents to us.
        if (IsSeeThrough) Msg.SendVoid(_layer, Sel.Get("setOpaque:"), false);
        Msg.SendVoid(_view, Sel.Get("setLayer:"), _layer);
        Msg.SendVoid(_view, Sel.Get("setWantsLayer:"), true);
        if (_backdrop != WindowBackdrop.None)
        {
            // The material behind the view, the view over it filling it: what the view leaves transparent shows it.
            var bounds = new CGRect(0, 0, Math.Max(1, size.Width), Math.Max(1, size.Height));
            _effectView = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSVisualEffectView"), Sel.Get("alloc")), Sel.Get("initWithFrame:"), bounds);
            Msg.SendVoid(_effectView, Sel.Get("setMaterial:"), MaterialOf(_backdrop));
            Msg.SendVoid(_effectView, Sel.Get("setBlendingMode:"), NS.VisualEffectBlendingBehindWindow);
            // A panel is often in front while the app isn't active: it keeps its look then.
            Msg.SendVoid(_effectView, Sel.Get("setState:"), _kind == WindowKind.Standard ? NS.VisualEffectStateFollowsWindowActiveState : NS.VisualEffectStateActive);
            Msg.SendVoid(_view, Sel.Get("setFrame:"), bounds);
            Msg.SendVoid(_view, Sel.Get("setAutoresizingMask:"), NS.ViewSizesWithSuperview);
            Msg.SendVoid(_effectView, Sel.Get("addSubview:"), _view);
            Msg.SendVoid(_window, Sel.Get("setContentView:"), _effectView);
        }
        else
        {
            Msg.SendVoid(_window, Sel.Get("setContentView:"), _view);
        }
        Msg.SendVoid(_window, Sel.Get("setDelegate:"), _view);
        // Keys go to the first responder, which is the window itself until something takes it.
        Msg.SendBool(_window, Sel.Get("makeFirstResponder:"), _view);
        RegisterDraggedTypes();

        _hidden = options.Hidden;
        _visible = platform.ScreensShown && !_hidden;
        _metrics = ReadMetrics();
        _colorScheme = platform.ColorScheme;
        SetContentsScale(_metrics.Scale);
        _loop = new RenderLoop(CreateSurface, OnSkipped, MacPlatform.ReportFailure, $"Cis render: {options.Title}");

        // Where the app kept it, if that is on a screen still; otherwise centered, as AppKit places a new window.
        _placed = options.Placement is { } placement && TryPlace(new Rect(placement.Bounds.Position, size));
        if (!_placed) Msg.SendVoid(_window, Sel.Get("center"));
        _restoreBounds = ContentBounds();
        UpdateFullScreenBehavior();
        UpdateZoomButton();
        // Tabs only within the app's group: a window of none is never merged with another, whatever the user's setting;
        // nor is a panel or a window without a frame.
        if (options.TabGroup is { } group && _kind == WindowKind.Standard && !_borderless)
        {
            _tabGroup = group;
            Msg.SendVoid(_window, Sel.Get("setTabbingIdentifier:"), NSString.Create(group));
            Msg.SendVoid(_window, Sel.Get("setTabbingMode:"), options.OpensAsTab ? NS.WindowTabbingModePreferred : NS.WindowTabbingModeAutomatic);
        }
        else
        {
            Msg.SendVoid(_window, Sel.Get("setTabbingMode:"), NS.WindowTabbingModeDisallowed);
        }
        // Zoomed before it shows, so it never shows at its bounds first; the bounds are where it goes back to.
        if (options.Placement is { IsMaximized: true, IsFullScreen: false }) Msg.SendVoid(_window, Sel.Get("zoom:"), 0);
        if (_owner is { } owning) owning._owned.Add(this);
        if (!_hidden) OrderIn(activate: _kind != WindowKind.Popup);
        _displayLink = ObjCRuntime.objc_retain(Msg.Send(_view, Sel.Get("displayLinkWithTarget:selector:"), _view, Sel.Get("cisDisplayLinkFired:")));
        Msg.SendVoid(_displayLink, Sel.Get("addToRunLoop:forMode:"),
            Msg.Send(ObjCRuntime.GetClass("NSRunLoop"), Sel.Get("mainRunLoop")),
            Frameworks.ReadPointerConstant(Frameworks.FoundationHandle, "NSRunLoopCommonModes"));

        // A new view requests its first frame itself; the handler hears nothing until CreateView returned.
        _frameRequested = true;
        _ready = true;
        _toldPlacement = Placement;
        platform.Dispatcher.Post(SyncState);
        // Once it is on screen: AppKit takes only a window that is into full screen, and minimizes only one shown.
        if (options.Placement is { IsFullScreen: true })
        {
            platform.Dispatcher.Post(() =>
            {
                if (!_closed) TrySetFullScreen(true);
            });
        }
        else if (options.Placement is { IsMinimized: true } && !_hidden)
        {
            platform.Dispatcher.Post(() =>
            {
                if (!_closed) TrySetMinimized(true);
            });
        }
    }

    public ViewMetrics Metrics => _metrics;

    public ColorScheme ColorScheme => _colorScheme;

    public ScrollBarStyle ScrollBarStyle => _platform.ScrollBarStyle;

    /// <summary>AppKit draws the window's buttons over an overlaid title bar too.</summary>
    public bool HandlerDrawsWindowButtons => false;

    public bool HandlerDrawsTitleBar => false;

    public bool ReducesMotion => _platform.ReducesMotion;

    /// <summary>More contrast while Increase contrast is on; macOS has no theme of colors to give (see <see cref="MacPlatform.Contrast"/>).</summary>
    public ContrastPreference Contrast => _platform.Contrast;

    /// <summary>
    /// Always 1, the standard size: macOS has no text size of the user's for apps to follow. Its Text size setting
    /// (Accessibility, Display, from macOS 14) applies to Apple's own apps listed there, and AppKit gives other apps
    /// neither its value nor its changes: <c>+[NSFont preferredFontForTextStyle:options:]</c> answers fixed sizes on
    /// macOS, which has no Dynamic Type and no content size category (UIKit's), and AppKit announces nothing when the
    /// setting changes. Reading where System Settings keeps it would be reading a private preference, which may move or
    /// change its meaning in any release, so it isn't read; a user who wants larger text everywhere on the Mac makes the
    /// display larger (Displays, a scaled resolution), which Cis follows as the view's scale.
    /// </summary>
    public float TextScale => 1;

    /// <summary>The <c>NSWindow</c>, for the end-to-end tests that send it events.</summary>
    internal nint Window => _window;

    /// <summary>Whether the view closed.</summary>
    internal bool IsClosed => _closed;

    /// <summary>The view's <c>NSView</c>.</summary>
    internal nint NativeView => _view;

    /// <summary>The content view (<c>CisView</c>), the first responder.</summary>
    internal nint ContentView => _view;

    /// <summary>The platform running the view's application.</summary>
    internal MacPlatform Platform => _platform;

    public ViewStatistics Statistics
    {
        get
        {
            var (gpuMemory, caches) = _loop.Memory;
            return new(Interlocked.Read(ref _produced), _loop.Presented, _loop.Skipped, _loop.DeviceLosses, _loop.Renderer, gpuMemory, caches);
        }
    }

    public void RequestFrame()
    {
        if (_closed) return;
        _frameRequested = true;
        UpdateDisplayLink();
    }

    // The timer of the frame asked for at a time, retained until it fires or is replaced, and that time.
    private nint _frameTimer;
    private TimeSpan _frameDueAt;

    public void RequestFrameAt(TimeSpan time)
    {
        if (_closed) return;
        var now = TimeSpan.FromSeconds(CoreAnimation.CACurrentMediaTime());
        // Due by the next refresh: that refresh's frame is the one.
        if (time <= now + _refreshInterval)
        {
            RequestFrame();
            return;
        }
        if (_frameTimer != 0 && _frameDueAt <= time) return;
        CancelFrameTimer();
        using var pool = AutoreleasePool.Push();
        // In the common modes, so it fires during live resize and modal loops too. The timer retains the view.
        var timer = Msg.Send(ObjCRuntime.GetClass("NSTimer"), Sel.Get("timerWithTimeInterval:target:selector:userInfo:repeats:"),
            (time - now).TotalSeconds, _view, Sel.Get("cisFrameTimerFired:"), 0, false);
        _frameTimer = Msg.Send(timer, Sel.Get("retain"));
        _frameDueAt = time;
        Msg.SendVoid(Msg.Send(ObjCRuntime.GetClass("NSRunLoop"), Sel.Get("mainRunLoop")), Sel.Get("addTimer:forMode:"), timer,
            Frameworks.ReadPointerConstant(Frameworks.FoundationHandle, "NSRunLoopCommonModes"));
    }

    /// <summary>The timer of <see cref="RequestFrameAt"/> fired: the time has come.</summary>
    internal void OnFrameTimer()
    {
        if (_frameTimer == 0) return;
        Msg.SendVoid(_frameTimer, Sel.Get("release"));
        _frameTimer = 0;
        RequestFrame();
    }

    private void CancelFrameTimer()
    {
        if (_frameTimer == 0) return;
        Msg.SendVoid(_frameTimer, Sel.Get("invalidate"));
        Msg.SendVoid(_frameTimer, Sel.Get("release"));
        _frameTimer = 0;
    }

    public bool TryResize(Size size)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_fullScreen || _inTransition || _minimized) return false;
        using var pool = AutoreleasePool.Push();
        // Read before resizing: a visible view draws its new size inside the resize (OnGeometryChanged), so afterwards
        // there is always a frame.
        var drawn = Interlocked.Read(ref _produced) != 0;
        // The view follows the window's content, and setFrameSize: delivers the change synchronously. AppKit keeps
        // only the user's resizing to the minimum, so a size asked for here is kept to it too.
        size = KeepToLimits(size);
        Msg.SendVoid(_window, Sel.Get("setContentSize:"), new CGSize(Math.Max(1, size.Width), Math.Max(1, size.Height)));
        // Resized before its first frame (fitted to its content as it opens), it is centered again as it opened: the
        // place isn't the user's yet, and nothing of the first size has reached the screen in this turn of the loop.
        // A popup window goes only where the app puts it.
        if (!drawn && !_placed && _kind != WindowKind.Popup) Msg.SendVoid(_window, Sel.Get("center"));
        return true;
    }

    // Whether the window opened where the app kept it (so resizing before the first frame doesn't center it); whether
    // it is in full screen, going in or out, and whether the app (or the user, with the window's button) last asked for
    // it to be; whether this view is asking AppKit for a transition now; where the window goes back to from full
    // screen; and the placement the handler was last told.
    private readonly bool _placed;
    private bool _fullScreen;
    private bool _inTransition;
    private bool _wantsFullScreen;
    private bool _toggling;
    private Rect _normalBounds;
    private WindowPlacement? _toldPlacement;

    public WindowPlacement? Placement
    {
        get
        {
            if (_fullScreen || _inTransition) return new WindowPlacement(_normalBounds, _fullScreen);
            if (_minimized) return new WindowPlacement(_restoreBounds, false, _minimizedFromZoom, true);
            // Zoomed, it goes back to where it was as it zoomed (OnZooming): not where it passed meanwhile, as AppKit
            // animates the frame there.
            var zoomed = Msg.SendBool(_window, Sel.Get("isZoomed"));
            return new WindowPlacement(zoomed ? _restoreBounds : ContentBounds(), false, zoomed);
        }
    }

    /// <inheritdoc/>
    /// <remarks>The window's content rectangle (<c>contentRectForFrameRect:</c> of its frame), wherever that is now.</remarks>
    public Rect? DesktopBounds
    {
        get
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (_hidden || _hiddenWithOwner || _minimized) return null;
            using var pool = AutoreleasePool.Push();
            return ContentBounds();
        }
    }

    public bool TryMove(Point position)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_fullScreen || _inTransition || _minimized) return false;
        using var pool = AutoreleasePool.Push();
        var frame = Msg.SendRect(_window, Sel.Get("frameRectForContentRect:"), FromDesktop(new Rect(position, _metrics.Size)));
        Msg.SendVoid(_window, Sel.Get("setFrameOrigin:"), frame.Origin);
        TellPlacement();
        return true;
    }

    /// <summary>The app places popup windows here (<see cref="MacPlatform.PlacesPopupWindows"/>).</summary>
    public bool TryPlacePopup(PopupPosition position) => false;

    public bool TrySetFullScreen(bool fullScreen)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // A panel or a window without a frame has no full screen of its own.
        if (!HasStandardFrame || _kiosk) return false;
        ChangeFullScreen(fullScreen);
        return true;
    }

    private void ChangeFullScreen(bool fullScreen)
    {
        _wantsFullScreen = fullScreen;
        // During a transition AppKit drops another; the one asked for now follows when it ends.
        if (!_inTransition && fullScreen != _fullScreen) ToggleFullScreen();
    }

    private void ToggleFullScreen()
    {
        using var pool = AutoreleasePool.Push();
        _toggling = true;
        // The app may put in full screen a window the user can't: allowed for the transition.
        UpdateFullScreenBehavior();
        try
        {
            Msg.SendVoid(_window, Sel.Get("toggleFullScreen:"), 0);
        }
        finally
        {
            _toggling = false;
        }
    }

    internal void OnMoved()
    {
        if (!_ready || _closed) return;
        TellPlacement();
    }

    internal void OnFullScreenTransition(FullScreenStage stage)
    {
        if (_closed) return;
        switch (stage)
        {
            case FullScreenStage.WillEnter or FullScreenStage.WillExit:
                var entering = stage == FullScreenStage.WillEnter;
                // Not asked for by this view: the user's, with the window's button or the system's menu item.
                // Kiosk mode isn't the user's to leave: it goes back in as soon as it is out.
                if (!_toggling) _wantsFullScreen = entering || _kiosk;
                if (entering && !_fullScreen) _normalBounds = ContentBounds();
                _inTransition = true;
                break;
            case FullScreenStage.DidEnter or FullScreenStage.DidExit:
                _inTransition = false;
                _fullScreen = stage == FullScreenStage.DidEnter;
                UpdateFullScreenBehavior();
                if (!_fullScreen) PlaceWindowButtons();
                if (_ready) TellPlacement();
                // Asked to go back meanwhile: now AppKit takes it.
                if (!_closed && _wantsFullScreen != _fullScreen) ToggleFullScreen();
                break;
            default:
                _inTransition = false;
                _wantsFullScreen = _fullScreen;
                _kiosk &= _fullScreen;
                UpdateFullScreenBehavior();
                break;
        }
    }

    /// <summary>Tells the handler where the window is now, unless that is what it was last told or a transition is under way.</summary>
    private void TellPlacement()
    {
        if (_closed || _inTransition) return;
        var placement = Placement!.Value;
        if (_toldPlacement == placement) return;
        _toldPlacement = placement;
        _handler.OnPlacementChanged(placement);
    }

    /// <summary>The window's content on the desktop (see <see cref="WindowPlacement.Bounds"/>).</summary>
    private Rect ContentBounds()
    {
        var content = Msg.SendRect(_window, Sel.Get("contentRectForFrameRect:"), Msg.SendRect(_window, Sel.Get("frame")));
        var top = MainScreenTop();
        return new Rect((float)content.X, (float)(top - (content.Y + content.Height)), (float)content.Width, (float)content.Height);
    }

    /// <summary>A rectangle on the desktop (y down from the main screen's top) in AppKit's screen coordinates (y up from its bottom).</summary>
    private static CGRect FromDesktop(Rect bounds) => new(bounds.X, MainScreenTop() - bounds.Y - bounds.Height, bounds.Width, bounds.Height);

    /// <summary>The top of the main screen, the one with the menu bar (first of <c>NSScreen.screens</c>, not the one with the key window).</summary>
    private static double MainScreenTop()
    {
        var screens = Msg.Send(ObjCRuntime.GetClass("NSScreen"), Sel.Get("screens"));
        if (Msg.Send(screens, Sel.Get("count")) == 0) return 0;
        var frame = Msg.SendRect(Msg.Send(screens, Sel.Get("objectAtIndex:"), 0), Sel.Get("frame"));
        return frame.Y + frame.Height;
    }

    /// <summary>
    /// Puts the window's content at <paramref name="bounds"/> on the desktop if the user can get hold of it there: at
    /// least 64 points (or its width, if less) of the strip 24 points high along its frame's top (its title bar) on a
    /// screen's usable part. False, leaving it be, otherwise: on a display since unplugged, or under the menu bar.
    /// </summary>
    private bool TryPlace(Rect bounds)
    {
        var frame = Msg.SendRect(_window, Sel.Get("frameRectForContentRect:"), FromDesktop(bounds));
        var strip = Math.Min(24, frame.Height);
        var screens = Msg.Send(ObjCRuntime.GetClass("NSScreen"), Sel.Get("screens"));
        var count = Msg.Send(screens, Sel.Get("count"));
        for (nint i = 0; i < count; i++)
        {
            var usable = Msg.SendRect(Msg.Send(screens, Sel.Get("objectAtIndex:"), i), Sel.Get("visibleFrame"));
            var width = Math.Min(frame.X + frame.Width, usable.X + usable.Width) - Math.Max(frame.X, usable.X);
            var height = Math.Min(frame.Y + frame.Height, usable.Y + usable.Height) - Math.Max(frame.Y + frame.Height - strip, usable.Y);
            if (width >= Math.Min(64, frame.Width) && height > 0)
            {
                Msg.SendVoid(_window, Sel.Get("setFrame:display:"), frame, false);
                return true;
            }
        }
        return false;
    }

    // The smallest content size (TrySetMinSize), which AppKit holds the user's resizing to.
    private Size _minSize;

    public bool TrySetMinSize(Size size)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        CheckMinSize(size, nameof(size));
        using var pool = AutoreleasePool.Push();
        _minSize = size;
        Msg.SendVoid(_window, Sel.Get("setContentMinSize:"), new CGSize(size.Width, size.Height));
        SetContentMaxSize();
        // Setting the minimum doesn't resize the window: one smaller now grows to it, keeping its top-left corner.
        var now = _metrics.Size;
        if (now.Width < size.Width || now.Height < size.Height)
        {
            var grown = Size.Max(now, size);
            Msg.SendVoid(_window, Sel.Get("setContentSize:"), new CGSize(grown.Width, grown.Height));
        }
        return true;
    }

    private static void CheckMinSize(Size size, string name)
    {
        if (!(float.IsFinite(size.Width) && float.IsFinite(size.Height) && size.Width >= 0 && size.Height >= 0))
            throw new ArgumentOutOfRangeException(name, size, "A minimum size has finite sides, none negative.");
    }

    // The largest content size (TrySetMaxSize): infinite across a side for none.
    private Size _maxSize;

    public bool TrySetMaxSize(Size size)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        CheckMaxSize(size, nameof(size));
        using var pool = AutoreleasePool.Push();
        _maxSize = size;
        SetContentMaxSize();
        // As for the minimum: a window larger now shrinks to it, keeping its top-left corner.
        var now = _metrics.Size;
        var kept = KeepToLimits(now);
        if (kept != now && !_fullScreen && !_inTransition) Msg.SendVoid(_window, Sel.Get("setContentSize:"), new CGSize(kept.Width, kept.Height));
        return true;
    }

    private static void CheckMaxSize(Size size, string name)
    {
        if (!(size.Width >= 0 && size.Height >= 0))
            throw new ArgumentOutOfRangeException(name, size, "A maximum size has sides that are numbers, none negative.");
    }

    /// <summary>The largest size, where it is not smaller than the smallest: there the smallest wins.</summary>
    private Size EffectiveMaxSize => Size.Max(_maxSize, _minSize);

    private Size KeepToLimits(Size size) => Size.Min(Size.Max(size, _minSize), EffectiveMaxSize);

    /// <summary>Gives AppKit the largest size, its own "none" (<c>FLT_MAX</c>) for an infinite side.</summary>
    private void SetContentMaxSize()
    {
        var max = EffectiveMaxSize;
        static double Side(float side) => float.IsPositiveInfinity(side) ? float.MaxValue : side;
        Msg.SendVoid(_window, Sel.Get("setContentMaxSize:"), new CGSize(Side(max.Width), Side(max.Height)));
    }

    // What the user may do with the window (TrySetAbilities).
    private WindowAbilities _abilities;

    public bool TrySetAbilities(WindowAbilities abilities)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (abilities == _abilities) return true;
        using var pool = AutoreleasePool.Push();
        _abilities = abilities;
        // Only the bits of the abilities: the others (full screen, an overlaid title bar) are kept as they are.
        const nint AbilityStyles = NS.WindowStyleClosable | NS.WindowStyleMiniaturizable | NS.WindowStyleResizable;
        var style = Msg.Send(_window, Sel.Get("styleMask"));
        Msg.SendVoid(_window, Sel.Get("setStyleMask:"), (style & ~AbilityStyles) | StyleFor(abilities));
        UpdateFullScreenBehavior();
        UpdateZoomButton();
        PlaceWindowButtons();
        return true;
    }

    private static nint StyleFor(WindowAbilities abilities) =>
        (abilities.HasFlag(WindowAbilities.Close) ? NS.WindowStyleClosable : 0) |
        (abilities.HasFlag(WindowAbilities.Minimize) ? NS.WindowStyleMiniaturizable : 0) |
        (abilities.HasFlag(WindowAbilities.Resize) ? NS.WindowStyleResizable : 0);

    private bool UserMaximizes => _abilities.HasFlag(WindowAbilities.Maximize | WindowAbilities.Resize);

    /// <summary>
    /// Lets the window into full screen, in a space of its own, where the user may put it there (its button, the View
    /// menu's command) or the app is putting it there or has, and keeps it out otherwise.
    /// </summary>
    private void UpdateFullScreenBehavior()
    {
        var allowed = HasStandardFrame && (UserMaximizes || _fullScreen || _inTransition || _toggling || _wantsFullScreen);
        var behavior = Msg.Send(_window, Sel.Get("collectionBehavior")) & ~(NS.WindowCollectionFullScreenPrimary | NS.WindowCollectionFullScreenNone);
        Msg.SendVoid(_window, Sel.Get("setCollectionBehavior:"), behavior | (allowed ? NS.WindowCollectionFullScreenPrimary : NS.WindowCollectionFullScreenNone));
    }

    /// <summary>The green button zooms (and, held or with Option, offers full screen) only where the user may maximize.</summary>
    private void UpdateZoomButton()
    {
        var button = Msg.Send(_window, Sel.Get("standardWindowButton:"), NS.WindowZoomButton);
        if (button != 0) Msg.SendVoid(button, Sel.Get("setEnabled:"), UserMaximizes);
    }

    // Whether the window is minimized, and whether it was zoomed when minimized; where it goes back to from being
    // zoomed or minimized.
    private bool _minimized;
    private bool _minimizedFromZoom;
    private Rect _restoreBounds;

    public bool TrySetMinimized(bool minimized)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_fullScreen || _inTransition || !HasStandardFrame) return false;
        if (minimized == Msg.SendBool(_window, Sel.Get("isMiniaturized"))) return true;
        using var pool = AutoreleasePool.Push();
        if (minimized)
        {
            // Shown first: a hidden window has nothing in the Dock to come back from.
            if (_hidden) Show(activate: false);
            Msg.SendVoid(_window, Sel.Get("miniaturize:"), 0);
        }
        else
        {
            Msg.SendVoid(_window, Sel.Get("deminiaturize:"), 0);
        }
        return true;
    }

    /// <summary><c>windowDidMiniaturize:</c> and <c>windowDidDeminiaturize:</c>.</summary>
    internal void OnMiniaturized(bool minimized)
    {
        if (_closed || minimized == _minimized) return;
        if (minimized)
        {
            // Read while not yet counted as minimized: where it goes back to.
            var placement = Placement!.Value;
            _restoreBounds = placement.Bounds;
            _minimizedFromZoom = placement.IsMaximized;
        }
        _minimized = minimized;
        if (_ready) TellPlacement();
    }

    public bool TrySetMaximized(bool maximized)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_fullScreen || _inTransition || !HasStandardFrame) return false;
        using var pool = AutoreleasePool.Push();
        // Brought back first, then zoomed or not as asked.
        if (_minimized) Msg.SendVoid(_window, Sel.Get("deminiaturize:"), 0);
        if (maximized != Msg.SendBool(_window, Sel.Get("isZoomed"))) Msg.SendVoid(_window, Sel.Get("zoom:"), 0);
        TellPlacement();
        return true;
    }

    /// <summary><c>windowShouldZoom:toFrame:</c>: about to zoom, or to go back; going in, where it is now is where it goes back to.</summary>
    internal void OnZooming()
    {
        if (_closed || _fullScreen || _inTransition) return;
        if (!Msg.SendBool(_window, Sel.Get("isZoomed"))) _restoreBounds = ContentBounds();
    }

    // Whether the app hid the window (TrySetHidden).
    private bool _hidden;

    public bool IsHidden => _hidden;

    public bool TrySetHidden(bool hidden)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (hidden == _hidden) return true;
        using var pool = AutoreleasePool.Push();
        if (hidden)
        {
            _hidden = true;
            if (_hiddenWithOwner) _hiddenWithOwner = false;
            else OrderOut();
            UpdateVisibility();
        }
        else
        {
            Show(activate: false);
        }
        return true;
    }

    /// <summary>
    /// Shows the hidden window, drawn: a frame asked for meanwhile (its first, when it opened hidden) is drawn before the
    /// window is ordered in, as the display link of a window off screen doesn't fire.
    /// </summary>
    private void Show(bool activate)
    {
        if (!_hidden) return;
        _hidden = false;
        if (_frameRequested) ProduceFrame(TimeSpan.FromSeconds(CoreAnimation.CACurrentMediaTime()) + _refreshInterval, synchronous: true);
        if (_closed) return;
        OrderIn(activate);
        UpdateVisibility();
    }

    /// <summary>
    /// Orders the window in, as a child of its owner's (above it, moving with it), unless the owner is hidden: then it
    /// waits for the owner to show (<see cref="_hiddenWithOwner"/>). The views it owns that it hid with it show again.
    /// </summary>
    private void OrderIn(bool activate)
    {
        if (_owner is { } owner && (owner._hidden || owner._hiddenWithOwner))
        {
            _hiddenWithOwner = true;
            return;
        }
        _hiddenWithOwner = false;
        Msg.SendVoid(_window, Sel.Get(activate ? "makeKeyAndOrderFront:" : "orderFront:"), 0);
        if (_owner is { } parent) Msg.SendVoid(parent._window, Sel.Get("addChildWindow:ordered:"), _window, NS.WindowAbove);
        foreach (var owned in _owned.ToArray())
        {
            if (owned._hiddenWithOwner && !owned._hidden && !owned._closed) owned.OrderIn(activate: false);
        }
    }

    /// <summary>Orders the window out, and the views it owns that show with it (they come back as it does).</summary>
    private void OrderOut()
    {
        foreach (var owned in _owned.ToArray())
        {
            if (owned._hidden || owned._hiddenWithOwner || owned._closed) continue;
            owned.OrderOut();
            owned._hiddenWithOwner = true;
            owned.UpdateVisibility();
        }
        // A child window ordered out stays attached, and AppKit would order it in with its parent: detached first.
        if (_owner is { } parent) Msg.SendVoid(parent._window, Sel.Get("removeChildWindow:"), _window);
        Msg.SendVoid(_window, Sel.Get("orderOut:"), 0);
    }

    public bool TryActivate()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // A popup window never takes the keyboard.
        if (_kind == WindowKind.Popup) return false;
        using var pool = AutoreleasePool.Push();
        // A view whose owner is hidden comes forward with it.
        if (_owner is { } owner && (owner._hidden || owner._hiddenWithOwner)) owner.TryActivate();
        Show(activate: true);
        if (_minimized) Msg.SendVoid(_window, Sel.Get("deminiaturize:"), 0);
        Msg.SendVoid(_window, Sel.Get("makeKeyAndOrderFront:"), 0);
        // A panel over other apps takes the keyboard without bringing the app forward.
        if (_kind != WindowKind.NonActivating) _platform.Activate();
        return true;
    }

    // The window's document: its file, and whether it is marked edited.
    private string? _representedFile;
    private bool _documentEdited;

    public bool TrySetRepresentedFile(string? path)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (path is not null && !System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("The path of a window's file is absolute.", nameof(path));
        if (path == _representedFile) return true;
        using var pool = AutoreleasePool.Push();
        _representedFile = path;
        var url = path is null ? 0 : Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(path));
        Msg.SendVoid(_window, Sel.Get("setRepresentedURL:"), url);
        return true;
    }

    public bool TrySetDocumentEdited(bool edited)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (edited == _documentEdited) return true;
        _documentEdited = edited;
        Msg.SendVoid(_window, Sel.Get("setDocumentEdited:"), edited);
        return true;
    }

    /// <summary>The window's file (<see cref="TrySetRepresentedFile"/>), for the end-to-end tests.</summary>
    internal string? RepresentedFile
    {
        get
        {
            var url = Msg.Send(_window, Sel.Get("representedURL"));
            return url == 0 ? null : NSString.ToManaged(Msg.Send(url, Sel.Get("path")));
        }
    }

    /// <summary>Whether AppKit has the window marked edited, for the end-to-end tests.</summary>
    internal bool DocumentEdited => Msg.SendBool(_window, Sel.Get("isDocumentEdited"));

    // The window's tab group (ViewOptions.TabGroup), null for none.
    private readonly string? _tabGroup;

    /// <inheritdoc/>
    /// <remarks><c>-[NSWindow screen]</c>: the screen with most of the window, while it is on screen.</remarks>
    public Screen? Screen
    {
        get
        {
            _platform.Dispatcher.VerifyAccess();
            if (_closed || !Msg.SendBool(_window, Sel.Get("isVisible"))) return null;
            return _platform.ScreenOf(Msg.Send(_window, Sel.Get("screen")));
        }
    }

    /// <summary>A standard window with the system's frame: one that minimizes, zooms, goes into full screen and takes tabs.</summary>
    private bool HasStandardFrame => _kind == WindowKind.Standard && !_borderless;

    /// <summary>Whether the view is see-through: transparent, or over a material (<see cref="IsTransparent"/>, <see cref="Backdrop"/>).</summary>
    internal bool IsSeeThrough => _transparent || _backdrop != WindowBackdrop.None;

    public bool IsTransparent => _transparent;

    public WindowBackdrop Backdrop => _backdrop;

    /// <summary>What kind of window it is (<see cref="ViewOptions.Kind"/>).</summary>
    internal WindowKind Kind => _kind;

    /// <summary>Whether the window takes the keyboard (<c>canBecomeKeyWindow</c>): while open, borderless or a panel as well, but never a popup window.</summary>
    internal bool CanBecomeKey => !_closed && _kind != WindowKind.Popup;

    /// <summary>Whether the window becomes the app's main window (<c>canBecomeMainWindow</c>): a standard one, while open.</summary>
    internal bool CanBecomeMain => !_closed && _kind == WindowKind.Standard;

    /// <summary>The <c>NSVisualEffectView</c> under the view, with a backdrop, for the end-to-end tests; 0 without one.</summary>
    internal nint EffectView => _effectView;

    /// <summary>The views this one owns that are open, for the end-to-end tests.</summary>
    internal IReadOnlyList<MacView> Owned => _owned;

    /// <summary>Whether the view's window is hidden as its owner is (<see cref="ViewOptions.Owner"/>), for the end-to-end tests.</summary>
    internal bool IsHiddenWithOwner => _hiddenWithOwner;

    private static nint MaterialOf(WindowBackdrop backdrop) => backdrop switch
    {
        WindowBackdrop.Window => NS.VisualEffectMaterialUnderWindowBackground,
        WindowBackdrop.Sidebar => NS.VisualEffectMaterialSidebar,
        WindowBackdrop.Menu => NS.VisualEffectMaterialMenu,
        WindowBackdrop.Hud => NS.VisualEffectMaterialHudWindow,
        _ => throw new ArgumentOutOfRangeException(nameof(backdrop), backdrop, "Not a material."),
    };

    public bool TryAddTab(IPlatformView view)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        ArgumentNullException.ThrowIfNull(view);
        if (view is not MacView other || other._platform != _platform) throw new ArgumentException("The view is another platform's.", nameof(view));
        if (other == this) throw new ArgumentException("A window can't be a tab of itself.", nameof(view));
        ObjectDisposedException.ThrowIf(other._closed, other);
        if (_tabGroup is null || _tabGroup != other._tabGroup || _fullScreen || other._fullScreen) return false;
        using var pool = AutoreleasePool.Push();
        other.Show(activate: false);
        Msg.SendVoid(_window, Sel.Get("addTabbedWindow:ordered:"), other._window, NS.WindowAbove);
        Msg.SendVoid(other._window, Sel.Get("makeKeyAndOrderFront:"), 0);
        return true;
    }

    /// <summary>The windows shown as tabs with this one, itself among them; empty when it has no tabs, for the end-to-end tests.</summary>
    internal int TabCount
    {
        get
        {
            var tabbed = Msg.Send(_window, Sel.Get("tabbedWindows"));
            return tabbed == 0 ? 0 : (int)Msg.Send(tabbed, Sel.Get("count"));
        }
    }

    public bool TrySetTopmost(bool topmost)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // The floating level, no higher: above it, the view would have to tell input methods its level (the text
        // input client's windowLevel) so that their windows show above it.
        // A panel floats whatever it is asked.
        Msg.SendVoid(_window, Sel.Get("setLevel:"), topmost || _kind != WindowKind.Standard ? NS.FloatingWindowLevel : NS.NormalWindowLevel);
        UpdateCollectionBehavior();
        return true;
    }

    // The pointer's look over the view, as the handler last set it, and the NSCursor of its image while it has one.
    private PointerCursor _cursor = PointerCursor.Arrow;
    private nint _imageCursor;

    public void SetCursor(PointerCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_cursor == cursor) return;
        _cursor = cursor;
        ReleaseImageCursor();
        // Shown at once only while the pointer is over the view; it is shown when the pointer comes in (cursorUpdate:).
        if (_pointer.IsHovering) ShowCursor();
    }

    /// <summary>
    /// Shows the view's cursor: when the pointer comes over the view (AppKit sends <c>cursorUpdate:</c> for the tracking
    /// area, and sets its own cursor again when the pointer leaves), and when it changes there.
    /// </summary>
    internal void ShowCursor()
    {
        // Over a page the pointer's shape is the page's, unless the window holds it.
        if (_closed || (!_pointerLocked && IsPointerOverPage())) return;
        Msg.SendVoid(NativeCursor(), Sel.Get("set"));
    }

    private nint NativeCursor()
    {
        if (_pointerLocked || _cursor.Shape == CursorShape.Hidden) return MacCursors.Hidden;
        if (_cursor.Shape != CursorShape.Image) return MacCursors.OfShape(_cursor.Shape);
        if (_imageCursor == 0) _imageCursor = MacCursors.CreateFromImage(_cursor);
        return _imageCursor;
    }

    /// <summary>Lets the image's cursor go; AppKit keeps the one it shows.</summary>
    private void ReleaseImageCursor()
    {
        if (_imageCursor == 0) return;
        ObjCRuntime.objc_release(_imageCursor);
        _imageCursor = 0;
    }

    // The file dialog attached to the window, while it is up.
    private MacFilePanel? _filePanel;

    public Task<IReadOnlyList<PickedFile>> OpenFilesAsync(OpenFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ShowFilePanel(MacFilePanel.ShowOpen(_platform, StartFilePanel(), options));
    }

    public Task<SaveDestination?> SaveFileAsync(SaveFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ShowFilePanel(MacFilePanel.ShowSave(_platform, StartFilePanel(), options));
    }

    public Task<PickedFolder?> OpenFolderAsync(OpenFolderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ShowFilePanel(MacFilePanel.ShowFolder(_platform, StartFilePanel(), options));
    }

    // The alert attached to the window, while it is up.
    private MacAlert? _alert;

    // The print running from the window (its panel a sheet on it), until AppKit said how it ran.
    private MacPrint? _print;

    /// <inheritdoc/>
    /// <remarks>A sheet on the window: an open, save or folder panel, an alert, or the print panel.</remarks>
    public bool IsDialogUp => _filePanel is { IsOpen: true } || _alert is { IsOpen: true } || _print is { IsOpen: true };

    /// <inheritdoc/>
    public bool SupportsPrinting => true;

    /// <summary>The print operation running from the window, for tests; 0 when none is.</summary>
    internal nint PrintOperation => _print?.Operation ?? 0;

    /// <summary>The print the panel is (or was last) up for, for tests: what became of it once the view closed.</summary>
    internal MacPrint? LastPrint { get; private set; }

    /// <inheritdoc/>
    /// <remarks>
    /// PDFKit's print of the document (<see cref="MacPrint"/>), its panel a sheet on the window; the job is named the
    /// window's title unless the request names it.
    /// </remarks>
    public Task<PrintResult> PrintAsync(PrintRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        var window = StartFilePanel();
        using var pool = AutoreleasePool.Push();
        var title = NSString.ToManaged(Msg.Send(window, Sel.Get("title")));
        _print = LastPrint = MacPrint.Show(_platform, window, request, title);
        if (_print.IsOpen) GiveKeyboardToSheet();
        return _print.Result;
    }

    /// <summary>The window to attach a file dialog to, once checked that one may be.</summary>
    private nint StartFilePanel()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (IsDialogUp) throw new InvalidOperationException("A dialog of this window (a file dialog, an alert or the print panel) is up already.");
        return _window;
    }

    public Task<AlertResult> ShowAlertAsync(AlertOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _alert = MacAlert.ShowSheet(_platform, StartFilePanel(), options);
        GiveKeyboardToSheet();
        return _alert.Result;
    }

    private Task<T> ShowFilePanel<T>(MacFilePanel<T> panel)
    {
        _filePanel = panel;
        GiveKeyboardToSheet();
        return panel.Result;
    }

    /// <summary>The sheet has the keyboard now, also over focus the view held for automation.</summary>
    private void GiveKeyboardToSheet()
    {
        if (_heldFocus)
        {
            _heldFocus = false;
            UpdateFocus();
        }
    }

    // The share menu while it is up (+1 reference), and what completes once the user chose or dismissed it.
    private nint _sharePicker;
    private TaskCompletionSource<string?>? _share;

    /// <inheritdoc/>
    public bool SupportsSharing => true;

    /// <inheritdoc/>
    /// <remarks>
    /// An <c>NSSharingServicePicker</c> of the content (an <c>NSString</c>, an <c>NSURL</c>, file URLs) shown below the
    /// anchor, the view its delegate. Where AppKit shows the picker as a menu it tracks it before this returns, the
    /// dispatcher's work running meanwhile, as in any menu.
    /// </remarks>
    public Task<string?> ShareAsync(ShareContent content, Rect anchor)
    {
        ArgumentNullException.ThrowIfNull(content);
        content.Validate();
        ObjectDisposedException.ThrowIf(_closed, this);
        _platform.Dispatcher.VerifyAccess();
        if (_share is not null) throw new InvalidOperationException("A share menu of this view is up already.");
        using var pool = AutoreleasePool.Push();
        var items = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        if (!string.IsNullOrEmpty(content.Text)) Msg.SendVoid(items, Sel.Get("addObject:"), NSString.Create(content.Text));
        if (content.Url is { } url)
        {
            var nsUrl = Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("URLWithString:"), NSString.Create(url.AbsoluteUri));
            if (nsUrl != 0) Msg.SendVoid(items, Sel.Get("addObject:"), nsUrl);
        }
        foreach (var file in content.Files) Msg.SendVoid(items, Sel.Get("addObject:"), MacPlatform.FileUrl(file));
        var share = new TaskCompletionSource<string?>();
        _share = share;
        _sharePicker = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSSharingServicePicker"), Sel.Get("alloc")), Sel.Get("initWithItems:"), items);
        Msg.SendVoid(_sharePicker, Sel.Get("setDelegate:"), _view);
        var rect = new CGRect(anchor.X, anchor.Y, Math.Max(1, anchor.Width), Math.Max(1, anchor.Height));
        // The view is flipped: its larger y is lower on screen, so the menu opens below the anchor.
        Msg.SendVoid(_sharePicker, Sel.Get("showRelativeToRect:ofView:preferredEdge:"), rect, _view, NSRectEdgeMaxY);
        return share.Task;
    }

    // NSRectEdgeMaxY (NSGeometry.h).
    private const nint NSRectEdgeMaxY = 3;

    /// <summary>The share menu's delegate heard the user choose <paramref name="service"/>, or dismiss it (0).</summary>
    internal void OnShareServiceChosen(nint picker, nint service)
    {
        if (picker != _sharePicker || _share is not { } share) return;
        var name = service == 0 ? null : NSString.ToManaged(Msg.Send(service, Sel.Get("title")));
        EndShare(close: false);
        _platform.Dispatcher.Post(() => share.SetResult(name));
    }

    /// <summary>Takes the share menu down as the view closes: the task completes with nothing.</summary>
    private void CloseShare()
    {
        if (_share is not { } share) return;
        EndShare(close: true);
        _platform.Dispatcher.Post(() => share.SetResult(null));
    }

    /// <summary>
    /// Lets the share menu go, its delegate cleared first so that nothing more is told; <paramref name="close"/> takes its
    /// UI down too (<c>-[NSSharingServicePicker close]</c>, macOS 13; before it, the menu goes with the window).
    /// </summary>
    private void EndShare(bool close)
    {
        var picker = _sharePicker;
        _sharePicker = 0;
        _share = null;
        if (picker == 0) return;
        Msg.SendVoid(picker, Sel.Get("setDelegate:"), 0);
        if (close && Msg.SendBool(picker, Sel.Get("respondsToSelector:"), Sel.Get("close"))) Msg.SendVoid(picker, Sel.Get("close"));
        Msg.SendVoid(picker, Sel.Get("release"));
    }

    /// <summary>Closes the window without asking the handler.</summary>
    public void Dispose()
    {
        if (_closed) return;
        using var pool = AutoreleasePool.Push();
        // Delivers windowWillClose:, which tears the view down (OnWindowClosing).
        Msg.SendVoid(_window, Sel.Get("close"));
    }

    // ---- frames --------------------------------------------------------------------------------------------

    internal void OnDisplayLink(nint link)
    {
        if (_closed || !_ready) return;
        var target = Msg.SendDouble(link, Sel.Get("targetTimestamp"));
        var interval = target - Msg.SendDouble(link, Sel.Get("timestamp"));
        if (interval > 0) _refreshInterval = TimeSpan.FromSeconds(interval);
        if (!_frameRequested || !_visible)
        {
            UpdateDisplayLink();
            return;
        }
        ProduceFrame(TimeSpan.FromSeconds(target), synchronous: _liveResize);
        UpdateDisplayLink();
    }

    /// <param name="followUp">This frame shows a size the handler set while producing the previous one.</param>
    private void ProduceFrame(TimeSpan targetTime, bool synchronous, bool followUp = false)
    {
        // The handler resized the window while producing a frame: AppKit reports the new size right away, inside
        // OnFrame. That frame is finished first; the new size gets its synchronous frame right after.
        if (_producing)
        {
            _resizedWhileProducing |= synchronous;
            return;
        }
        // Change how frames are presented only while the render thread is idle and the last frame's presentation
        // is scheduled, so the change cannot catch a frame on its way to the display (see MetalLayerPresenter).
        if (synchronous || _presentsWithTransaction) _loop.WaitIdle();
        if (synchronous != _presentsWithTransaction)
        {
            _loop.WaitUntilScheduled();
            SetPresentsWithTransaction(synchronous);
        }
        // Both scenes busy: the render thread is behind; the request stays and the next refresh tries again.
        if (!_loop.TryGetFreeScene(out var scene)) return;

        _frameRequested = false;
        Interlocked.Increment(ref _produced);
        var metrics = _metrics;
        Rect? damage;
        _producing = true;
        try
        {
            damage = _handler.OnFrame(scene, new FrameTiming(targetTime, _refreshInterval));
        }
        finally
        {
            _producing = false;
        }
        if (_closed) return;
        _loop.Submit(scene, metrics.Size, metrics.Scale, damage, synchronous);
        if (synchronous)
        {
            _loop.WaitIdle();
            _loop.ShowScheduled();
        }
        if (_resizedWhileProducing && !_closed)
        {
            _resizedWhileProducing = false;
            // One follow-up only: a handler that resizes on every frame gets its next size at the next refresh,
            // instead of an endless chain of frames inside this one.
            if (followUp) RequestFrame();
            else ProduceFrame(targetTime, synchronous: true, followUp: true);
        }
    }

    private void UpdateDisplayLink()
    {
        if (_displayLink == 0) return;
        var paused = !_frameRequested || !_visible;
        Msg.SendVoid(_displayLink, Sel.Get("setPaused:"), paused);
    }

    private void SetPresentsWithTransaction(bool value)
    {
        _presentsWithTransaction = value;
        if (_metalLayer) Msg.SendVoid(_layer, Sel.Get("setPresentsWithTransaction:"), value);
    }

    /// <summary>Called on the render thread when a frame could not be shown: the display catches up with a new frame.</summary>
    private void OnSkipped() => _platform.Dispatcher.Post(_requestAfterSkip);

    /// <summary>Creates the renderer, on the render thread: Metal on a Metal layer when it can, else the CPU fallback.</summary>
    private IRenderSurface CreateSurface()
    {
        using var pool = AutoreleasePool.Push();
        return (_metalLayer ? MetalSurface.TryCreate(_layer) : null) ?? (IRenderSurface)new SoftwareSurface(_layer);
    }

    // ---- appearance ----------------------------------------------------------------------------------------

    /// <summary>The system asks the app to look another way now (see <see cref="MacPlatform.OnAppearanceChanged"/>).</summary>
    internal void OnColorSchemeChanged(ColorScheme scheme)
    {
        if (!_ready || _closed || scheme == _colorScheme) return;
        _colorScheme = scheme;
        _handler.OnColorSchemeChanged(scheme);
    }

    /// <summary>
    /// Sets the window's <c>NSAppearance</c>, which its title bar, its buttons and the sheets attached to it are drawn
    /// in; nil, as at first, inherits the app's, the user's setting. The view's own effective appearance changes with
    /// it, which is why <see cref="ColorScheme"/> is read from the app's, not the view's.
    /// </summary>
    public void SetAppearance(ColorScheme? appearance)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_appearance == appearance) return;
        _appearance = appearance;
        using var pool = AutoreleasePool.Push();
        var named = appearance is { } scheme
            ? Msg.Send(ObjCRuntime.GetClass("NSAppearance"), Sel.Get("appearanceNamed:"), Frameworks.ReadPointerConstant(Frameworks.AppKitHandle,
                scheme == ColorScheme.Dark ? "NSAppearanceNameDarkAqua" : "NSAppearanceNameAqua"))
            : 0;
        Msg.SendVoid(_window, Sel.Get("setAppearance:"), named);
        PlaceWindowButtons();
    }

    /// <summary>The system shows scroll bars another way now (see <see cref="MacPlatform.OnScrollerStyleChanged"/>).</summary>
    internal void OnScrollBarStyleChanged(ScrollBarStyle style)
    {
        if (_ready && !_closed) _handler.OnScrollBarStyleChanged(style);
    }

    /// <summary>The user asks for less motion now, or no longer does (see <see cref="MacPlatform.OnDisplayOptionsChanged"/>).</summary>
    internal void OnReducesMotionChanged(bool reduces)
    {
        if (_ready && !_closed) _handler.OnReducesMotionChanged(reduces);
    }

    /// <summary>The user asks for more contrast now, or no longer does (see <see cref="MacPlatform.OnDisplayOptionsChanged"/>).</summary>
    internal void OnContrastChanged(ContrastPreference contrast)
    {
        if (_ready && !_closed) _handler.OnContrastChanged(contrast);
    }

    // ---- geometry ------------------------------------------------------------------------------------------

    /// <summary>The view's size or the window's backing scale changed.</summary>
    internal void OnGeometryChanged()
    {
        if (!_ready || _closed) return;
        var metrics = ReadMetrics();
        if (metrics == _metrics) return;
        if (metrics.Scale != _metrics.Scale) SetContentsScale(metrics.Scale);
        _metrics = metrics;
        PlaceWindowButtons();
        _handler.OnMetricsChanged(metrics);
        if (_closed) return;
        TellPlacement();
        if (_closed) return;
        _frameRequested = true;
        // Draw the new size now, inside the transaction that resizes the window, so both appear together.
        if (_visible) ProduceFrame(TimeSpan.FromSeconds(CoreAnimation.CACurrentMediaTime()) + _refreshInterval, synchronous: true);
        UpdateDisplayLink();
    }

    internal void OnLiveResize(bool started)
    {
        if (!_ready || _closed) return;
        _liveResize = started;
        // After the drag, return to asynchronous presentation with the next frame.
        if (!started && _presentsWithTransaction)
        {
            _frameRequested = true;
            UpdateDisplayLink();
        }
    }

    private ViewMetrics ReadMetrics()
    {
        var bounds = Msg.SendRect(_view, Sel.Get("bounds"));
        var scale = (float)Msg.SendDouble(_window, Sel.Get("backingScaleFactor"));
        var insets = AppKitMsg.SendEdgeInsets(_view, Sel.Get("safeAreaInsets"));
        // A title bar made higher for buttons the app moved: AppKit's insets follow it on some machines and not on others.
        var top = Math.Max(insets.Top, MovedTitleBarHeight());
        return new ViewMetrics(new Size((float)bounds.Width, (float)bounds.Height), scale > 0 ? scale : 1,
            new Thickness((float)insets.Left, (float)top, (float)insets.Right, (float)insets.Bottom), default);
    }

    private void SetContentsScale(float scale)
    {
        using var transaction = CoreAnimation.BeginTransaction();
        Msg.SendVoid(_layer, Sel.Get("setContentsScale:"), (double)scale);
    }

    private static nint CreateLayer(bool metal)
    {
        Frameworks.EnsureQuartzCoreLoaded();
        var layer = Msg.Send(ObjCRuntime.GetClass(metal ? "CAMetalLayer" : "CALayer"), Sel.Get("new"));
        if (metal)
        {
            Msg.SendVoid(layer, Sel.Get("setPixelFormat:"), NS.PixelFormatBGRA8Unorm);
            Msg.SendVoid(layer, Sel.Get("setFramebufferOnly:"), true);
            // The renderer blends sRGB-encoded values, as the reference does: tag the pixels as sRGB so the window
            // server converts them for the display instead of treating them as the display's own color space.
            var srgb = Native.CreateSrgbColorSpace();
            Msg.SendVoid(layer, Sel.Get("setColorspace:"), srgb);
            Native.CGColorSpaceRelease(srgb);
        }
        Msg.SendVoid(layer, Sel.Get("setOpaque:"), true);
        // A frame of the old size (between a resize and its frame) stays pinned to the top-left corner instead of
        // being stretched; synchronous resizing normally leaves no such frame on screen.
        Msg.SendVoid(layer, Sel.Get("setContentsGravity:"), Frameworks.ReadPointerConstant(Frameworks.QuartzCoreHandle, "kCAGravityTopLeft"));
        Msg.SendVoid(layer, Sel.Get("setNeedsDisplayOnBoundsChange:"), false);
        return layer;
    }

    // ---- input ---------------------------------------------------------------------------------------------

    internal void OnMouseButton(nint e, bool down)
    {
        if (_closed) return;
        var button = EventTranslation.Button(Msg.Send(e, Sel.Get("type")), Msg.Send(e, Sel.Get("buttonNumber")));
        var position = EventTranslation.Position(e, _view);
        var modifiers = EventTranslation.Modifiers(Msg.Send(e, Sel.Get("modifierFlags")));
        var type = EventTranslation.IsPen(e) ? PointerType.Pen : PointerType.Mouse;
        var timestamp = EventTranslation.Timestamp(e);
        // AppKit counts presses in a row by the user's double-click settings.
        var clickCount = (int)Msg.Send(e, Sel.Get("clickCount"));
        if ((_overlaidTitleBar || _movesFromAnywhere) && button == PointerButtons.Primary)
        {
            // AppKit gives presses in the overlaid title bar to the content view: where the handler leaves them, the
            // view does what the title bar would have done. A press that moved the window may end in AppKit's own
            // tracking, its release never arriving here, so each press decides afresh.
            if (down) _pressMovesWindow = _handler.HitTestWindow(position) == WindowRegion.TitleBar;
            if (_pressMovesWindow)
            {
                if (!down) _pressMovesWindow = false;
                // A window without a frame has nothing to zoom or minimize to.
                else if (clickCount != 2) Msg.SendVoid(_window, Sel.Get("performWindowDragWithEvent:"), e);
                else if (HasStandardFrame) TitleBarDoubleClicked();
                return;
            }
        }
        if (!down)
        {
            _pointer.Released(button, position, type, modifiers, timestamp, clickCount);
            return;
        }
        // A press of the primary button may start a drag (StartDrag), from this event; from automation's, one within the app.
        if (button == PointerButtons.Primary) BeginDragFrom(e);
        var handled = false;
        try
        {
            _pointer.Pressed(button, position, type, modifiers, Msg.SendFloat(e, Sel.Get("pressure")), timestamp, clickCount);
            handled = true;
        }
        finally
        {
            EndDragFrom(handled);
        }
        DragStarted(timestamp);
    }

    /// <summary>What a double click on the title bar does, as the user chose in Desktop &amp; Dock settings.</summary>
    private void TitleBarDoubleClicked()
    {
        using var pool = AutoreleasePool.Push();
        var defaults = Msg.Send(ObjCRuntime.GetClass("NSUserDefaults"), Sel.Get("standardUserDefaults"));
        var action = NSString.ToManaged(Msg.Send(defaults, Sel.Get("stringForKey:"), NSString.Create("AppleActionOnDoubleClick")));
        switch (action)
        {
            case "None":
                break;
            case "Minimize":
                Msg.SendVoid(_window, Sel.Get("miniaturize:"), 0);
                break;
            default:
                // "Maximize" (the default when unset) or a newer choice such as filling the screen: zoom, whose
                // standard frame for this window is the whole visible screen.
                Msg.SendVoid(_window, Sel.Get("zoom:"), 0);
                break;
        }
    }

    internal void OnMouseMoved(nint e)
    {
        if (_closed || !TakeMove(e)) return;
        if (_pointerLocked)
        {
            OnMouseMotion(e);
            return;
        }
        var type = EventTranslation.IsPen(e) ? PointerType.Pen : PointerType.Mouse;
        var timestamp = EventTranslation.Timestamp(e);
        // The tracking area is the whole view's, pages in it included: over one, the pointer has left what the view draws.
        if (_pointer.Buttons == PointerButtons.None && EventTranslation.Position(e, _view) is var over && IsOverPage(over))
        {
            _pointer.Exited(over, EventTranslation.Modifiers(Msg.Send(e, Sel.Get("modifierFlags"))), timestamp);
            return;
        }
        // A move with the primary button held may start a drag (StartDrag), from this event; from automation's, one within the app.
        if ((_pointer.Buttons & PointerButtons.Primary) != 0) BeginDragFrom(e);
        var handled = false;
        try
        {
            _pointer.Moved(EventTranslation.Position(e, _view), type, EventTranslation.Modifiers(Msg.Send(e, Sel.Get("modifierFlags"))),
                Msg.SendFloat(e, Sel.Get("pressure")), timestamp);
            handled = true;
        }
        finally
        {
            EndDragFrom(handled);
        }
        DragStarted(timestamp);
    }

    internal void OnMouseEntered(nint e, bool entered)
    {
        if (_closed) return;
        var position = EventTranslation.Position(e, _view);
        var modifiers = EventTranslation.Modifiers(Msg.Send(e, Sel.Get("modifierFlags")));
        if (entered)
        {
            if (IsOverPage(position)) return;
            _pointer.Entered(position, modifiers, EventTranslation.Timestamp(e));
            ShowCursor();
        }
        else
        {
            _pointer.Exited(position, modifiers, EventTranslation.Timestamp(e));
        }
    }

    internal void OnScroll(nint e)
    {
        if (_closed) return;
        _handler.OnScroll(EventTranslation.Scroll(e, EventTranslation.Position(e, _view)));
    }

    // ---- drags in and out --------------------------------------------------------------------------------

    /// <summary>The types the view takes dragged onto it: the standard ones, and the app's own it registered.</summary>
    internal void RegisterDraggedTypes()
    {
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(_view, Sel.Get("registerForDraggedTypes:"), MacDragging.DraggedTypes(_platform.DataTypes));
    }

    /// <summary>Where the drag over the view was last: a drag that leaves may come with no dragging info.</summary>
    private Point _dragAt;

    /// <summary>The drag over the view (its <c>draggingSequenceNumber</c>) and what it carries, worked out as it came.</summary>
    private nint _dragSequence;
    private MacDragging.Kinds? _dragKinds;

    private MacDragging.Kinds KindsOf(nint info)
    {
        var sequence = MacDragging.Sequence(info);
        if (_dragKinds is not { } kinds || sequence != _dragSequence)
        {
            kinds = MacDragging.KindsOn(MacDragging.Pasteboard(info), _platform.DataTypes, MacDragSession.Current);
            _dragSequence = sequence;
            _dragKinds = kinds;
        }
        return kinds;
    }

    /// <summary><c>draggingEntered:</c> and <c>draggingUpdated:</c>: what a drop where the drag is would do.</summary>
    internal nuint OnDragOver(nint info)
    {
        if (_closed || !_ready) return MacDragging.OperationNone;
        var kinds = KindsOf(info);
        var e = MacDragging.Event(DragEventKind.Over, info, _view, kinds);
        _dragAt = e.Position;
        return MacDragging.Operation(_handler.OnDrag(e), MacDragging.SourceMask(info));
    }

    /// <summary><c>draggingExited:</c>: the drag left the view, or was given up over it.</summary>
    internal void OnDragExited(nint info)
    {
        if (_closed || !_ready) return;
        var e = info != 0
            ? MacDragging.Event(DragEventKind.Leave, info, _view, KindsOf(info))
            : new DragEvent(DragEventKind.Leave, _dragAt, DropEffects.None, KeyModifiers.None);
        _ = _handler.OnDrag(e);
    }

    /// <summary><c>performDragOperation:</c>: what the drag carries, read now; whether the handler took it.</summary>
    internal bool OnDrop(nint info)
    {
        if (_closed || !_ready) return false;
        var kinds = KindsOf(info);
        // A drag of this app's hands over what it started with, as it is; another's is read from its pasteboard.
        var content = kinds.Local is { } local
            ? local.Start.Content ?? new ClipboardContent()
            : MacClipboard.ContentOn(MacDragging.Pasteboard(info), kinds.DataTypes);
        if (content.IsEmpty && kinds.Local is null)
        {
            // Nothing to hand over after all (a URL that isn't a file's, data larger than is read): the drag is gone.
            _ = _handler.OnDrag(new DragEvent(DragEventKind.Leave, _dragAt, DropEffects.None, KeyModifiers.None, kinds.Formats, kinds.DataTypes));
            return false;
        }
        var e = MacDragging.Event(DragEventKind.Drop, info, _view, kinds, content);
        return MacDragging.Operation(_handler.OnDrag(e), MacDragging.SourceMask(info)) != MacDragging.OperationNone;
    }

    /// <summary>The mouse event being handled that a drag may start from: a press or move of the primary button.</summary>
    private nint _dragFrom;

    /// <summary>Whether that event is automation's (sent through <see cref="SendMouse"/>), which a drag within the app starts from.</summary>
    private bool _inAppDragFrom;

    /// <summary>Whether a drag started from the event being handled, which then hands the pointer to AppKit (or the drag within the app).</summary>
    private bool _dragStarted;

    /// <summary>The drag within the app started from automation's event being handled, which follows automation's mouse once it has been.</summary>
    private InAppDrag? _startedInAppDrag;

    /// <summary>Has the press or move <paramref name="e"/>, about to go to the handler, be one a drag may start from, until <see cref="EndDragFrom"/>.</summary>
    private void BeginDragFrom(nint e)
    {
        if (_sendingMouse) _inAppDragFrom = true;
        else _dragFrom = e;
    }

    /// <summary>
    /// The press or move has been handled (<paramref name="handled"/>; false when the handler threw): a drag within
    /// the app it started is given up if the handler failed; otherwise <see cref="DragStarted"/> sets it going.
    /// </summary>
    private void EndDragFrom(bool handled)
    {
        _dragFrom = 0;
        _inAppDragFrom = false;
        if (handled || _startedInAppDrag is not { } drag) return;
        _startedInAppDrag = null;
        _dragStarted = false;
        drag.Cancel();
    }

    /// <inheritdoc/>
    public bool SupportsDragOut => true;

    /// <inheritdoc/>
    public IDragSession StartDrag(DragStart drag)
    {
        ArgumentNullException.ThrowIfNull(drag);
        drag.Validate();
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_dragFrom == 0 && !_inAppDragFrom) throw new InvalidOperationException("A drag starts while the primary button, pressed on the view, is held: from its press or a move.");
        if (MacDragSession.Current is not null || _platform.InAppDrag is not null || _startedInAppDrag is not null)
            throw new InvalidOperationException("A drag is under way already.");
        if (_inAppDragFrom)
        {
            // From automation's mouse: AppKit's drag would follow the user's own mouse, so one within the app follows automation's.
            _startedInAppDrag = new InAppDrag(_platform.Dispatcher, drag, MacDragging.NarrowedByKeys);
            _dragStarted = true;
            return _startedInAppDrag;
        }
        using var pool = AutoreleasePool.Push();
        var session = new MacDragSession(_platform.Dispatcher, drag);
        var native = Msg.Send(_view, Sel.Get("beginDraggingSessionWithItems:event:source:"), session.CreateItems(), _dragFrom, _view);
        if (native == 0)
        {
            session.Abandon();
            throw new InvalidOperationException("AppKit didn't start the drag.");
        }
        session.Began(native);
        _dragStarted = true;
        return session;
    }

    /// <summary>
    /// After a mouse event was handled: when a drag started from it, AppKit has the pointer, so the press is let go
    /// (the handler hears <see cref="PointerEventKind.Cancel"/>), as its release won't come here.
    /// </summary>
    private void DragStarted(TimeSpan timestamp)
    {
        if (!_dragStarted) return;
        _dragStarted = false;
        if (!_closed) _pointer.Cancel(timestamp);
        if (_startedInAppDrag is not { } drag) return;
        _startedInAppDrag = null;
        if (_closed || _platform.Failed) drag.Cancel();
        else _platform.InAppDrag = drag;
    }

    internal void OnGesture(nint e, GestureKind kind)
    {
        if (_closed) return;
        var position = EventTranslation.Position(e, _view);
        _handler.OnGesture(kind == GestureKind.Magnify ? EventTranslation.Magnify(e, position) : EventTranslation.Rotate(e, position));
    }

    internal bool OnKey(nint e, KeyEventKind kind)
    {
        var used = !_closed && _handler.OnKey(EventTranslation.Key(e, kind));
        SentKeyHandled(e, used);
        return used;
    }

    internal bool OnModifierKey(nint e)
    {
        var used = !_closed && EventTranslation.ModifierKey(e, out var key) && _handler.OnKey(key);
        SentKeyHandled(e, used);
        return used;
    }

    internal void UpdateTrackingArea()
    {
        if (_trackingArea != 0)
        {
            Msg.SendVoid(_view, Sel.Get("removeTrackingArea:"), _trackingArea);
            ObjCRuntime.objc_release(_trackingArea);
            _trackingArea = 0;
        }
        if (_closed) return;
        // In the visible rect: AppKit keeps the area matching the view, through resizes and scrolling.
        var options = NS.TrackingMouseEnteredAndExited | NS.TrackingMouseMoved | NS.TrackingCursorUpdate | NS.TrackingActiveInActiveApp |
            NS.TrackingInVisibleRect | NS.TrackingEnabledDuringMouseDrag;
        _trackingArea = AppKitMsg.InitTrackingArea(Msg.Send(ObjCRuntime.GetClass("NSTrackingArea"), Sel.Get("alloc")), default, options, _view);
        Msg.SendVoid(_view, Sel.Get("addTrackingArea:"), _trackingArea);
    }

    // ---- window state --------------------------------------------------------------------------------------

    /// <summary>
    /// Why the view is visible or not as the platform last worked out (see <see cref="UpdateVisibility"/>), for
    /// diagnostics: read from any thread, it says what AppKit and the app last told, asking AppKit nothing.
    /// </summary>
    internal string DescribeVisibility() =>
        $"{(_visible ? "visible" : "hidden")}: {(_occluded ? "occluded" : "not occluded")}, {(_hidden ? "hidden by the app" : "not hidden by the app")}, {_platform.DescribeScreens()}";

    /// <summary>
    /// What AppKit says of the window now, on the UI thread, for diagnostics: its occlusion state (and whether that
    /// says visible), whether it is on screen, minimized, on the active Space, and its number.
    /// </summary>
    internal string DescribeWindowNow()
    {
        var occlusion = Msg.Send(_window, Sel.Get("occlusionState"));
        return $"occlusionState {occlusion} ({((occlusion & NS.WindowOcclusionStateVisible) != 0 ? "visible" : "not visible")}), " +
            $"isVisible {Msg.SendBool(_window, Sel.Get("isVisible"))}, isMiniaturized {Msg.SendBool(_window, Sel.Get("isMiniaturized"))}, " +
            $"isOnActiveSpace {Msg.SendBool(_window, Sel.Get("isOnActiveSpace"))}, windowNumber {Msg.Send(_window, Sel.Get("windowNumber"))}";
    }

    internal void OnOcclusionChanged()
    {
        if (_closed) return;
        _occluded = (Msg.Send(_window, Sel.Get("occlusionState")) & NS.WindowOcclusionStateVisible) == 0;
        UpdateVisibility();
    }

    /// <summary>
    /// The window is visible when it is not occluded, nor hidden by the app, and the screens are shown (see
    /// <see cref="MacPlatform.ScreensShown"/>).
    /// </summary>
    internal void UpdateVisibility()
    {
        if (_closed) return;
        var visible = !_occluded && !_hidden && !_hiddenWithOwner && _platform.ScreensShown;
        if (visible != _visible)
        {
            // Hidden: the display link pauses, so a pending request waits until the window shows again.
            _visible = visible;
            UpdateDisplayLink();
        }
        // Before CreateView returned the handler hears nothing; SyncState catches it up.
        if (_ready) ReportVisibility();
    }

    internal void OnKeyWindowChanged(bool isKey)
    {
        if (!_ready || _closed) return;
        if (!isKey && _pointer.Buttons != PointerButtons.None)
            _pointer.Cancel(TimeSpan.FromSeconds(CoreAnimation.CACurrentMediaTime()));
        _keyWindow = isKey;
        PlaceWindowButtons();
        if (!isKey) EndPointerLock();
        if (_closed) return;
        // AppKit's focus replaces a hold, here and in the app's other views, and taking it away ends one.
        _heldFocus = false;
        if (isKey) _platform.ReleaseHeldFocus(this);
        UpdateFocus();
    }

    /// <summary>Reports the focus the window got while the view was being created, once the handler may hear about it.</summary>
    /// <summary>Tells the handler, once CreateView returned, the focus and visibility the window opened with.</summary>
    private void SyncState()
    {
        if (!_closed)
        {
            _keyWindow = Msg.SendBool(_window, Sel.Get("isKeyWindow"));
            UpdateFocus();
        }
        TellPlacement();
        ReportVisibility();
    }

    private void ReportVisibility()
    {
        if (_closed || _visible == _reportedVisible) return;
        _reportedVisible = _visible;
        _handler.OnVisibilityChanged(_visible);
    }

    internal bool OnCloseRequested() => _closed || _handler.OnCloseRequested();

    /// <summary>
    /// The window is closing (the user agreed to, or <see cref="Dispose"/>): stop frames and the render thread, tell
    /// the handler, and release the window once AppKit is done with it.
    /// </summary>
    internal void OnWindowClosing()
    {
        if (_closed) return;
        // The views it owns close first, as their owner is still there.
        while (_owned.Count > 0)
        {
            var owned = _owned[^1];
            owned.Dispose();
            _owned.Remove(owned);
        }
        if (_owner is { } owner)
        {
            owner._owned.Remove(this);
            if (!owner._closed) Msg.SendVoid(owner._window, Sel.Get("removeChildWindow:"), _window);
        }
        _closed = true;
        _ready = false;
        _heldFocus = false;
        _sentButtons = PointerButtons.None;
        ReleasePointerLock();
        ReleaseImageCursor();
        // Out of full screen with the window, AppKit goes back to its own; told of kiosk mode there, it is told so.
        if (_kiosk) SetPresentation(NS.PresentationDefault);
        // The timer retains the view too.
        CancelFrameTimer();
        // A sheet still up ends with the window; its task completes with nothing.
        _filePanel?.Abandon(_window);
        _filePanel = null;
        _alert?.Abandon(_window);
        _alert = null;
        _print?.Abandon(_window);
        _print = null;
        CloseShare();
        TakeOutWebViews();
        EndTextInput();
        EndAccessibility();
        if (_displayLink != 0)
        {
            // The link retains its target (the view): invalidating breaks the cycle.
            Msg.SendVoid(_displayLink, Sel.Get("invalidate"));
            ObjCRuntime.objc_release(_displayLink);
            _displayLink = 0;
        }
        _loop.Dispose();
        UpdateTrackingArea();
        _platform.InAppDrag?.Closed(_handler);
        try
        {
            _handler.OnClosed();
        }
        finally
        {
            CocoaClasses.View.ClearPeer(_view);
            (_kind == WindowKind.Standard ? CocoaClasses.Window : CocoaClasses.Panel).ClearPeer(_window);
            Msg.SendVoid(_window, Sel.Get("setDelegate:"), 0);
            // The window may be closing from inside one of its own callbacks (a key or click that closes it, a frame):
            // AppKit still uses it until that returns, so it is released afterwards.
            _platform.ReleaseLater(_window);
            _platform.ReleaseLater(_view);
            _platform.ReleaseLater(_layer);
            if (_effectView != 0) _platform.ReleaseLater(_effectView);
            _platform.OnViewClosed(this);
        }
    }
}

/// <summary>Where a window is in going into or out of full screen, as its delegate hears.</summary>
internal enum FullScreenStage : byte
{
    WillEnter,
    DidEnter,
    WillExit,
    DidExit,
    Failed,
}
