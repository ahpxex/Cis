using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// A window: an xdg-shell toplevel whose surface the frames are drawn into, by the view's <see cref="RenderLoop"/> on
/// its thread.
/// </summary>
/// <remarks>
/// <para>
/// The compositor decides the window's size and state: it sends a configure (a size, maximized, full screen, active,
/// suspended), which the view acknowledges and answers with a frame of that size. A size of 0 leaves it to the window,
/// which keeps the size it has. The frame for a new size is produced synchronously, the UI thread waiting for the render
/// thread, so the buffer that answers the configure is of the new size.
/// </para>
/// <para>
/// Frames are paced by frame callbacks: producing a frame asks for one, which the compositor sends when it is a good
/// time for the next; a window it doesn't show gets none, and draws nothing until it is shown. A frame the render
/// thread couldn't show (no buffer to draw into, a lost device) commits nothing, so its callback never comes: the
/// view stops waiting for it and asks again.
/// </para>
/// <para>
/// Sizes are logical units; the surface's buffers are larger by the scale: a fractional one from
/// <c>wp_fractional_scale_v1</c>, with a viewport mapping the buffer onto the logical size, or else the integer one the
/// compositor prefers for the surface (<c>preferred_buffer_scale</c>), or the highest of the outputs it is on.
/// </para>
/// <para>
/// Where the compositor draws the window's frame and title bar (<c>xdg-decoration</c>, server side) it does; else the
/// handler draws the title bar and the window moves and resizes itself through the compositor (see LinuxView.Frame.cs).
/// </para>
/// </remarks>
internal sealed unsafe partial class LinuxView : IPlatformView, XdgSurface.IEvents, XdgToplevel.IEvents, WlSurface.IEvents,
    WpFractionalScaleV1.IEvents, ZxdgToplevelDecorationV1.IEvents
{
    private readonly LinuxPlatform _platform;
    private readonly WaylandConnection _wayland;
    private readonly IViewHandler _handler;
    private readonly RenderLoop _loop;
    private readonly PointerTracker _pointer;
    private readonly string _title;
    private readonly HashSet<nint> _outputs = [];
    private readonly FrameCallbacks _callbacks;
    private readonly bool _transparent;
    private readonly bool _ignoresPointer;

    private nint _surface;
    private nint _xdgSurface;
    private nint _toplevel;
    private nint _decoration;
    private nint _viewport;
    private nint _fractionalScale;

    private WindowAbilities _abilities;
    private Size _minSize;
    private Size _maxSize;
    private ViewMetrics _metrics;
    // The size the window keeps when the compositor leaves it to the window (a configure of 0), in logical units.
    private Size _size;
    // The size it has, or last had, floating: neither maximized nor in full screen.
    private Size _floatingSize;
    private readonly List<Size> _ownSizes = [];
    private int _scale120;
    private int _bufferScale = 1;
    // The size and corners the opaque region was last set for: the whole surface of a view that isn't transparent, less its corners.
    private (Size Size, bool Rounded) _opaque;

    private bool _closed;
    private bool _hidden;
    private bool _mapped;
    private bool _configured;
    private bool _frameRequested;
    private bool _awaitingFrame;
    private bool _producing;
    // Whether the frame being rendered may be committed to the surface: read by the render thread.
    private bool _presenting;
    private long _produced;

    // What the latest configure said, applied when its xdg_surface.configure comes.
    private int _pendingWidth;
    private int _pendingHeight;
    private bool _pendingMaximized;
    private bool _pendingFullScreen;
    private bool _pendingActivated;
    private bool _pendingSuspended;

    private bool _maximized;
    private bool _fullScreen;
    private bool _activated;
    private bool _suspended;
    private bool _reportedVisible;
    private bool _focused;
    // Whether the compositor's keyboard is on the window.
    private bool _keyboard;
    private PointerCursor _cursor = PointerCursor.Arrow;

    public LinuxView(LinuxPlatform platform, ViewOptions options, IViewHandler handler)
    {
        _platform = platform;
        _wayland = platform.Wayland;
        _handler = handler;
        _pointer = new PointerTracker(handler);
        _callbacks = new FrameCallbacks(this);
        _title = options.Title;
        Kind = options.Kind;
        _transparent = options.Transparent;
        _ignoresPointer = options.IgnoresPointer;
        _abilities = options.Abilities;
        CheckLimits(options.MinSize, options.MaxSize);
        _minSize = options.MinSize;
        _maxSize = options.MaxSize;
        _hidden = options.Hidden;
        _owner = OwnerOf(platform, options);
        if (Kind == WindowKind.Popup && _owner is null) throw new ArgumentException("A popup window has an owner: an open view of the same platform.", nameof(options));
        _clientSide = IsClientSide(options, _wayland.DecorationManager != 0);
        _drawsTitleBar = DrawsTitleBar(options, _clientSide);
        _hasEdge = _clientSide && Kind != WindowKind.Popup && !options.Borderless && !_transparent && WindowShadow.IsAvailable(_wayland);
        _movesFromAnywhere = (options.TitleBar == TitleBarStyle.None || options.Borderless) && options.Kind != WindowKind.Popup;
        _size = KeepToLimits(options.Placement?.Bounds.Size ?? options.Size);
        _floatingSize = _size;
        _metrics = new ViewMetrics(_size, 1, SafeArea, default);

        _surface = WlCompositor.CreateSurface(_wayland.Compositor);
        WlSurface.Listen(_surface, this);
        // The pointer passes through a view that ignores it: nothing of it takes input.
        if (_ignoresPointer) SetInputRegion(0, 0, 0, 0);
        if (_wayland.FractionalScaleManager != 0 && _wayland.Viewporter != 0)
        {
            _viewport = WpViewporter.GetViewport(_wayland.Viewporter, _surface);
            _fractionalScale = WpFractionalScaleManagerV1.GetFractionalScale(_wayland.FractionalScaleManager, _surface);
            WpFractionalScaleV1.Listen(_fractionalScale, this);
        }
        _loop = new RenderLoop(CreateSurface, OnSkipped, LinuxPlatform.ReportFailure, $"Cis render: {_title}");
        platform.OnViewOpened(this);
        // A popup window isn't among the windows its owner hides and shows: it is dismissed as its owner hides, and
        // shown beside a parent that shows.
        if (Kind != WindowKind.Popup) _owner?._owned.Add(this);
        // A window shown while its owner is hidden waits for the owner, as it would have hidden with it.
        if (!_hidden && Kind != WindowKind.Popup && _owner is { HidesOwned: true }) _hiddenWithOwner = true;
        else if (!_hidden) Map(options.Placement);
        // A new view requests its first frame itself; the handler hears nothing until CreateView returned.
        _frameRequested = true;
    }

    /// <summary>What kind of window it is.</summary>
    public WindowKind Kind { get; }

    /// <summary>Whether the compositor says the window is the active one (it has the keyboard, or would).</summary>
    public bool IsActivated => _activated;

    /// <summary>The <c>wl_surface</c>.</summary>
    internal nint Surface => _surface;

    /// <summary>The <c>xdg_toplevel</c>, while mapped.</summary>
    internal nint Toplevel => _toplevel;

    /// <summary>Whether the surface has its window role (it is shown, or asked to be).</summary>
    internal bool IsMapped => _mapped;

    /// <summary>
    /// Gives the surface its role and asks the compositor to show it: its first configure comes, which the first frame
    /// answers.
    /// </summary>
    private void Map(WindowPlacement? placement)
    {
        if (Kind == WindowKind.Popup)
        {
            MapPopup();
            return;
        }
        _xdgSurface = XdgWmBase.GetXdgSurface(_wayland.WmBase, _surface);
        XdgSurface.Listen(_xdgSurface, this);
        _toplevel = XdgSurface.GetToplevel(_xdgSurface);
        XdgToplevel.Listen(_toplevel, this);
        XdgToplevel.SetTitle(_toplevel, _title);
        XdgToplevel.SetAppId(_toplevel, LinuxApp.Id);
        ParentToplevels();
        ApplyLimits();
        // Without a decoration object, the compositor draws none: the protocol's default is the client's own.
        if (_wayland.DecorationManager != 0 && !_clientSide)
        {
            _decoration = ZxdgDecorationManagerV1.GetToplevelDecoration(_wayland.DecorationManager, _toplevel);
            ZxdgToplevelDecorationV1.Listen(_decoration, this);
            ZxdgToplevelDecorationV1.SetMode(_decoration, ZxdgToplevelDecorationV1.Mode.ServerSide);
        }
        if (placement is { IsMaximized: true }) XdgToplevel.SetMaximized(_toplevel);
        if (placement is { IsFullScreen: true }) XdgToplevel.SetFullscreen(_toplevel, 0);
        _configured = false;
        WlSurface.Commit(_surface);
        _mapped = true;
        _platform.OnViewMapped(this);
    }

    /// <summary>Takes the surface's role away: the window disappears until mapped again, the popups beside it first.</summary>
    private void Unmap()
    {
        if (!_mapped) return;
        DismissPopupsOn();
        if (_closed) return;
        _loop.WaitIdle();
        DropShadow();
        if (_popup != 0)
        {
            UnmapPopup();
        }
        else
        {
            Unexport();
            if (_decoration != 0) ZxdgToplevelDecorationV1.Destroy(_decoration);
            _decoration = 0;
            XdgToplevel.Destroy(_toplevel);
            _toplevel = 0;
        }
        XdgSurface.Destroy(_xdgSurface);
        _xdgSurface = 0;
        WlSurface.Attach(_surface, 0, 0, 0);
        WlSurface.Commit(_surface);
        _mapped = false;
        _configured = false;
        _callbacks.Forget();
        _awaitingFrame = false;
        ReportVisibility();
    }

    // ---- configure --------------------------------------------------------------------------------------------

    void XdgToplevel.IEvents.Configure(nint proxy, int width, int height, ReadOnlySpan<byte> states)
    {
        _pendingWidth = width;
        _pendingHeight = height;
        _pendingMaximized = _pendingFullScreen = _pendingActivated = _pendingSuspended = false;
        _pendingTiled = XdgToplevel.ResizeEdge.None;
        for (var i = 0; i + 4 <= states.Length; i += 4)
        {
            switch ((XdgToplevel.State)BitConverter.ToUInt32(states.Slice(i, 4)))
            {
                case XdgToplevel.State.Maximized:
                    _pendingMaximized = true;
                    break;
                case XdgToplevel.State.Fullscreen:
                    _pendingFullScreen = true;
                    break;
                case XdgToplevel.State.Activated:
                    _pendingActivated = true;
                    break;
                case XdgToplevel.State.Suspended:
                    _pendingSuspended = true;
                    break;
                case var state:
                    ReadTiled(state);
                    break;
            }
        }
    }

    void XdgSurface.IEvents.Configure(nint proxy, uint serial)
    {
        if (_closed) return;
        if (Kind == WindowKind.Popup)
        {
            OnPopupConfigured(proxy, serial);
            return;
        }
        XdgSurface.AckConfigure(proxy, serial);
        var first = !_configured;
        _configured = true;
        _maximized = _pendingMaximized;
        var wasFullScreen = _fullScreen;
        _fullScreen = _pendingFullScreen;
        _tiled = _pendingTiled;
        KeepKiosk(wasFullScreen);
        var activated = _pendingActivated;
        _suspended = _pendingSuspended;
        if (_pendingWidth > 0 && _pendingHeight > 0)
        {
            var offered = new Size(_pendingWidth, _pendingHeight);
            if (!AnswersOwnSize(offered)) _size = Offered(offered);
        }
        else if (!_maximized && !_fullScreen)
        {
            // Left to the window: what it had before it was maximized or in full screen.
            _size = _floatingSize;
        }
        if (!_maximized && !_fullScreen) _floatingSize = _size;
        var changed = UpdateMetrics() || EdgeChanges(activated);
        if (activated != _activated)
        {
            _activated = activated;
            _platform.OnViewActivationChanged(this);
        }
        ReportVisibility();
        if (_closed) return;
        TellPlacement();
        if (_closed) return;
        _frameRequested = true;
        // The configure is answered with a frame of its size, now, so the buffer that comes with the acknowledgment
        // has it; the first one too, which maps the window.
        if ((changed || first) && Visible) ProduceFrame(synchronous: true);
        // Popups asked for beside it before it was shown go now.
        if (first && !_closed) PlaceWaitingPopups();
    }

    /// <summary>
    /// Whether a configure's size answers one the window gave itself (<see cref="TryResize"/>), which it keeps. A
    /// compositor may answer each size a window commits with a configure of that size (sway does for a floating
    /// window); when the window resizes itself twice before the first answer comes, that answer is stale, and following
    /// it would set the window back, its commit answered in turn, the two sizes alternating for good. Any other size is
    /// the compositor's own and ends the run of answers waited for.
    /// </summary>
    private bool AnswersOwnSize(Size offered)
    {
        var at = _maximized || _fullScreen ? -1 : _ownSizes.IndexOf(offered);
        if (at < 0)
        {
            _ownSizes.Clear();
            return false;
        }
        _ownSizes.RemoveRange(0, at + 1);
        return true;
    }

    void XdgToplevel.IEvents.Close(nint proxy)
    {
        if (AskToClose()) Dispose();
    }

    /// <summary>
    /// The compositor says who draws the frame. Only a standard window asks it to, and one that offers the protocol
    /// does: a compositor that answered otherwise would leave the window without a title bar, which it can't then get,
    /// as whether the handler draws one is settled when the view is made (<see cref="HandlerDrawsTitleBar"/>).
    /// </summary>
    void ZxdgToplevelDecorationV1.IEvents.Configure(nint proxy, ZxdgToplevelDecorationV1.Mode mode)
    {
    }

    /// <summary>Asks the handler whether the window may close, as the user closing it does; true once closed already.</summary>
    internal bool AskToClose() => _closed || _platform.Failed || _handler.OnCloseRequested();

    // ---- scale -------------------------------------------------------------------------------------------------

    void WpFractionalScaleV1.IEvents.PreferredScale(nint proxy, uint scale)
    {
        _scale120 = (int)scale;
        OnScaleChanged();
    }

    void WlSurface.IEvents.PreferredBufferScale(nint proxy, int factor)
    {
        _bufferScale = Math.Max(1, factor);
        OnScaleChanged();
    }

    void WlSurface.IEvents.Enter(nint proxy, nint output)
    {
        _outputs.Add(output);
        OnScaleChanged();
    }

    void WlSurface.IEvents.Leave(nint proxy, nint output)
    {
        _outputs.Remove(output);
        OnScaleChanged();
    }

    /// <summary>An output changed (its scale, say): the surface's scale may follow.</summary>
    internal void OnOutputsChanged() => OnScaleChanged();

    private void OnScaleChanged()
    {
        if (_closed || !UpdateMetrics()) return;
        // A pointer shown from the theme on the window is drawn for the new scale.
        _wayland.OnCursorChanged(this);
        _frameRequested = true;
        if (_configured && Visible) ProduceFrame(synchronous: true);
    }

    /// <summary>The scale the buffers are drawn at.</summary>
    private float Scale =>
        _viewport != 0 && _scale120 > 0 ? _scale120 / 120f
        : _wayland.CompositorVersion >= 6 && _bufferScale > 1 ? _bufferScale
        : _wayland.ScaleOf(_outputs);

    /// <summary>Reads the size and scale again; tells the handler when they changed, and whether they did.</summary>
    private bool UpdateMetrics()
    {
        var metrics = new ViewMetrics(_size, Scale, SafeArea, default);
        if (metrics == _metrics) return false;
        _metrics = metrics;
        if (!_platform.Failed) _handler.OnMetricsChanged(metrics);
        return true;
    }

    /// <summary>
    /// Tells the compositor how the next buffer maps onto the surface: through the viewport, onto the logical size, or
    /// at the integer scale. Sent from the UI thread while the render thread is idle, before the frame of that size.
    /// </summary>
    private void ApplyBufferGeometry()
    {
        if (_viewport != 0 && _scale120 > 0)
        {
            // The viewport does the scaling; an integer scale set before the fractional one came must go, or the
            // compositor holds the buffer's size to it.
            WlSurface.SetBufferScale(_surface, 1);
            WpViewport.SetDestination(_viewport, Math.Max(1, (int)MathF.Round(_metrics.Size.Width)), Math.Max(1, (int)MathF.Round(_metrics.Size.Height)));
        }
        else if (_viewport != 0)
        {
            // No fractional scale said yet: no destination, the buffer's own size at its scale.
            WpViewport.SetDestination(_viewport, -1, -1);
            WlSurface.SetBufferScale(_surface, (int)_metrics.Scale);
        }
        else
        {
            WlSurface.SetBufferScale(_surface, (int)_metrics.Scale);
        }
        ApplyEdge();
        ApplyOpacity();
        // All of a view that isn't transparent is opaque, but for its rounded corners: the compositor draws nothing of
        // what is under it.
        if (!_transparent && _opaque != (_metrics.Size, IsRounded))
        {
            _opaque = (_metrics.Size, IsRounded);
            var region = WlCompositor.CreateRegion(_wayland.Compositor);
            var (width, height) = ((int)MathF.Ceiling(_metrics.Size.Width), (int)MathF.Ceiling(_metrics.Size.Height));
            WlRegion.Add(region, 0, 0, width, height);
            if (IsRounded)
            {
                foreach (var (x, y) in (ReadOnlySpan<(int, int)>)[(0, 0), (width - CornerRadius, 0), (0, height - CornerRadius), (width - CornerRadius, height - CornerRadius)])
                {
                    WlRegion.Subtract(region, x, y, CornerRadius, CornerRadius);
                }
            }
            WlSurface.SetOpaqueRegion(_surface, region);
            WlRegion.Destroy(region);
        }
    }

    /// <summary>
    /// Where the pointer reaches the view, in surface coordinates: nowhere for one it passes through
    /// (<see cref="ViewOptions.IgnoresPointer"/>), else the rectangle given (a popup window's placed part, without its
    /// shadow). A view that never sets it takes the pointer all over.
    /// </summary>
    private void SetInputRegion(int x, int y, int width, int height)
    {
        var region = WlCompositor.CreateRegion(_wayland.Compositor);
        if (!_ignoresPointer) WlRegion.Add(region, x, y, width, height);
        WlSurface.SetInputRegion(_surface, region);
        WlRegion.Destroy(region);
    }

    // ---- frames ------------------------------------------------------------------------------------------------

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
    }

    public void RequestFrameAt(TimeSpan time)
    {
        if (_closed) return;
        var delay = time - _platform.Dispatcher.Time.GetElapsedTime(0);
        if (delay <= _wayland.RefreshInterval)
        {
            RequestFrame();
            return;
        }
        _frameTimer?.Dispose();
        _frameTimer = _platform.Dispatcher.PostDelayed(delay, RequestFrame);
    }

    private IDisposable? _frameTimer;

    /// <summary>Whether anything of the window can be seen: mapped, configured and not suspended.</summary>
    private bool Visible => _mapped && _configured && !_hidden && !_suspended;

    /// <summary>Whether the window has a frame to produce now: one is asked for and the previous one was shown.</summary>
    internal bool HasDueFrame => _frameRequested && !_awaitingFrame && !_closed && Visible;

    /// <summary>Produces the frame asked for, from the event loop.</summary>
    internal void ProduceDueFrame() => ProduceFrame(synchronous: false);

    private void ProduceFrame(bool synchronous)
    {
        if (_producing || _closed) return;
        if (synchronous)
        {
            _loop.WaitIdle();
            ApplyBufferGeometry();
        }
        // Both scenes busy: the render thread is behind; the request stays and the next callback tries again.
        if (!_loop.TryGetFreeScene(out var scene)) return;
        _frameRequested = false;
        // A touchpad's momentum moves on to this frame first, as the input before it (asking for the next while it moves).
        StepMomentum();
        if (_closed) return;
        Interlocked.Increment(ref _produced);
        var metrics = _metrics;
        Rect? damage;
        _producing = true;
        try
        {
            damage = _handler.OnFrame(scene, new FrameTiming(_platform.Dispatcher.Time.GetElapsedTime(0) + _wayland.RefreshInterval, _wayland.RefreshInterval));
        }
        finally
        {
            _producing = false;
        }
        if (_closed) return;
        // Corners cut to another radius are new pixels of the window, though nothing in the view changed.
        if (_cornersChanged) damage = null;
        _cornersChanged = false;
        // A frame the compositor may show is committed, and the next waits for it to show this one; one drawn while the
        // window can't be shown (for automation's capture) is only drawn, as no callback would come for it.
        var presenting = Visible;
        Volatile.Write(ref _presenting, presenting);
        if (presenting)
        {
            _callbacks.Request(_surface);
            _awaitingFrame = true;
        }
        _loop.Submit(scene, metrics.Size, metrics.Scale, damage, synchronous);
        if (synchronous)
        {
            _loop.WaitIdle();
            _loop.ShowScheduled();
        }
    }

    /// <summary>The compositor's frame callback came: the next frame may be produced.</summary>
    private void OnFrameDone()
    {
        _awaitingFrame = false;
    }

    /// <summary>Called on the render thread when a frame could not be shown: no callback comes for it, so the view asks again.</summary>
    private void OnSkipped() => _platform.Dispatcher.Post(() =>
    {
        if (_closed) return;
        _awaitingFrame = false;
        RequestFrame();
    });

    /// <summary>Creates the renderer, on the render thread: OpenGL where a context can be made, else the CPU renderer.</summary>
    private IRenderSurface CreateSurface()
    {
        Func<bool> presenting = () => Volatile.Read(ref _presenting);
        Func<float> cornerRadius = () => Volatile.Read(ref _cornerRadius);
        if (_platform.UsesGpu && GLWindowSurface.TryCreate(_wayland, _surface, presenting, cornerRadius) is { } gpu) return gpu;
        return new ShmWindowSurface(_wayland, _surface, presenting, cornerRadius);
    }

    /// <summary>
    /// The frame callbacks the view asked for: only the latest one counts; an earlier one that comes later (it was
    /// committed with an earlier frame) is let go.
    /// </summary>
    private sealed class FrameCallbacks(LinuxView view) : WlCallback.IEvents
    {
        private nint _latest;

        public void Request(nint surface)
        {
            var callback = WlSurface.Frame(surface);
            WlCallback.Listen(callback, this);
            _latest = callback;
        }

        public void Forget() => _latest = 0;

        void WlCallback.IEvents.Done(nint proxy, uint callbackData)
        {
            var latest = proxy == _latest;
            WaylandProxies.Destroy(proxy);
            if (!latest) return;
            _latest = 0;
            view.OnFrameDone();
        }
    }

    // ---- what the window is ------------------------------------------------------------------------------------

    public ViewMetrics Metrics => _metrics;

    public ColorScheme ColorScheme => _platform.ColorScheme;

    /// <summary>
    /// Nothing the system draws here takes an appearance: Wayland's decorations, where the compositor draws them, follow
    /// its own theme, and where it doesn't, the handler draws them in the app's.
    /// </summary>
    public void SetAppearance(ColorScheme? appearance)
    {
    }

    public ScrollBarStyle ScrollBarStyle => _platform.Settings.ScrollBarStyle;

    public bool ReducesMotion => _platform.Settings.ReducesMotion;

    public ContrastPreference Contrast => _platform.Settings.Contrast;

    public float TextScale => _platform.Settings.TextScale;

    /// <summary>The user's settings changed from <paramref name="old"/> to <paramref name="now"/>: the handler hears what the view reports differently.</summary>
    internal void OnSettingsChanged(LinuxSettings old, LinuxSettings now)
    {
        if (_closed || _platform.Failed) return;
        if (now.ColorScheme != old.ColorScheme) _handler.OnColorSchemeChanged(now.ColorScheme);
        if (_closed || _platform.Failed) return;
        if (now.Contrast != old.Contrast) _handler.OnContrastChanged(now.Contrast);
        if (_closed || _platform.Failed) return;
        if (now.ReducesMotion != old.ReducesMotion) _handler.OnReducesMotionChanged(now.ReducesMotion);
        if (_closed || _platform.Failed) return;
        if (now.TextScale != old.TextScale) _handler.OnTextScaleChanged(now.TextScale);
        if (_closed || _platform.Failed) return;
        if (now.ScrollBarStyle != old.ScrollBarStyle) _handler.OnScrollBarStyleChanged(now.ScrollBarStyle);
        // The line around the window follows the contrast.
        if (!_closed && Visible && EdgeChanges(_activated)) ProduceFrame(synchronous: true);
    }

    public WindowPlacement? Placement =>
        _mapped && _configured ? new WindowPlacement(new Rect(Point.Zero, _floatingSize), _fullScreen, _maximized) : null;

    private WindowPlacement? _toldPlacement;

    private void TellPlacement()
    {
        if (Placement is not { } placement || placement == _toldPlacement || _platform.Failed) return;
        _toldPlacement = placement;
        _handler.OnPlacementChanged(placement);
    }

    /// <summary>Wayland doesn't tell a window where it is on the desktop.</summary>
    public Rect? DesktopBounds => null;

    /// <summary>The screen of the first output the surface is on (see <see cref="WaylandConnection.ScreenOf(IReadOnlyCollection{nint})"/>), while mapped.</summary>
    public Screen? Screen => _mapped ? _wayland.ScreenOf(_outputs) : null;

    public bool TryResize(Size size)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // A popup window takes the size the compositor places it at.
        if (_fullScreen || _maximized || Kind == WindowKind.Popup) return false;
        var kept = KeepToLimits(size);
        _size = _floatingSize = new Size(MathF.Round(kept.Width), MathF.Round(kept.Height));
        // Remembered while answers may come (a few: a compositor that doesn't answer leaves only the latest ones).
        _ownSizes.Add(_size);
        if (_ownSizes.Count > 4) _ownSizes.RemoveAt(0);
        if (!UpdateMetrics()) return true;
        TellPlacement();
        _frameRequested = true;
        if (Visible) ProduceFrame(synchronous: true);
        return true;
    }

    /// <summary>Wayland doesn't let a window place itself.</summary>
    public bool TryMove(Point position) => false;

    public bool TrySetFullScreen(bool fullScreen)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_toplevel == 0 || _kiosk) return false;
        if (fullScreen) XdgToplevel.SetFullscreen(_toplevel, 0);
        else XdgToplevel.UnsetFullscreen(_toplevel);
        return true;
    }

    public bool TrySetMinSize(Size size)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        CheckLimits(size, _maxSize);
        _minSize = size;
        ApplyLimits();
        GrowToLimits();
        return true;
    }

    public bool TrySetMaxSize(Size size)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        CheckLimits(_minSize, size);
        _maxSize = size;
        ApplyLimits();
        GrowToLimits();
        return true;
    }

    private void ApplyLimits()
    {
        if (_toplevel == 0) return;
        var fixedSize = (_abilities & WindowAbilities.Resize) == 0;
        var min = fixedSize ? _size : _minSize;
        var max = fixedSize ? _size : _maxSize;
        XdgToplevel.SetMinSize(_toplevel, Logical(min.Width), Logical(min.Height));
        XdgToplevel.SetMaxSize(_toplevel, Logical(max.Width), Logical(max.Height));

        static int Logical(float value) => float.IsInfinity(value) ? 0 : Math.Max(0, (int)MathF.Ceiling(value));
    }

    private void GrowToLimits()
    {
        var kept = KeepToLimits(_size);
        if (kept != _size) _ = TryResize(kept);
    }

    private Size KeepToLimits(Size size) => new(
        Math.Clamp(size.Width, _minSize.Width, Math.Max(_minSize.Width, _maxSize.Width)),
        Math.Clamp(size.Height, _minSize.Height, Math.Max(_minSize.Height, _maxSize.Height)));

    private static void CheckLimits(Size min, Size max)
    {
        if (!(min.Width >= 0 && min.Height >= 0 && float.IsFinite(min.Width) && float.IsFinite(min.Height)))
            throw new ArgumentOutOfRangeException(nameof(min), min, "A minimum size is finite and not negative.");
        if (!(max.Width > 0 && max.Height > 0)) throw new ArgumentOutOfRangeException(nameof(max), max, "A maximum size is positive.");
    }

    public bool TrySetTopmost(bool topmost) => false;

    public bool TrySetAbilities(WindowAbilities abilities)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        _abilities = abilities;
        ApplyLimits();
        return true;
    }

    public bool TrySetMinimized(bool minimized)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // A client can ask to be minimized; nothing brings it back but the user.
        if (!minimized || _toplevel == 0) return false;
        XdgToplevel.SetMinimized(_toplevel);
        return true;
    }

    public bool TrySetMaximized(bool maximized)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_toplevel == 0) return false;
        if (maximized) XdgToplevel.SetMaximized(_toplevel);
        else XdgToplevel.UnsetMaximized(_toplevel);
        return true;
    }

    public bool IsHidden => _hidden;

    public bool TrySetHidden(bool hidden)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (hidden == _hidden) return true;
        _hidden = hidden;
        if (hidden)
        {
            if (_hiddenWithOwner)
            {
                // Hidden now as asked, it no longer waits for its owner.
                _hiddenWithOwner = false;
                return true;
            }
            // The popups beside it go first, then the windows it owns hide, then it does.
            DismissPopupsOn();
            HideOwned();
            Unmap();
        }
        else if (Kind != WindowKind.Popup && _owner is { HidesOwned: true })
        {
            _hiddenWithOwner = true;
            return true;
        }
        else
        {
            Map(null);
            _frameRequested = true;
        }
        ReportVisibility();
        if (!hidden) ShowOwned();
        return true;
    }

    public bool TryActivate()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Kind == WindowKind.Popup || _wayland.Activation == 0) return false;
        // Shown first: a window mapped anew is activated as it maps, by the token made below.
        if (_hidden && !TrySetHidden(false)) return false;
        _platform.ActivateForApp(this);
        return true;
    }

    public bool TrySetRepresentedFile(string? path) => false;

    public bool TrySetDocumentEdited(bool edited) => false;

    public bool TryAddTab(IPlatformView view) => false;

    public void SetCursor(PointerCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (_cursor == cursor) return;
        _cursor = cursor;
        _wayland.OnCursorChanged(this);
    }

    /// <inheritdoc/>
    /// <remarks>By the seat whose keyboard the window has, where the compositor has pointer constraints (the desktops' do).</remarks>
    public bool TrySetPointerLock(PointerLock mode)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (mode == PointerLock.None)
        {
            foreach (var seat in _wayland.Seats) _ = seat.LetGoOfPointer(this);
            return true;
        }
        if (_ignoresPointer || !_focused) return false;
        foreach (var seat in _wayland.Seats)
        {
            if (seat.TryHoldPointer(this, _surface, mode)) return true;
        }
        return false;
    }

    /// <summary>How the pointer looks over the window.</summary>
    internal PointerCursor Cursor => _cursor;

    public bool SupportsSharing => false;

    public bool SupportsLookUp => false;

    /// <summary>
    /// Whether it was asked (<see cref="ViewOptions.Transparent"/>): its buffers have alpha either way (ARGB8888, an EGL
    /// configuration with 8 bits of it); one that isn't transparent says it is opaque all over (its opaque region).
    /// </summary>
    public bool IsTransparent => _transparent;

    public WindowBackdrop Backdrop => WindowBackdrop.None;

    public bool TryLookUp(LookUpText text) => false;


    // ---- visibility and focus ----------------------------------------------------------------------------------

    private void ReportVisibility()
    {
        var visible = Visible;
        if (visible == _reportedVisible || _platform.Failed) return;
        _reportedVisible = visible;
        // Momentum isn't moved on while no frames are made: a window put away stops it rather than jumping on later.
        if (!visible) StopMomentum();
        _handler.OnVisibilityChanged(visible);
        _platform.Accessibility?.OnWindowChanged(this);
    }

    /// <summary>The seat's keyboard entered or left the window.</summary>
    internal void OnKeyboardFocus(bool focused)
    {
        if (focused == _keyboard || _closed) return;
        _keyboard = focused;
        // The compositor's keyboard replaces automation's held focus.
        if (focused) _platform.ReleaseHeldFocus(this);
        UpdateFocus();
    }

    /// <summary>Tells the handler whether the view has the keyboard: the compositor's, or automation's held focus.</summary>
    private void UpdateFocus()
    {
        var focused = !_closed && !IsDialogUp && (_keyboard || _heldFocus);
        if (focused == _focused || _platform.Failed) return;
        _focused = focused;
        if (!focused)
        {
            foreach (var seat in _wayland.Seats) seat.EndHold(this);
            if (_closed) return;
        }
        _handler.OnFocusChanged(focused);
        _platform.Accessibility?.OnWindowChanged(this);
    }

    /// <summary>The handler, for the seat's input.</summary>
    internal IViewHandler Handler => _handler;

    /// <summary>The pointer's state, for the seat's input.</summary>
    internal PointerTracker Pointer => _pointer;

    internal bool IsClosed => _closed;

    // ---- closing -----------------------------------------------------------------------------------------------

    public void Dispose()
    {
        if (_closed) return;
        // The popups beside it are dismissed and those it owns close, then the windows it owns close, each told as for
        // any close, before it goes.
        DismissPopupsOn();
        CloseOwnedPopups();
        CloseOwned();
        _closed = true;
        LeaveOwner();
        _frameTimer?.Dispose();
        _momentum.Stop();
        // The render thread stops before the surface it draws into goes.
        _loop.Dispose();
        DropShadow();
        _callbacks.Forget();
        if (_decoration != 0) ZxdgToplevelDecorationV1.Destroy(_decoration);
        if (_toplevel != 0) XdgToplevel.Destroy(_toplevel);
        if (_popup != 0) XdgPopup.Destroy(_popup);
        if (_xdgSurface != 0) XdgSurface.Destroy(_xdgSurface);
        if (_fractionalScale != 0) WpFractionalScaleV1.Destroy(_fractionalScale);
        if (_viewport != 0) WpViewport.Destroy(_viewport);
        DropOpacity();
        CloseInputMethod();
        _platform.InAppDrag?.Closed(_handler);
        _wayland.OnViewClosing(this);
        CloseDialogs();
        WlSurface.Destroy(_surface);
        _decoration = _toplevel = _popup = _xdgSurface = _fractionalScale = _viewport = _surface = 0;
        _platform.OnViewClosed(this);
        _handler.OnClosed();
    }
}
