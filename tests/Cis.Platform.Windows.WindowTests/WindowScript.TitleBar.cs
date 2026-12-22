using Cis.Graphics;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// A window whose content reaches into its title bar (<see cref="TitleBarStyle.Overlay"/>): the content starts at the
/// window's top, hit testing answers the top resizing edge and what the handler says of the strip (the title bar, its
/// buttons), the mouse's messages over the strip, which Windows sends as the frame's, reach the handler as the client
/// area's, and a press on the title bar is the system's (automation's too), a double click maximizing the window.
/// </summary>
internal sealed partial class WindowScript
{
    private async Task OverlaidTitleBar(WinView standard)
    {
        Step("an overlaid title bar");
        Check(!standard.HandlerDrawsWindowButtons, "a window with the system's title bar has the system's buttons");
        var handler = new OverlayWindow();
        var view = (WinView)_platform!.CreateView(
            new ViewOptions { Title = "Cis window tests (overlaid title bar)", Size = new Size(400, 240), TitleBar = TitleBarStyle.Overlay }, handler);
        handler.OnMetricsChanged(view.Metrics);
        await Frames(1);
        var scale = view.Metrics.Scale;
        Check(view.HandlerDrawsWindowButtons, "over an overlaid title bar the handler draws the window's buttons");
        Check(handler.Strip is >= 20 and <= 60, $"the strip the caption had is the safe area's top: {view.Metrics.SafeArea}");
        var top = ScreenOf(view.Handle).Top;
        var clientTop = (short)(ScreenParam(view, default) >> 16);
        Check(clientTop == top, $"the content starts at the window's top: the client area at {clientTop}, the window at {top}");

        Step("its hit testing");
        var width = (int)MathF.Round(handler.Width * scale);
        var middle = (int)MathF.Round(handler.Strip * scale / 2);
        var button = (int)MathF.Round(OverlayWindow.ButtonWidth * scale);
        Check(HitTest(view, width / 2, middle) == HTCAPTION, $"the strip's middle is the title bar: {HitTest(view, width / 2, middle)}");
        Check(HitTest(view, width - (button / 2), middle) == HTCLOSE, $"the handler's close button is the close button: {HitTest(view, width - (button / 2), middle)}");
        Check(HitTest(view, width - (button * 3 / 2), middle) == HTMAXBUTTON,
            $"its maximize button the maximize button, where Windows 11 shows its snap layouts: {HitTest(view, width - (button * 3 / 2), middle)}");
        Check(HitTest(view, width - (button * 5 / 2), middle) == HTMINBUTTON, $"its minimize button the minimize button: {HitTest(view, width - (button * 5 / 2), middle)}");
        Check(HitTest(view, width / 2, (int)MathF.Round(handler.Strip * scale) + 4) == HTCLIENT, "below the strip is content, not asked of");
        Check(HitTest(view, width / 2, 1) == HTTOP && HitTest(view, 1, 1) == HTTOPLEFT && HitTest(view, width - 2, 1) == HTTOPRIGHT,
            $"the top edge resizes the window, its ends diagonally: {HitTest(view, width / 2, 1)}, {HitTest(view, 1, 1)}, {HitTest(view, width - 2, 1)}");

        Step("the mouse over the strip");
        // The real pointer is put off the window, so the frame's leaving is the pointer's.
        var rect = ScreenOf(view.Handle);
        _ = Native.SetCursorPos(rect.Left - 40 < 0 ? rect.Right + 40 : rect.Left - 40, rect.Top + 20);
        handler.Pointers.Clear();
        var close = new POINT { X = width - (button / 2), Y = middle };
        _ = SendMessageW(view.Handle, WM_NCMOUSEMOVE, (nuint)HTCLOSE, ScreenParam(view, close));
        _ = SendMessageW(view.Handle, WM_NCLBUTTONDOWN, (nuint)HTCLOSE, ScreenParam(view, close));
        Check(GetCapture() == view.Handle, "a press of the handler's button holds the mouse");
        _ = SendMessageW(view.Handle, WM_LBUTTONUP, 0, (nint)((close.Y << 16) | close.X));
        Check(GetCapture() == 0, "and lets it go once released");
        var at = $"{close.X / scale},{close.Y / scale}";
        var events = handler.Pointers.Where(p => p.Kind != PointerEventKind.Enter).ToList();
        Check(Describe(events) == $"Move@{at} Down@{at} Up@{at}", $"the frame's moves, press and release over a button are the client area's: {Describe(handler.Pointers)}");
        Check(events.Find(p => p.Kind == PointerEventKind.Down) is { ChangedButton: PointerButtons.Primary, ClickCount: 1 },
            $"the press is the primary button's: {events.Find(p => p.Kind == PointerEventKind.Down)}");

        handler.Pointers.Clear();
        var title = new POINT { X = width / 2, Y = middle };
        _ = SendMessageW(view.Handle, WM_NCMOUSEMOVE, (nuint)HTCAPTION, ScreenParam(view, title));
        Check(handler.Pointers is [{ Kind: PointerEventKind.Move }], $"a move over the title bar is delivered too, for what it hovers: {Describe(handler.Pointers)}");
        _ = SendMessageW(view.Handle, WM_NCMOUSELEAVE, 0, 0);
        Check(handler.Pointers is [.., { Kind: PointerEventKind.Leave }], $"leaving the frame off the window, the pointer leaves the view: {Describe(handler.Pointers)}");

        Step("automation's press on the title bar");
        var restoredStrip = handler.Strip;
        handler.Pointers.Clear();
        var strip = new Point(handler.Width / 2, handler.Strip / 2);
        view.SendMouse(PointerEventKind.Down, strip, PointerButtons.Primary, KeyModifiers.None, 1);
        view.SendMouse(PointerEventKind.Up, strip, PointerButtons.Primary, KeyModifiers.None, 1);
        Check(!handler.Pointers.Exists(p => p.Kind is PointerEventKind.Down or PointerEventKind.Up), $"a press on the title bar is the system's, not delivered: {Describe(handler.Pointers)}");
        Check(IsZoomed(view.Handle) == 0, "a single click leaves the window as it was");
        view.SendMouse(PointerEventKind.Down, strip, PointerButtons.Primary, KeyModifiers.None, 2);
        view.SendMouse(PointerEventKind.Up, strip, PointerButtons.Primary, KeyModifiers.None, 2);
        Check(IsZoomed(view.Handle) != 0, "a double click on it maximizes the window, as Windows' own does");
        Check(!handler.Pointers.Exists(p => p.Kind is PointerEventKind.Down or PointerEventKind.Up), $"its presses not delivered either: {Describe(handler.Pointers)}");
        Check(handler.Strip is > 0 and < 60 && handler.Strip < restoredStrip,
            $"maximized, the strip is the caption alone, its edge off the screen: {handler.Strip}, was {restoredStrip}");
        strip = new Point(handler.Width / 2, handler.Strip / 2);
        view.SendMouse(PointerEventKind.Down, strip, PointerButtons.Primary, KeyModifiers.None, 1);
        view.SendMouse(PointerEventKind.Up, strip, PointerButtons.Primary, KeyModifiers.None, 1);
        view.SendMouse(PointerEventKind.Down, strip, PointerButtons.Primary, KeyModifiers.None, 2);
        view.SendMouse(PointerEventKind.Up, strip, PointerButtons.Primary, KeyModifiers.None, 2);
        Check(IsZoomed(view.Handle) == 0, "and another restores it");
        handler.Pointers.Clear();
        view.SendMouse(PointerEventKind.Down, new Point(handler.Width / 2, handler.Strip + 20), PointerButtons.Primary, KeyModifiers.None, 1);
        view.SendMouse(PointerEventKind.Up, new Point(handler.Width / 2, handler.Strip + 20), PointerButtons.Primary, KeyModifiers.None, 1);
        Check(handler.Pointers.Exists(p => p.Kind == PointerEventKind.Down), $"a press below the strip is delivered: {Describe(handler.Pointers)}");

        _ = PostMessageW(view.Handle, WM_CLOSE, 0, 0);
        await Until(() => handler.Closed);
        Check(handler.Closed, "the window with the overlaid title bar closes");
        if (GetFocus() != Hwnd) _ = SetForegroundWindow(Hwnd);
        await Frames(1);
    }

    /// <summary>A window's rectangle on the screen.</summary>
    private static unsafe RECT ScreenOf(nint window)
    {
        RECT rect;
        _ = GetWindowRect(window, &rect);
        return rect;
    }

    /// <summary>What a window answers Windows' hit test with at a point of its client area, in pixels.</summary>
    private static unsafe nint HitTest(WinView view, int x, int y) =>
        SendMessageW(view.Handle, WM_NCHITTEST, 0, ScreenParam(view, new POINT { X = x, Y = y }));

    /// <summary>A point of a window's client area, in pixels, as a place on the screen packed as a frame message's <c>lParam</c>.</summary>
    private static unsafe nint ScreenParam(WinView view, POINT client)
    {
        _ = ClientToScreen(view.Handle, &client);
        return (nint)(((client.Y & 0xFFFF) << 16) | (client.X & 0xFFFF));
    }

    /// <summary>A window whose title bar is a strip at the top, its three buttons at the right, as Cis.UI's is.</summary>
    private sealed class OverlayWindow : IViewHandler
    {
        public const float ButtonWidth = 46;

        public float Strip { get; private set; }

        public float Width { get; private set; }

        public List<PointerEvent> Pointers { get; } = [];

        public bool Closed { get; private set; }

        public bool OnCloseRequested() => true;

        public void OnClosed() => Closed = true;

        public Rect? OnFrame(Scene target, in FrameTiming timing) => null;

        public void OnMetricsChanged(in ViewMetrics metrics)
        {
            Strip = metrics.SafeArea.Top;
            Width = metrics.Size.Width;
        }

        public void OnColorSchemeChanged(ColorScheme scheme)
        {
        }

        public void OnScrollBarStyleChanged(ScrollBarStyle style)
        {
        }

        public void OnReducesMotionChanged(bool reduces)
        {
        }

        public void OnContrastChanged(in ContrastPreference contrast)
        {
        }

        public void OnTextScaleChanged(float scale)
        {
        }

        public void OnPopupPlaced(Rect? bounds)
        {
        }

        public void OnPlacementChanged(in WindowPlacement placement)
        {
        }

        public WindowRegion HitTestWindow(Point position)
        {
            if (position.Y >= Strip) return WindowRegion.Content;
            var fromRight = Width - position.X;
            return fromRight < ButtonWidth ? WindowRegion.CloseButton
                : fromRight < ButtonWidth * 2 ? WindowRegion.MaximizeButton
                : fromRight < ButtonWidth * 3 ? WindowRegion.MinimizeButton
                : WindowRegion.TitleBar;
        }

        public void OnPointer(in PointerEvent e) => Pointers.Add(e);

        public void OnScroll(in ScrollEvent e)
        {
        }

        public void OnGesture(in GestureEvent e)
        {
        }

        public DropEffects OnDrag(in DragEvent e) => DropEffects.None;

        public bool OnEditCommand(EditCommand command, bool perform) => false;

        public bool OnKey(in KeyEvent e) => false;

        public void OnFocusChanged(bool focused)
        {
        }

        public void OnVisibilityChanged(bool visible)
        {
        }

        public IAccessibilityTree? Accessibility => null;
    }
}
