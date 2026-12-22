using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A window of a popup's own (<see cref="WindowKind.Popup"/>): a second surface of the <see cref="Window"/> that shows
/// the popup, where the popup may reach past the window's edges, as a native menu does. It is no window of Cis.UI's:
/// the popup's elements stay in the window's tree, with its focus, theme, input routing and accessibility tree, laid
/// out in the window's coordinates; the surface only shows them, from <see cref="Area"/>, and hands the window the input
/// it gets, moved into the window's coordinates.
/// </summary>
/// <remarks>
/// <para>
/// It composes its frames with a <see cref="FrameComposer"/> of its own, as its view has a render thread of its own;
/// it takes no keyboard (a popup window never does: keys go to the window, where focus is) and has no accessibility
/// tree (its elements are read in the window's, where assistive technology reads them, at their place on the screen).
/// </para>
/// <para>
/// Surfaces are kept for reuse: one opens hidden for a popup that needs one, shows as the popup is laid out, and hides
/// as it closes, kept for the next popup (see <see cref="Window"/>), so opening a menu doesn't make a window each time.
/// </para>
/// </remarks>
internal sealed class PopupSurface : IViewHandler
{
    private readonly Window _window;
    private readonly IPlatformView? _view;
    // Where the content's top-left corner was last asked to go on the desktop, and the size asked for.
    private Point _desktopOrigin = new(float.NaN, float.NaN);
    private Size _size;

    public PopupSurface(Window window, IPlatform platform, IPlatformView owner, bool ignoresPointer)
    {
        _window = window;
        Composer = new FrameComposer(window);
        IgnoresPointer = ignoresPointer;
        _view = platform.CreateView(new ViewOptions
        {
            Title = window.Title,
            Size = new Size(1, 1),
            Kind = WindowKind.Popup,
            Owner = owner,
            Transparent = true,
            Hidden = true,
            IgnoresPointer = ignoresPointer,
        }, this);
        if (IsClosed) return;
        Scale = _view.Metrics.Scale;
    }

    /// <summary>Composes the surface's frames.</summary>
    public FrameComposer Composer { get; }

    /// <summary>The surface's view; null once it closed.</summary>
    public IPlatformView? View => IsClosed ? null : _view;

    /// <summary>Whether the pointer passes through it (a tooltip's): it was made so, and only such a popup takes it.</summary>
    public bool IgnoresPointer { get; }

    /// <summary>The popup it shows; null while it is kept for another.</summary>
    public Popup? Popup { get; set; }

    /// <summary>What of the window's coordinates it shows: its popup's element where it draws, out to whole pixels.</summary>
    public Rect Area { get; private set; }

    /// <summary>
    /// Whether it shows its popup: placed over it and not hidden by the window (though the system may not show it now:
    /// with its window hidden or covered). What automation sees and draws.
    /// </summary>
    public bool IsPlaced { get; private set; }

    /// <summary>Whether its view is shown, as the platform last said: it draws the frames it asks for.</summary>
    public bool IsShown { get; private set; }

    /// <summary>Whether its view closed: with the window's, or released.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>Whether the window asked it for a frame it hasn't produced: it has something new to show.</summary>
    public bool IsFrameRequested { get; private set; }

    /// <summary>Device pixels per logical unit on the screen it is on.</summary>
    public float Scale { get; private set; } = 1;

    /// <summary>
    /// Asks its view for a frame, if it shows its popup: the window changed, or its popup. The request stays while the
    /// system doesn't show it (with its window hidden or covered), as the window's view's does.
    /// </summary>
    public void RequestFrame()
    {
        if (!IsPlaced || View is not { } view) return;
        IsFrameRequested = true;
        view.RequestFrame();
    }

    /// <summary>
    /// Shows its popup where the window laid it out, <paramref name="area"/> in the window's coordinates, the window's
    /// content being at <paramref name="desktop"/> on the desktop; hides it for an empty area. Moved and resized only as
    /// that changes.
    /// </summary>
    public void Place(Rect area, Point desktop)
    {
        if (View is not { } view) return;
        if (area.IsEmpty)
        {
            Hide();
            return;
        }
        var origin = new Point(desktop.X + area.X, desktop.Y + area.Y);
        // Set first: resizing a shown view may draw its new size right away, from the area.
        var moved = Area.TopLeft != area.TopLeft;
        Area = area;
        // Resized first: a desktop window keeps its bottom-left corner as it is resized where y goes up (macOS), so
        // its top-left corner goes where it is asked only once its size is the new one.
        if (area.Size != _size)
        {
            _size = area.Size;
            _ = view.TryResize(area.Size);
            if (View is null) return;
        }
        if (origin != _desktopOrigin)
        {
            _desktopOrigin = origin;
            _ = view.TryMove(origin);
        }
        // The same pixels drawn elsewhere in the window are new on the surface, though the elements stayed.
        if (moved) Composer.FullDamage = true;
        if (View is null) return;
        IsPlaced = true;
        // Asked before it shows, so it shows its popup's first frame, not what it showed for the last popup it had.
        RequestFrame();
        if (view.IsHidden) _ = view.TrySetHidden(false);
    }

    /// <summary>Hides its view, if shown: its popup closed, or shows nothing.</summary>
    public void Hide()
    {
        IsPlaced = false;
        IsFrameRequested = false;
        if (View is not { } view || view.IsHidden) return;
        _ = view.TrySetHidden(true);
    }

    /// <summary>Lets go of what it drew, for a surface kept for another popup: all of its next frame is new.</summary>
    public void Clear()
    {
        Composer.Clear();
        Area = Rect.Empty;
        _size = default;
        _desktopOrigin = new Point(float.NaN, float.NaN);
    }

    /// <summary>Closes its view.</summary>
    public void Close()
    {
        if (IsClosed) return;
        var view = _view;
        IsClosed = true;
        view?.Dispose();
    }

    // ---- The view's events -----------------------------------------------------------------------------------

    void IViewHandler.OnMetricsChanged(in ViewMetrics metrics)
    {
        // Drawn anew at a new size or scale, as the window's view is.
        Composer.FullDamage = true;
        Scale = metrics.Scale;
    }

    void IViewHandler.OnColorSchemeChanged(ColorScheme scheme)
    {
        // The window follows the system itself, as its own view tells it.
    }

    void IViewHandler.OnScrollBarStyleChanged(ScrollBarStyle style)
    {
    }

    void IViewHandler.OnReducesMotionChanged(bool reduces)
    {
    }

    void IViewHandler.OnContrastChanged(in ContrastPreference contrast)
    {
        // The window follows the system itself, as its own view tells it.
    }

    void IViewHandler.OnTextScaleChanged(float scale)
    {
        // The window follows the system itself, as its own view tells it, and lays out what is on this surface.
    }

    void IViewHandler.OnPlacementChanged(in WindowPlacement placement)
    {
        // Placed by the window; moved with it by the system.
    }

    // Placed by the window; popup windows the system places itself are not used yet.
    void IViewHandler.OnPopupPlaced(Rect? bounds)
    {
    }

    void IViewHandler.OnPointer(in PointerEvent e)
    {
        // What reaches it after its popup closed (the rest of a press that closed it) is over nothing of the window's.
        if (Popup is null) return;
        _window.OnSurfacePointer(this, e with { Position = e.Position + Area.TopLeft });
    }

    WindowRegion IViewHandler.HitTestWindow(Point position) => WindowRegion.Content;

    void IViewHandler.OnScroll(in ScrollEvent e)
    {
        if (Popup is not null) ((IViewHandler)_window).OnScroll(e with { Position = e.Position + Area.TopLeft });
    }

    void IViewHandler.OnGesture(in GestureEvent e)
    {
        if (Popup is not null) ((IViewHandler)_window).OnGesture(e with { Position = e.Position + Area.TopLeft });
    }

    // Nothing is dropped on a popup: what is dragged over it is over nothing of the app's.
    DropEffects IViewHandler.OnDrag(in DragEvent e) => DropEffects.None;

    // A popup window never has the keyboard; keys go to the window.
    bool IViewHandler.OnKey(in KeyEvent e) => false;

    bool IViewHandler.OnEditCommand(EditCommand command, bool perform) => false;

    void IViewHandler.OnFocusChanged(bool focused)
    {
    }

    void IViewHandler.OnVisibilityChanged(bool visible)
    {
        IsShown = visible;
        // No frame lets go of what the last one drew until it shows again.
        if (!visible) Composer.ForgetDrawnThatLeft();
    }

    Rect? IViewHandler.OnFrame(Scene target, in FrameTiming timing)
    {
        IsFrameRequested = false;
        return _window.ProduceSurfaceFrame(this, target, timing);
    }

    // Closed with the window, which it goes with.
    bool IViewHandler.OnCloseRequested() => true;

    void IViewHandler.OnClosed()
    {
        IsClosed = true;
        IsShown = false;
        IsPlaced = false;
        IsFrameRequested = false;
        Composer.Clear();
        _window.OnSurfaceClosed(this);
    }

    // Its popup's elements are read in the window's tree (see PopupSurface).
    IAccessibilityTree? IViewHandler.Accessibility => null;
}
