using System.Numerics;
using Cis.Graphics;
using Cis.Rendering.Software;

namespace Cis.Platform.Headless;

/// <summary>
/// A view of the <see cref="HeadlessPlatform"/>: an in-memory image plus the driver methods a test uses in place of a
/// user and a display.
/// </summary>
public sealed partial class HeadlessView : IPlatformView, IViewInput, IViewCapture
{
    private readonly HeadlessPlatform _platform;
    // The mouse buttons input sent through IViewInput holds down.
    private PointerButtons _mouseButtons;
    private readonly IViewHandler _handler;
    private readonly SoftwareRenderer _renderer = new();
    private SoftwareRenderer? _fullRenderer;
    private SoftwareRenderer? _lifetimeRenderer;
    // Each scene's full image as it was produced and the metrics it was drawn at, to check it still draws the same.
    private readonly byte[][] _sceneImages = [[], []];
    private readonly ViewMetrics[] _sceneMetrics = new ViewMetrics[2];
    private readonly int[] _sceneFrames = [-1, -1];

    // Two scenes, as a real backend fills one while the other is being rendered: a handler that wrongly keeps a scene
    // sees it change under it here too.
    private readonly Scene[] _scenes = [new(), new()];
    private int _nextScene;
    private ViewMetrics _metrics;
    // Whether the handler is asked where presses move the window (an overlaid title bar's strip, or anywhere in a window
    // with none), and whether the primary button went down there and is still held.
    private readonly bool _overlaidTitleBar;
    // Whether the handler draws the title bar, as the system draws none (HeadlessOptions.HandlerDrawsTitleBars): the
    // whole of a standard one, an overlaid one's buttons.
    private readonly bool _drawsTitleBar;
    private readonly bool _movesFromAnywhere;
    // The views this one owns (ViewOptions.Owner), which close before it does.
    private readonly List<HeadlessView> _owned = new();
    private bool _pressOnTitleBar;

    // Where the view is on the desktop (outside full screen, or where it goes back to), on a multi-view platform; whether
    // it is in full screen, whether the app last asked for it to be, and whether the transition to that is posted.
    private Rect? _bounds;
    private bool _fullScreen;
    private bool _wantsFullScreen;
    private bool _transitionPosted;

    internal HeadlessView(HeadlessPlatform platform, ViewOptions options, IViewHandler handler, ViewMetrics metrics, Rect? bounds)
    {
        _bounds = bounds;
        _platform = platform;
        Title = options.Title;
        TitleBar = options.TitleBar;
        Appearance = options.Appearance;
        _overlaidTitleBar = options.TitleBar == TitleBarStyle.Overlay && !options.Borderless && platform.SupportsMultipleViews;
        _drawsTitleBar = options.TitleBar != TitleBarStyle.None && !options.Borderless && options.Kind != WindowKind.Popup
            && platform.SupportsMultipleViews && platform.Options.HandlerDrawsTitleBars;
        // A popup window is never moved by a press: it goes where the app puts it.
        _movesFromAnywhere = (options.TitleBar == TitleBarStyle.None || options.Borderless) && options.Kind != WindowKind.Popup && platform.SupportsMultipleViews;
        _handler = handler;
        _metrics = metrics;
        if (platform.SupportsMultipleViews)
        {
            MinSize = options.MinSize;
            MaxSize = options.MaxSize;
            Abilities = options.Abilities;
            TabGroup = options.Borderless ? null : options.TabGroup;
            OpensAsTab = options.OpensAsTab;
            IsHidden = options.Hidden;
            Kind = options.Kind;
            Borderless = options.Borderless || options.Kind == WindowKind.Popup;
            IgnoresPointer = options.IgnoresPointer;
            IsTransparent = options.Transparent && platform.Options.SupportsTransparency;
            Backdrop = platform.Options.Backdrops.Contains(options.Backdrop) ? options.Backdrop : WindowBackdrop.None;
            if (options.Owner is { } owner)
            {
                if (owner is not HeadlessView ownerView || ownerView._platform != platform || ownerView.IsClosed)
                    throw new ArgumentException("A view's owner is an open view of the same platform.", nameof(options));
                Owner = ownerView;
                ownerView._owned.Add(this);
            }
            if (options.Placement is { IsFullScreen: false } placement)
            {
                // Opened as kept: maximized to the main screen, or minimized, its bounds where it goes back to.
                _maximized = placement.IsMaximized;
                _minimized = placement.IsMinimized;
                if (_maximized) _metrics = _metrics with { Size = MaximizedSize };
            }
        }
        ColorScheme = platform.Options.ColorScheme;
        ScrollBarStyle = platform.Options.ScrollBarStyle;
        ReducesMotion = platform.Options.ReducesMotion;
        Contrast = platform.Options.Contrast;
        TextScale = platform.Options.TextScale;
        // A new view asks for its first frame itself (see IPlatform.CreateView).
        IsFrameRequested = true;
    }

    public string Title { get; }

    /// <summary>The title bar the view was opened with (an overlaid one adds to the top of its safe area).</summary>
    public TitleBarStyle TitleBar { get; }

    /// <summary>
    /// The presses an overlaid title bar took (<see cref="IViewHandler.HitTestWindow"/>), which on a desktop platform
    /// move the window, or on a double click zoom it: they, the moves while the button is held and the release reach
    /// the handler no more than on such a platform.
    /// </summary>
    public int TitleBarPresses { get; private set; }

    public ViewMetrics Metrics => _metrics;

    /// <summary>Whether a frame has been requested and not yet produced.</summary>
    public bool IsFrameRequested { get; private set; }

    public bool IsClosed { get; private set; }

    /// <summary>The number of frames produced so far.</summary>
    public int FrameCount { get; private set; }

    /// <inheritdoc/>
    /// <remarks>
    /// Rendering is synchronous and always presents, so every produced frame counts as presented. The caches are those of
    /// every CPU renderer the view draws its frames with: its own, and those its checks redraw them with (see
    /// <see cref="HeadlessOptions.CheckDamage"/> and <see cref="HeadlessOptions.CheckSceneLifetime"/>).
    /// </remarks>
    public ViewStatistics Statistics => new(FrameCount, FrameCount, 0, 0, "Software", 0, Caches);

    private RendererCaches Caches =>
        _renderer.Caches + (_fullRenderer?.Caches ?? default) + (_lifetimeRenderer?.Caches ?? default);

    /// <summary>Whether the view has keyboard focus. A new view starts without it; give it with <see cref="SetFocus"/>.</summary>
    public bool IsFocused { get; private set; }

    /// <summary>
    /// Whether the view can be seen: not covered (<see cref="SetVisible"/>), minimized (<see cref="TrySetMinimized"/>)
    /// or hidden by the app (<see cref="TrySetHidden"/>), and the platform shows views at all (the app isn't hidden, the
    /// screens aren't asleep, the session isn't locked: see <see cref="HeadlessPlatform"/>). A new view starts visible,
    /// unless it opened hidden or minimized.
    /// </summary>
    /// <remarks>
    /// A view with an <see cref="Owner"/> can't be seen while its owner is minimized or hidden; a
    /// <see cref="WindowKind.Utility"/> panel can't while the app isn't the active one (<see cref="HeadlessPlatform.SetActive"/>);
    /// a popup window the platform places itself, until it is placed (<see cref="PopupBounds"/>).
    /// </remarks>
    public bool IsVisible => !_covered && !_minimized && !IsHidden && _platform.ShowsViews && ShownWithOwner &&
        (Kind != WindowKind.Utility || _platform.IsActive) && (!IsPlacedBySystem || PopupBounds is not null);

    // Whether the owners up the chain are neither minimized nor hidden.
    private bool ShownWithOwner => Owner is not { } owner || (!owner._minimized && !owner.IsHidden && owner.ShownWithOwner);

    /// <summary>What kind of window the view is (<see cref="ViewOptions.Kind"/>); standard on a single-view platform.</summary>
    public WindowKind Kind { get; }

    /// <summary>The view that owns this one (<see cref="ViewOptions.Owner"/>): this one closes, hides and minimizes with it.</summary>
    public HeadlessView? Owner { get; }

    /// <summary>The open views this one owns, in the order they opened.</summary>
    public IReadOnlyList<HeadlessView> Owned => _owned;

    // A standard window with the system's frame: one that minimizes, maximizes and goes into full screen, as on macOS.
    private bool HasStandardFrame => Kind == WindowKind.Standard && !Borderless;

    /// <summary>Whether the view opened without the system's frame (<see cref="ViewOptions.Borderless"/>, or a <see cref="WindowKind.Popup"/> window).</summary>
    public bool Borderless { get; }

    /// <summary>
    /// Whether the pointer passes through the view (<see cref="ViewOptions.IgnoresPointer"/>): sending it pointer, scroll,
    /// gesture or drag events throws, as the system gives them to what is under it.
    /// </summary>
    public bool IgnoresPointer { get; }

    /// <summary>Whether the view never takes the keyboard: a <see cref="WindowKind.Popup"/> window's.</summary>
    private bool NeverFocused => Kind == WindowKind.Popup;

    /// <inheritdoc/>
    /// <remarks>
    /// Its bounds while not in full screen or maximized; the main screen in full screen, and at its top-left corner,
    /// at the maximized size, while maximized (see <see cref="TrySetFullScreen"/>, <see cref="TrySetMaximized"/>).
    /// </remarks>
    public Rect? DesktopBounds
    {
        get
        {
            ThrowIfClosed();
            if (_bounds is not { } bounds || IsHidden || _minimized) return null;
            var main = _platform.Options.MainScreen;
            if (_fullScreen) return main;
            return _maximized ? new Rect(main.Position, _metrics.Size) : bounds;
        }
    }

    /// <inheritdoc/>
    /// <remarks>As asked, where <see cref="HeadlessOptions.SupportsTransparency"/>.</remarks>
    public bool IsTransparent { get; }

    /// <inheritdoc/>
    /// <remarks>As asked, where <see cref="HeadlessOptions.Backdrops"/> has it.</remarks>
    public WindowBackdrop Backdrop { get; }

    // Whether the view is covered (SetVisible).
    private bool _covered;

    /// <summary>Makes a change to what <see cref="IsVisible"/> depends on, telling the handler when that changes it.</summary>
    private void ChangeVisibility(Action change)
    {
        // The views it owns show or hide with it.
        if (_owned.Count > 0)
        {
            _platform.ChangeShown(change);
            return;
        }
        var was = IsVisible;
        change();
        TellVisibility(was);
    }

    /// <summary>Tells the handler the view's visibility changed, if it did from <paramref name="was"/>.</summary>
    internal void TellVisibility(bool was)
    {
        if (IsVisible != was && !IsClosed) _handler.OnVisibilityChanged(IsVisible);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The screen of <see cref="HeadlessPlatform.Screens"/> with most of the view's bounds; null while the view isn't
    /// on screen (hidden, minimized, the app hidden) or is on none. A single-view platform's view is on the main screen.
    /// </remarks>
    public Screen? Screen
    {
        get
        {
            ThrowIfClosed();
            var screens = _platform.ScreenList;
            if (IsHidden || _minimized || _platform.IsHidden || screens.Count == 0) return null;
            // Full screen and maximized views fill the main screen (see TrySetFullScreen, TrySetMaximized).
            if (_bounds is not { } bounds || _fullScreen || _maximized) return screens[0];
            Screen? best = null;
            float bestArea = 0;
            // Indexed: the list is an interface, whose enumerator a layout reading this shouldn't allocate.
            for (var i = 0; i < screens.Count; i++)
            {
                var screen = screens[i];
                var overlap = screen.Bounds.Intersect(bounds);
                var area = overlap.Width * overlap.Height;
                if (area > bestArea)
                {
                    best = screen;
                    bestArea = area;
                }
            }
            return best;
        }
    }

    /// <summary>
    /// Raised as each frame is produced, with its scene and the damage the handler reported, before the view renders
    /// it: for tests that also draw every frame with another renderer. Render the scene before returning; don't keep it.
    /// </summary>
    public event Action<Scene, Rect?>? FrameProduced;

    /// <summary>The damage the handler reported for the last frame (null: everything).</summary>
    public Rect? LastDamage { get; private set; }

    /// <summary>The last rendered image: premultiplied BGRA8, rows of <see cref="PixelWidth"/> * 4 bytes.</summary>
    public ReadOnlySpan<byte> Pixels => _renderer.Pixels;

    public int PixelWidth => _renderer.PixelWidth;
    public int PixelHeight => _renderer.PixelHeight;

    /// <inheritdoc/>
    /// <remarks>Does nothing once the view is closed.</remarks>
    public void RequestFrame()
    {
        if (!IsClosed) IsFrameRequested = true;
    }

    /// <summary>The earliest time a frame was asked for with <see cref="RequestFrameAt"/>, until a frame uses it up.</summary>
    public TimeSpan? FrameDueAt { get; private set; }

    /// <inheritdoc/>
    /// <remarks>The frame is produced by the first <see cref="HeadlessPlatform.RenderFrames"/> once the platform's clock reaches the time.</remarks>
    public void RequestFrameAt(TimeSpan time)
    {
        if (IsClosed) return;
        if (FrameDueAt is not { } due || time < due) FrameDueAt = time;
    }

    /// <summary>
    /// Produces a frame if one was requested, the view is visible and the app is in the foreground: the handler fills a
    /// scene, which is rendered right away. The request is cleared first, so the handler can request the next frame
    /// (an animation) while producing this one.
    /// </summary>
    /// <returns>Whether a frame was produced.</returns>
    public bool RenderFrame()
    {
        using var app = _platform.EnterAppCode();
        var due = FrameDueAt is { } at && at <= _platform.Time;
        if (IsClosed || !(IsFrameRequested || due) || !IsVisible || _platform.IsSuspended) return false;
        return Produce(due);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The frame is checked as <see cref="RenderFrame"/> checks frames, and what the handler throws comes out of this
    /// call, as from <see cref="RenderFrame"/> (the caller plays the event loop).
    /// </remarks>
    public void DrawFrame()
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        Produce(FrameDueAt is { } at && at <= _platform.Time);
    }

    /// <inheritdoc/>
    /// <remarks>The frame drawn first, if any, is checked as <see cref="RenderFrame"/> checks frames.</remarks>
    public Task<CapturedFrame> CaptureAsync()
    {
        ThrowIfClosed();
        if (IsFrameRequested || FrameCount == 0)
        {
            using var app = _platform.EnterAppCode();
            var due = FrameDueAt is { } at && at <= _platform.Time;
            Produce(due);
            if (IsClosed) throw new InvalidOperationException("The view closed while drawing the frame to capture.");
        }
        var pixels = _renderer.Pixels.ToArray();
        return Task.FromResult(new CapturedFrame(_renderer.PixelWidth, _renderer.PixelHeight, _metrics.Scale, pixels));
    }

    /// <summary>Produces and renders a frame now; returns false when the handler closed the view meanwhile.</summary>
    private bool Produce(bool due)
    {
        IsFrameRequested = false;
        if (due) FrameDueAt = null;
        var index = _nextScene;
        var scene = _scenes[index];
        _nextScene ^= 1;
        var damage = _handler.OnFrame(scene, new FrameTiming(_platform.Time, _platform.Options.RefreshInterval));
        if (IsClosed) return false; // The handler closed its own view.
        FrameProduced?.Invoke(scene, damage);
        LastDamage = damage;
        _renderer.Render(scene, _metrics.Size, _metrics.Scale, damage);
        FrameCount++;
        if (_platform.Options.CheckDamage) CheckDamage(scene, damage);
        if (_platform.Options.CheckSceneLifetime) CheckSceneLifetime(index);
        if (_platform.Options.CheckAccessibility) CheckAccessibilityAfterFrame();
        return true;
    }

    /// <summary>Checks the scenes renderers may still be drawing, after the frame filled scene <paramref name="index"/>.</summary>
    private void CheckSceneLifetime(int index)
    {
        var producing = $"Producing frame {FrameCount} of view '{Title}'";
        // The render thread may have been drawing the frame before all the while this one was produced.
        CheckUnchanged(index ^ 1, producing);
        _lifetimeRenderer ??= new SoftwareRenderer();
        _lifetimeRenderer.Render(_scenes[index], _metrics.Size, _metrics.Scale, null);
        var image = _lifetimeRenderer.Pixels;
        if (_sceneImages[index].Length != image.Length) _sceneImages[index] = new byte[image.Length];
        image.CopyTo(_sceneImages[index]);
        _sceneMetrics[index] = _metrics;
        _sceneFrames[index] = FrameCount;
        // Other views' render threads may be drawing (or about to draw) either of their scenes meanwhile.
        foreach (var view in _platform.Views)
        {
            if (view == this || view.IsClosed) continue;
            view.CheckUnchanged(0, producing);
            view.CheckUnchanged(1, producing);
        }
    }

    /// <summary>Fails if scene <paramref name="index"/> no longer draws what it did when it was produced.</summary>
    private void CheckUnchanged(int index, string during)
    {
        if (_sceneFrames[index] < 0) return;
        _lifetimeRenderer ??= new SoftwareRenderer();
        var metrics = _sceneMetrics[index];
        _lifetimeRenderer.Render(_scenes[index], metrics.Size, metrics.Scale, null);
        var again = _lifetimeRenderer.Pixels;
        var expected = _sceneImages[index];
        var at = again.CommonPrefixLength(expected);
        if (at == again.Length && again.Length == expected.Length) return;
        var pixel = at / 4;
        throw new InvalidOperationException(
            $"{during} changed what the scene of frame {_sceneFrames[index]} of view '{Title}' draws, while a renderer may still have been " +
            $"drawing it, first at device pixel ({pixel % _lifetimeRenderer.PixelWidth}, {pixel / _lifetimeRenderer.PixelWidth}).");
    }

    private void CheckDamage(Scene scene, Rect? damage)
    {
        _fullRenderer ??= new SoftwareRenderer();
        _fullRenderer.Render(scene, _metrics.Size, _metrics.Scale, null);
        var drawn = _renderer.Pixels;
        var full = _fullRenderer.Pixels;
        var index = drawn.CommonPrefixLength(full);
        if (index == drawn.Length && drawn.Length == full.Length) return;
        var pixel = index / 4;
        throw new InvalidOperationException(
            $"Frame {FrameCount} of view '{Title}' reported damage {damage?.ToString() ?? "everything"}, but a full redraw differs outside it, " +
            $"first at device pixel ({pixel % _renderer.PixelWidth}, {pixel / _renderer.PixelWidth}).");
    }

    /// <summary>
    /// Changes the view's metrics, as a window resize or a rotation would; the handler is told and a frame requested.
    /// A new size outside full screen is the window's new size on the desktop too, which the handler is told after.
    /// </summary>
    public void SetMetrics(ViewMetrics metrics)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (!(metrics.Scale > 0)) throw new ArgumentOutOfRangeException(nameof(metrics), "Scale must be positive.");
        if (metrics == _metrics) return;
        var resized = metrics.Size != _metrics.Size;
        ApplyMetrics(metrics);
        if (!resized || IsClosed || _fullScreen || _bounds is not { } bounds) return;
        // Resized as the user resizes it: no longer maximized, at the size it was given.
        _maximized = false;
        _bounds = new Rect(bounds.Position, metrics.Size);
        _handler.OnPlacementChanged(Placement!.Value);
    }

    private void ApplyMetrics(ViewMetrics metrics)
    {
        _metrics = metrics;
        IsFrameRequested = true;
        _handler.OnMetricsChanged(metrics);
    }

    public WindowPlacement? Placement => _bounds is { } bounds ? new WindowPlacement(bounds, _fullScreen, _maximized && !_fullScreen, _minimized) : null;

    // Whether the window is maximized (to the main screen) or minimized; its bounds are where it goes back to.
    private bool _maximized;
    private bool _minimized;

    /// <summary>The size a maximized window takes: the main screen's, kept to its limits.</summary>
    private Size MaximizedSize => Size.Min(Size.Max(_platform.Options.MainScreen.Size, MinSize), Size.Max(MaxSize, MinSize));

    /// <summary>
    /// Moves the window so that its content's top-left corner is at <paramref name="position"/> on the desktop, as the
    /// user does by dragging its title bar; the handler is told.
    /// </summary>
    /// <exception cref="NotSupportedException">The platform's views have no place (a single-view platform).</exception>
    /// <exception cref="InvalidOperationException">The window is in full screen, where it can't be dragged.</exception>
    public void Move(Point position)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (_bounds is not { } bounds) throw new NotSupportedException("A view of a single-view platform has no place to move from.");
        if (_fullScreen) throw new InvalidOperationException("A window in full screen can't be moved.");
        if (_minimized) throw new InvalidOperationException("A minimized window can't be moved.");
        if (bounds.Position == position && !_maximized) return;
        // Moved as the user moves it: no longer maximized, at its size now.
        if (_maximized) _maximized = false;
        _bounds = new Rect(position, _metrics.Size);
        _handler.OnPlacementChanged(Placement!.Value);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Moves right away on a multi-view platform, as <see cref="Move"/>; a popup window the platform places itself
    /// isn't moved by the app (false).
    /// </remarks>
    public bool TryMove(Point position)
    {
        ThrowIfClosed();
        if (_bounds is null || _fullScreen || _transitionPosted || _minimized || IsPlacedBySystem) return false;
        Move(position);
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// On a multi-view platform the transition is posted to the dispatcher, as a real one comes after an animation: it
    /// runs with the work posted by then (<see cref="HeadlessPlatform.RunPending"/>), the view taking the size of
    /// <see cref="HeadlessOptions.MainScreen"/> (and, with an overlaid title bar, losing its strip from the safe area),
    /// or going back to its bounds.
    /// </remarks>
    public bool TrySetFullScreen(bool fullScreen)
    {
        ThrowIfClosed();
        if (_bounds is null || !HasStandardFrame || IsKiosk) return false;
        return ChangeFullScreen(fullScreen);
    }

    private bool ChangeFullScreen(bool fullScreen)
    {
        _wantsFullScreen = fullScreen;
        if (!_transitionPosted && fullScreen != _fullScreen)
        {
            _transitionPosted = true;
            _platform.Dispatcher.Post(Transition);
        }
        return true;
    }

    private void Transition()
    {
        _transitionPosted = false;
        if (IsClosed || _wantsFullScreen == _fullScreen) return;
        using var app = _platform.EnterAppCode();
        _fullScreen = _wantsFullScreen;
        var size = _fullScreen ? _platform.Options.MainScreen.Size : _maximized ? MaximizedSize : _bounds!.Value.Size;
        ApplyMetrics(_metrics with { Size = size, SafeArea = _platform.SafeAreaOf(TitleBar, _fullScreen) });
        if (!IsClosed) _handler.OnPlacementChanged(Placement!.Value);
        // Asked to go back meanwhile, as AppKit does after its transition.
        if (!IsClosed && _wantsFullScreen != _fullScreen) ChangeFullScreen(_wantsFullScreen);
    }

    /// <summary>
    /// Resizes the view as the user does, by dragging a window's edge or corner: to no less than <see cref="MinSize"/>,
    /// and at its ratio, if it keeps one (<see cref="TrySetAspectRatio"/>), the other side following the one that changed.
    /// The handler is told and a frame requested.
    /// </summary>
    public void Resize(Size size)
    {
        var now = _metrics.Size;
        if (_aspectRatio is { } ratio && size != now)
        {
            size = ratio.Follow(size, dragsWidth: size.Width != now.Width, dragsHeight: size.Height != now.Height, MinSize, Size.Max(MaxSize, MinSize));
        }
        ResizeTo(size);
    }

    /// <summary>Resizes the view to <paramref name="size"/>, kept to its limits.</summary>
    private void ResizeTo(Size size) => SetMetrics(_metrics with { Size = Size.Min(Size.Max(size, MinSize), Size.Max(MaxSize, MinSize)) });

    public ColorScheme ColorScheme { get; private set; }

    /// <summary>
    /// Switches the system's appearance, as the user does in the system's settings, and tells the handler; whatever
    /// <see cref="Appearance"/> the app gave the view.
    /// </summary>
    public void SetColorScheme(ColorScheme scheme)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (scheme == ColorScheme) return;
        ColorScheme = scheme;
        _handler.OnColorSchemeChanged(scheme);
    }

    /// <summary>The appearance the app gave the view's own parts (<see cref="SetAppearance"/>): null, as at first, for the user's setting.</summary>
    public ColorScheme? Appearance { get; private set; }

    public void SetAppearance(ColorScheme? appearance)
    {
        ThrowIfClosed();
        Appearance = appearance;
    }

    public ScrollBarStyle ScrollBarStyle { get; private set; }

    public bool HandlerDrawsWindowButtons => (_overlaidTitleBar && _platform.Options.HandlerDrawsWindowButtons) || _drawsTitleBar;

    public bool HandlerDrawsTitleBar => _drawsTitleBar;

    /// <summary>Switches how the system shows scroll bars, as the user does in the system's settings, and tells the handler.</summary>
    public void SetScrollBarStyle(ScrollBarStyle style)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (style == ScrollBarStyle) return;
        ScrollBarStyle = style;
        _handler.OnScrollBarStyleChanged(style);
    }

    public bool ReducesMotion { get; private set; }

    /// <summary>Asks for less motion, or no longer does, as the user does in the system's settings, and tells the handler.</summary>
    public void SetReducesMotion(bool reduces)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (reduces == ReducesMotion) return;
        ReducesMotion = reduces;
        _handler.OnReducesMotionChanged(reduces);
    }

    public ContrastPreference Contrast { get; private set; }

    /// <summary>
    /// Asks for <paramref name="contrast"/>, as the user does in the system's settings (turning more contrast or a high
    /// contrast theme on or off, or choosing another theme), and tells the handler if it differs from what it was.
    /// </summary>
    public void SetContrast(ContrastPreference contrast)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (contrast == Contrast) return;
        Contrast = contrast;
        _handler.OnContrastChanged(contrast);
    }

    public float TextScale { get; private set; }

    /// <summary>
    /// Asks for text <paramref name="scale"/> times its standard size, as the user does in the system's settings, and
    /// tells the handler if it differs from what it was.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A scale not positive and finite.</exception>
    public void SetTextScale(float scale)
    {
        if (!IsTextScale(scale)) throw new ArgumentOutOfRangeException(nameof(scale), scale, "A text scale is positive and finite.");
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (scale == TextScale) return;
        TextScale = scale;
        _handler.OnTextScaleChanged(scale);
    }

    /// <summary>Whether <paramref name="scale"/> can be a text scale (<see cref="IPlatformView.TextScale"/>): positive and finite.</summary>
    internal static bool IsTextScale(float scale) => scale > 0 && float.IsFinite(scale);

    /// <inheritdoc/>
    /// <remarks>
    /// Resizes right away on a multi-view platform; a single view fills the screen and cannot be resized, and a popup
    /// window the platform places itself takes the size it is placed at (false).
    /// </remarks>
    public bool TryResize(Size size)
    {
        ThrowIfClosed();
        if (!_platform.SupportsMultipleViews || _fullScreen || _transitionPosted || _minimized || IsPlacedBySystem) return false;
        ResizeTo(size);
        return true;
    }

    /// <summary>The smallest size the view takes (<see cref="TrySetMinSize"/>, <see cref="ViewOptions.MinSize"/>): zero across a side for none.</summary>
    public Size MinSize { get; private set; }

    /// <inheritdoc/>
    /// <remarks>Recorded on a multi-view platform, growing the view right away if it is smaller; a single view fills the screen.</remarks>
    public bool TrySetMinSize(Size size)
    {
        ThrowIfClosed();
        CheckMinSize(size, nameof(size));
        if (!_platform.SupportsMultipleViews) return false;
        MinSize = size;
        ResizeTo(_metrics.Size);
        return true;
    }

    internal static void CheckMinSize(Size size, string name)
    {
        if (!(float.IsFinite(size.Width) && float.IsFinite(size.Height) && size.Width >= 0 && size.Height >= 0))
            throw new ArgumentOutOfRangeException(name, size, "A minimum size has finite sides, none negative.");
    }

    /// <summary>The largest size the view takes (<see cref="TrySetMaxSize"/>, <see cref="ViewOptions.MaxSize"/>): infinite across a side for none.</summary>
    public Size MaxSize { get; private set; } = new(float.PositiveInfinity, float.PositiveInfinity);

    /// <inheritdoc/>
    /// <remarks>Recorded on a multi-view platform, shrinking the view right away if it is larger; a single view fills the screen.</remarks>
    public bool TrySetMaxSize(Size size)
    {
        ThrowIfClosed();
        if (!(size.Width >= 0 && size.Height >= 0)) throw new ArgumentOutOfRangeException(nameof(size), size, "A maximum size has sides that are numbers, none negative.");
        if (!_platform.SupportsMultipleViews) return false;
        MaxSize = size;
        if (!_fullScreen && !_transitionPosted) ResizeTo(_metrics.Size);
        return true;
    }

    /// <summary>What the user may do with the window (<see cref="TrySetAbilities"/>, <see cref="ViewOptions.Abilities"/>).</summary>
    public WindowAbilities Abilities { get; private set; } = WindowAbilities.All;

    /// <inheritdoc/>
    /// <remarks>
    /// Recorded on a multi-view platform: <see cref="RequestClose"/>, the user's close, then does nothing without
    /// <see cref="WindowAbilities.Close"/>.
    /// </remarks>
    public bool TrySetAbilities(WindowAbilities abilities)
    {
        ThrowIfClosed();
        if (!_platform.SupportsMultipleViews) return false;
        Abilities = abilities;
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>Right away on a multi-view platform: the handler is told the placement, then that the view is hidden or shown.</remarks>
    public bool TrySetMinimized(bool minimized)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (_bounds is null || _fullScreen || _transitionPosted || !HasStandardFrame) return false;
        if (minimized == _minimized) return true;
        if (minimized && IsHidden) IsHidden = false;
        ChangeVisibility(() =>
        {
            _minimized = minimized;
            _handler.OnPlacementChanged(Placement!.Value);
        });
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Right away on a multi-view platform: maximized, the view takes the size of <see cref="HeadlessOptions.MainScreen"/>
    /// (kept to its limits); restored, its bounds' size.
    /// </remarks>
    public bool TrySetMaximized(bool maximized)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (_bounds is not { } bounds || _fullScreen || _transitionPosted || !HasStandardFrame) return false;
        if (_minimized) TrySetMinimized(false);
        if (IsClosed || maximized == _maximized) return true;
        _maximized = maximized;
        ApplyMetrics(_metrics with { Size = maximized ? MaximizedSize : bounds.Size });
        if (!IsClosed) _handler.OnPlacementChanged(Placement!.Value);
        return true;
    }

    public bool IsHidden { get; private set; }

    /// <inheritdoc/>
    /// <remarks>
    /// Right away on a multi-view platform; hidden, the view also loses the keyboard. Where the platform places popup
    /// windows itself, hiding a view takes the popup windows placed beside it off the screen first (as a compositor
    /// dismisses them), and a popup window hidden loses its place: shown, it is placed again from posted work.
    /// </remarks>
    public bool TrySetHidden(bool hidden)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (!_platform.SupportsMultipleViews) return false;
        if (hidden == IsHidden) return true;
        if (hidden && _windowFocused) SetFocus(false);
        if (hidden && _platform.PlacesPopupWindows) DismissPopupsOn();
        if (IsClosed) return true;
        ChangeVisibility(() =>
        {
            IsHidden = hidden;
            if (hidden && IsPlacedBySystem) Unplace();
        });
        if (!hidden && IsPlacedBySystem && PopupRequest is not null) PostPlacement();
        return true;
    }

    /// <summary>How many times the view was activated (<see cref="TryActivate"/>).</summary>
    public int Activations { get; private set; }

    /// <inheritdoc/>
    /// <remarks>
    /// On a multi-view platform the view is shown, brought back if minimized and given the keyboard, which the platform's
    /// other views lose; a single view is only given the keyboard. A popup window, which never takes the keyboard, isn't
    /// activated: false.
    /// </remarks>
    public bool TryActivate()
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (NeverFocused) return false;
        Activations++;
        if (_platform.SupportsMultipleViews)
        {
            TrySetHidden(false);
            TrySetMinimized(false);
            // A copy: losing the keyboard may close a view, as it does a panel put away so.
            foreach (var other in _platform.Views.ToArray())
            {
                if (other != this && !other.IsClosed && other._windowFocused) other.SetFocus(false);
            }
        }
        if (!IsClosed) SetFocus(true);
        return true;
    }

    /// <summary>The file the window shows (<see cref="TrySetRepresentedFile"/>).</summary>
    public string? RepresentedFile { get; private set; }

    /// <inheritdoc/>
    /// <remarks>Recorded on a multi-view platform, as macOS shows it.</remarks>
    public bool TrySetRepresentedFile(string? path)
    {
        ThrowIfClosed();
        if (path is not null && !System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("The path of a window's file is absolute.", nameof(path));
        if (!_platform.ShowsWindowDocuments) return false;
        RepresentedFile = path;
        return true;
    }

    /// <summary>Whether the window's document is marked edited (<see cref="TrySetDocumentEdited"/>).</summary>
    public bool IsDocumentEdited { get; private set; }

    /// <inheritdoc/>
    /// <remarks>Recorded on a multi-view platform, as macOS shows it.</remarks>
    public bool TrySetDocumentEdited(bool edited)
    {
        ThrowIfClosed();
        if (!_platform.ShowsWindowDocuments) return false;
        IsDocumentEdited = edited;
        return true;
    }

    /// <summary>The buttons under the window's preview (<see cref="TrySetThumbnailButtons"/>); press one with <see cref="PressThumbnailButton"/>.</summary>
    public IReadOnlyList<ViewThumbnailButton> ThumbnailButtons { get; private set; } = [];

    /// <inheritdoc/>
    /// <remarks>Kept on a multi-view platform, as Windows shows them, unless <see cref="HeadlessOptions.SupportsThumbnailButtons"/> says otherwise.</remarks>
    public bool TrySetThumbnailButtons(IReadOnlyList<ViewThumbnailButton> buttons)
    {
        ThrowIfClosed();
        ArgumentNullException.ThrowIfNull(buttons);
        if (buttons.Count > ViewThumbnailButton.Most) throw new ArgumentException($"A window shows {ViewThumbnailButton.Most} thumbnail buttons at most.", nameof(buttons));
        if (!_platform.SupportsMultipleViews || !_platform.Options.SupportsThumbnailButtons) return false;
        ThumbnailButtons = [.. buttons];
        return true;
    }

    /// <summary>Presses the button <paramref name="toolTip"/> names, as the user would; false when there is none, or it is disabled.</summary>
    public bool PressThumbnailButton(string toolTip)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (ThumbnailButtons.FirstOrDefault(button => button.ToolTip == toolTip) is not { IsEnabled: true } found) return false;
        found.Pressed();
        return true;
    }

    /// <summary>The window's tab group (<see cref="ViewOptions.TabGroup"/>), recorded: the headless platform has no tabs.</summary>
    public string? TabGroup { get; }

    /// <summary>Whether the window was to open as a tab (<see cref="ViewOptions.OpensAsTab"/>), recorded.</summary>
    public bool OpensAsTab { get; }

    /// <inheritdoc/>
    /// <remarks>Always false: the headless platform has no tabs, as Windows and Linux have none of the system's own.</remarks>
    public bool TryAddTab(IPlatformView view)
    {
        ThrowIfClosed();
        ArgumentNullException.ThrowIfNull(view);
        if (view is not HeadlessView other || other._platform != _platform) throw new ArgumentException("The view is another platform's.", nameof(view));
        if (other == this) throw new ArgumentException("A window can't be a tab of itself.", nameof(view));
        return false;
    }

    /// <summary>Whether the view was last asked to stay above other windows (<see cref="TrySetTopmost"/>).</summary>
    public bool IsTopmost { get; private set; }

    /// <inheritdoc/>
    /// <remarks>Recorded on a multi-view platform; a single view fills the screen and has nothing to stay above.</remarks>
    public bool TrySetTopmost(bool topmost)
    {
        ThrowIfClosed();
        if (!_platform.SupportsMultipleViews) return false;
        IsTopmost = topmost;
        return true;
    }

    /// <summary>The shape the mouse pointer was last given over the view (<see cref="SetCursor"/>).</summary>
    public PointerCursor Cursor { get; private set; } = PointerCursor.Arrow;

    public void SetCursor(PointerCursor cursor)
    {
        ThrowIfClosed();
        Cursor = cursor;
    }

    // The mouse's buttons as the last event sent left them, which a locked pointer's motion reports.
    private PointerButtons _heldButtons;

    /// <summary>How the view holds the pointer now (<see cref="TrySetPointerLock"/>).</summary>
    public PointerLock PointerLock { get; private set; }

    /// <inheritdoc/>
    /// <remarks>
    /// In the ways the platform has (<see cref="HeadlessOptions.PointerLocks"/>). While it is locked, the test moves the mouse
    /// with <see cref="SendPointerMotion"/>; a move sent as a pointer event throws, as no platform sends one.
    /// </remarks>
    public bool TrySetPointerLock(PointerLock mode)
    {
        ThrowIfClosed();
        if (mode == PointerLock.None)
        {
            PointerLock = mode;
            return true;
        }
        if (!IsFocused || IgnoresPointer || !_platform.Options.PointerLocks.Contains(mode)) return false;
        PointerLock = mode;
        return true;
    }

    /// <summary>Moves the mouse by <paramref name="delta"/> while the view has the pointer locked (<see cref="PointerLock.Locked"/>).</summary>
    /// <exception cref="InvalidOperationException">The pointer isn't locked: send it moves (<see cref="SendPointer"/>).</exception>
    public void SendPointerMotion(System.Numerics.Vector2 delta, KeyModifiers modifiers = KeyModifiers.None)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (PointerLock != PointerLock.Locked) throw new InvalidOperationException("The pointer isn't locked, so its moves are to places: send them with SendPointer.");
        _handler.OnPointerMotion(new PointerMotion(delta, _heldButtons, modifiers, _platform.Time));
    }

    /// <summary>The system lets go of the pointer the view holds, as it does when the view loses the keyboard; nothing while it holds none.</summary>
    public void EndPointerLock()
    {
        using var app = _platform.EnterAppCode();
        if (IsClosed || PointerLock == PointerLock.None) return;
        PointerLock = PointerLock.None;
        _handler.OnPointerLockEnded();
    }

    /// <summary>
    /// Delivers a pointer event. Its <see cref="PointerEvent.ClickCount"/> is the caller's to give, as a platform counts
    /// presses: at least 1 for a press or release, 0 for anything else.
    /// </summary>
    public void SendPointer(in PointerEvent e)
    {
        _platform.NoteInput();
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        ThrowIfDialogUp();
        ThrowIfPointerPasses();
        if (PointerLock == PointerLock.Locked && e.Kind == PointerEventKind.Move && e.Type == PointerType.Mouse)
        {
            throw new InvalidOperationException("The view has the pointer locked, so it moves nowhere: send how far the mouse moved with SendPointerMotion.");
        }
        if (e.Type == PointerType.Mouse) _heldButtons = e.Kind == PointerEventKind.Cancel ? PointerButtons.None : e.Buttons;
        var press = e.Kind is PointerEventKind.Down or PointerEventKind.Up;
        if (press ? e.ClickCount < 1 : e.ClickCount != 0)
        {
            throw new ArgumentException($"A {e.Kind} event has a click count of {(press ? "at least 1" : "0")}, not {e.ClickCount}.", nameof(e));
        }
        if ((_overlaidTitleBar || _drawsTitleBar || _movesFromAnywhere) && e.ChangedButton == PointerButtons.Primary && e.Kind == PointerEventKind.Down)
        {
            var region = _handler.HitTestWindow(e.Position);
            if (region is WindowRegion.MinimizeButton or WindowRegion.MaximizeButton or WindowRegion.CloseButton && !HandlerDrawsWindowButtons)
            {
                throw new InvalidOperationException($"The handler answered {region} at {e.Position}, but the window's buttons are the system's to draw here.");
            }
            _pressOnTitleBar = region == WindowRegion.TitleBar;
            if (_pressOnTitleBar)
            {
                TitleBarPresses++;
                return;
            }
        }
        else if (_pressOnTitleBar)
        {
            // The window follows the pointer until the button is released.
            if (e.Kind is PointerEventKind.Up or PointerEventKind.Cancel && e.ChangedButton == PointerButtons.Primary) _pressOnTitleBar = false;
            if (e.Kind is PointerEventKind.Move or PointerEventKind.Up or PointerEventKind.Cancel) return;
        }
        // A drag the app started has the pointer: the drag follows it, over this view or another of the app's, and
        // releasing the button drops it, as the system does.
        if (_platform.DragSession is { IsEnded: false } session)
        {
            if (e.Kind == PointerEventKind.Move) session.MoveTo(this, e.Position, e.Modifiers);
            else if (e.Kind == PointerEventKind.Up && e.ChangedButton == PointerButtons.Primary) session.DropOrCancel(e.Modifiers);
            if (e.Type == PointerType.Mouse && e.Kind is PointerEventKind.Up or PointerEventKind.Cancel) _mouseButtons &= ~e.ChangedButton;
            return;
        }
        _pointerHandled = e.Kind is PointerEventKind.Down or PointerEventKind.Move && (e.Buttons & PointerButtons.Primary) != 0 ? e : null;
        try
        {
            _handler.OnPointer(e);
        }
        finally
        {
            _pointerHandled = null;
        }
        // The app started a drag from this event: the system takes the pointer, and the handler is told it is gone.
        if (_platform.DragSession is { From: var from, PointerTaken: false } started && from == this)
        {
            started.PointerTaken = true;
            // As a real platform does: every button the pointer held is let go (the press does nothing).
            if (e.Type == PointerType.Mouse) _mouseButtons = PointerButtons.None;
            _handler.OnPointer(new PointerEvent(PointerEventKind.Cancel, e.Type, e.PointerId, e.Position, PointerButtons.None,
                PointerButtons.None, KeyModifiers.None, 0, _platform.Time, 0));
        }
    }

    // The pointer event the handler is handling, while it is one a drag may start from: the primary button held.
    private PointerEvent? _pointerHandled;

    /// <inheritdoc/>
    /// <remarks>
    /// The test moves the drag on (<see cref="HeadlessPlatform.DragSession"/>); a mouse moved and released on the app's
    /// views moves and drops it, as the system's drag follows the pointer.
    /// </remarks>
    public IDragSession StartDrag(DragStart drag)
    {
        ArgumentNullException.ThrowIfNull(drag);
        drag.Validate();
        ThrowIfClosed();
        if (!SupportsDragOut) throw new InvalidOperationException("The platform can't drag out of views (HeadlessOptions.SupportsDragOut).");
        if (_pointerHandled is null) throw new InvalidOperationException("A drag starts while the primary button, pressed on the view, is held: from its press or a move.");
        if (_platform.DragSession is { IsEnded: false }) throw new InvalidOperationException("A drag is under way already.");
        var session = new HeadlessDragSession(_platform, this, drag);
        _platform.DragSession = session;
        return session;
    }

    /// <inheritdoc/>
    public bool SupportsDragOut => _platform.Options.SupportsDragOut;

    /// <inheritdoc/>
    /// <remarks>Here the platform's focus is <see cref="SetFocus"/>: the view never holds focus of its own.</remarks>
    InputFocus IViewInput.Focus => IsFocused ? InputFocus.Platform : InputFocus.None;

    /// <inheritdoc/>
    /// <remarks>
    /// There is no user here to take the keyboard from: the view's window gets the platform's focus, as with
    /// <see cref="SetFocus"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A file dialog of the view is up: it has the keyboard.</exception>
    /// <exception cref="InvalidOperationException">The view never takes the keyboard (a <see cref="WindowKind.Popup"/> window).</exception>
    InputFocus IViewInput.TakeFocus()
    {
        ThrowIfClosed();
        ThrowIfDialogUp();
        if (NeverFocused) throw new InvalidOperationException("A popup window never takes the keyboard: give it to its owner, which keys go to.");
        SetFocus(true);
        return InputFocus.Platform;
    }

    void IViewInput.ReleaseFocus()
    {
    }

    void IViewInput.SendMouse(PointerEventKind kind, Point position, PointerButtons button, KeyModifiers modifiers, int clickCount)
    {
        if (kind is not (PointerEventKind.Move or PointerEventKind.Down or PointerEventKind.Up))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "A mouse moves, or a button goes down or up.");
        }
        var move = kind == PointerEventKind.Move;
        if (!move && button is not (PointerButtons.Primary or PointerButtons.Secondary))
        {
            throw new ArgumentOutOfRangeException(nameof(button), button, "A mouse presses its primary or secondary button.");
        }
        if (kind == PointerEventKind.Down) _mouseButtons |= button;
        else if (kind == PointerEventKind.Up) _mouseButtons &= ~button;
        SendPointer(new PointerEvent(kind, PointerType.Mouse, 1, position, _mouseButtons, move ? PointerButtons.None : button, modifiers,
            _mouseButtons == PointerButtons.None ? 0 : 0.5f, _platform.Time, move ? 0 : clickCount));
    }

    void IViewInput.SendScroll(Point position, Vector2 delta, ScrollUnit unit, KeyModifiers modifiers) =>
        SendScroll(new ScrollEvent(position, delta, unit, GesturePhase.None, false, modifiers, _platform.Time));

    bool IViewInput.SendKey(KeyEventKind kind, Key key, KeyModifiers modifiers) =>
        SendKey(new KeyEvent(kind, key, key, modifiers, false, _platform.Time));

    void IViewInput.SendText(string text) => SendText(text);

    /// <summary>
    /// Stands in for another app (the Finder) dragging the files at <paramref name="paths"/> towards the view, which
    /// allows <paramref name="allowed"/>: nothing reaches the handler until the drag moves over the view
    /// (<see cref="HeadlessDrag.MoveTo"/>), and it is over once dropped or gone.
    /// </summary>
    /// <param name="paths">The files' full paths.</param>
    public HeadlessDrag DragFiles(IReadOnlyList<string> paths, DropEffects allowed = DropEffects.Copy | DropEffects.Link | DropEffects.Move)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0) throw new ArgumentException("A drag carries at least one file.", nameof(paths));
        return DragContent(new ClipboardContent { Files = [.. paths] }, allowed);
    }

    /// <summary>
    /// Stands in for another app dragging <paramref name="content"/> (text from a text editor, a link from a browser,
    /// another copy of this app's own data) towards the view, which allows <paramref name="allowed"/>: nothing reaches
    /// the handler until the drag moves over the view (<see cref="HeadlessDrag.MoveTo"/>).
    /// </summary>
    public HeadlessDrag DragContent(ClipboardContent content, DropEffects allowed = DropEffects.Copy)
    {
        ArgumentNullException.ThrowIfNull(content);
        content.Validate();
        if (allowed == DropEffects.None) throw new ArgumentException("A drag allows a drop to do something.", nameof(allowed));
        ThrowIfClosed();
        return new HeadlessDrag(this, content, allowed, _platform.RegisteredDataTypes);
    }

    /// <summary>Delivers a drag event, and checks the answer is one the drag allows (or none).</summary>
    internal DropEffects SendDrag(in DragEvent e)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        ThrowIfDialogUp();
        ThrowIfPointerPasses();
        var answer = _handler.OnDrag(e);
        if (e.Kind != DragEventKind.Leave && answer != DropEffects.None && ((answer & (answer - 1)) != 0 || (answer & e.Allowed) != answer))
        {
            throw new InvalidOperationException($"The handler answered a drag allowing {e.Allowed} with {answer}: one of those, or None.");
        }
        return e.Kind == DragEventKind.Leave ? DropEffects.None : answer;
    }

    public void SendScroll(in ScrollEvent e)
    {
        _platform.NoteInput();
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        ThrowIfDialogUp();
        ThrowIfPointerPasses();
        _handler.OnScroll(e);
    }

    public void SendGesture(in GestureEvent e)
    {
        _platform.NoteInput();
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        ThrowIfDialogUp();
        ThrowIfPointerPasses();
        _handler.OnGesture(e);
    }

    /// <summary>
    /// Delivers a key event, as if the user pressed or released a key while the view has focus. Keys don't type text
    /// here (there is no keyboard layout): text arrives with <see cref="SendText"/> and <see cref="SendComposition"/>,
    /// as from an input method. A key the handler leaves chooses the shown, enabled command of the menu bar whose
    /// shortcut it is (<see cref="HeadlessPlatform.MenuBar"/>), as AppKit's key equivalents do; while text input is
    /// active, a key neither uses goes to the client as the editing command it is bound to
    /// (<see cref="HeadlessOptions.KeyBindings"/>), as on a real backend, and otherwise a key bound to one of the Edit
    /// menu's commands chooses it (<see cref="ChooseEditCommand"/>), as that menu's key equivalents do. While the client
    /// has a composition, the input method takes the key instead: Enter commits it, Escape removes it.
    /// </summary>
    /// <returns>
    /// Whether the input method, the handler, a menu command, or else the client with its command (or the handler with
    /// the Edit menu's) used the key.
    /// </returns>
    public bool SendKey(in KeyEvent e)
    {
        _platform.NoteInput();
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (!IsFocused) throw new InvalidOperationException("Key events go to the focused view; call SetFocus(true) first.");
        // Escape gives up a drag the app started, as the systems' drags have it; the key goes no further.
        if (e.Kind == KeyEventKind.Down && e.Key == Key.Escape && _platform.DragSession is { IsEnded: false } drag)
        {
            drag.Cancel();
            return true;
        }
        if (TextInput is { Composition: { } composition } composing)
        {
            // An input method that is composing text takes every key first, as on a real backend: Enter commits what
            // it composed, Escape drops it, and the rest (choosing candidates, editing the reading) stay with it. None
            // reaches the view.
            if (e.Kind == KeyEventKind.Down && e.Key == Key.Enter) SendText(composing.GetText(composition));
            else if (e.Kind == KeyEventKind.Down && e.Key == Key.Escape) SendComposition("", default);
            return true;
        }
        // A web page with the keyboard gets the keys, but those of shortcuts only after the app.
        if (_platform.WebViews?.WithKeyboard(this) is { } page)
        {
            const KeyModifiers ShortcutModifiers = KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta;
            if ((e.Modifiers & ShortcutModifiers) != 0 && (_handler.OnKey(e) || _platform.PerformMenuShortcut(e))) return true;
            return page.TakeKey(e);
        }
        if (_handler.OnKey(e)) return true;
        // A key the handler left may be a menu command's shortcut, which the menu bar takes before text input does.
        if (_platform.PerformMenuShortcut(e)) return true;
        if (TextKeyBindings.Lookup(e, _platform.Options.KeyBindings) is not { } command) return false;
        if (TextInput is { } client) return client.OnCommand(command);
        return EditCommands.Of(command.Kind) is { } edit && _handler.OnEditCommand(edit, perform: false) && _handler.OnEditCommand(edit, perform: true);
    }

    /// <summary>
    /// Whether the Edit menu's <paramref name="command"/> is enabled, as the platform's Edit menu asks as it shows: while
    /// text input is active, whether the client's options allow it (a read-only editable only selects and copies, a
    /// password is never copied or cut); otherwise whether the handler takes it (<see cref="IViewHandler.OnEditCommand"/>).
    /// </summary>
    public bool IsEditCommandEnabled(EditCommand command)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (!IsFocused) throw new InvalidOperationException("The Edit menu acts on the focused view; call SetFocus(true) first.");
        return TextInput is not null ? TextInputOptions.Allows(EditCommands.ToTextCommand(command)) : _handler.OnEditCommand(command, perform: false);
    }

    /// <summary>
    /// Chooses the Edit menu's <paramref name="command"/>, as the user would, if it is enabled
    /// (<see cref="IsEditCommandEnabled"/>): the client's editing command while text input is active, otherwise the
    /// handler's to do on what the view shows.
    /// </summary>
    /// <returns>Whether the item was enabled, and so chosen.</returns>
    public bool ChooseEditCommand(EditCommand command)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (!IsFocused) throw new InvalidOperationException("The Edit menu acts on the focused view; call SetFocus(true) first.");
        if (TextInput is { } client)
        {
            var kind = EditCommands.ToTextCommand(command);
            if (!TextInputOptions.Allows(kind)) return false;
            _ = client.OnCommand(new TextInputCommand(kind));
            return true;
        }
        return _handler.OnEditCommand(command, perform: false) && _handler.OnEditCommand(command, perform: true);
    }

    /// <summary>The client text input goes to, while it is active (<see cref="IPlatformView.SetTextInput"/>).</summary>
    public ITextInputClient? TextInput { get; private set; }

    /// <summary>The options text input was started with.</summary>
    public TextInputOptions TextInputOptions { get; private set; }

    /// <inheritdoc/>
    public void SetTextInput(ITextInputClient? client, TextInputOptions options = default)
    {
        ThrowIfClosed();
        TextInput = client;
        TextInputOptions = client is null ? default : options;
        _textInputChanges = TextInputChanges.None;
    }

    private TextInputChanges _textInputChanges;

    /// <inheritdoc/>
    public void NotifyTextInputChanged(TextInputChanges changes)
    {
        ThrowIfClosed();
        if (TextInput is null) throw new InvalidOperationException("Text input changes are only told while text input is active.");
        _textInputChanges |= changes;
    }

    // The tree as notices alone keep it, once it was first pulled (CheckAccessibility).
    private AccessibilityMirror? _accessibilityMirror;

    /// <summary>The handler's accessibility tree (<see cref="IViewHandler.Accessibility"/>), for reading as assistive technology does.</summary>
    public IAccessibilityTree? Accessibility
    {
        get
        {
            _accessibilityRead = true;
            return _handler.Accessibility;
        }
    }

    // Whether the tree was read, here or by the checks: announcements are heard from then on, as on a real platform.
    private bool _accessibilityRead;
    private readonly List<(string Message, AnnouncementPriority Priority)> _announcements = new();

    /// <summary>What the app had assistive technology read out (<see cref="Announce"/>) once the tree was read, in order.</summary>
    public IReadOnlyList<(string Message, AnnouncementPriority Priority)> Announcements => _announcements;

    /// <inheritdoc/>
    /// <remarks>Recorded in <see cref="Announcements"/> once the tree was read (through <see cref="Accessibility"/> or the checks).</remarks>
    public void Announce(string message, AnnouncementPriority priority)
    {
        ArgumentNullException.ThrowIfNull(message);
        ThrowIfClosed();
        if ((!_accessibilityRead && _accessibilityMirror is null) || message.Length == 0) return;
        _announcements.Add((message, priority));
    }

    /// <summary>Raised for every <see cref="NotifyAccessibilityChanged"/>.</summary>
    public event Action<IAccessibilityNode?, AccessibilityChanges>? AccessibilityChanged;

    /// <inheritdoc/>
    public void NotifyAccessibilityChanged(IAccessibilityNode? node, AccessibilityChanges changes)
    {
        ThrowIfClosed();
        _accessibilityMirror?.Notify(node, changes);
        AccessibilityChanged?.Invoke(node, changes);
    }

    // After the first frame the tree is pulled; after each later one it is checked.
    private void CheckAccessibilityAfterFrame()
    {
        if (_accessibilityMirror is null && _handler.Accessibility is { } tree) (_accessibilityMirror = new AccessibilityMirror(tree)).Pull();
        else CheckAccessibility();
    }

    /// <summary>
    /// Compares the tree as the notices kept it with a fresh read, as after every frame (see
    /// <see cref="HeadlessOptions.CheckAccessibility"/>); throws at the first change never told. Assistive technology
    /// reads whenever it likes, not only at frames, so once the handler is idle (no frame requested) everything must
    /// have been told, including changes that never ask for a frame. Does nothing before the first frame pulled the tree.
    /// </summary>
    public void CheckAccessibility()
    {
        ThrowIfClosed();
        _accessibilityMirror?.Check();
    }

    /// <summary>The changes told with <see cref="NotifyTextInputChanged"/> since the last call, which clears them.</summary>
    public TextInputChanges TakeTextInputChanges()
    {
        var changes = _textInputChanges;
        _textInputChanges = TextInputChanges.None;
        return changes;
    }

    /// <summary>
    /// Commits <paramref name="text"/> to the active client, as an input method does for a typed character or a
    /// finished composition (see <see cref="ITextInputClient.CommitText"/>). Checks the client applied it: the text in
    /// place, no composition, and the caret after the text. As on a real backend, a single-line client gets line
    /// breaks as spaces, and a read-only one gets no text at all (sending it some throws).
    /// </summary>
    public void SendText(string text, TextRange? replace = null)
    {
        _platform.NoteInput();
        using var app = _platform.EnterAppCode();
        var client = EditableTextInput();
        ArgumentNullException.ThrowIfNull(text);
        if (!TextInputOptions.IsMultiline) text = TextInputOptions.ToSingleLine(text);
        var target = CheckRange(client, replace ?? client.Composition ?? client.Selection);
        var length = client.Length;
        client.CommitText(text, replace);
        Check(client.Composition is null, "still has a composition after text was committed");
        Check(client.Length == length - target.Length + text.Length, "doesn't have the length the commit gives");
        Check(client.GetText(new TextRange(target.Start, target.Start + text.Length)) == AsRead(text), "doesn't hold the committed text where it went");
        Check(client.Selection == TextRange.Caret(target.Start + text.Length), "doesn't have the caret after the committed text");
    }

    /// <summary>
    /// Composes <paramref name="text"/> in the active client, as an input method does while the user types a word
    /// it will convert (see <see cref="ITextInputClient.SetComposition"/>); empty text removes the composition. Checks
    /// the client applied it: the composition and selection where they were put. Line breaks and read-only clients
    /// are as for <see cref="SendText"/>.
    /// </summary>
    public void SendComposition(string text, TextRange selection, TextRange? replace = null)
    {
        using var app = _platform.EnterAppCode();
        var client = EditableTextInput();
        ArgumentNullException.ThrowIfNull(text);
        if (!TextInputOptions.IsMultiline) text = TextInputOptions.ToSingleLine(text);
        if (selection.End > text.Length) throw new ArgumentOutOfRangeException(nameof(selection), "The selection lies outside the composed text.");
        var target = CheckRange(client, replace ?? client.Composition ?? client.Selection);
        var length = client.Length;
        client.SetComposition(text, selection, replace);
        Check(client.Length == length - target.Length + text.Length, "doesn't have the length the composition gives");
        if (text.Length == 0)
        {
            Check(client.Composition is null, "still has a composition after it was removed");
            return;
        }
        var composition = new TextRange(target.Start, target.Start + text.Length);
        Check(client.Composition == composition, "doesn't have the composition where it was put");
        Check(client.GetText(composition) == AsRead(text), "doesn't hold the composed text");
        Check(client.Selection == new TextRange(target.Start + selection.Start, target.Start + selection.End), "doesn't select what the composition selects");
    }

    /// <summary><paramref name="text"/> as the active client reads it back: a password as bullets (see <see cref="ITextInputClient.GetText"/>).</summary>
    private string AsRead(string text) => TextInputOptions.Kind == TextInputKind.Password ? new string('\u2022', text.Length) : text;

    /// <summary>Ends the active client's composition as it stands, as an input method does when it is switched off.</summary>
    public void FinishComposition()
    {
        using var app = _platform.EnterAppCode();
        var client = ActiveTextInput();
        var length = client.Length;
        client.FinishComposition();
        Check(client.Composition is null, "still has a composition after it was finished");
        Check(client.Length == length, "changed its text when the composition was finished");
    }

    /// <summary>Selects <paramref name="selection"/> in the active client, as an input method may before converting text again.</summary>
    public void SendSelection(TextRange selection)
    {
        using var app = _platform.EnterAppCode();
        var client = ActiveTextInput();
        CheckRange(client, selection);
        client.SetSelection(selection);
        Check(client.Selection == selection, "doesn't have the selection it was given");
    }

    private ITextInputClient ActiveTextInput()
    {
        ThrowIfClosed();
        return TextInput ?? throw new InvalidOperationException("Text input isn't active: no editable has focus.");
    }

    private ITextInputClient EditableTextInput()
    {
        var client = ActiveTextInput();
        if (TextInputOptions.IsReadOnly) throw new InvalidOperationException("The editable is read-only: text input sends it no text.");
        return client;
    }

    private static TextRange CheckRange(ITextInputClient client, TextRange range)
    {
        if (range.End > client.Length) throw new ArgumentOutOfRangeException(nameof(range), $"{range} lies outside the client's text of {client.Length}.");
        return range;
    }

    private static void Check(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException($"The text input client {failure}.");
    }

    /// <summary>
    /// Gives the view's window the keyboard or takes it away, as activating it or another window would. While a file
    /// dialog is up it has the keyboard instead of the view: the view gets it once the dialog closed, if its window
    /// has it then.
    /// </summary>
    /// <exception cref="InvalidOperationException">The view is given the keyboard, and it never takes it (a <see cref="WindowKind.Popup"/> window).</exception>
    public void SetFocus(bool focused)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (focused && NeverFocused) throw new InvalidOperationException("A popup window never takes the keyboard: its owner keeps it.");
        _windowFocused = focused;
        UpdateFocus();
    }

    // Whether the view's window has the keyboard; the view has it unless a file dialog is up.
    private bool _windowFocused;

    internal void UpdateFocus()
    {
        var focused = _windowFocused && !IsDialogUp && _platform.AlertRequest is null;
        if (focused == IsFocused) return;
        IsFocused = focused;
        if (!focused) EndPointerLock();
        if (IsClosed) return;
        _handler.OnFocusChanged(focused);
    }

    // ---- file dialogs --------------------------------------------------------------------------------------

    // Completes the task of the dialog up now with nothing, as cancelling it does; null while none is up.
    private Action? _cancelDialog;
    private TaskCompletionSource<IReadOnlyList<PickedFile>>? _openFiles;
    private TaskCompletionSource<SaveDestination?>? _saveFile;
    private TaskCompletionSource<IReadOnlyList<PickedFolder>>? _openFolder;

    /// <summary>
    /// Whether a dialog of the view is up: <see cref="OpenFileRequest"/>, <see cref="SaveFileRequest"/>,
    /// <see cref="OpenFolderRequest"/>, <see cref="AlertRequest"/> or <see cref="PrintRequest"/>. While one is up the
    /// view has no keyboard focus and takes no pointer input, as a window with its dialog attached takes none. Answer it as the user would, or <see cref="CancelDialog"/>.
    /// </summary>
    public bool IsDialogUp => _cancelDialog is not null;

    /// <summary>
    /// The open-file dialog up now (<see cref="IPlatformView.OpenFilesAsync"/>), or null: answer it with
    /// <see cref="AnswerOpenFiles(string[])"/> or <see cref="CancelDialog"/>.
    /// </summary>
    public OpenFileOptions? OpenFileRequest { get; private set; }

    /// <summary>
    /// The save dialog up now (<see cref="IPlatformView.SaveFileAsync"/>), or null: answer it with
    /// <see cref="AnswerSaveFile(string)"/> or <see cref="CancelDialog"/>.
    /// </summary>
    public SaveFileOptions? SaveFileRequest { get; private set; }

    /// <summary>
    /// The folder dialog up now (<see cref="IPlatformView.OpenFoldersAsync"/>), or null: answer it with
    /// <see cref="AnswerFolder"/> or <see cref="CancelDialog"/>.
    /// </summary>
    public OpenFolderOptions? OpenFolderRequest { get; private set; }

    /// <inheritdoc/>
    public Task<IReadOnlyList<PickedFile>> OpenFilesAsync(OpenFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = BeginDialog<IReadOnlyList<PickedFile>>([], () => OpenFileRequest = options);
        _openFiles = result;
        return result.Task;
    }

    /// <inheritdoc/>
    public Task<SaveDestination?> SaveFileAsync(SaveFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = BeginDialog<SaveDestination?>(null, () => SaveFileRequest = options);
        _saveFile = result;
        return result.Task;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<PickedFolder>> OpenFoldersAsync(OpenFolderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = BeginDialog<IReadOnlyList<PickedFolder>>([], () => OpenFolderRequest = options);
        _openFolder = result;
        return result.Task;
    }

    private TaskCompletionSource<AlertResult>? _alert;

    /// <summary>
    /// The alert up on the view now (<see cref="IPlatformView.ShowAlertAsync"/>), or null: answer it with
    /// <see cref="AnswerAlert"/>, or <see cref="CancelDialog"/> for its cancel button.
    /// </summary>
    public AlertOptions? AlertRequest { get; private set; }

    /// <inheritdoc/>
    /// <remarks>The alert stays up (<see cref="AlertRequest"/>) until a test answers it; it is one of the view's dialogs (<see cref="IsDialogUp"/>).</remarks>
    public Task<AlertResult> ShowAlertAsync(AlertOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (!_platform.Options.HasAlerts) throw new NotSupportedException("The platform has no message box (HeadlessOptions.HasAlerts is false).");
        var result = BeginDialog(new AlertResult(-1, false), () => AlertRequest = options);
        _alert = result;
        return result.Task;
    }

    /// <summary>
    /// Presses the button at <paramref name="button"/> of the alert up now, as the user would, the suppression check box
    /// checked or not; the task completes in posted work.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// No alert is up, the button isn't one of its, or the check box is checked on an alert without one.
    /// </exception>
    public void AnswerAlert(int button, bool suppressed = false)
    {
        var request = AlertRequest ?? throw new InvalidOperationException(DialogMismatch("an alert"));
        if ((uint)button >= (uint)request.Buttons.Count)
            throw new InvalidOperationException($"The alert has {request.Buttons.Count} buttons ({string.Join(", ", request.Buttons.Select(b => b.Text))}), not one at {button}.");
        if (suppressed && request.SuppressionText is null) throw new InvalidOperationException("The alert has no suppression check box to check.");
        EndDialog(_alert!, new AlertResult(button, suppressed));
    }

    private TaskCompletionSource<PrintResult>? _print;

    /// <summary>
    /// The print panel up on the view now (<see cref="IPlatformView.PrintAsync"/>): the document to print, its title and
    /// orientation; or null. Answer it with <see cref="AnswerPrint"/>, <see cref="CancelPrint"/> or <see cref="FailPrint"/>.
    /// </summary>
    public PrintRequest? PrintRequest { get; private set; }

    /// <inheritdoc/>
    public bool SupportsPrinting => _platform.Options.SupportsPrinting;

    /// <inheritdoc/>
    /// <remarks>
    /// The panel stays up (<see cref="PrintRequest"/>) until a test answers it; it is one of the view's dialogs
    /// (<see cref="IsDialogUp"/>). Without <see cref="HeadlessOptions.SupportsPrinting"/> the task completes with
    /// <see cref="PrintOutcome.Failed"/>, in posted work, and no panel shows.
    /// </remarks>
    public Task<PrintResult> PrintAsync(PrintRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        ThrowIfClosed();
        if (IsDialogUp) throw new InvalidOperationException("A dialog of this view (a file dialog, an alert or the print panel) is up already.");
        if (!SupportsPrinting)
        {
            var failed = new TaskCompletionSource<PrintResult>();
            _platform.Dispatcher.Post(() => failed.SetResult(PrintResult.Failed("This system can't print.")));
            return failed.Task;
        }
        var result = BeginDialog(PrintResult.Cancelled, () => PrintRequest = request);
        _print = result;
        return result.Task;
    }

    /// <summary>
    /// Prints from the print panel up now, as the user would press Print: the panel goes and the task completes with
    /// <see cref="PrintOutcome.Printed"/>, in posted work. Nothing goes to a printer.
    /// </summary>
    /// <exception cref="InvalidOperationException">No print panel is up.</exception>
    public void AnswerPrint() => EndDialog(PrintPanel(), PrintResult.Printed);

    /// <summary>
    /// Cancels the print panel up now, as the user would: the task completes with <see cref="PrintOutcome.Cancelled"/>,
    /// in posted work.
    /// </summary>
    /// <exception cref="InvalidOperationException">No print panel is up.</exception>
    public void CancelPrint() => EndDialog(PrintPanel(), PrintResult.Cancelled);

    /// <summary>
    /// Takes the print panel down as the system does when it can't print the document: the task completes with
    /// <see cref="PrintOutcome.Failed"/> and <paramref name="reason"/>, in posted work.
    /// </summary>
    /// <exception cref="InvalidOperationException">No print panel is up.</exception>
    public void FailPrint(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        EndDialog(PrintPanel(), PrintResult.Failed(reason));
    }

    private TaskCompletionSource<PrintResult> PrintPanel() =>
        PrintRequest is null ? throw new InvalidOperationException(DialogMismatch("a print panel")) : _print!;

    /// <summary>Puts a dialog up (<paramref name="ask"/> says which), whose task <paramref name="nothing"/> completes when cancelled.</summary>
    private TaskCompletionSource<T> BeginDialog<T>(T nothing, Action ask)
    {
        ThrowIfClosed();
        if (IsDialogUp) throw new InvalidOperationException("A dialog of this view (a file dialog, an alert or the print panel) is up already.");
        var result = new TaskCompletionSource<T>();
        _cancelDialog = () => EndDialog(result, nothing);
        ask();
        // The dialog takes the keyboard.
        UpdateFocus();
        return result;
    }

    /// <summary>
    /// Chooses files on disk in the dialog up now, as the user would, and closes it: the view gets the keyboard back
    /// and the task completes in work posted to the dispatcher (run by the next <see cref="HeadlessPlatform.RunPending"/>
    /// or <see cref="HeadlessPlatform.RenderFrames"/>).
    /// </summary>
    /// <param name="paths">Full paths of files that exist, as a real dialog only offers those.</param>
    /// <exception cref="InvalidOperationException">
    /// No dialog is up, or the answer is not one the dialog allows: no file, several when it takes one, a file of a
    /// kind it doesn't offer, or a path that is not a file.
    /// </exception>
    public void AnswerOpenFiles(params string[] paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var files = new PickedFile[paths.Length];
        for (var i = 0; i < paths.Length; i++)
        {
            if (!System.IO.Path.IsPathFullyQualified(paths[i]) || !File.Exists(paths[i]))
                throw new InvalidOperationException($"\"{paths[i]}\" is not the full path of a file: a file dialog only offers files that exist.");
            files[i] = new PickedFile(paths[i]);
        }
        AnswerOpenFiles(files);
    }

    /// <summary>
    /// Chooses <paramref name="files"/> in the dialog up now and closes it, as <see cref="AnswerOpenFiles(string[])"/>
    /// does; files without a path stand for those a system hands out as content only (Android's documents). Nothing
    /// is checked of the files themselves.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// No dialog is up, or the answer is not one the dialog allows: no file, several when it takes one, or a file of a
    /// kind it doesn't offer.
    /// </exception>
    public void AnswerOpenFiles(params PickedFile[] files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var request = OpenFileRequest ?? throw new InvalidOperationException(DialogMismatch("an open-file dialog"));
        if (files.Length == 0) throw new InvalidOperationException("Choosing no file is cancelling: call CancelDialog.");
        if (files.Length > 1 && !request.AllowMultiple)
            throw new InvalidOperationException($"The dialog takes one file, not {files.Length}.");
        foreach (var file in files)
        {
            ArgumentNullException.ThrowIfNull(file, nameof(files));
            if (request.FileTypes.Count > 0 && !request.FileTypes.Any(type => type.Matches(file.Name)))
                throw new InvalidOperationException($"The dialog doesn't offer \"{file.Name}\": it offers {string.Join(", ", request.FileTypes.SelectMany(t => t.Extensions))}.");
        }
        EndDialog(_openFiles!, [.. files]);
    }

    /// <summary>
    /// Chooses <paramref name="path"/> in the save dialog up now, as the user would (confirming, if a file is there, that
    /// it may be replaced), and closes it; the task completes in posted work, as for <see cref="AnswerOpenFiles(string[])"/>.
    /// Nothing is written.
    /// </summary>
    /// <param name="path">The full path of a file in a folder that exists, as a real dialog only offers those.</param>
    /// <exception cref="InvalidOperationException">
    /// No save dialog is up, or the answer is not one it allows: a path in no folder that exists, or a name without the
    /// extension of a kind it saves as (a real dialog adds one).
    /// </exception>
    public void AnswerSaveFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var inFolder = System.IO.Path.IsPathFullyQualified(path) && System.IO.Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder);
        if (!inFolder || System.IO.Path.GetFileName(path).Length == 0 || Directory.Exists(path))
            throw new InvalidOperationException($"\"{path}\" is not the full path of a file in a folder that exists: a save dialog only offers those.");
        AnswerSaveFile(new SaveDestination(path));
    }

    /// <summary>
    /// Chooses <paramref name="destination"/> in the save dialog up now and closes it, as <see cref="AnswerSaveFile(string)"/>
    /// does; one without a path stands for a document a system hands out as content only (Android's).
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// No save dialog is up, or the name lacks the extension of a kind it saves as.
    /// </exception>
    public void AnswerSaveFile(SaveDestination destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var request = SaveFileRequest ?? throw new InvalidOperationException(DialogMismatch("a save dialog"));
        if (request.FileTypes.Count > 0 && !request.FileTypes.Any(type => type.Matches(destination.Name)))
            throw new InvalidOperationException($"The dialog saves as {string.Join(", ", request.FileTypes.SelectMany(t => t.Extensions))}, and gives the name one of those extensions: \"{destination.Name}\" has none.");
        EndDialog(_saveFile!, destination);
    }

    /// <summary>
    /// Chooses the folders at <paramref name="paths"/> in the folder dialog up now, as the user would, and closes it; the
    /// task completes in posted work, as for <see cref="AnswerOpenFiles(string[])"/>.
    /// </summary>
    /// <param name="paths">
    /// The full paths of folders that exist, as a real dialog only offers those: one, or several where the dialog allows
    /// them (<see cref="OpenFolderOptions.AllowMultiple"/>). To choose none, cancel (<see cref="CancelDialog"/>).
    /// </param>
    /// <exception cref="InvalidOperationException">No folder dialog is up, or a real one couldn't give this answer.</exception>
    public void AnswerFolder(params string[] paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var request = OpenFolderRequest ?? throw new InvalidOperationException(DialogMismatch("a folder dialog"));
        if (paths.Length == 0) throw new InvalidOperationException("Choosing nothing is cancelling: call CancelDialog.");
        if (paths.Length > 1 && !request.AllowMultiple)
            throw new InvalidOperationException($"The dialog lets the user choose one folder, not {paths.Length} (AllowMultiple is false).");
        foreach (var path in paths)
        {
            if (!System.IO.Path.IsPathFullyQualified(path) || !Directory.Exists(path))
                throw new InvalidOperationException($"\"{path}\" is not the full path of a folder: a folder dialog only offers folders that exist.");
        }
        EndDialog(_openFolder!, Array.ConvertAll(paths, path => new PickedFolder(path)));
    }

    /// <summary>Cancels the dialog up now, as the user would: its task completes with nothing, as posted work.</summary>
    /// <exception cref="InvalidOperationException">No dialog is up.</exception>
    /// <remarks>An alert is cancelled with its cancel button (Escape); one without such a button can't be.</remarks>
    public void CancelDialog()
    {
        if (AlertRequest is { } alert)
        {
            var cancel = alert.Buttons.ToList().FindIndex(b => b.IsCancel);
            if (cancel < 0) throw new InvalidOperationException("The alert up has no cancel button: Escape does nothing; press one of its buttons (AnswerAlert).");
            AnswerAlert(cancel);
            return;
        }
        (_cancelDialog ?? throw new InvalidOperationException("No dialog is up."))();
    }

    /// <summary>Why an answer for <paramref name="wanted"/> doesn't fit: which dialog is up, if any.</summary>
    private string DialogMismatch(string wanted) =>
        OpenFileRequest is not null ? $"The dialog up is an open-file dialog, not {wanted}." :
        SaveFileRequest is not null ? $"The dialog up is a save dialog, not {wanted}." :
        OpenFolderRequest is not null ? $"The dialog up is a folder dialog, not {wanted}." :
        AlertRequest is not null ? $"The dialog up is an alert, not {wanted}." :
        PrintRequest is not null ? $"The dialog up is the print panel, not {wanted}." :
        $"No dialog is up, so there is no {wanted} to answer.";

    /// <summary>Takes the dialog down; its task completes with <paramref name="value"/> in posted work.</summary>
    private void EndDialog<T>(TaskCompletionSource<T> result, T value)
    {
        using var app = _platform.EnterAppCode();
        _cancelDialog = null;
        _openFiles = null;
        _saveFile = null;
        _openFolder = null;
        OpenFileRequest = null;
        SaveFileRequest = null;
        OpenFolderRequest = null;
        _alert = null;
        AlertRequest = null;
        _print = null;
        PrintRequest = null;
        // Posted, as on a real backend: the code awaiting the answer runs as UI work of its own.
        _platform.Dispatcher.Post(() => result.SetResult(value));
        if (!IsClosed) UpdateFocus();
    }

    private TaskCompletionSource<string?>? _share;

    /// <summary>
    /// The share menu up now (<see cref="IPlatformView.ShareAsync"/>): what is shared and where the menu points, or null.
    /// Answer it with <see cref="ChooseShareService"/> or <see cref="DismissShare"/>.
    /// </summary>
    public (ShareContent Content, Rect Anchor)? ShareRequest { get; private set; }

    /// <inheritdoc/>
    public bool SupportsSharing => _platform.Options.SupportsSharing;

    /// <inheritdoc/>
    /// <remarks>
    /// The menu stays up (<see cref="ShareRequest"/>) until a test answers it; without
    /// <see cref="HeadlessOptions.SupportsSharing"/> the task completes with null at once.
    /// </remarks>
    public Task<string?> ShareAsync(ShareContent content, Rect anchor)
    {
        ArgumentNullException.ThrowIfNull(content);
        content.Validate();
        ThrowIfClosed();
        _platform.Dispatcher.VerifyAccess();
        if (!SupportsSharing) return Task.FromResult<string?>(null);
        if (_share is not null) throw new InvalidOperationException("A share menu of this view is up already.");
        _share = new TaskCompletionSource<string?>();
        ShareRequest = (content, anchor);
        return _share.Task;
    }

    /// <summary>
    /// Chooses <paramref name="service"/> in the share menu up now, as the user would: the menu goes and the task
    /// completes with the service's name, in posted work.
    /// </summary>
    /// <exception cref="InvalidOperationException">No share menu is up.</exception>
    public void ChooseShareService(string service)
    {
        ArgumentException.ThrowIfNullOrEmpty(service);
        EndShare(service);
    }

    /// <summary>Dismisses the share menu up now, as the user would: the task completes with null, in posted work.</summary>
    /// <exception cref="InvalidOperationException">No share menu is up.</exception>
    public void DismissShare() => EndShare(null);

    private void EndShare(string? service)
    {
        var share = _share ?? throw new InvalidOperationException("No share menu is up.");
        using var app = _platform.EnterAppCode();
        _share = null;
        ShareRequest = null;
        _platform.Dispatcher.Post(() => share.SetResult(service));
    }

    private readonly List<LookUpText> _lookUps = new();

    /// <summary>What the app had the system show what it knows of (<see cref="TryLookUp"/>), in order.</summary>
    public IReadOnlyList<LookUpText> LookUps => _lookUps;

    /// <inheritdoc/>
    public bool SupportsLookUp => _platform.Options.SupportsLookUp;

    /// <inheritdoc/>
    /// <remarks>Nothing shows: the text is recorded in <see cref="LookUps"/>; false without <see cref="HeadlessOptions.SupportsLookUp"/>.</remarks>
    public bool TryLookUp(LookUpText text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text.Text);
        if (!(text.FontSize > 0)) throw new ArgumentOutOfRangeException(nameof(text), "The font's size is positive.");
        ThrowIfClosed();
        _platform.Dispatcher.VerifyAccess();
        if (!SupportsLookUp) return false;
        _lookUps.Add(text);
        return true;
    }

    /// <inheritdoc/>
    public bool SupportsEmojiPanel => _platform.Options.SupportsEmojiPanel;

    /// <summary>Whether the emoji panel is up for the text being edited (<see cref="IPlatformView.TryShowEmojiPanel"/>): pick from it with <see cref="PickEmoji"/>.</summary>
    public bool IsEmojiPanelOpen { get; private set; }

    /// <inheritdoc/>
    public bool TryShowEmojiPanel()
    {
        ThrowIfClosed();
        _platform.Dispatcher.VerifyAccess();
        if (!SupportsEmojiPanel || !IsFocused || TextInput is null || TextInputOptions.IsReadOnly) return false;
        IsEmojiPanelOpen = true;
        return true;
    }

    /// <summary>Picks <paramref name="emoji"/> in the emoji panel, as the user would: it is committed to the text being edited, and the panel closes.</summary>
    /// <exception cref="InvalidOperationException">The panel isn't open.</exception>
    public void PickEmoji(string emoji)
    {
        if (!IsEmojiPanelOpen) throw new InvalidOperationException("The emoji panel isn't open: nothing can be picked in it.");
        IsEmojiPanelOpen = false;
        SendText(emoji);
    }

    /// <summary>
    /// Uses one of the system's services on the selection of the active text input, as the user would from the
    /// Services menu: <paramref name="service"/> reads the selected text and, when <paramref name="returnsText"/>, gives
    /// the text that replaces it (null for none). As on macOS, a service is offered only for selected text that isn't a
    /// password, and one that returns text only where the text can be edited: false, without calling it, otherwise.
    /// </summary>
    public bool UseService(Func<string, string?> service, bool returnsText = false)
    {
        ArgumentNullException.ThrowIfNull(service);
        ThrowIfClosed();
        string? result;
        TextRange selection;
        using (_platform.EnterAppCode())
        {
            if (TextInput is not { } client || TextInputOptions.Kind == TextInputKind.Password) return false;
            if (returnsText && TextInputOptions.IsReadOnly) return false;
            selection = client.Selection;
            if (selection.IsEmpty) return false;
            result = service(client.GetText(selection));
        }
        if (returnsText && result is not null) SendText(result, selection);
        return true;
    }

    private void ThrowIfDialogUp()
    {
        if (IsDialogUp) throw new InvalidOperationException("A dialog is up on the view: it takes no input until it is answered.");
        if (_platform.AlertRequest is not null) throw new InvalidOperationException("The app's alert is up: no window takes input until it is answered.");
    }

    /// <summary>
    /// Simulates the view being covered, minimized or uncovered. Frames requested while it is hidden are produced once
    /// it is visible again.
    /// </summary>
    public void SetVisible(bool visible)
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        ChangeVisibility(() => _covered = !visible);
    }

    /// <summary>
    /// Asks to close the view, as the user clicking its close button would. The handler decides; when it agrees, the
    /// view closes. Without <see cref="WindowAbilities.Close"/> the button is disabled: nothing happens.
    /// </summary>
    /// <returns>Whether the view closed.</returns>
    public bool RequestClose()
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (!Abilities.HasFlag(WindowAbilities.Close) || !_handler.OnCloseRequested()) return false;
        Close();
        return true;
    }

    /// <summary>Closes the view without asking the handler, as an app closing its own window does.</summary>
    public void Dispose() => Close();

    /// <summary>Asks the handler whether the view may close (<see cref="IViewHandler.OnCloseRequested"/>), closing nothing: the platform's Exit asks every view before it closes any.</summary>
    internal bool AsksToClose() => IsClosed || _handler.OnCloseRequested();

    private void Close()
    {
        using var app = _platform.EnterAppCode();
        if (IsClosed) return;
        // The popup windows placed beside it are taken off the screen first, as a compositor dismisses them; the views
        // it owns close first, as the system closes child windows with theirs.
        if (_platform.PlacesPopupWindows) DismissPopupsOn();
        if (IsClosed) return;
        while (_owned.Count > 0) _owned[^1].Close();
        IsClosed = true;
        PointerLock = PointerLock.None;
        Owner?._owned.Remove(this);
        // A dialog still up closes with the view, choosing nothing.
        _cancelDialog?.Invoke();
        if (_share is not null) EndShare(null);
        IsFrameRequested = false;
        FrameDueAt = null;
        TextInput = null;
        _platform.WebViews?.Leave(this);
        _platform.Remove(this);
        _renderer.Dispose();
        _handler.OnClosed();
    }

    private void ThrowIfClosed() => ObjectDisposedException.ThrowIf(IsClosed, this);

    private void ThrowIfPointerPasses()
    {
        if (IgnoresPointer) throw new InvalidOperationException("The pointer passes through this view (ViewOptions.IgnoresPointer): send it to what is under it.");
    }
}
