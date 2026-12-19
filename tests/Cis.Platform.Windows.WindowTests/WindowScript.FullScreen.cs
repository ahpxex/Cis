using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Full screen: asked for, the window is told it changed only after the request returned, covers its whole monitor
/// without a frame, refuses to be moved, resized or maximized meanwhile, and leaves it for where it was (maximized, if
/// it was); asked in and out before the change is made, the last request is kept; F11 the handler leaves goes in and
/// out; and a window with an overlaid title bar has no strip in full screen, nor a resizing edge or a title bar to drag.
/// </summary>
internal sealed partial class WindowScript
{
    private const int VK_F11 = 0x7A;

    private async Task FullScreen(WinView view)
    {
        Step("full screen");
        var normal = view.Placement!.Value.Bounds;
        _placements.Clear();
        Check(view.TrySetFullScreen(true), "a window with a frame can go into full screen");
        Check(view.Placement is { IsFullScreen: false } && _placements.Count == 0, $"told nothing before the request returned: {view.Placement}, {string.Join(", ", _placements)}");
        await Until(() => view.Placement is { IsFullScreen: true });
        var screen = view.Screen!.Bounds;
        Check(view.DesktopBounds is { } covering && Near(covering, screen), $"in full screen it covers its monitor: {view.DesktopBounds}, the monitor {screen}");
        Check(view.Placement is { IsFullScreen: true } placement && placement.Bounds == normal, $"its placement keeps where it goes back to: {view.Placement}, was {normal}");
        Check(_placements is [.., { IsFullScreen: true }], $"and that was told: {string.Join(", ", _placements)}");
        Check((GetWindowLongPtrW(view.Handle, GWL_STYLE) & WS_CAPTION) == 0, "without a caption or a frame");
        Check(Near(view.Metrics.Size, screen.Size) && view.Metrics.SafeArea == default, $"the view is the monitor's size, with no safe area: {view.Metrics.Size}, {view.Metrics.SafeArea}");
        var width = (int)MathF.Round(view.Metrics.Size.Width * view.Metrics.Scale);
        Check(HitTest(view, width / 2, 1) == HTCLIENT, $"its top edge is content, not a resizing edge: {HitTest(view, width / 2, 1)}");
        Check(!view.TryMove(new Point(screen.X + 10, screen.Y + 10)) && !view.TryResize(new Size(300, 200)) && !view.TrySetMaximized(true),
            "nothing moves, resizes or maximizes it in full screen");
        Check(view.DesktopBounds is { } still && Near(still, screen), $"and it still covers the monitor: {view.DesktopBounds}");
        await Frames(1);

        _placements.Clear();
        view.TrySetFullScreen(false);
        Check(view.Placement is { IsFullScreen: true }, "leaving is told after the request returned too");
        await Until(() => view.Placement is { IsFullScreen: false });
        Check(view.DesktopBounds is { } back && Near(back, normal), $"out of full screen it is where it was: {view.DesktopBounds}, was {normal}");
        Check((GetWindowLongPtrW(view.Handle, GWL_STYLE) & WS_CAPTION) == WS_CAPTION, "with its caption");
        Check(_placements is [.., { IsFullScreen: false }], $"and that was told: {string.Join(", ", _placements)}");

        Step("full screen asked in and out at once");
        _placements.Clear();
        view.TrySetFullScreen(true);
        view.TrySetFullScreen(false);
        Check(!view.TryMove(normal.Position), "going in or out, it isn't moved either");
        await Frames(2);
        Check(view.Placement is { IsFullScreen: false } && !_placements.Exists(p => p.IsFullScreen), $"the last request is kept: {view.Placement}, {string.Join(", ", _placements)}");

        Step("full screen from maximized");
        view.TrySetMaximized(true);
        view.TrySetFullScreen(true);
        await Until(() => view.Placement is { IsFullScreen: true });
        Check(IsZoomed(view.Handle) == 0 && view.Placement is { IsMaximized: false } inFull && inFull.Bounds == normal,
            $"a maximized window in full screen is no longer maximized, and keeps where it is restored to: {view.Placement}");
        Check(view.DesktopBounds is { } whole && Near(whole, screen), $"it covers the monitor, taskbar included: {view.DesktopBounds}, the monitor {screen}");
        view.TrySetFullScreen(false);
        await Until(() => view.Placement is { IsFullScreen: false });
        Check(IsZoomed(view.Handle) != 0 && view.Placement is { IsMaximized: true } maximized && maximized.Bounds == normal,
            $"out of it, it is maximized again, restored to where it was: {view.Placement}, was {normal}");
        view.TrySetMaximized(false);
        Check(view.DesktopBounds is { } restored && Near(restored, normal), $"and restores there: {view.DesktopBounds}, was {normal}");

        Step("F11");
        var useKeys = _useKeys;
        _useKeys = false;
        SendKey(WM_KEYDOWN, VK_F11, 0x57);
        SendKey(WM_KEYUP, VK_F11, 0x57);
        await Until(() => view.Placement is { IsFullScreen: true });
        Check(view.Placement is { IsFullScreen: true }, "F11 the handler leaves puts the window in full screen");
        SendKey(WM_KEYDOWN, VK_F11, 0x57);
        SendKey(WM_KEYUP, VK_F11, 0x57);
        await Until(() => view.Placement is { IsFullScreen: false });
        Check(view.DesktopBounds is { } afterKey && Near(afterKey, normal), $"and again takes it out: {view.DesktopBounds}, was {normal}");
        _useKeys = true;
        SendKey(WM_KEYDOWN, VK_F11, 0x57);
        SendKey(WM_KEYUP, VK_F11, 0x57);
        await Frames(2);
        Check(view.Placement is { IsFullScreen: false }, "F11 the handler uses is the handler's");
        _useKeys = useKeys;

        Step("opening in full screen");
        var work = view.Screen!.WorkArea;
        var kept = new Rect(work.X + 100, work.Y + 120, 420, 260);
        foreach (var maximizedToo in new[] { false, true })
        {
            var opened = new OverlayWindow();
            var opening = (WinView)_platform!.CreateView(new ViewOptions
            {
                Title = "Cis window tests (opened in full screen)",
                Size = new Size(300, 200),
                Placement = new WindowPlacement(kept, IsFullScreen: true, IsMaximized: maximizedToo),
            }, opened);
            await Until(() => opening.Placement is { IsFullScreen: true });
            var what = maximizedToo ? "kept maximized and in full screen" : "kept in full screen";
            Check(opening.DesktopBounds is { } opens && Near(opens, opening.Screen!.Bounds), $"{what}, it opens covering its monitor: {opening.DesktopBounds}");
            Check(opening.Placement is { IsFullScreen: true, IsMaximized: false } keeps && Near(keeps.Bounds, kept), $"its placement the bounds it was kept with: {opening.Placement}, kept {kept}");
            opening.TrySetFullScreen(false);
            await Until(() => opening.Placement is { IsFullScreen: false });
            Check(IsZoomed(opening.Handle) != 0 == maximizedToo && opening.Placement is { } left && left.IsMaximized == maximizedToo && Near(left.Bounds, kept),
                $"out of it, {(maximizedToo ? "maximized, restored to" : "at")} the bounds kept: {opening.Placement}, {opening.DesktopBounds}, kept {kept}");
            if (!maximizedToo) Check(opening.DesktopBounds is { } at && Near(at, kept), $"and there: {opening.DesktopBounds}");
            _ = PostMessageW(opening.Handle, WM_CLOSE, 0, 0);
            await Until(() => opened.Closed);
        }

        Step("full screen with an overlaid title bar");
        var handler = new OverlayWindow();
        var overlaid = (WinView)_platform!.CreateView(
            new ViewOptions { Title = "Cis window tests (full screen)", Size = new Size(400, 240), TitleBar = TitleBarStyle.Overlay }, handler);
        handler.OnMetricsChanged(overlaid.Metrics);
        await Frames(1);
        var strip = handler.Strip;
        overlaid.TrySetFullScreen(true);
        await Until(() => overlaid.Placement is { IsFullScreen: true });
        Check(handler.Strip == 0, $"in full screen there is no title bar's strip: {handler.Strip}, was {strip}");
        var overlaidWidth = (int)MathF.Round(handler.Width * overlaid.Metrics.Scale);
        Check(HitTest(overlaid, overlaidWidth / 2, 1) == HTCLIENT && HitTest(overlaid, overlaidWidth / 2, 10) == HTCLIENT,
            $"its top is content, neither a resizing edge nor a title bar: {HitTest(overlaid, overlaidWidth / 2, 1)}, {HitTest(overlaid, overlaidWidth / 2, 10)}");
        overlaid.TrySetFullScreen(false);
        await Until(() => overlaid.Placement is { IsFullScreen: false });
        Check(handler.Strip == strip, $"out of it, the strip is back: {handler.Strip}, was {strip}");
        var top = ScreenOf(overlaid.Handle).Top;
        var clientTop = (short)(ScreenParam(overlaid, default) >> 16);
        Check(clientTop == top, $"the content starts at the window's top again: the client area at {clientTop}, the window at {top}");
        _ = PostMessageW(overlaid.Handle, WM_CLOSE, 0, 0);
        await Until(() => handler.Closed);
        if (GetFocus() != Hwnd) _ = SetForegroundWindow(Hwnd);
        await Frames(1);
    }

    private bool Near(Rect rect, Rect expected) =>
        MathF.Abs(rect.X - expected.X) <= 1 / Scale && MathF.Abs(rect.Y - expected.Y) <= 1 / Scale && Near(rect.Size, expected.Size);
}
