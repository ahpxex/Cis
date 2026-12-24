using System.Numerics;
using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// What an app asks of a window beyond its size and place, as Windows has it: drawn translucent (read from the screen, a
/// window with its own frames composed too), kept out of captures, sized at a ratio, off the taskbar and Alt+Tab, without
/// its title bar's buttons, in kiosk mode; every pointer cursor; and the pointer locked and confined, with the mouse's own
/// input told. On windows of their own.
/// </summary>
internal sealed partial class WindowScript
{
    private async Task WindowTraits(WinView view)
    {
        Step("window traits: opacity");
        await Opacity(view, transparent: false);
        await Opacity(view, transparent: true);
        Shape(new ViewOptions { Title = "Cis window tests (traits)", Size = new Size(320, 200) }, out var window, s_shapeGreen);
        try
        {
            Check(window.TryMove(view.DesktopBounds!.Value.Position + new Point(40, 40)), "the window is put over the script's");
            Step("window traits: captures");
            ContentProtection(window);
            Step("window traits: ratio");
            Ratio(window);
            Step("window traits: listed");
            Listed(window);
            Step("window traits: buttons");
            await Buttons(window);
            Step("window traits: kiosk");
            await Kiosk(window);
            Check(!window.TrySetOnAllDesktops(true), "Windows has no way to ask for every desktop, and the view says so");
        }
        finally
        {
            window.Dispose();
        }
        _ = SetForegroundWindow(view.Handle);
        await Frames(2);
    }

    /// <summary>Half drawn, the window shows what is behind it, half: an ordinary window, and one whose frames the DWM composes.</summary>
    private async Task Opacity(WinView view, bool transparent)
    {
        var behind = Shape(new ViewOptions { Title = "Cis window tests (behind)", Size = new Size(240, 160), Borderless = true }, out var back, s_shapeGreen);
        var front = Shape(new ViewOptions { Title = "Cis window tests (translucent)", Size = new Size(240, 160), Borderless = true, Transparent = transparent }, out var shape, s_shapeRed);
        try
        {
            var kind = transparent ? "a composed window" : "a window";
            var at = view.DesktopBounds!.Value.Position + new Point(40, 40);
            Check(back.TryMove(at) && shape.TryMove(at), "the two are put one over the other");
            _ = SetForegroundWindow(back.Handle);
            _ = SetWindowPos(shape.Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            await Until(() => behind.Frames > 0 && front.Frames > 0);
            var origin = ScreenOf(shape.Handle);
            var (x, y) = (origin.Left + (int)(120 * shape.Metrics.Scale), origin.Top + (int)(80 * shape.Metrics.Scale));
            await CheckScreen(x, y, s_shapeRed, $"{kind} is opaque at first");

            Check(shape.TrySetOpacity(0.5f) && AlphaOf(shape) == 128, $"{kind} takes an opacity: {AlphaOf(shape)}");
            await CheckScreen(x, y, Color.FromRgba(120, 100, 40, 255), $"{kind} at half opacity shows half of what is behind");
            // Frames drawn meanwhile keep it.
            var frames = front.Frames;
            front.Fill = s_shapeGreen;
            shape.RequestFrame();
            await Until(() => front.Frames > frames);
            await CheckScreen(x, y, s_shapeGreen, $"{kind} at half opacity goes on drawing");
            front.Fill = s_shapeRed;
            shape.RequestFrame();
            Check(shape.TrySetOpacity(0), $"{kind} can be drawn not at all");
            await CheckScreen(x, y, s_shapeGreen, $"{kind} at no opacity shows only what is behind");
            Check(shape.TrySetOpacity(1) && (GetWindowLongPtrW(shape.Handle, GWL_EXSTYLE) & WS_EX_LAYERED) == 0, $"{kind} is opaque again, and layered no more");
            await CheckScreen(x, y, s_shapeRed, $"{kind} opaque again shows itself alone");
        }
        finally
        {
            shape.Dispose();
            back.Dispose();
        }
    }

    private static unsafe int AlphaOf(WinView view)
    {
        uint key, flags;
        byte alpha;
        return GetLayeredWindowAttributes(view.Handle, &key, &alpha, &flags) == 0 || (flags & LWA_ALPHA) == 0 ? -1 : alpha;
    }

    private void ContentProtection(WinView window)
    {
        Check(AffinityOf(window) == WDA_NONE, $"captures have the window at first: {AffinityOf(window):X}");
        Check(window.TrySetContentProtected(true) && AffinityOf(window) == WDA_EXCLUDEFROMCAPTURE, $"asked to, it is kept out of them: {AffinityOf(window):X}");
        Check(window.TrySetContentProtected(false) && AffinityOf(window) == WDA_NONE, $"and is back: {AffinityOf(window):X}");
    }

    private static unsafe uint AffinityOf(WinView view)
    {
        uint affinity;
        return GetWindowDisplayAffinity(view.Handle, &affinity) == 0 ? uint.MaxValue : affinity;
    }

    /// <summary>The rectangle the user drags the window to is changed to one whose content is twice as wide as it is high.</summary>
    private void Ratio(WinView window)
    {
        Check(window.TrySetAspectRatio(2), "the window takes a ratio");
        CheckSizing(window, WMSZ_RIGHT, 100, 0, "by its right edge");
        CheckSizing(window, WMSZ_BOTTOM, 0, 60, "by its bottom edge");
        CheckSizing(window, WMSZ_LEFT, -80, 0, "by its left edge");
        CheckSizing(window, WMSZ_TOP, 0, -50, "by its top edge");
        CheckSizing(window, WMSZ_BOTTOMRIGHT, 90, 10, "by a corner");
        CheckSizing(window, WMSZ_TOPLEFT, -10, -70, "by the corner across");
        Check(window.TrySetAspectRatio(null), "and gives it up");
        var free = Sizing(window, WMSZ_RIGHT, 100, 0, out var proposed);
        Check(free.Equals(proposed), $"then it is sized as the user drags it: {Text(free)}, dragged to {Text(proposed)}");
    }

    private void CheckSizing(WinView window, nuint edge, int dx, int dy, string how)
    {
        var got = Sizing(window, edge, dx, dy, out _);
        var before = ScreenOf(window.Handle);
        RECT client;
        unsafe
        {
            _ = GetClientRect(window.Handle, &client);
        }
        var width = got.Width - (before.Width - client.Width);
        var height = got.Height - (before.Height - client.Height);
        Check(Math.Abs(width - (2 * height)) <= 2, $"sized {how}, its content keeps the ratio: {width}×{height}");
        var anchored = (edge is WMSZ_LEFT or WMSZ_TOPLEFT ? got.Right == before.Right : got.Left == before.Left)
            && (edge is WMSZ_TOP or WMSZ_TOPLEFT ? got.Bottom == before.Bottom : got.Top == before.Top);
        Check(anchored, $"and the edges not dragged stay: {Text(got)}, from {Text(before)}");
    }

    /// <summary>What <c>WM_SIZING</c> makes of the window's edge dragged by a distance.</summary>
    private static unsafe RECT Sizing(WinView window, nuint edge, int dx, int dy, out RECT proposed)
    {
        var rect = ScreenOf(window.Handle);
        if (edge is WMSZ_LEFT or WMSZ_TOPLEFT) rect.Left += dx;
        else rect.Right += dx;
        if (edge is WMSZ_TOP or WMSZ_TOPLEFT) rect.Top += dy;
        else rect.Bottom += dy;
        proposed = rect;
        _ = SendMessageW(window.Handle, WM_SIZING, edge, (nint)(&rect));
        return rect;
    }

    private static string Text(in RECT rect) => $"{rect.Left},{rect.Top} {rect.Width}×{rect.Height}";

    /// <summary>Not listed, the window is a tool window, which Alt+Tab leaves out; its content stays the size it was, where it was.</summary>
    private void Listed(WinView window)
    {
        var size = window.Metrics.Size;
        var bounds = window.DesktopBounds;
        Check(window.TrySetListed(false), "the window is taken off the taskbar and Alt+Tab");
        var style = GetWindowLongPtrW(window.Handle, GWL_EXSTYLE);
        Check((style & WS_EX_TOOLWINDOW) != 0 && (style & WS_EX_APPWINDOW) == 0, $"a tool window, as Windows leaves out: {style:X}");
        Check(window.Metrics.Size == size && window.DesktopBounds == bounds, $"its content is as it was: {window.DesktopBounds}, was {bounds}");
        Check(IsWindowVisible(window.Handle) != 0, "and it shows");
        Check(window.TrySetListed(true), "it is put back");
        style = GetWindowLongPtrW(window.Handle, GWL_EXSTYLE);
        Check((style & WS_EX_TOOLWINDOW) == 0 && (style & WS_EX_APPWINDOW) != 0, $"an app's window again: {style:X}");
        Check(window.Metrics.Size == size && window.DesktopBounds == bounds, $"as it was: {window.DesktopBounds}, was {bounds}");
    }

    private async Task Buttons(WinView window)
    {
        Check(!window.TrySetWindowButtons(true, new Point(20, 20)), "the title bar's buttons aren't the app's to move");
        Check(window.TrySetMaximized(true), "the window is maximized");
        await Until(() => window.Placement is { IsMaximized: true });
        Check(window.TrySetWindowButtons(false), "its buttons are hidden");
        Check((GetWindowLongPtrW(window.Handle, GWL_STYLE) & WS_SYSMENU) == 0, "which its title bar has with the window's menu");
        Check(IsZoomed(window.Handle) != 0 && window.Placement is { IsMaximized: true }, "it is still maximized");
        Check(window.TrySetWindowButtons(true) && (GetWindowLongPtrW(window.Handle, GWL_STYLE) & WS_SYSMENU) != 0, "and they are back");
        Check(window.TrySetMaximized(false), "the window is given back its size");
        await Until(() => window.Placement is { IsMaximized: false });
    }

    /// <summary>Kiosk mode: full screen above every window, the taskbar among them, that neither F11 nor the app's full screen leaves.</summary>
    private async Task Kiosk(WinView window)
    {
        var bounds = window.DesktopBounds;
        Check(window.TrySetKiosk(true), "the window goes into kiosk mode");
        await Until(() => window.Placement is { IsFullScreen: true });
        Check(window.DesktopBounds is { } covering && Near(covering, window.Screen!.Bounds), $"it covers its monitor: {window.DesktopBounds}");
        Check((GetWindowLongPtrW(window.Handle, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0, "above every other window");
        _ = SendMessageW(window.Handle, WM_KEYDOWN, VK_F11, 0);
        _ = SendMessageW(window.Handle, WM_KEYUP, VK_F11, 0);
        Check(!window.TrySetFullScreen(false), "full screen isn't left meanwhile");
        await Delay(TimeSpan.FromMilliseconds(200));
        Check(window.Placement is { IsFullScreen: true }, "nor by F11");
        Check(window.TrySetKiosk(false), "the window leaves kiosk mode");
        await Until(() => window.Placement is { IsFullScreen: false });
        Check((GetWindowLongPtrW(window.Handle, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0, "no longer above the others");
        Check(window.DesktopBounds == bounds, $"where it was: {window.DesktopBounds}, was {bounds}");
    }

    /// <summary>Every shape is one of the system's cursors, an image is one made for the view, and hidden is none.</summary>
    private async Task Cursors(WinView view)
    {
        Step("cursors");
        view.TrySetTopmost(true);
        try
        {
            var inside = ToScreen(new Point(60, 50));
            _pointers.Clear();
            // Moved for sure, wherever it was: two moves at once are one, which may end where it began.
            _ = Native.MouseAt(inside.X - 30, inside.Y);
            await Delay(TimeSpan.FromMilliseconds(50));
            _ = Native.MouseAt(inside.X, inside.Y);
            await Until(() => _pointers.Exists(p => p.Kind == PointerEventKind.Move));
            if (!_pointers.Exists(p => p.Kind == PointerEventKind.Move))
            {
                NotChecked($"the cursors: {DescribePointer(inside)}");
                return;
            }
            var arrow = Shown(PointerCursor.Arrow);
            Check(arrow != 0, "the arrow shows");
            foreach (var cursor in PointerCursor.Shapes)
            {
                if (cursor != PointerCursor.Hidden) Check(Shown(cursor) != 0, $"a cursor shows for {cursor}");
            }
            PointerCursor[] own = [PointerCursor.Text, PointerCursor.PointingHand, PointerCursor.ResizeLeftRight, PointerCursor.ResizeUpDown, PointerCursor.Crosshair,
                PointerCursor.Move, PointerCursor.NotAllowed, PointerCursor.Wait, PointerCursor.Progress, PointerCursor.Help];
            foreach (var cursor in own) Check(Shown(cursor) != arrow, $"and it isn't the arrow for {cursor}");
            var pixels = new byte[16 * 16 * 4];
            Array.Fill<byte>(pixels, 255);
            var image = Shown(PointerCursor.FromImage(Bitmap.FromStraightRgba(16, 16, pixels), new Point(8, 4)));
            Check(image != 0 && image != arrow, "an image is a cursor");
            var hotSpot = HotSpotOf(image);
            Check(hotSpot == ((uint)MathF.Round(8 * Scale), (uint)MathF.Round(4 * Scale)), $"with its hot spot: {hotSpot} at {Scale}");
            Check(Shown(PointerCursor.Hidden) == 0, "hidden, none shows");
            Check(Shown(PointerCursor.Arrow) == arrow, "and the arrow is back");
        }
        finally
        {
            view.TrySetTopmost(false);
        }

        nint Shown(PointerCursor cursor)
        {
            view.SetCursor(cursor);
            return Native.GetCursor();
        }
    }

    /// <summary>The pixel of a cursor that points; (0, 0) when Windows doesn't say.</summary>
    private static unsafe (uint X, uint Y) HotSpotOf(nint cursor)
    {
        Taskbar.ICONINFO info;
        if (Taskbar.GetIconInfo(cursor, &info) == 0) return default;
        _ = Native.DeleteObject(info.hbmMask);
        if (info.hbmColor != 0) _ = Native.DeleteObject(info.hbmColor);
        return (info.xHotspot, info.yHotspot);
    }

    /// <summary>
    /// The pointer locked: it stays where it is, no cursor showing, however the mouse moves, and the handler is told by how
    /// much; confined, it stops at the content's edges; and another window coming to the front takes it back.
    /// </summary>
    private async Task PointerLocks(WinView view)
    {
        Step("pointer lock");
        var handler = Shape(new ViewOptions { Title = "Cis window tests (lock)", Size = new Size(300, 200) }, out var window, s_shapeGreen);
        try
        {
            Check(window.TryMove(view.DesktopBounds!.Value.Position + new Point(40, 40)), "the window is put over the script's");
            window.TrySetTopmost(true);
            if (!window.TryActivate() || !await Eventually(() => GetForegroundWindow() == window.Handle && handler.Focused))
            {
                NotChecked($"the pointer's lock: the window couldn't be brought to the front, {Native.TitleOf(GetForegroundWindow())} is");
                return;
            }
            var origin = ContentOrigin(window);
            var (x, y) = (origin.X + 150, origin.Y + 100);
            _ = Native.MouseAt(x, y);
            await Until(() => handler.Pointers.Count > 0);
            Check(window.TrySetPointerLock(PointerLock.Locked) && window.HeldPointer == PointerLock.Locked, "the pointer is locked");
            _ = Native.GetCursorPos(out var held);
            Check(Native.GetCursor() == 0, "no cursor shows");
            for (var i = 0; i < 8; i++) _ = Native.MouseBy(200, -30);
            await Until(() => Moved(handler).X * window.Metrics.Scale >= 1600);
            var moved = Moved(handler) * window.Metrics.Scale;
            Check(Near(moved, new Vector2(1600, -240)), $"the mouse's motion is told, further than the screen is wide: {moved}");
            _ = Native.GetCursorPos(out var after);
            Check(after.X == held.X && after.Y == held.Y, $"the pointer stayed: {after.X},{after.Y}, was {held.X},{held.Y}");
            Check(window.TrySetPointerLock(PointerLock.None) && window.HeldPointer == PointerLock.None && handler.LocksEnded == 0, "let go by the app, which isn't told so");
            handler.Motions.Clear();
            _ = Native.MouseAt(x + 20, y);
            await Until(() => handler.Pointers[^1].Kind == PointerEventKind.Move);
            Check(handler.Motions.Count == 0, "then motion alone is told no more");

            Check(window.TrySetPointerLock(PointerLock.Confined), "the pointer is confined to the window");
            _ = Native.MouseAt(x + 2000, y + 2000);
            await Delay(TimeSpan.FromMilliseconds(100));
            _ = Native.GetCursorPos(out after);
            var right = origin.X + (int)MathF.Round(300 * window.Metrics.Scale);
            var bottom = origin.Y + (int)MathF.Round(200 * window.Metrics.Scale);
            Check(after.X == right - 1 && after.Y == bottom - 1, $"it stops in the content's corner: {after.X},{after.Y}, the corner {right},{bottom}");

            using var other = new OtherThreadWindow();
            if (!await other.Activate(this))
            {
                NotChecked("the pointer given back as another app comes forward: another thread's window couldn't be activated");
                return;
            }
            await Until(() => handler.LocksEnded > 0);
            Check(handler.LocksEnded == 1 && window.HeldPointer == PointerLock.None, $"another window in front takes the pointer back, and the handler hears it: {handler.LocksEnded}");
            Check(!window.TrySetPointerLock(PointerLock.Locked), "without the keyboard the window can't have it");
        }
        finally
        {
            window.Dispose();
            _ = SetForegroundWindow(view.Handle);
        }
        await Frames(2);

        static Vector2 Moved(ShapeWindow handler) => handler.Motions.Aggregate(Vector2.Zero, (sum, motion) => sum + motion.Delta);
        static bool Near(Vector2 a, Vector2 b) => Vector2.Distance(a, b) < 2;
    }

    private async Task<bool> Eventually(Func<bool> condition)
    {
        await Until(condition);
        return condition();
    }

    private static unsafe POINT ContentOrigin(WinView view)
    {
        var origin = new POINT();
        _ = ClientToScreen(view.Handle, &origin);
        return origin;
    }
}
