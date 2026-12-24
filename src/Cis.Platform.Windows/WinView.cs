using Cis.Interop.Windows;
using static Cis.Interop.Windows.Taskbar;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>A window: a top-level Win32 window of the backend's class, whose client area the frames are drawn into.</summary>
/// <remarks>
/// <para>
/// Frames are paced by the platform's <see cref="FrameClock"/>, which ticks with the DWM's compositions while some view
/// asks for a frame, so an idle window costs nothing. On a tick the handler fills a scene, which the view's
/// <see cref="RenderLoop"/> renders on its thread.
/// </para>
/// <para>
/// While the window changes size (the user dragging its edge, or the app), the frame for the new size is produced
/// right away from the size message, synchronously: the UI thread waits for the render thread and shows the frame
/// before the message returns, so the content keeps up with the window's edge. Windows runs the drag in a modal loop
/// of its own, which still delivers the ticks and posted work, as they are messages to windows. While the UI thread
/// waits for the render thread (a synchronous frame, a paint, the view closing) it answers only the messages other
/// threads send it (<see cref="SentMessageWait"/>): the window procedure isn't run again in the middle of a frame.
/// </para>
/// <para>
/// Sizes and positions are kept in physical pixels, as Windows gives them; the handler hears logical units, at the
/// scale of the monitor the window is on (its DPI, which changes as it moves between monitors: the system then
/// proposes a size for the new scale, which the window takes, <c>WM_DPICHANGED</c>).
/// </para>
/// </remarks>
internal sealed unsafe partial class WinView : WindowTarget, IPlatformView
{
    private readonly WinPlatform _platform;
    private readonly IViewHandler _handler;
    private readonly RenderLoop _loop;
    private readonly PointerTracker _pointer;
    private readonly Action _requestAfterSkip;
    private readonly string _title;
    private readonly bool _borderless;
    private SoftwareWindowSurface? _software;

    private WindowAbilities _abilities;
    private Size _minSize;
    private Size _maxSize;
    private ViewMetrics _metrics;
    private uint _dpi = USER_DEFAULT_SCREEN_DPI;
    private ColorScheme? _appearance;
    private readonly bool _ready;
    private bool _closed;
    private bool _hidden;
    private bool _minimized;
    private bool _frameRequested;
    private long _scenesBusy;
    private bool _reportedVisible = true;
    // Whether the handler was told the view has the keyboard, and whether Windows gave the window the keyboard
    // (WM_SETFOCUS until WM_KILLFOCUS); the handler's focus is that or focus automation holds (WinView.Automation.cs).
    private bool _focused;
    private bool _keyboard;
    private bool _sizing;
    private bool _producing;
    private bool _resizedWhileProducing;
    private long _produced;
    private bool _topmost;
    private Rect _restoreBounds;
    private WindowPlacement? _toldPlacement;
    // The timer of the frame asked for at a time, and that time.
    private bool _frameTimer;
    private TimeSpan _frameDueAt;
    private PointerCursor _cursor = PointerCursor.Arrow;

    private const nuint FrameTimerId = 1;

    public WinView(WinPlatform platform, ViewOptions options, IViewHandler handler)
    {
        _platform = platform;
        _handler = handler;
        _pointer = new PointerTracker(handler);
        _requestAfterSkip = () =>
        {
            if (!_closed) RequestFrame();
        };
        _title = options.Title;
        _abilities = options.Abilities;
        _kind = options.Kind;
        _owner = OwnerOf(platform, options);
        // A popup window has no frame of the system's, whatever was asked.
        _borderless = options.Borderless || _kind == WindowKind.Popup;
        _titleBar = _borderless ? TitleBarStyle.Standard : options.TitleBar;
        // See-through only where the session can compose: whether the window has a surface of its own is decided now.
        _composed = (options.Transparent || options.Backdrop != WindowBackdrop.None || options.IgnoresPointer) && platform.CanCompose;
        _transparent = options.Transparent && _composed;
        _backdrop = _composed ? BackdropShown(options.Backdrop) : WindowBackdrop.None;
        _ignoresPointer = options.IgnoresPointer;
        _hidden = options.Hidden;
        CheckMinSize(options.MinSize, nameof(options));
        CheckMaxSize(options.MaxSize, nameof(options));
        _minSize = options.MinSize;
        _maxSize = options.MaxSize;
        _appearance = options.Appearance;

        var size = KeepToLimits(options.Placement?.Bounds.Size ?? options.Size);
        // The monitor it opens on: where the app kept it, if that is on a monitor still, else the main one; centered
        // in its work area unless placed.
        var placed = options.Placement is { } placement && OnSomeMonitor(new Rect(placement.Bounds.Position, size));
        var (monitor, _) = placed ? WinScreens.MonitorAt(options.Placement!.Value.Bounds.Position) : (WinScreens.Primary, 1f);
        _dpi = WinScreens.DpiOf(monitor);
        var scale = WinScreens.ScaleOf(_dpi);
        var outer = OuterRect(PhysicalSize(size, scale), _dpi);
        int x, y;
        if (placed)
        {
            var origin = WinScreens.ToPhysical(options.Placement!.Value.Bounds.Position);
            (x, y) = (origin.X + outer.Left, origin.Y + outer.Top);
        }
        else
        {
            var work = WinScreens.InfoOf(monitor).rcWork;
            x = work.Left + Math.Max(0, (work.Width - outer.Width) / 2);
            y = work.Top + Math.Max(0, (work.Height - outer.Height) / 2);
        }
        WindowClass.Create(this, _title, Style, ExStyle, x, y, outer.Width, outer.Height, _owner?.Handle ?? 0);
        WinPlatform.AllowTaskbarMessages(Handle);
        ApplyShape();
        _dpi = GetDpiForWindow(Handle);
        ApplyIcon();
        _metrics = ReadMetrics();
        _restoreBounds = ContentBounds();
        _loop = new RenderLoop(CreateSurface, OnSkipped, WinPlatform.ReportFailure, $"Cis render: {_title}", SentMessageWait.Wait);
        RegisterDropTarget();
        StartTextServices();
        ApplyAppearance(_appearance ?? _platform.ColorScheme);
        if (options.Placement is { IsMaximized: true } && HasStandardFrame) _ = ShowWindow(Handle, _hidden ? SW_HIDE : SW_SHOWMAXIMIZED);
        else if (!_hidden) ShowIn(activate: true);
        _minimized = IsIconic(Handle) != 0;
        // Into full screen once shown, from where it was kept (and maximized, if it was), where it goes back to.
        if (options.Placement is { IsFullScreen: true }) _ = TrySetFullScreen(true);

        // A new view requests its first frame itself; the handler hears nothing until CreateView returned.
        _frameRequested = true;
        _ready = true;
        _toldPlacement = Placement;
        _platform.WantFrames();
        _platform.Dispatcher.Post(SyncState);
    }

    // ---- what the window is ---------------------------------------------------------------------------------

    private uint Style
    {
        get
        {
            if (_borderless || _fullScreen) return WS_POPUP | WS_CLIPCHILDREN;
            var style = WS_OVERLAPPED | WS_CAPTION | WS_CLIPCHILDREN;
            if (!_buttonsHidden) style |= WS_SYSMENU;
            if ((_abilities & WindowAbilities.Resize) != 0) style |= WS_THICKFRAME;
            if ((_abilities & WindowAbilities.Minimize) != 0) style |= WS_MINIMIZEBOX;
            if ((_abilities & WindowAbilities.Maximize) != 0 && (_abilities & WindowAbilities.Resize) != 0) style |= WS_MAXIMIZEBOX;
            return style;
        }
    }

    /// <summary>The window's outer rectangle around a client area of <paramref name="client"/> pixels, relative to the client's origin.</summary>
    private RECT OuterRect(System.Drawing.Size client, uint dpi)
    {
        var rect = new RECT { Right = client.Width, Bottom = client.Height };
        _ = AdjustWindowRectExForDpi(&rect, Style, 0, ExStyle, dpi);
        // The content starts at the window's top in place of the caption (WinView.Frame.cs).
        if (OwnsCaption) rect.Top = 0;
        return rect;
    }

    private static System.Drawing.Size PhysicalSize(Size size, float scale) =>
        new(Math.Max(1, (int)MathF.Ceiling((size.Width * scale) - 1e-3f)), Math.Max(1, (int)MathF.Ceiling((size.Height * scale) - 1e-3f)));

    internal float Scale => WinScreens.ScaleOf(_dpi);

    /// <summary>
    /// Gives the window the app's icon at the sizes its DPI asks for (<see cref="WinAppIcon"/>): large for Alt+Tab and
    /// the taskbar, small for the title bar; none takes the system's.
    /// </summary>
    internal void ApplyIcon()
    {
        if (Handle == 0) return;
        var icons = _platform.AppIcon;
        _ = SendMessageW(Handle, WM_SETICON, ICON_BIG, icons.IconOf(GetSystemMetricsForDpi(SM_CXICON, _dpi)));
        _ = SendMessageW(Handle, WM_SETICON, ICON_SMALL, icons.IconOf(GetSystemMetricsForDpi(SM_CXSMICON, _dpi)));
    }

    /// <summary>The icons the window shows (<c>WM_GETICON</c>): large and small; 0 for none.</summary>
    internal (nint Big, nint Small) Icons =>
        (SendMessageW(Handle, WM_GETICON, ICON_BIG, 0), SendMessageW(Handle, WM_GETICON, ICON_SMALL, 0));

    private static bool OnSomeMonitor(Rect bounds)
    {
        foreach (var screen in WinScreens.Screens())
        {
            if (screen.Bounds.Intersects(bounds)) return true;
        }
        return false;
    }

    // ---- IPlatformView ------------------------------------------------------------------------------------

    public ViewMetrics Metrics => _metrics;

    public ColorScheme ColorScheme => _platform.ColorScheme;

    public void SetAppearance(ColorScheme? appearance)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_appearance == appearance) return;
        _appearance = appearance;
        ApplyAppearance(appearance ?? ColorScheme);
    }

    /// <summary>Has the DWM draw the title bar and frame light or dark.</summary>
    private void ApplyAppearance(ColorScheme scheme)
    {
        // A heads-up display's material is dark in either appearance, and its frame with it.
        var dark = scheme == ColorScheme.Dark || _backdrop == WindowBackdrop.Hud ? 1 : 0;
        _ = Dwm.DwmSetWindowAttribute(Handle, Dwm.DWMWA_USE_IMMERSIVE_DARK_MODE, &dark, sizeof(int));
    }

    public ScrollBarStyle ScrollBarStyle => _platform.ScrollBarStyle;

    /// <summary>The DWM's buttons are drawn under the client area, which covers them over an overlaid title bar (WinView.Frame.cs).</summary>
    public bool HandlerDrawsWindowButtons => _titleBar == TitleBarStyle.Overlay;

    public bool HandlerDrawsTitleBar => false;

    public bool ReducesMotion => _platform.ReducesMotion;

    /// <summary>A contrast theme with its colors while one is on, else the standard look (see <see cref="WinContrast"/>).</summary>
    public ContrastPreference Contrast => _platform.Contrast;

    /// <summary>Text size in the Accessibility settings, <c>UISettings.TextScaleFactor</c> (see <see cref="WinSettings"/>).</summary>
    public float TextScale => _platform.TextScale;

    /// <summary>The user switched between light and dark mode: the frame follows unless the app set the window's appearance, and the handler hears it.</summary>
    internal void OnSystemColorSchemeChanged(ColorScheme scheme)
    {
        if (_closed) return;
        if (_appearance is null) ApplyAppearance(scheme);
        if (_ready && !_platform.Failed) _handler.OnColorSchemeChanged(scheme);
    }

    internal void OnSystemReducesMotionChanged(bool reduces)
    {
        if (_ready && !_closed && !_platform.Failed) _handler.OnReducesMotionChanged(reduces);
    }

    internal void OnSystemContrastChanged(ContrastPreference contrast)
    {
        if (_ready && !_closed && !_platform.Failed) _handler.OnContrastChanged(contrast);
    }

    internal void OnSystemTextScaleChanged(float scale)
    {
        if (_ready && !_closed && !_platform.Failed) _handler.OnTextScaleChanged(scale);
    }

    internal void OnSystemScrollBarStyleChanged(ScrollBarStyle style)
    {
        if (_ready && !_closed && !_platform.Failed) _handler.OnScrollBarStyleChanged(style);
    }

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
        _platform.WantFrames();
    }

    public void RequestFrameAt(TimeSpan time)
    {
        if (_closed) return;
        var now = WinClock.Now;
        // Due by the next refresh: that refresh's frame is the one.
        if (time <= now + _platform.RefreshInterval)
        {
            RequestFrame();
            return;
        }
        if (_frameTimer && _frameDueAt <= time) return;
        _frameDueAt = time;
        _frameTimer = true;
        // A window's timer: its message comes in the system's modal loops too. Rounded up, so it isn't early.
        _ = SetTimer(Handle, FrameTimerId, (uint)Math.Ceiling((time - now).TotalMilliseconds), 0);
    }

    private void OnFrameTimer()
    {
        if (!_frameTimer) return;
        _ = KillTimer(Handle, FrameTimerId);
        _frameTimer = false;
        RequestFrame();
    }

    public bool TryResize(Size size)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (InFullScreenOrGoing) return false;
        size = KeepToLimits(size);
        if (_minimized || IsZoomed(Handle) != 0) _ = ShowWindow(Handle, SW_RESTORE);
        var outer = OuterRect(PhysicalSize(size, Scale), _dpi);
        _ = SetWindowPos(Handle, 0, 0, 0, outer.Width, outer.Height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        return true;
    }

    public WindowPlacement? Placement => new WindowPlacement(_restoreBounds, _fullScreen, IsZoomed(Handle) != 0, _minimized);

    public Rect? DesktopBounds => _hidden || _minimized ? null : ContentBounds();

    public bool TryMove(Point position)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (InFullScreenOrGoing) return false;
        if (_minimized || IsZoomed(Handle) != 0) _ = ShowWindow(Handle, SW_RESTORE);
        var (_, scale) = WinScreens.MonitorAt(position);
        var origin = new POINT { X = (int)MathF.Round(position.X * scale), Y = (int)MathF.Round(position.Y * scale) };
        var outer = OuterRect(new System.Drawing.Size(1, 1), _dpi);
        _ = SetWindowPos(Handle, 0, origin.X + outer.Left, origin.Y + outer.Top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        return true;
    }

    /// <summary>The app places popup windows here (<see cref="WinPlatform.PlacesPopupWindows"/>).</summary>
    public bool TryPlacePopup(PopupPosition position) => false;

    public bool TrySetMinSize(Size size)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        CheckMinSize(size, nameof(size));
        _minSize = size;
        GrowToLimits();
        return true;
    }

    public bool TrySetMaxSize(Size size)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        CheckMaxSize(size, nameof(size));
        _maxSize = size;
        GrowToLimits();
        return true;
    }

    /// <summary>Resizes the window into its limits, if it is outside them now.</summary>
    private void GrowToLimits()
    {
        var size = _metrics.Size;
        var kept = KeepToLimits(size);
        if (kept != size) TryResize(kept);
    }

    private static void CheckMinSize(Size size, string name)
    {
        if (!(size.Width >= 0) || !(size.Height >= 0) || !float.IsFinite(size.Width) || !float.IsFinite(size.Height))
            throw new ArgumentOutOfRangeException(name, size, "A minimum size is finite and not negative.");
    }

    private static void CheckMaxSize(Size size, string name)
    {
        if (!(size.Width > 0) || !(size.Height > 0)) throw new ArgumentOutOfRangeException(name, size, "A maximum size is positive.");
    }

    private Size EffectiveMaxSize => Size.Max(_maxSize, _minSize);

    private Size KeepToLimits(Size size) => Size.Min(Size.Max(size, _minSize), EffectiveMaxSize);

    public bool TrySetTopmost(bool topmost)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // A panel floats whatever it is asked; a popup window stays just above its owner.
        if (_kind != WindowKind.Standard) return true;
        _topmost = topmost;
        ApplyTopmost();
        return true;
    }

    private void ApplyTopmost() =>
        _ = SetWindowPos(Handle, _topmost || _kiosk ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    public bool TrySetAbilities(WindowAbilities abilities)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        _abilities = abilities;
        if (!_borderless) RefreshStyle();
        return true;
    }

    /// <summary>Gives the window the style it has now (<see cref="Style"/>), its frame drawn anew.</summary>
    /// <remarks>What Windows itself keeps there stays: whether it shows, is maximized or minimized, and is held by a dialog.</remarks>
    private void RefreshStyle()
    {
        const uint State = WS_VISIBLE | WS_MAXIMIZE | WS_MINIMIZE | WS_DISABLED;
        _ = SetWindowLongPtrW(Handle, GWL_STYLE, (nint)(Style | ((uint)GetWindowLongPtrW(Handle, GWL_STYLE) & State)));
        _ = SetWindowPos(Handle, 0, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    public bool TrySetMinimized(bool minimized)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // A panel or a window without a frame can't be minimized.
        if (!HasStandardFrame) return false;
        if (minimized == _minimized) return true;
        // Posted, as the change is told only after this returned.
        _platform.Dispatcher.Post(() =>
        {
            if (!_closed) _ = ShowWindow(Handle, minimized ? SW_MINIMIZE : SW_RESTORE);
        });
        return true;
    }

    public bool TrySetMaximized(bool maximized)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!HasStandardFrame || InFullScreenOrGoing || ((_abilities & WindowAbilities.Resize) == 0 && maximized)) return false;
        _ = ShowWindow(Handle, maximized ? SW_SHOWMAXIMIZED : SW_RESTORE);
        return true;
    }

    public bool IsHidden => _hidden;

    public bool TrySetHidden(bool hidden)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // Not hidden by the app, the window may still be hidden by its launcher (the show command a process is started
        // with, which Windows applies to its first window): shown, it shows.
        // Hidden with its owner or the app, it shows as they do.
        if (hidden == _hidden && (hidden || IsWindowVisible(Handle) != 0 || _hiddenWithOwner || _hiddenWithApp || _showWhenDrawn)) return true;
        _hidden = hidden;
        if (hidden)
        {
            _hiddenWithOwner = false;
            _hiddenWithApp = false;
            HideOut();
        }
        else
        {
            ShowIn(activate: false);
        }
        ReportVisibility();
        return true;
    }

    public bool TryActivate()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // A popup window never takes the keyboard.
        if (_kind == WindowKind.Popup) return false;
        // A view whose owner is hidden comes forward with it.
        if (_owner is { HidesOwned: true } owner) _ = owner.TryActivate();
        _hidden = false;
        _hiddenWithApp = false;
        ShowIn(activate: true);
        _ = SetForegroundWindow(Handle);
        ReportVisibility();
        return true;
    }

    public bool TrySetRepresentedFile(string? path) => false;

    public bool TrySetDocumentEdited(bool edited) => false;

    public bool TryAddTab(IPlatformView view) => false;

    public Screen? Screen
    {
        get
        {
            var monitor = MonitorFromWindow(Handle, MONITOR_DEFAULTTONEAREST);
            var info = WinScreens.InfoOf(monitor);
            var device = new string(info.szDevice);
            foreach (var screen in WinScreens.Screens())
            {
                if (screen.Id == device) return screen;
            }
            return null;
        }
    }

    // The cursor made of the image the view's shows, and the scale it was made at; 0 while it shows none.
    private nint _imageCursor;
    private float _imageCursorScale;

    public void SetCursor(PointerCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (_cursor == cursor) return;
        var old = _imageCursor;
        _imageCursor = 0;
        _cursor = cursor;
        // Shown now if the pointer is over the content; WM_SETCURSOR keeps it as it moves.
        if (_pointer.IsHovering && !_closed) ShowCursor();
        // Only once another shows: the system mustn't lose one it is showing.
        if (old != 0) _ = DestroyIcon(old);
    }

    private void ShowCursor()
    {
        if (_pointerLock == PointerLock.Locked)
        {
            User32.SetCursor(0);
            return;
        }
        if (_cursor.Shape != CursorShape.Image)
        {
            User32.SetCursor(WinCursors.OfShape(_cursor.Shape));
            return;
        }
        var old = _imageCursor;
        if (old == 0 || _imageCursorScale != _metrics.Scale)
        {
            _imageCursor = WinCursors.CreateFromImage(_cursor, _metrics.Scale);
            _imageCursorScale = _metrics.Scale;
        }
        else
        {
            old = 0;
        }
        User32.SetCursor(_imageCursor != 0 ? _imageCursor : WinCursors.OfShape(CursorShape.Arrow));
        if (old != 0) _ = DestroyIcon(old);
    }

    /// <inheritdoc/>
    /// <remarks>Windows' share sheet for the window (<see cref="WinShareSheet"/>), which Windows places itself: the anchor isn't used.</remarks>
    public Task<string?> ShareAsync(ShareContent content, Rect anchor)
    {
        ArgumentNullException.ThrowIfNull(content);
        content.Validate();
        ObjectDisposedException.ThrowIf(_closed, this);
        _platform.Dispatcher.VerifyAccess();
        if (!SupportsSharing) return Task.FromResult<string?>(null);
        _shareSheet ??= new WinShareSheet(_platform.Dispatcher, Handle, _title);
        return _shareSheet.Share(content);
    }

    public bool SupportsSharing => s_supportsSharing.Value;

    private static readonly Lazy<bool> s_supportsSharing = new(() => WinShareSheet.IsAvailable);

    /// <inheritdoc/>
    /// <remarks>False: Windows has no dictionary of its own that apps show over a word (as macOS's Look Up).</remarks>
    public bool SupportsLookUp => false;

    /// <inheritdoc/>
    public bool SupportsEmojiPanel => true;

    /// <inheritdoc/>
    /// <remarks>
    /// The panel has no call to open it: it opens as the user opens it, with Windows and period, sent to the system as
    /// the keyboard sends them (as Chromium does for its apps' Emoji command). So only while the window is the one in
    /// front, whose text the panel then types into; a modifier the user still holds from the shortcut that asked is let
    /// go first, which would make other keys of them.
    /// </remarks>
    public bool TryShowEmojiPanel()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        _platform.Dispatcher.VerifyAccess();
        if (_textInput is null || _textInputOptions.IsReadOnly || User32.GetForegroundWindow() != Handle) return false;
        return Keyboard.Send(User32.VK_LWIN, User32.VK_OEM_PERIOD);
    }

    public bool IsTransparent => _transparent;

    public WindowBackdrop Backdrop => _backdrop;

    public bool TryLookUp(LookUpText text) => false;

    /// <inheritdoc/>
    /// <remarks>Windows.Data.Pdf, which reads and draws the document, is every Windows 10's and later.</remarks>
    public bool SupportsPrinting => true;

    /// <summary>Asks the handler whether the window may close, as the user closing it does; true once closed already.</summary>
    internal bool AskToClose() => _closed || _platform.Failed || _handler.OnCloseRequested();

    public void Dispose()
    {
        if (_closed) return;
        Destroy();
    }

    /// <summary>
    /// Destroys the window, its render thread stopped first: a renderer must not be making or using the window's swap
    /// chain while the window goes (DXGI refuses a window being destroyed, E_ACCESSDENIED). WM_DESTROY tears the rest
    /// of the view down (<see cref="OnDestroying"/>), and stops the render thread itself when something else destroyed
    /// the window.
    /// </summary>
    private void Destroy()
    {
        // The windows it owns close first, as their owner is still there (and their render threads stop before
        // Windows destroys their windows with it).
        CloseOwned();
        TakeOutWebViews();
        _loop.Dispose();
        _ = DestroyWindow(Handle);
    }

    // ---- frames --------------------------------------------------------------------------------------------

    /// <summary>A refresh: produces the frame asked for, if any. Whether the view still wants refreshes.</summary>
    internal bool OnTick(in FrameTiming timing)
    {
        if (_closed || !_ready) return false;
        if (!_frameRequested) return false;
        // A popup window waiting to show produces the frame it waits for (see WinView.Shapes).
        if (!Visible && !_showWhenDrawn) return true;
        ProduceFrame(timing.TargetTime, synchronous: _sizing);
        return _frameRequested;
    }

    /// <param name="followUp">This frame shows a size the handler set while producing the previous one.</param>
    private void ProduceFrame(TimeSpan targetTime, bool synchronous, bool followUp = false)
    {
        // The handler resized the window while producing a frame: Windows reports the new size right away, inside
        // OnFrame. That frame is finished first; the new size gets its synchronous frame right after.
        if (_producing)
        {
            _resizedWhileProducing |= synchronous;
            return;
        }
        if (synchronous) _loop.WaitIdle();
        // Both scenes busy: the render thread is behind; the request stays and the next refresh tries again.
        if (!_loop.TryGetFreeScene(out var scene))
        {
            Interlocked.Increment(ref _scenesBusy);
            return;
        }

        _frameRequested = false;
        Interlocked.Increment(ref _produced);
        var metrics = _metrics;
        Rect? damage;
        _producing = true;
        try
        {
            damage = _handler.OnFrame(scene, new FrameTiming(targetTime, _platform.RefreshInterval));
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
        if (_showWhenDrawn) ShowDrawn();
        if (_resizedWhileProducing && !_closed)
        {
            _resizedWhileProducing = false;
            // One follow-up only: a handler that resizes on every frame gets its next size at the next refresh.
            if (followUp) RequestFrame();
            else ProduceFrame(targetTime, synchronous: true, followUp: true);
        }
    }

    /// <summary>The refreshes since this was last asked that found both scenes still with the render thread, and starts over (the window tests report it).</summary>
    internal long TakeScenesBusy() => Interlocked.Exchange(ref _scenesBusy, 0);

    /// <summary>How long the render thread took to draw and show the latest frame (the window tests report it).</summary>
    internal TimeSpan LastRenderTime => _loop.LastRenderTime;

    /// <summary>Waits until the render thread drew and showed every frame produced so far (for the window tests, which read the window's pixels).</summary>
    internal void WaitUntilRendered() => _loop.WaitIdle();

    /// <summary>Called on the render thread when a frame could not be shown: the window catches up with a new frame.</summary>
    private void OnSkipped() => _platform.Dispatcher.Post(_requestAfterSkip);

    /// <summary>
    /// Creates the renderer, on the render thread: Direct3D 11 where a device can be made, else the CPU renderer. A
    /// surface made again after a lost device follows the same rule.
    /// </summary>
    private IRenderSurface CreateSurface()
    {
        if (_platform.UsesGpu && D3D11WindowSurface.TryCreate(Handle, _composed) is { } gpu)
        {
            // Nothing for WM_PAINT to copy: the compositor keeps the swap chain's last frame.
            Volatile.Write(ref _software, null);
            return gpu;
        }
        var surface = new SoftwareWindowSurface(Handle, _composed);
        // A composed window's frames are kept by the compositor too.
        Volatile.Write(ref _software, _composed ? null : surface);
        return surface;
    }

    /// <summary>The system lost what the window showed (<c>WM_PAINT</c>): shows the last frame again.</summary>
    private void OnPaint()
    {
        PAINTSTRUCT paint;
        var hdc = BeginPaint(Handle, &paint);
        try
        {
            if (hdc == 0 || Volatile.Read(ref _software) is not { } software) return;
            _loop.WaitIdle();
            software.Paint(hdc);
        }
        finally
        {
            _ = EndPaint(Handle, &paint);
        }
    }

    // ---- geometry ------------------------------------------------------------------------------------------

    private ViewMetrics ReadMetrics()
    {
        RECT client;
        _ = GetClientRect(Handle, &client);
        var scale = Scale;
        // An overlaid title bar's strip, which full screen has none of.
        var safeArea = _titleBar == TitleBarStyle.Overlay && !_fullScreen ? new Thickness(0, CaptionStrip / scale, 0, 0) : default;
        return new ViewMetrics(new Size(client.Width / scale, client.Height / scale), scale, safeArea, default);
    }

    /// <summary>Where the content is on the desktop, in logical units, by the monitor it is on.</summary>
    private Rect ContentBounds()
    {
        RECT client;
        _ = GetClientRect(Handle, &client);
        var origin = new POINT();
        _ = ClientToScreen(Handle, &origin);
        var scale = Scale;
        return new Rect(origin.X / scale, origin.Y / scale, client.Width / scale, client.Height / scale);
    }

    /// <summary>The client area's size or the window's DPI changed.</summary>
    private void OnGeometryChanged()
    {
        if (!_ready || _closed) return;
        var metrics = ReadMetrics();
        if (metrics == _metrics || metrics.Size.Width <= 0 || metrics.Size.Height <= 0) return;
        _metrics = metrics;
        if (!_platform.Failed) _handler.OnMetricsChanged(metrics);
        if (_closed) return;
        TellPlacement();
        if (_closed) return;
        _frameRequested = true;
        // Draw the new size now, before the size message returns, so the content keeps up with the window's edge.
        if (Visible) ProduceFrame(WinClock.Now + _platform.RefreshInterval, synchronous: true);
        _platform.WantFrames();
    }

    /// <summary>The window moved or changed state: the bounds it goes back to follow it while it is neither maximized, minimized nor in full screen.</summary>
    private void OnMovedOrSized()
    {
        if (!_ready || _closed) return;
        if (!_minimized && !_fullScreen && IsZoomed(Handle) == 0) _restoreBounds = ContentBounds();
        MoveOwned();
        HoldPointer();
        TellPagesMoved();
        TellPlacement();
    }

    private void TellPlacement()
    {
        if (Placement is not { } placement || placement == _toldPlacement || _platform.Failed) return;
        _toldPlacement = placement;
        _handler.OnPlacementChanged(placement);
    }

    // ---- visibility and focus ------------------------------------------------------------------------------

    /// <summary>Whether anything of the window can be seen: shown and not minimized.</summary>
    /// <remarks>A window wholly covered by others isn't told apart: Windows says nothing of it (it keeps getting frames).</remarks>
    private bool Visible => !_hidden && !_minimized && !_cloaked && IsWindowVisible(Handle) != 0;

    // Whether the DWM cloaks the window: shown, but none of it drawn (on another virtual desktop).
    private bool _cloaked;

    /// <summary>The DWM cloaked or uncloaked the window (<c>EVENT_OBJECT_CLOAKED</c>): what it says now is read.</summary>
    internal void OnCloakChanged()
    {
        if (_closed) return;
        _cloaked = IsCloaked();
        ReportVisibility();
    }

    private bool IsCloaked()
    {
        uint cloaked = 0;
        return Dwm.DwmGetWindowAttribute(Handle, Dwm.DWMWA_CLOAKED, &cloaked, sizeof(uint)) >= 0 && cloaked != 0;
    }

    /// <summary>
    /// What the view and the system say of the window now, for diagnostics: hidden by the app or minimized, and what
    /// Windows says (visible, minimized, the way it is shown, cloaked by the DWM).
    /// </summary>
    internal string DescribeVisibility()
    {
        var placement = new WINDOWPLACEMENT { length = (uint)sizeof(WINDOWPLACEMENT) };
        _ = GetWindowPlacement(Handle, &placement);
        uint cloaked = 0;
        _ = Dwm.DwmGetWindowAttribute(Handle, Dwm.DWMWA_CLOAKED, &cloaked, sizeof(uint));
        return $"{(Visible ? "visible" : "hidden")}: {(_hidden ? "hidden by the app" : "not hidden by the app")}, {(_minimized ? "minimized" : "not minimized")}, {(_cloaked ? "cloaked" : "not cloaked")}; " +
            $"Windows: IsWindowVisible {IsWindowVisible(Handle)}, IsIconic {IsIconic(Handle)}, showCmd {placement.showCmd}, cloaked {cloaked}";
    }

    private void ReportVisibility()
    {
        if (!_ready || _closed || _platform.Failed) return;
        var visible = Visible;
        if (visible == _reportedVisible) return;
        _reportedVisible = visible;
        _handler.OnVisibilityChanged(visible);
        // A frame asked for while hidden is produced once it shows.
        if (visible && _frameRequested) _platform.WantFrames();
    }

    /// <summary>
    /// Windows gave the window the keyboard or took it away. Focus automation held (<see cref="InputFocus.Held"/>) ends
    /// when Windows gives the keyboard to this window, which then has it as the platform's, or to another of the app.
    /// </summary>
    private void OnKeyboard(bool keyboard)
    {
        _keyboard = keyboard;
        if (keyboard)
        {
            _heldFocus = false;
            _platform.ReleaseHeldFocus(this);
        }
        UpdateFocus();
    }

    /// <summary>Tells the handler whether the view has the keyboard: Windows' focus, or focus automation holds.</summary>
    private void UpdateFocus()
    {
        var focused = _keyboard || _heldFocus;
        if (!_ready || _closed || focused == _focused || _platform.Failed) return;
        _focused = focused;
        if (!focused)
        {
            _pointer.Cancel(WinClock.Now);
            _penInContact = false;
            CancelTouches(WinClock.Now);
            EndPointerLock();
            if (_closed) return;
        }
        _handler.OnFocusChanged(focused);
    }

    /// <summary>Tells the handler what changed while it couldn't hear it (during CreateView).</summary>
    private void SyncState()
    {
        if (_closed) return;
        _cloaked = IsCloaked();
        ReportVisibility();
        OnKeyboard(GetFocus() == Handle);
    }

    // ---- messages ------------------------------------------------------------------------------------------

    protected internal override nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        if (HandleFrame(message, wParam, lParam, out var frameResult)) return frameResult;
        if (HandleAccessibility(message, wParam, lParam, out var accessibilityResult)) return accessibilityResult;
        if (message == WinPlatform.TaskbarButtonCreatedMessage && message != 0)
        {
            _platform.OnTaskbarButtonCreated(hwnd);
            OnTaskbarButtonForThumbnail();
            // Made anew as Explorer restarts, for a window left out of it too.
            if (!_listed) _platform.Tile?.ShowButton(hwnd, false);
            return 0;
        }
        switch (message)
        {
            case WM_PAINT:
                OnPaint();
                return 0;
            case WM_ERASEBKGND:
                // Frames cover the client area: nothing to erase.
                return 1;
            case WM_SIZE:
                _minimized = wParam == SIZE_MINIMIZED;
                OnGeometryChanged();
                OnMovedOrSized();
                ReportVisibility();
                return 0;
            case WM_MOVE:
                OnMovedOrSized();
                return 0;
            case WM_SHOWWINDOW when wParam != 0 && lParam == SW_PARENTOPENING && (_hidden || _hiddenWithOwner || _hiddenWithApp):
                // The owner is restored, and Windows shows again what it hid as the owner was minimized, even a window
                // hidden since: left out of the default handling, it stays hidden.
                return 0;
            case WM_SHOWWINDOW:
                _platform.Dispatcher.Post(ReportVisibilityLater);
                break;
            case WM_DPICHANGED:
                {
                    _dpi = (uint)(wParam & 0xFFFF);
                    ApplyIcon();
                    var suggested = (RECT*)lParam;
                    // In full screen, moved to another monitor: it covers that one.
                    if (_fullScreen) CoverMonitor(MonitorFromRect(suggested, MONITOR_DEFAULTTONEAREST));
                    else _ = SetWindowPos(hwnd, 0, suggested->Left, suggested->Top, suggested->Width, suggested->Height, SWP_NOZORDER | SWP_NOACTIVATE);
                    OnGeometryChanged();
                    return 0;
                }
            case WM_DISPLAYCHANGE when _fullScreen:
                // The monitors' resolution or arrangement changed: it covers its monitor as it is now.
                CoverMonitor(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST));
                break;
            case WM_GETMINMAXINFO:
                // In full screen it is its monitor's size, whatever the app's limits.
                if (_ready && !_fullScreen) LimitTracking((MINMAXINFO*)lParam);
                return 0;
            case WM_SIZING when _aspectRatio is { } ratio:
                KeepRatio(ratio, wParam, (RECT*)lParam);
                return 1;
            case WM_ENTERSIZEMOVE:
                _sizing = true;
                return 0;
            case WM_EXITSIZEMOVE:
                _sizing = false;
                HoldPointer();
                ReleaseKeysLetGo();
                return 0;
            case WM_EXITMENULOOP:
                // The window menu (Alt and Space) took the keys while it was open: Alt's release among them.
                ReleaseKeysLetGo();
                return 0;
            case WM_SETFOCUS:
                OnKeyboard(true);
                if (!_closed) ReleaseKeysLetGo();
                if (!_closed) ReturnKeyboardToPage();
                return 0;
            case WM_KILLFOCUS:
                // To a page in it, the keyboard is the view's still.
                if (!IsPageWindow((nint)wParam)) OnKeyboard(false);
                return 0;
            case WM_ACTIVATEAPP:
                _platform.OnActivateApp(wParam != 0);
                return 0;
            case WM_ACTIVATE when (wParam & 0xFFFF) != WA_INACTIVE:
                _platform.OnViewActivated(this);
                break;
            case WM_NCACTIVATE when _backdrop != WindowBackdrop.None && _kind != WindowKind.Standard:
                // A panel's material stays as it is in front, as on macOS, where it is active whether the app is or not:
                // the DWM draws a window's material as its frame is drawn, a solid color while inactive.
                return DefWindowProcW(hwnd, message, 1, lParam);
            case WM_MOUSEACTIVATE when _kind == WindowKind.Popup:
                // A press on a popup window leaves its owner active, with the keyboard.
                return MA_NOACTIVATE;
            case WM_TIMER when wParam == FrameTimerId:
                OnFrameTimer();
                return 0;
            case WM_SETCURSOR when SignedLow(lParam) == HTCLIENT:
                ShowCursor();
                return 1;
            case WM_CLOSE:
                if (AskToClose()) Destroy();
                return 0;
            case WM_COMMAND when (wParam >> 16 & 0xFFFF) == Taskbar.THBN_CLICKED:
                OnThumbnailButton((int)(wParam & 0xFFFF));
                return 0;
            case WM_DESTROY:
                OnDestroying();
                return 0;
        }
        if (HandleInput(message, wParam, lParam, out var result)) return result;
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private void ReportVisibilityLater()
    {
        if (!_closed) ReportVisibility();
    }

    /// <summary>Keeps the user's resizing within the minimum and maximum sizes, at the window's scale.</summary>
    private void LimitTracking(MINMAXINFO* info)
    {
        var scale = Scale;
        if (_minSize.Width > 0 || _minSize.Height > 0)
        {
            var min = OuterRect(PhysicalSize(Size.Max(_minSize, new Size(1, 1)), scale), _dpi);
            info->ptMinTrackSize = new POINT { X = Math.Max(info->ptMinTrackSize.X, min.Width), Y = Math.Max(info->ptMinTrackSize.Y, min.Height) };
        }
        var max = EffectiveMaxSize;
        if (float.IsFinite(max.Width) || float.IsFinite(max.Height))
        {
            var limit = new Size(float.IsFinite(max.Width) ? max.Width : 1 << 15, float.IsFinite(max.Height) ? max.Height : 1 << 15);
            var outer = OuterRect(PhysicalSize(limit, scale), _dpi);
            if (float.IsFinite(max.Width)) info->ptMaxTrackSize.X = outer.Width;
            if (float.IsFinite(max.Height)) info->ptMaxTrackSize.Y = outer.Height;
        }
    }

    /// <summary>The window is being destroyed: its render thread stops and the handler hears it closed.</summary>
    private void OnDestroying()
    {
        if (_closed) return;
        ReleasePointerLock();
        _closed = true;
        TakeOutWebViews();
        LeaveOwner();
        if (_frameTimer) _ = KillTimer(Handle, FrameTimerId);
        _frameTimer = false;
        if (_imageCursor != 0) _ = DestroyIcon(_imageCursor);
        _imageCursor = 0;
        _loop.Dispose();
        RevokeDropTarget();
        _textStore?.Close();
        _textStore = null;
        EndAccessibility();
        AbandonDialog();
        _shareSheet?.Close();
        _shareSheet = null;
        _platform.InAppDrag?.Closed(_handler);
        try
        {
            _handler.OnClosed();
        }
        finally
        {
            _platform.OnViewClosed(this);
        }
    }
}
