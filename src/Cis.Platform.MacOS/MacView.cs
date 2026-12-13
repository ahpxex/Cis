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
    // Whether the window's title bar is overlaid, and whether the primary button last went down on it.
    private readonly bool _overlaidTitleBar;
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
        var style = NS.WindowStyleTitled | NS.WindowStyleClosable | NS.WindowStyleMiniaturizable | NS.WindowStyleResizable;
        // An overlaid title bar: the content view takes the whole window, the title bar draws nothing but its buttons.
        if (options.TitleBar == TitleBarStyle.Overlay) style |= NS.WindowStyleFullSizeContentView;
        CheckMinSize(options.MinSize, nameof(options));
        _minSize = options.MinSize;
        var size = Size.Max(options.Size, _minSize);
        _window = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSWindow"), Sel.Get("alloc")),
            Sel.Get("initWithContentRect:styleMask:backing:defer:"),
            new CGRect(0, 0, Math.Max(1, size.Width), Math.Max(1, size.Height)), style, NS.BackingStoreBuffered, false);
        // The view owns the window: it is released after closing, once AppKit is done with it.
        Msg.SendVoid(_window, Sel.Get("setReleasedWhenClosed:"), false);
        // Not restored by AppKit: the app makes its own windows when it starts. Left restorable, AppKit saves their
        // state, and after the app quits abnormally (a crash, a kill) its next launch stops on a modal alert asking
        // whether to reopen windows it can't reopen, before the app is told it launched.
        Msg.SendVoid(_window, Sel.Get("setRestorable:"), false);
        Msg.SendVoid(_window, Sel.Get("setTitle:"), NSString.Create(options.Title));
        Msg.SendVoid(_window, Sel.Get("setContentMinSize:"), new CGSize(_minSize.Width, _minSize.Height));
        if (options.TitleBar == TitleBarStyle.Overlay)
        {
            _overlaidTitleBar = true;
            // The title still names the window (the Window menu, Mission Control); it just isn't drawn.
            Msg.SendVoid(_window, Sel.Get("setTitlebarAppearsTransparent:"), true);
            Msg.SendVoid(_window, Sel.Get("setTitleVisibility:"), NS.WindowTitleHidden);
        }
        // Before the window is shown, so its title bar never shows in another appearance first.
        SetAppearance(options.Appearance);

        _view = CocoaClasses.View.CreateInstance(this);
        _metalLayer = useMetal;
        _layer = CreateLayer(useMetal);
        // Setting the layer before wantsLayer makes the view layer-hosting: AppKit sizes the layer but leaves its
        // contents to us.
        Msg.SendVoid(_view, Sel.Get("setLayer:"), _layer);
        Msg.SendVoid(_view, Sel.Get("setWantsLayer:"), true);
        Msg.SendVoid(_window, Sel.Get("setContentView:"), _view);
        Msg.SendVoid(_window, Sel.Get("setDelegate:"), _view);
        // Keys go to the first responder, which is the window itself until something takes it.
        Msg.SendBool(_window, Sel.Get("makeFirstResponder:"), _view);

        _visible = platform.ScreensShown;
        _metrics = ReadMetrics();
        _colorScheme = platform.ColorScheme;
        SetContentsScale(_metrics.Scale);
        _loop = new RenderLoop(CreateSurface, OnSkipped, MacPlatform.ReportFailure, $"Cis render: {options.Title}");

        Msg.SendVoid(_window, Sel.Get("center"));
        Msg.SendVoid(_window, Sel.Get("makeKeyAndOrderFront:"), 0);
        _displayLink = ObjCRuntime.objc_retain(Msg.Send(_view, Sel.Get("displayLinkWithTarget:selector:"), _view, Sel.Get("cisDisplayLinkFired:")));
        Msg.SendVoid(_displayLink, Sel.Get("addToRunLoop:forMode:"),
            Msg.Send(ObjCRuntime.GetClass("NSRunLoop"), Sel.Get("mainRunLoop")),
            Frameworks.ReadPointerConstant(Frameworks.FoundationHandle, "NSRunLoopCommonModes"));

        // A new view requests its first frame itself; the handler hears nothing until CreateView returned.
        _frameRequested = true;
        _ready = true;
        platform.Dispatcher.Post(SyncState);
    }

    public ViewMetrics Metrics => _metrics;

    public ColorScheme ColorScheme => _colorScheme;

    public ScrollBarStyle ScrollBarStyle => _platform.ScrollBarStyle;

    /// <summary>The <c>NSWindow</c>, for the end-to-end tests that send it events.</summary>
    internal nint Window => _window;

    /// <summary>The view's <c>NSView</c>.</summary>
    internal nint NativeView => _view;

    /// <summary>The content view (<c>CisView</c>), the first responder.</summary>
    internal nint ContentView => _view;

    /// <summary>The platform running the view's application.</summary>
    internal MacPlatform Platform => _platform;

    public ViewStatistics Statistics => new(Interlocked.Read(ref _produced), _loop.Presented, _loop.Skipped, _loop.DeviceLosses, _loop.Renderer, _loop.GpuMemory);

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
        using var pool = AutoreleasePool.Push();
        // Read before resizing: a visible view draws its new size inside the resize (OnGeometryChanged), so afterwards
        // there is always a frame.
        var drawn = Interlocked.Read(ref _produced) != 0;
        // The view follows the window's content, and setFrameSize: delivers the change synchronously. AppKit keeps
        // only the user's resizing to the minimum, so a size asked for here is kept to it too.
        size = Size.Max(size, _minSize);
        Msg.SendVoid(_window, Sel.Get("setContentSize:"), new CGSize(Math.Max(1, size.Width), Math.Max(1, size.Height)));
        // Resized before its first frame (fitted to its content as it opens), it is centered again as it opened: the
        // place isn't the user's yet, and nothing of the first size has reached the screen in this turn of the loop.
        if (!drawn) Msg.SendVoid(_window, Sel.Get("center"));
        return true;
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

    public bool TrySetTopmost(bool topmost)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // The floating level, no higher: above it, the view would have to tell input methods its level (the text
        // input client's windowLevel) so that their windows show above it.
        Msg.SendVoid(_window, Sel.Get("setLevel:"), topmost ? NS.FloatingWindowLevel : NS.NormalWindowLevel);
        // A window above the normal level otherwise follows the user to every desktop and leaves the Command+`
        // cycle; topmost, it stays an ordinary window apart from its level. (These are the normal level's defaults,
        // so they change nothing once it is back there.)
        var behavior = Msg.Send(_window, Sel.Get("collectionBehavior"));
        Msg.SendVoid(_window, Sel.Get("setCollectionBehavior:"), behavior | NS.WindowCollectionManaged | NS.WindowCollectionParticipatesInCycle);
        return true;
    }

    // The pointer's shape over the view, as the handler last set it.
    private PointerCursor _cursor;

    public void SetCursor(PointerCursor cursor)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_cursor == cursor) return;
        _cursor = cursor;
        // Shown at once only while the pointer is over the view; it is shown when the pointer comes in (cursorUpdate:).
        if (_pointer.IsHovering) ShowCursor();
    }

    /// <summary>
    /// Shows the view's cursor: when the pointer comes over the view (AppKit sends <c>cursorUpdate:</c> for the tracking
    /// area, and sets its own cursor again when the pointer leaves), and when it changes there.
    /// </summary>
    internal void ShowCursor()
    {
        if (_closed) return;
        var name = _cursor switch
        {
            PointerCursor.Text => "IBeamCursor",
            PointerCursor.PointingHand => "pointingHandCursor",
            PointerCursor.ResizeLeftRight => "resizeLeftRightCursor",
            PointerCursor.ResizeUpDown => "resizeUpDownCursor",
            _ => "arrowCursor",
        };
        Msg.SendVoid(Msg.Send(ObjCRuntime.GetClass("NSCursor"), Sel.Get(name)), Sel.Get("set"));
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

    /// <summary>The window to attach a file dialog to, once checked that one may be.</summary>
    private nint StartFilePanel()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_filePanel is { IsOpen: true }) throw new InvalidOperationException("A file dialog of this window is up already.");
        return _window;
    }

    private Task<T> ShowFilePanel<T>(MacFilePanel<T> panel)
    {
        _filePanel = panel;
        // The dialog has the keyboard now, also over focus the view held for automation.
        if (_heldFocus)
        {
            _heldFocus = false;
            UpdateFocus();
        }
        return panel.Result;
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
    private IRenderSurface CreateSurface() =>
        (_metalLayer ? MetalSurface.TryCreate(_layer) : null) ?? (IRenderSurface)new SoftwareSurface(_layer);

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
    }

    /// <summary>The system shows scroll bars another way now (see <see cref="MacPlatform.OnScrollerStyleChanged"/>).</summary>
    internal void OnScrollBarStyleChanged(ScrollBarStyle style)
    {
        if (_ready && !_closed) _handler.OnScrollBarStyleChanged(style);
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
        _handler.OnMetricsChanged(metrics);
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
        return new ViewMetrics(new Size((float)bounds.Width, (float)bounds.Height), scale > 0 ? scale : 1,
            new Thickness((float)insets.Left, (float)insets.Top, (float)insets.Right, (float)insets.Bottom), default);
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
        if (_overlaidTitleBar && button == PointerButtons.Primary)
        {
            // AppKit gives presses in the overlaid title bar to the content view: where the handler leaves them, the
            // view does what the title bar would have done. A press that moved the window may end in AppKit's own
            // tracking, its release never arriving here, so each press decides afresh.
            if (down) _pressMovesWindow = _handler.HitTestWindow(position) == WindowRegion.TitleBar;
            if (_pressMovesWindow)
            {
                if (!down) _pressMovesWindow = false;
                else if (clickCount == 2) TitleBarDoubleClicked();
                else Msg.SendVoid(_window, Sel.Get("performWindowDragWithEvent:"), e);
                return;
            }
        }
        if (down) _pointer.Pressed(button, position, type, modifiers, Msg.SendFloat(e, Sel.Get("pressure")), timestamp, clickCount);
        else _pointer.Released(button, position, type, modifiers, timestamp, clickCount);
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
        var type = EventTranslation.IsPen(e) ? PointerType.Pen : PointerType.Mouse;
        _pointer.Moved(EventTranslation.Position(e, _view), type, EventTranslation.Modifiers(Msg.Send(e, Sel.Get("modifierFlags"))),
            Msg.SendFloat(e, Sel.Get("pressure")), EventTranslation.Timestamp(e));
    }

    internal void OnMouseEntered(nint e, bool entered)
    {
        if (_closed) return;
        var position = EventTranslation.Position(e, _view);
        var modifiers = EventTranslation.Modifiers(Msg.Send(e, Sel.Get("modifierFlags")));
        if (entered)
        {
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

    internal void OnOcclusionChanged()
    {
        if (_closed) return;
        _occluded = (Msg.Send(_window, Sel.Get("occlusionState")) & NS.WindowOcclusionStateVisible) == 0;
        UpdateVisibility();
    }

    /// <summary>The window is visible when it is not occluded and the screens are shown (see <see cref="MacPlatform.ScreensShown"/>).</summary>
    internal void UpdateVisibility()
    {
        if (_closed) return;
        var visible = !_occluded && _platform.ScreensShown;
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
        _closed = true;
        _ready = false;
        _heldFocus = false;
        _sentButtons = PointerButtons.None;
        // The timer retains the view too.
        CancelFrameTimer();
        // A sheet still up ends with the window; its task completes with nothing.
        _filePanel?.Abandon(_window);
        _filePanel = null;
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
        try
        {
            _handler.OnClosed();
        }
        finally
        {
            CocoaClasses.View.ClearPeer(_view);
            Msg.SendVoid(_window, Sel.Get("setDelegate:"), 0);
            // The window may be closing from inside one of its own callbacks (a key or click that closes it, a frame):
            // AppKit still uses it until that returns, so it is released afterwards.
            _platform.ReleaseLater(_window);
            _platform.ReleaseLater(_view);
            _platform.ReleaseLater(_layer);
            _platform.OnViewClosed(this);
        }
    }
}
