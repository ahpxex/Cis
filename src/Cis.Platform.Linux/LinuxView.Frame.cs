using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The window's frame where the compositor draws none: the title bar the handler draws
/// (<see cref="HandlerDrawsTitleBar"/>), which moves the window, maximizes or restores it with a double press and shows
/// the compositor's window menu with the secondary button, and the band inside the window's edges that resizes it.
/// </summary>
/// <remarks>
/// <para>
/// A standard window asks the compositor to draw its frame (<c>xdg-decoration</c>, server side); a compositor without
/// the protocol (GNOME's) draws none, and the window draws its own. A window that keeps the system's frame without its
/// title bar (<see cref="TitleBarStyle.None"/>), one whose title bar is overlaid (<see cref="TitleBarStyle.Overlay"/>)
/// and a borderless one ask for none: a compositor's frame is a title bar too, which they have none of, or have the
/// handler draw.
/// </para>
/// <para>
/// A press the frame takes (on the title bar, on the edge band) never reaches the content, nor does its release: the
/// window moves once the pointer goes past the drag threshold with the button held, so a press that doesn't move (the
/// first of a double press) leaves the window where it is; an edge's press resizes at once, as the compositor's frames
/// do. Over the edge band the pointer shows the resize shape of the edge or corner it is on.
/// </para>
/// </remarks>
internal sealed partial class LinuxView
{
    /// <summary>The title bar's height where the handler draws it, in logical units.</summary>
    internal const float TitleBarHeight = 36;

    /// <summary>How far in from its edges a press resizes a window that draws its own frame, in logical units.</summary>
    internal const float ResizeBorder = 6;

    /// <summary>How far along an edge from a corner a press resizes by the corner, in logical units.</summary>
    internal const float ResizeCorner = 16;

    // Whether the window asks the compositor to draw no frame: it draws what it has of one itself.
    private readonly bool _clientSide;
    private readonly bool _drawsTitleBar;
    // Whether the handler is asked of every primary press whether it moves the window (no title bar, or no frame).
    private readonly bool _movesFromAnywhere;
    // The edges the latest configure said the window is tiled against: they don't resize.
    private XdgToplevel.ResizeEdge _pendingTiled;
    private XdgToplevel.ResizeEdge _tiled;
    // A primary press on the title bar, held, that moves the window once the pointer goes past the drag threshold.
    private WaylandSeat? _moveSeat;
    private uint _moveSerial;
    private Point _moveFrom;

    /// <summary>
    /// Whether the handler draws the window's whole title bar: where the compositor draws no frame and the window has
    /// a standard or overlaid title bar. The strip is <see cref="TitleBarHeight"/> high, outside full screen.
    /// </summary>
    public bool HandlerDrawsTitleBar => _drawsTitleBar;

    /// <summary>Whether the handler draws the window's buttons: wherever it draws the title bar.</summary>
    public bool HandlerDrawsWindowButtons => _drawsTitleBar;

    /// <summary>The safe area: the strip of the title bar the handler draws, outside full screen.</summary>
    private Thickness SafeArea => _drawsTitleBar && !_fullScreen ? new Thickness(0, TitleBarHeight, 0, 0) : default;

    /// <summary>Whether a window of these options asks the compositor to draw no frame.</summary>
    private static bool IsClientSide(ViewOptions options, bool compositorDrawsFrames) =>
        options.Kind == WindowKind.Popup || options.Borderless || options.TitleBar != TitleBarStyle.Standard || !compositorDrawsFrames;

    /// <summary>Whether the handler draws the title bar of a window of these options.</summary>
    private static bool DrawsTitleBar(ViewOptions options, bool clientSide) =>
        clientSide && options.Kind != WindowKind.Popup && !options.Borderless && options.TitleBar != TitleBarStyle.None;

    private void ReadTiled(XdgToplevel.State state)
    {
        _pendingTiled |= state switch
        {
            XdgToplevel.State.TiledLeft => XdgToplevel.ResizeEdge.Left,
            XdgToplevel.State.TiledRight => XdgToplevel.ResizeEdge.Right,
            XdgToplevel.State.TiledTop => XdgToplevel.ResizeEdge.Top,
            XdgToplevel.State.TiledBottom => XdgToplevel.ResizeEdge.Bottom,
            _ => XdgToplevel.ResizeEdge.None,
        };
    }

    /// <summary>The edges a press at <paramref name="position"/> resizes the window by; none where it doesn't.</summary>
    internal XdgToplevel.ResizeEdge ResizeEdgeAt(Point position)
    {
        if (!_clientSide || Kind == WindowKind.Popup || _toplevel == 0 || _maximized || _fullScreen) return XdgToplevel.ResizeEdge.None;
        if ((_abilities & WindowAbilities.Resize) == 0) return XdgToplevel.ResizeEdge.None;
        return EdgeAt(position, _size, _tiled);
    }

    /// <summary>
    /// The edges a press at <paramref name="position"/> in a window of <paramref name="size"/> resizes it by: within
    /// <see cref="ResizeBorder"/> of an edge, both edges of a corner within <see cref="ResizeCorner"/> of it, but none
    /// of <paramref name="tiled"/> (the window's against the screen's edge or another window there).
    /// </summary>
    internal static XdgToplevel.ResizeEdge EdgeAt(Point position, Size size, XdgToplevel.ResizeEdge tiled)
    {
        if (position.X < 0 || position.Y < 0 || position.X >= size.Width || position.Y >= size.Height) return XdgToplevel.ResizeEdge.None;
        var left = position.X < ResizeBorder;
        var right = position.X >= size.Width - ResizeBorder;
        var top = position.Y < ResizeBorder;
        var bottom = position.Y >= size.Height - ResizeBorder;
        if (!left && !right && !top && !bottom) return XdgToplevel.ResizeEdge.None;
        // On an edge, near a corner: the corner's other edge too.
        if (top || bottom)
        {
            left |= position.X < ResizeCorner;
            right |= position.X >= size.Width - ResizeCorner;
        }
        if (left || right)
        {
            top |= position.Y < ResizeCorner;
            bottom |= position.Y >= size.Height - ResizeCorner;
        }
        var edges = XdgToplevel.ResizeEdge.None;
        if (left && !right) edges |= XdgToplevel.ResizeEdge.Left;
        if (right && !left) edges |= XdgToplevel.ResizeEdge.Right;
        if (top && !bottom) edges |= XdgToplevel.ResizeEdge.Top;
        if (bottom && !top) edges |= XdgToplevel.ResizeEdge.Bottom;
        return edges & ~tiled;
    }

    /// <summary>The pointer's shape over <paramref name="edges"/>; null off the edges.</summary>
    internal static WpCursorShapeDeviceV1.Shape? ResizeShape(XdgToplevel.ResizeEdge edges) => edges switch
    {
        XdgToplevel.ResizeEdge.Left or XdgToplevel.ResizeEdge.Right => WpCursorShapeDeviceV1.Shape.EwResize,
        XdgToplevel.ResizeEdge.Top or XdgToplevel.ResizeEdge.Bottom => WpCursorShapeDeviceV1.Shape.NsResize,
        XdgToplevel.ResizeEdge.TopLeft or XdgToplevel.ResizeEdge.BottomRight => WpCursorShapeDeviceV1.Shape.NwseResize,
        XdgToplevel.ResizeEdge.TopRight or XdgToplevel.ResizeEdge.BottomLeft => WpCursorShapeDeviceV1.Shape.NeswResize,
        _ => null,
    };

    /// <summary>
    /// A button went down at <paramref name="position"/> (the <paramref name="count"/>th in a row): whether the frame
    /// takes the press, which the content then doesn't see (nor its release, which <see cref="EndFramePress"/> hears).
    /// </summary>
    internal bool TakePress(WaylandSeat seat, uint serial, PointerButtons button, Point position, int count)
    {
        if (_closed || _platform.Failed || _toplevel == 0) return false;
        if (button == PointerButtons.Primary && ResizeEdgeAt(position) is var edges && edges != XdgToplevel.ResizeEdge.None)
        {
            XdgToplevel.Resize(_toplevel, seat.Proxy, serial, edges);
            return true;
        }
        if (button is not (PointerButtons.Primary or PointerButtons.Secondary)) return false;
        var onTitleBar = _drawsTitleBar && position.Y < SafeArea.Top;
        if (!onTitleBar && !(_movesFromAnywhere && button == PointerButtons.Primary)) return false;
        if (_handler.HitTestWindow(position) != WindowRegion.TitleBar) return false;
        // The handler may have closed the window as it was asked.
        if (_closed || _toplevel == 0) return true;
        if (button == PointerButtons.Secondary)
        {
            XdgToplevel.ShowWindowMenu(_toplevel, seat.Proxy, serial, (int)position.X, (int)position.Y);
            return true;
        }
        if (onTitleBar && count % 2 == 0 && (_abilities & WindowAbilities.Maximize) != 0)
        {
            _moveSeat = null;
            if (_maximized) XdgToplevel.UnsetMaximized(_toplevel);
            else XdgToplevel.SetMaximized(_toplevel);
            return true;
        }
        _moveSeat = seat;
        _moveSerial = serial;
        _moveFrom = position;
        return true;
    }

    /// <summary>The pointer moved to <paramref name="position"/>: past the drag threshold from a held press on the title bar, the window moves.</summary>
    internal void OnFramePointerMoved(Point position)
    {
        if (_moveSeat is not { } seat || _toplevel == 0) return;
        var threshold = _platform.InputSettings.DragThreshold;
        if (MathF.Abs(position.X - _moveFrom.X) < threshold.Width && MathF.Abs(position.Y - _moveFrom.Y) < threshold.Height) return;
        _moveSeat = null;
        XdgToplevel.Move(_toplevel, seat.Proxy, _moveSerial);
    }

    /// <summary>The button of a press the frame took went up.</summary>
    internal void EndFramePress() => _moveSeat = null;
}
