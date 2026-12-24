using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Popups on windows of their own (<see cref="PopupSurface"/>): where the platform has popup windows
/// (<see cref="IPlatform.SupportsPopupWindows"/>), a popup beside an element reaches past the window's edges, as a
/// native menu does.
/// </summary>
/// <remarks>
/// <para>
/// Which popups: those beside an element, but for one over it (<see cref="PopupPlacement.Over"/>, a dialog's dimmed
/// layer), whatever they show (menus, a combo box's list, a date picker's calendar, popovers, tooltips, context menus),
/// so they look and act the same wherever they go. Those on the window itself (notices) and over an element stay in
/// the window, being about it. Which it is is settled as the popup opens, for as long as it is open: in the window
/// where the platform has no popup windows, where the window isn't on the screen then, or where the platform can't make
/// one see-through.
/// </para>
/// <para>
/// Such a popup is laid out in the window's coordinates as any, in the work area of the screen its anchor is on instead
/// of the window (it goes below its anchor, or above where there is more room there, and is moved along to stay on the
/// screen), and is drawn on its surface, which the window moves over it, rather than in the window: so it comes above
/// everything the window draws, the popups shown in it (notices, dialogs) too.
/// </para>
/// <para>
/// Where the system places popup windows itself (<see cref="IPlatform.PlacesPopupWindows"/>: Wayland, where a window
/// knows neither where it is nor where the screens are), such a popup is measured in the room of a screen and asked for
/// beside its anchor, on the view its anchor is on (the window's, or the surface of the menu a submenu hangs from), with
/// what the system may do to keep it on the screen: flip it to the anchor's other side, slide it along, make it smaller,
/// as the window does inside itself. The system answers where it put it, and the popup is laid out there (made smaller,
/// a long list scrolls). Until then it is laid out where it was asked for, but its surface shows nothing, and it is
/// neither hit nor drawn; the system taking it off the screen on its own closes it (<see cref="PopupCloseReason.Dismissed"/>).
/// </para>
/// <para>
/// Frames: each of the window's views asks for frames and produces them on its own (its render thread draws them as
/// its display refreshes). The window is moved on and laid out (its animations, its <see cref="Rendering"/> handlers,
/// its layout, hover) by the first of them to produce a frame once something changed, at most once for a display
/// refresh unless something changed again; the others draw what that frame laid out.
/// </para>
/// <para>
/// Input: what a surface gets is the window's input, moved into the window's coordinates; the window keeps the view each
/// pointer was last over, so that the system telling one view the pointer left as it comes into another is no news.
/// Keys always go to the window's view, which keeps the keyboard while a popup shows.
/// </para>
/// <para>
/// Accessibility: a surface has no tree of its own; its popup's elements are read in the window's, as any popup's, at
/// their place on the screen past the window's edges. Tools: the elements are listed and laid out with the window's
/// (described as on a window of their own), automation's screenshots show the surfaces where they are
/// (<see cref="CaptureShownAsync"/>), but what tools draw over the window (a highlight, flashing) and the frames they
/// are told of are its view's only.
/// </para>
/// </remarks>
public partial class Window
{
    // How many surfaces whose popups closed are kept for the next ones: a menu and its submenu, or a list.
    private const int KeptSurfaces = 2;

    // The surfaces showing popups, as the popups opened; and those kept for the next popups, hidden.
    private readonly List<PopupSurface> _surfaces = new();
    private readonly List<PopupSurface> _keptSurfaces = new();

    // The target time of the frame that last moved the window on and laid it out, on whichever view; whether anything
    // asked for a frame since (a change, not just a frame each refresh); and whether the window's view hasn't drawn
    // that frame yet.
    private TimeSpan? _preparedAt;
    private bool _askedSincePrepared;
    private bool _viewBehind;

    // The surface each pointer was last over (null for the window's view), while it is over one of the window's views.
    private readonly Dictionary<long, PopupSurface?> _pointerSurfaces = new();

    // The view the pointer's shape was last given to.
    private IPlatformView? _cursorView;

    /// <summary>
    /// Whether a popup that opens now beside <paramref name="anchor"/> as <paramref name="placement"/> says goes on a
    /// window of its own (see <see cref="Window"/>).
    /// </summary>
    private bool OpensOnSurface(Element? anchor, PopupPlacement placement) =>
        anchor is not null && placement != PopupPlacement.Over && _platform is { SupportsPopupWindows: true } platform && _view is { } view
        && (platform.PlacesPopupWindows ? !view.IsHidden : view.DesktopBounds is not null);

    /// <summary>A surface for a popup, kept or new, hidden; null where the platform can't make one that shows only what is drawn.</summary>
    private PopupSurface? TakeSurface(bool passesThrough)
    {
        for (var i = _keptSurfaces.Count - 1; i >= 0; i--)
        {
            var kept = _keptSurfaces[i];
            if (kept.IgnoresPointer != passesThrough || kept.IsClosed) continue;
            _keptSurfaces.RemoveAt(i);
            return kept;
        }
        if (_platform is not { } platform || _view is not { } view) return null;
        var surface = new PopupSurface(this, platform, view, passesThrough);
        if (surface.View is { IsTransparent: true }) return surface;
        surface.Close();
        return null;
    }

    /// <summary>
    /// <paramref name="popup"/> closed: its surface hides, and is kept for another popup, or closes. Called once its
    /// element has left the tree, so what it drew is forgotten.
    /// </summary>
    private void ReleaseSurface(Popup popup)
    {
        if (popup.Surface is not { } surface) return;
        popup.Surface = null;
        _ = _surfaces.Remove(surface);
        surface.Popup = null;
        // Where the pointers over it are is known again from the next view to tell of them.
        foreach (var (id, over) in _pointerSurfaces)
        {
            if (over == surface) _ = _pointerSurfaces.Remove(id);
        }
        if (_cursorView == surface.View) _cursorView = null;
        if (surface.IsClosed) return;
        surface.Hide();
        surface.Clear();
        if (IsOpen && _keptSurfaces.Count < KeptSurfaces) _keptSurfaces.Add(surface);
        else surface.Close();
    }

    /// <summary>The window closed: the surfaces kept close too (the platform closed those showing popups with the window).</summary>
    private void CloseKeptSurfaces()
    {
        foreach (var surface in _keptSurfaces) surface.Close();
        _keptSurfaces.Clear();
        _pointerSurfaces.Clear();
        _cursorView = null;
        _preparedAt = null;
        _viewBehind = false;
    }

    /// <summary>A surface's view closed: with the window's, or as it was released.</summary>
    internal void OnSurfaceClosed(PopupSurface surface) => _ = _keptSurfaces.Remove(surface);

    /// <summary>The system placed a surface it places itself (<see cref="PopupSurface.Placed"/>): its popup is laid out there, and drawn.</summary>
    internal void OnSurfacePlaced(PopupSurface surface)
    {
        if (surface.Popup is null || !IsOpen) return;
        // Its popup may have come under a still pointer, or left it.
        OnElementsMoved();
        Ask("the system placed a popup window");
    }

    /// <summary>
    /// The system took a surface it places off the screen on its own (on Wayland, the compositor dismissed it): its
    /// popup closes, from posted work, as the system tells it in the middle of whatever it does (hiding the window).
    /// </summary>
    internal void OnSurfaceDismissed(PopupSurface surface)
    {
        if (surface.Popup is not { } popup || !IsOpen || _dispatcher is not { } dispatcher) return;
        Ask("the system took a popup window off the screen");
        dispatcher.Post(() =>
        {
            if (popup.Surface == surface && popup.IsOpen) ClosePopup(popup, PopupCloseReason.Dismissed);
        });
    }

    /// <summary>
    /// Whether <paramref name="popup"/> waits for the system to place it (<see cref="IPlatform.PlacesPopupWindows"/>):
    /// shown nowhere yet, it is neither hit nor covers what is under where it is laid out.
    /// </summary>
    private static bool AwaitsPlace(Popup popup) => popup.Surface is { IsSystemPlaced: true, IsPlaced: false };

    /// <summary>The surface of the popup <paramref name="element"/> is in; null for one in the window's content or in a popup drawn in the window.</summary>
    private static PopupSurface? SurfaceHolding(Element element)
    {
        var root = element;
        while (root.Parent is { } parent) root = parent;
        return root.HostPopup?.Surface;
    }

    /// <summary>
    /// The room a popup the system places is measured in: the work area of the screen the window is on, or the largest
    /// screen's, as its place isn't known; the window's size where no screen is known.
    /// </summary>
    private Size SystemPopupRoom()
    {
        if (_view?.Screen is { } screen) return screen.WorkArea.Size;
        var room = Size.Zero;
        if (_platform is { } platform)
        {
            // Indexed: the list is an interface, whose enumerator a layout shouldn't allocate.
            var screens = platform.Screens;
            for (var i = 0; i < screens.Count; i++)
            {
                var size = screens[i].WorkArea.Size;
                if (size.Width * size.Height > room.Width * room.Height) room = size;
            }
        }
        return room.Width > 0 && room.Height > 0 ? room : _metrics.Size;
    }

    /// <summary>
    /// Where a popup on a surface the system places goes: where the system put it, once it answered; else where it is
    /// asked to go, before any adjustment. Settles what the surface asks for: beside its anchor on the view the anchor is
    /// on, at the size its popup wants in the room of a screen, with what the system may do to keep it on the screen
    /// (as the window does inside itself: flipped to the anchor's other side, slid along it, made smaller).
    /// </summary>
    private Rect PlacedBySystem(Popup popup, PopupSurface surface, Element content, Rect anchor)
    {
        var room = SystemPopupRoom();
        content.Measure(room);
        var desired = content.DesiredSize;
        var width = MathF.Min(popup.MatchAnchorWidth ? MathF.Max(desired.Width, anchor.Width) : desired.Width, room.Width);
        var height = MathF.Min(desired.Height, room.Height);
        // In whole units, as systems place them: so what is asked for stays the same from one layout to the next.
        var size = new Size(MathF.Ceiling(width - Slack), MathF.Ceiling(height - Slack));
        var reach = content.DrawingReach(new Rect(Point.Zero, size));
        var outset = new Thickness(
            MathF.Ceiling(MathF.Max(0, -reach.X) - Slack), MathF.Ceiling(MathF.Max(0, -reach.Y) - Slack),
            MathF.Ceiling(MathF.Max(0, reach.Right - size.Width) - Slack), MathF.Ceiling(MathF.Max(0, reach.Bottom - size.Height) - Slack));
        var side = popup.Placement switch
        {
            PopupPlacement.Above => PopupSide.Above,
            PopupPlacement.End => PopupSide.Right,
            PopupPlacement.Start => PopupSide.Left,
            _ => PopupSide.Below,
        };
        var align = popup.Alignment switch
        {
            PopupAlignment.Center => PopupAlign.Center,
            PopupAlignment.End => PopupAlign.End,
            _ => PopupAlign.Start,
        };
        var adjustments = side is PopupSide.Right or PopupSide.Left
            ? PopupAdjustments.FlipX | PopupAdjustments.SlideY | PopupAdjustments.ResizeX | PopupAdjustments.ResizeY
            : PopupAdjustments.FlipY | PopupAdjustments.SlideX | PopupAdjustments.ResizeX | PopupAdjustments.ResizeY;
        // Beside the view its anchor is on, in that view's coordinates (a submenu's beside its menu's surface, once that
        // is placed: the system puts a popup beside one it shows), in whole units.
        var parent = SurfaceHolding(popup.Anchor!);
        var parentView = parent is null ? _view : parent is { IsPlaced: true } ? parent.View : null;
        var parentOrigin = parent?.Area.TopLeft ?? Point.Zero;
        var parentAnchor = RoundOut(anchor.Offset(-parentOrigin.X, -parentOrigin.Y));
        PopupPosition? wanted = null;
        if (parentView is not null)
        {
            // The same as last asked, the same object: a layout that changed nothing of it allocates nothing.
            wanted = surface.Wanted is { } last && last.Parent == parentView && last.Anchor == parentAnchor && last.Size == size && last.Side == side
                && last.Align == align && last.Gap == popup.Gap && last.Offset == popup.Offset && last.Adjustments == adjustments && last.Outset == outset
                ? last
                : new PopupPosition
                {
                    Parent = parentView,
                    Anchor = parentAnchor,
                    Size = size,
                    Side = side,
                    Align = align,
                    Gap = popup.Gap,
                    Offset = popup.Offset,
                    Adjustments = adjustments,
                    Outset = outset,
                };
        }
        Rect rect;
        if (surface.Placed is { } placed)
        {
            var origin = surface.PlacedParent is { } placedParent ? placedParent.Area.TopLeft : Point.Zero;
            rect = placed.Offset(origin);
            // To be asked for anew (it wants another size, say): at the size it asks for from where it is, until the
            // system answers; its surface draws nothing new until then (see PopupSurface.AwaitsAnswer).
            if (wanted is not null && wanted != surface.PlacedFor) rect = new Rect(rect.X, rect.Y, size.Width, size.Height);
        }
        else if (wanted is not null)
        {
            rect = wanted.Unadjusted.Offset(parentOrigin);
        }
        else
        {
            // Its parent not placed yet (for a moment): where it would go beside the anchor, seen from the window.
            rect = new PopupPosition { Parent = _view!, Anchor = anchor, Size = size, Side = side, Align = align, Gap = popup.Gap, Offset = popup.Offset }.Unadjusted;
        }
        // Made smaller than it wants by the system, or by the room: laid out in that (a long list scrolls).
        if (rect.Width < desired.Width - Slack || rect.Height < desired.Height - Slack) content.Measure(rect.Size);
        surface.Want(wanted, parent, rect.Inflate(surface.PlacedOutset));
        return rect;

        static Rect RoundOut(Rect rect) => Rect.FromLTRB(MathF.Floor(rect.X + Slack), MathF.Floor(rect.Y + Slack), MathF.Ceiling(rect.Right - Slack), MathF.Ceiling(rect.Bottom - Slack));
    }

    // What lengths may be off by, from adding up fractions of units, and still be the whole units they are near.
    private const float Slack = 0.001f;

    /// <summary>Whether some popup shows on a surface, whose frames may lay the window out.</summary>
    private bool HasSurfaces => _surfaces.Count > 0;

    /// <summary>
    /// Whether a frame of the window's view (<paramref name="surface"/> null) or of a surface's, at
    /// <paramref name="timing"/>, moves the window on and lays it out while popups show on surfaces: unless another
    /// view's frame did that for this refresh and nothing asked since. A surface's frame does it only for a frame the
    /// window asked for; the window's view for any (one it asked for at a time, a caret's blink, too), as without
    /// surfaces.
    /// </summary>
    private bool ShouldPrepare(PopupSurface? surface, in FrameTiming timing)
    {
        if (surface is not null && !_frameRequested) return false;
        if (_askedSincePrepared || _preparedAt is not { } at) return true;
        // Views on the same display are told the same refresh, if not to the tick: within half of one is the same.
        var apart = (timing.TargetTime - at).Duration();
        return apart.Ticks * 2 >= timing.RefreshInterval.Ticks;
    }

    /// <summary>Asks every view of the window for a frame: the window's, and the surfaces showing popups.</summary>
    private void RequestViewFrames()
    {
        _view?.RequestFrame();
        foreach (var surface in _surfaces) surface.RequestFrame();
    }

    /// <summary>
    /// A frame laid the window out, on <paramref name="producer"/>'s view (null for the window's): the other views draw
    /// it too.
    /// </summary>
    private void RequestOtherViewFrames(PopupSurface? producer)
    {
        if (producer is not null && _view is { } view)
        {
            _viewBehind = true;
            view.RequestFrame();
        }
        foreach (var surface in _surfaces)
        {
            if (surface != producer) surface.RequestFrame();
        }
    }

    /// <summary>
    /// After layout: each popup on a surface shows there, the surface over where it was laid out (its element and what it
    /// draws around it, such as its shadow, out to whole pixels); hidden while it shows nothing.
    /// </summary>
    private void PlaceSurfaces()
    {
        if (_platform is { PlacesPopupWindows: true })
        {
            // Placed by the system, as the window last laid them out, the parents first (they opened first).
            for (var i = 0; i < _surfaces.Count; i++)
            {
                var surface = _surfaces[i];
                if (surface.Popup is not { } placed) continue;
                surface.PlaceBySystem(placed.Content.IsVisible);
                if (IsClosedDuringFrame) return;
            }
            return;
        }
        // Where the window isn't on the screen (hidden, minimized) its surfaces aren't either, and stay as they are.
        if (_view?.DesktopBounds is not { } desktop) return;
        var scale = LayoutScale;
        for (var i = 0; i < _surfaces.Count; i++)
        {
            var surface = _surfaces[i];
            if (surface.Popup is not { } popup) continue;
            var content = popup.Content;
            var area = content.IsVisible ? content.DrawingReach(content.Bounds).SnapOut(scale) : Rect.Empty;
            surface.Place(area, desktop.TopLeft);
            if (IsClosedDuringFrame) return;
        }
    }

    /// <summary>
    /// Where a popup on a surface may go: the work area of the screen its anchor (<paramref name="anchor"/>, in the
    /// window) is on, in the window's coordinates; <paramref name="area"/>, the
    /// window's, where the window isn't on the screen.
    /// </summary>
    private Rect ScreenAreaFor(Rect anchor, Rect area)
    {
        if (_view is not { } view || view.DesktopBounds is not { } desktop || _platform is not { } platform) return area;
        var center = anchor.Center + desktop.TopLeft;
        var screens = platform.Screens;
        Screen? on = null;
        for (var i = 0; i < screens.Count; i++)
        {
            if (screens[i].Bounds.Contains(center))
            {
                on = screens[i];
                break;
            }
        }
        on ??= view.Screen;
        return on is null ? area : on.WorkArea.Offset(-desktop.X, -desktop.Y);
    }

    /// <summary>Produces a frame of <paramref name="surface"/>'s: its popup as the window last laid it out, moving the window on first where it is the first view to draw since it changed.</summary>
    internal Rect? ProduceSurfaceFrame(PopupSurface surface, Scene target, in FrameTiming timing)
    {
        surface.Composer.Recycler.NextFrame();
        // Drawn as the window lays out a frame (resized from there): the layout is done, the window drew nothing yet.
        if (_phase != FramePhase.None) return ComposeSurface(surface, target);
        try
        {
            if (ShouldPrepare(surface, timing) && !Prepare(timing, surface, timed: false, out _)) return null;
            _phase = FramePhase.Composition;
            return ComposeSurface(surface, target);
        }
        finally
        {
            EndFrame();
        }
    }

    private Rect? ComposeSurface(PopupSurface surface, Scene target)
    {
        var composer = surface.Composer;
        var background = Color.Transparent;
        composer.Begin(++_frameNumber, surface.Scale, background);
        // A surface whose popup closed draws nothing (it is about to hide).
        if (surface.Popup is { } popup && popup.IsOpen)
        {
            var area = surface.Area;
            _ = composer.Compose(popup.Content, -area.X, -area.Y, new Rect(0, 0, area.Width, area.Height), 1);
        }
        composer.LeaveUndrawn();
        composer.SettleWebViews(surface.View);
        return composer.Finish(target, background);
    }

    /// <summary>What a surface's element left as it left the tree was drawn on one of the surfaces: repainted there in its next frame.</summary>
    private void TakeDetachedOnSurfaces(in CompositionState state)
    {
        foreach (var surface in _surfaces)
        {
            if (surface.Composer.TakeDetached(state)) return;
        }
    }

    /// <summary>The surfaces not shown let go of the elements that left the tree, as their next frames would.</summary>
    private void ForgetDrawnThatLeftOnHiddenSurfaces()
    {
        foreach (var surface in _surfaces)
        {
            if (!surface.IsShown) surface.Composer.ForgetDrawnThatLeft();
        }
    }

    /// <summary>A pointer event on <paramref name="surface"/>, in the window's coordinates.</summary>
    internal void OnSurfacePointer(PopupSurface surface, in PointerEvent e) => OnPointerFrom(surface, e);

    /// <summary>
    /// Whether an event of pointer <paramref name="e"/> from <paramref name="from"/> (a surface, or null for the
    /// window's view) is news: a pointer leaving a view it is no longer over, as it came into another, isn't. Keeps the
    /// view the pointer is over.
    /// </summary>
    private bool TrackPointerView(PopupSurface? from, in PointerEvent e)
    {
        if (from is null && _surfaces.Count == 0 && _pointerSurfaces.Count == 0) return true;
        var id = e.PointerId;
        var known = _pointerSurfaces.TryGetValue(id, out var over);
        if (e.Kind is PointerEventKind.Leave or PointerEventKind.Cancel)
        {
            if (known && over != from && !(over?.IsClosed ?? false)) return false;
            _ = _pointerSurfaces.Remove(id);
            return true;
        }
        if (!known || over != from) _pointerSurfaces[id] = from;
        return true;
    }

    /// <summary>The view the pointer shapes are given to: that of the surface the mouse is over, else the window's.</summary>
    private IPlatformView? CursorView(long? pointer) =>
        pointer is { } id && _pointerSurfaces.TryGetValue(id, out var over) && over is { View: { } view } ? view : _view;

    /// <summary>
    /// The surface showing a popup at <paramref name="point"/> in the window's coordinates, the last opened first, and
    /// the point in it; null where the window's view is there. Surfaces the pointer passes through don't count.
    /// </summary>
    internal PopupSurface? SurfaceAt(Point point)
    {
        for (var i = _surfaces.Count - 1; i >= 0; i--)
        {
            var surface = _surfaces[i];
            if (surface.IsPlaced && !surface.IgnoresPointer && surface.Area.Contains(point)) return surface;
        }
        return null;
    }

    /// <summary>
    /// For automation, which lets a window catch up with what it was told wherever it is: draws a frame on each of the
    /// window's views that asks for one now, even hidden (<see cref="IViewCapture.DrawFrame"/>), the window's first.
    /// </summary>
    internal void DrawAskedFrames()
    {
        if (View is IViewCapture view && (_frameRequested || _nextFrameRequested || _viewBehind)) view.DrawFrame();
        for (var i = _surfaces.Count - 1; i >= 0; i--)
        {
            if (i < _surfaces.Count && _surfaces[i] is { IsFrameRequested: true, View: IViewCapture surface }) surface.DrawFrame();
        }
    }

    /// <summary>What the window shows, in its coordinates: its view, and its popups on windows of their own wherever they reach.</summary>
    internal Rect ShownArea
    {
        get
        {
            var area = new Rect(0, 0, _metrics.Size.Width, _metrics.Size.Height);
            foreach (var surface in _surfaces)
            {
                if (surface.IsPlaced) area = area.Union(surface.Area);
            }
            return area;
        }
    }

    /// <summary>
    /// For automation and tests: what the window shows, as its renderers drew it (covered or hidden too): its view's
    /// frame, with its popups on windows of their own drawn over it where they are, the last opened on top; the image
    /// reaches as far as they do (<see cref="ShownArea"/>), transparent around the window there. Call on the UI thread.
    /// </summary>
    /// <returns>The image, at the window's scale, and where its top-left corner is in the window's coordinates.</returns>
    /// <exception cref="InvalidOperationException">The window isn't open, or its platform draws no frames to capture.</exception>
    internal async Task<(CapturedFrame Frame, Point Origin)> CaptureShownAsync()
    {
        if (View is not IViewCapture view) throw new InvalidOperationException("The window isn't open, or its platform draws no frames to capture.");
        // The pages of web views are the system's, drawn over the window's own frames: pictures of them are drawn in those.
        await HoldWebStillsAsync().ConfigureAwait(true);
        if (View != view) throw new InvalidOperationException("The window closed before its capture.");
        var shown = ShownArea;
        var main = view.CaptureAsync();
        var popups = new List<(Rect Area, Task<CapturedFrame> Frame)>();
        foreach (var surface in _surfaces)
        {
            if (surface is { IsPlaced: true, View: IViewCapture capture }) popups.Add((surface.Area, capture.CaptureAsync()));
        }
        var frame = await main.ConfigureAwait(true);
        if (popups.Count == 0) return (frame, Point.Zero);
        var frames = new List<(Rect Area, CapturedFrame Frame)>(popups.Count);
        foreach (var (area, popup) in popups) frames.Add((area, await popup.ConfigureAwait(true)));
        return (WithPopups(frame, shown, frames), shown.TopLeft);
    }

    private async Task HoldWebStillsAsync()
    {
        if (!_main.DrawsWebViews && !_surfaces.Exists(static surface => surface.Composer.DrawsWebViews)) return;
        // Up to date first: what the frame asked for changes may hide or show pages.
        DrawAskedFrames();
        var pages = new List<WebView>();
        _main.CollectWebViews(pages);
        foreach (var surface in _surfaces) surface.Composer.CollectWebViews(pages);
        foreach (var page in pages) await page.HoldStillAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// <paramref name="window"/>, the window's frame, with its popups' over it, the last on top, on an image of
    /// <paramref name="shown"/> (the window's coordinates: the window and wherever its popups reach) at the window's
    /// scale; transparent where neither is. A popup on a screen of another scale is taken at the nearest of its pixels.
    /// </summary>
    private static CapturedFrame WithPopups(CapturedFrame window, Rect shown, List<(Rect Area, CapturedFrame Frame)> popups)
    {
        var scale = window.Scale;
        var left = (int)MathF.Floor(shown.X * scale);
        var top = (int)MathF.Floor(shown.Y * scale);
        var width = (int)MathF.Ceiling(shown.Right * scale) - left;
        var height = (int)MathF.Ceiling(shown.Bottom * scale) - top;
        var pixels = new byte[width * height * 4];
        // The window's own pixels, where its (0, 0) is in the image (the shown area holds the window).
        var windowLeft = -left;
        var count = Math.Min(window.PixelWidth, width - windowLeft);
        for (var y = 0; y < window.PixelHeight && count > 0; y++)
        {
            var row = y - top;
            if (row < 0 || row >= height) continue;
            Array.Copy(window.Pixels, y * window.PixelWidth * 4, pixels, ((row * width) + windowLeft) * 4, count * 4);
        }
        foreach (var (area, popup) in popups)
        {
            var x0 = (int)MathF.Round(area.X * scale) - left;
            var y0 = (int)MathF.Round(area.Y * scale) - top;
            var w = (int)MathF.Round(area.Width * scale);
            var h = (int)MathF.Round(area.Height * scale);
            var ratio = popup.Scale / scale;
            for (var y = 0; y < h; y++)
            {
                var row = y0 + y;
                var sourceY = Math.Min(popup.PixelHeight - 1, (int)(y * ratio));
                if (row < 0 || row >= height || sourceY < 0) continue;
                for (var x = 0; x < w; x++)
                {
                    var column = x0 + x;
                    var sourceX = Math.Min(popup.PixelWidth - 1, (int)(x * ratio));
                    if (column < 0 || column >= width || sourceX < 0) continue;
                    // Premultiplied "over": the popup's pixel, and what is under it as far as it is see-through.
                    var from = ((sourceY * popup.PixelWidth) + sourceX) * 4;
                    var to = ((row * width) + column) * 4;
                    var keep = 255 - popup.Pixels[from + 3];
                    for (var c = 0; c < 4; c++) pixels[to + c] = (byte)(popup.Pixels[from + c] + (((pixels[to + c] * keep) + 127) / 255));
                }
            }
        }
        return new CapturedFrame(width, height, scale, pixels);
    }

    /// <summary>The surfaces showing popups now, the last opened on top: for automation, which shows what the user sees.</summary>
    internal IReadOnlyList<PopupSurface> Surfaces => _surfaces;

    /// <summary>Whether a view of the window hasn't drawn what the window last laid out: the window's view, or a surface.</summary>
    private bool AreViewsBehind
    {
        get
        {
            if (_viewBehind) return true;
            foreach (var surface in _surfaces)
            {
                if (surface.IsFrameRequested) return true;
            }
            return false;
        }
    }
}
