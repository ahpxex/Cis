using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// The window's frame when the view reaches into its title bar (<see cref="TitleBarStyle.Overlay"/>,
/// <see cref="TitleBarStyle.None"/>), and moving a window without one (<see cref="ViewOptions.Borderless"/>).
/// </summary>
/// <remarks>
/// <para>
/// The window keeps its caption style, so the system still treats it as a window with a title bar (snapping, the
/// window menu, the frame's shadow, rounded corners and resizing edges), but its client area is told to start at the
/// window's top (<c>WM_NCCALCSIZE</c>): the content is drawn where the caption was. The top resizing edge is then in
/// the client area, so hit testing answers it there; elsewhere the handler says what a point is
/// (<see cref="IViewHandler.HitTestWindow"/>): the title bar (<c>HTCAPTION</c>, which Windows moves the window by),
/// the window's buttons (<c>HTMINBUTTON</c>, <c>HTMAXBUTTON</c>, <c>HTCLOSE</c>), or content.
/// </para>
/// <para>
/// The DWM draws the caption buttons under the client area, which covers them, so over an overlaid title bar the
/// handler draws them (<see cref="IPlatformView.HandlerDrawsWindowButtons"/>). Windows sends the mouse's messages over
/// what hit testing calls the title bar or a button as the frame's (<c>WM_NC...</c>), with the place on the screen:
/// they are delivered as the client area's, so the handler's buttons are hovered and pressed as content is, and the
/// pointer moving between the strip and the content below stays over the view. A press on a button captures the mouse,
/// so its release comes back wherever it is; a press on the title bar is the system's, which moves or (double
/// clicked) maximizes the window, and isn't delivered.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinView
{
    private readonly TitleBarStyle _titleBar;

    /// <summary>Whether the content starts at the window's top, in place of the caption.</summary>
    private bool OwnsCaption => _titleBar != TitleBarStyle.Standard;

    /// <summary>Whether the handler says where the window moves from: a title bar of its own, or none.</summary>
    /// <remarks>A popup window goes where the app puts it: no press moves it.</remarks>
    private bool AsksWhereItMoves => (OwnsCaption || _borderless) && _kind != WindowKind.Popup;

    /// <summary>The height of the resizing edge, in pixels at the window's DPI.</summary>
    private int ResizeEdge => GetSystemMetricsForDpi(SM_CYSIZEFRAME, _dpi) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, _dpi);

    /// <summary>
    /// The height of the strip the caption had above the content, in pixels at the window's DPI: its edge and caption,
    /// or only the caption while maximized, when the edge is off the screen.
    /// </summary>
    private int CaptionStrip => GetSystemMetricsForDpi(SM_CYCAPTION, _dpi) + (IsZoomed(Handle) != 0 ? 0 : ResizeEdge);

    private static bool IsButton(nint hit) => hit is HTMINBUTTON or HTMAXBUTTON or HTCLOSE;

    /// <summary>Whether the mouse's messages over a part of the frame are delivered: the handler's title bar and buttons.</summary>
    private bool IsDelivered(nint hit) => AsksWhereItMoves && (hit == HTCAPTION || IsButton(hit));

    /// <summary>Handles the frame's messages for a view in the caption's place; false for those the window handles otherwise.</summary>
    private bool HandleFrame(uint message, nuint wParam, nint lParam, out nint result)
    {
        result = 0;
        if (!AsksWhereItMoves || _closed) return false;
        switch (message)
        {
            case WM_NCCALCSIZE when OwnsCaption:
                {
                    // The first rectangle is the window's; the system's answer is the client area inside its frame. The
                    // client keeps the window's top instead, or while maximized, the top the edge hanging off the
                    // screen leaves.
                    var rect = wParam != 0 ? &((NCCALCSIZE_PARAMS*)lParam)->rgrc0 : (RECT*)lParam;
                    var top = rect->Top;
                    result = DefWindowProcW(Handle, message, wParam, lParam);
                    rect->Top = top + (IsZoomed(Handle) != 0 ? ResizeEdge : 0);
                    return true;
                }
            case WM_NCHITTEST:
                result = HitTest(new POINT { X = SignedLow(lParam), Y = SignedHigh(lParam) }, DefWindowProcW(Handle, message, wParam, lParam));
                return true;
            case WM_NCMOUSEMOVE when IsDelivered((nint)wParam) && !_platform.Failed:
                TrackLeave(nonClient: true);
                OnMouseMove(ClientLParam(lParam));
                // Over the title bar Windows goes on with its own handling; over a button there is none of it.
                return IsButton((nint)wParam);
            case WM_NCLBUTTONDOWN or WM_NCLBUTTONDBLCLK when IsButton((nint)wParam) && !_platform.Failed:
                // A press of the handler's button, captured, so its release comes back as the client area's.
                OnButton(PointerButtons.Primary, down: true, ClientLParam(lParam));
                return true;
            case WM_NCLBUTTONUP when IsButton((nint)wParam) && !_platform.Failed:
                OnButton(PointerButtons.Primary, down: false, ClientLParam(lParam));
                return true;
            case WM_NCMOUSELEAVE:
                _trackingNonClientLeave = false;
                // Into the client area, the pointer stays over the view.
                if (!_platform.Failed && !IsOverClient()) _pointer.Exited(_lastPointer, KeyCodes.Modifiers(), MessageTime);
                return false;
        }
        return false;
    }

    /// <summary>
    /// What a point of the screen is to the window, given the system's answer: the top resizing edge and its corners, then what the
    /// handler says, for a point of the client area. Windows asks it as the mouse moves, not only when pressed.
    /// </summary>
    private nint HitTest(POINT screen, nint system)
    {
        if (system != HTCLIENT) return system;
        // In full screen nothing moves or resizes the window: no title bar, no edge.
        if (_fullScreen) return HTCLIENT;
        var point = screen;
        _ = ScreenToClient(Handle, &point);
        if (OwnsCaption && point.Y < ResizeEdge && IsZoomed(Handle) == 0 && (_abilities & WindowAbilities.Resize) != 0)
        {
            // The top edge, its ends the corners, as the system's frame has them.
            RECT client;
            _ = GetClientRect(Handle, &client);
            return point.X < ResizeEdge ? HTTOPLEFT : point.X >= client.Right - ResizeEdge ? HTTOPRIGHT : HTTOP;
        }
        // An overlaid title bar is its strip; a window without one is asked of everywhere.
        if (_titleBar == TitleBarStyle.Overlay && point.Y >= CaptionStrip) return HTCLIENT;
        if (_platform.Failed) return HTCLIENT;
        var scale = Scale;
        return _handler.HitTestWindow(new Point(point.X / scale, point.Y / scale)) switch
        {
            WindowRegion.TitleBar => HTCAPTION,
            WindowRegion.MinimizeButton => HTMINBUTTON,
            WindowRegion.MaximizeButton => HTMAXBUTTON,
            WindowRegion.CloseButton => HTCLOSE,
            _ => HTCLIENT,
        };
    }

    /// <summary>A frame message's place on the screen as a client message's place, packed as its <c>lParam</c>.</summary>
    private nint ClientLParam(nint lParam)
    {
        var point = new POINT { X = SignedLow(lParam), Y = SignedHigh(lParam) };
        _ = ScreenToClient(Handle, &point);
        return (nint)(((point.Y & 0xFFFF) << 16) | (point.X & 0xFFFF));
    }

    /// <summary>Whether the mouse is now over this window's client area, uncovered.</summary>
    private bool IsOverClient()
    {
        POINT cursor;
        if (GetCursorPos(&cursor) == 0 || WindowFromPoint(cursor) != Handle) return false;
        return HitTestAt(cursor) == HTCLIENT;
    }

    /// <summary>Whether the mouse is now over a part of this window's frame whose moves are delivered.</summary>
    private bool IsOverDeliveredFrame()
    {
        if (!AsksWhereItMoves) return false;
        POINT cursor;
        if (GetCursorPos(&cursor) == 0 || WindowFromPoint(cursor) != Handle) return false;
        return IsDelivered(HitTestAt(cursor));
    }

    private nint HitTestAt(POINT screen) =>
        HitTest(screen, DefWindowProcW(Handle, WM_NCHITTEST, 0, (nint)(((screen.Y & 0xFFFF) << 16) | (screen.X & 0xFFFF))));
}
