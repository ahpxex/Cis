using System.Diagnostics;
using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Windows of other shapes (<see cref="ViewOptions"/>'s <c>Kind</c>, <c>Owner</c>, <c>Borderless</c>, <c>Transparent</c>,
/// <c>Backdrop</c>, <c>IgnoresPointer</c>) as Windows has them: a see-through window shows what is behind it where it
/// draws nothing, read from the screen; one that ignores the pointer isn't what is under the pointer; materials are the
/// DWM's; panels are topmost tool windows, a utility panel hiding while the app is in the background and a
/// non-activating one not counting as the app being active; an owned window moves, hides, minimizes and closes with its
/// owner; and a popup window is shown and pressed without activating, the owner keeping the keyboard.
/// </summary>
internal sealed partial class WindowScript
{
    private static readonly Color s_shapeRed = Color.FromRgba(220, 20, 20, 255);
    private static readonly Color s_shapeGreen = Color.FromRgba(20, 180, 60, 255);

    private async Task WindowShapes(WinView view)
    {
        Step("window shapes: see-through");
        await SeeThrough(view);
        Step("window shapes: the pointer passes through");
        await PointerPassesThrough(view);
        Step("window shapes: materials");
        await Materials(view);
        Step("window shapes: panels");
        await Panels(view);
        Step("window shapes: owned");
        await Owned(view);
        Step("popup windows");
        await PopupWindows(view);
        Step("app activation");
        await AppActivation(view);
        _ = SetForegroundWindow(view.Handle);
        await Frames(2);
    }

    /// <summary>
    /// The app's activation (<see cref="IPlatform.TryActivate"/>) brings forward its window last active, or another it
    /// shows when the app hid that one; the app can't be hidden, nor leave the taskbar.
    /// </summary>
    private async Task AppActivation(WinView view)
    {
        Check(!_platform!.TryHide(true) && !_platform.IsHidden, "the app can't be hidden");
        Check(!_platform.TrySetActivationPolicy(ActivationPolicy.Accessory) && _platform.ActivationPolicy == ActivationPolicy.Regular,
            "nor leave the taskbar");
        Shape(new ViewOptions { Title = "Cis window tests (second to activate)", Size = new Size(200, 120) }, out var second, s_shapeGreen);
        using var other = new OtherThreadWindow();
        try
        {
            Check(second.TryActivate(), "a second window is activated");
            await Until(() => GetForegroundWindow() == second.Handle);
            if (!await other.Activate(this))
            {
                NotChecked("the app's activation: another thread's window couldn't be brought forward");
                return;
            }
            await Until(() => !_platform.IsActive);
            Check(_platform.TryActivate(), "the app is activated");
            await Until(() => GetForegroundWindow() == second.Handle && _platform.IsActive);
            Check(GetForegroundWindow() == second.Handle && _platform.IsActive, $"its window last active comes forward: the foreground {GetForegroundWindow():X}");

            // The app hides that window: another of its windows comes forward.
            Check(second.TrySetHidden(true), "the app hides that window");
            Check(await other.Activate(this), "another thread's window is in front");
            Check(_platform.TryActivate(), "the app is activated again");
            await Until(() => GetForegroundWindow() == view.Handle && _platform.IsActive);
            Check(GetForegroundWindow() == view.Handle, $"its other window comes forward: the foreground {GetForegroundWindow():X}");
            Check(IsWindowVisible(second.Handle) == 0, "the window the app hid stays hidden");
        }
        finally
        {
            second.Dispose();
        }
    }

    /// <summary>A window drawing <paramref name="fill"/> on its left half, or all of it, with nothing on the rest.</summary>
    private ShapeWindow Shape(ViewOptions options, out WinView shape, Color fill, bool leftHalf = false)
    {
        var handler = new ShapeWindow(fill, leftHalf);
        shape = (WinView)_platform!.CreateView(options, handler);
        handler.View = shape;
        return handler;
    }

    /// <summary>
    /// Borderless and transparent, over an opaque window: where it draws it shows its own color, where it draws nothing
    /// the window behind, read from the screen. It has no surface of its own, and no frame: it isn't minimized,
    /// maximized or put in full screen.
    /// </summary>
    private async Task SeeThrough(WinView view)
    {
        var behind = Shape(new ViewOptions { Title = "Cis window tests (behind)", Size = new Size(320, 200), Borderless = true }, out var back, s_shapeGreen);
        var front = Shape(new ViewOptions { Title = "Cis window tests (see-through)", Size = new Size(320, 200), Borderless = true, Transparent = true }, out var shape, s_shapeRed, leftHalf: true);
        try
        {
            Check(shape.IsTransparent && shape.IsComposed, "the window is see-through");
            Check(!back.IsTransparent && !back.IsComposed, "one not asked to be isn't");
            Check((GetWindowLongPtrW(shape.Handle, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0, "it has no surface of its own: its frames are composed");
            var at = view.DesktopBounds!.Value.Position + new Point(40, 40);
            Check(back.TryMove(at) && shape.TryMove(at), "the two are put one over the other");
            _ = SetForegroundWindow(back.Handle);
            _ = SetWindowPos(shape.Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            await Until(() => behind.Frames > 0 && front.Frames > 0);

            var origin = ScreenOf(shape.Handle);
            var scale = shape.Metrics.Scale;
            await CheckScreen(origin.Left + (int)(60 * scale), origin.Top + (int)(100 * scale), s_shapeRed, "where the see-through window draws, it shows its color");
            await CheckScreen(origin.Left + (int)(260 * scale), origin.Top + (int)(100 * scale), s_shapeGreen, "where it draws nothing, the window behind shows");

            Check(!shape.TrySetMinimized(true) && !shape.TrySetMaximized(true) && !shape.TrySetFullScreen(true),
                "without a frame it is neither minimized, maximized nor put in full screen");
            Check(IsIconic(shape.Handle) == 0 && IsZoomed(shape.Handle) == 0, "and it wasn't");

            // A press on it reaches its handler: it takes the pointer where it draws nothing too.
            front.Pointers.Clear();
            _ = SendMessageW(shape.Handle, WM_LBUTTONDOWN, 1, PointOf(shape, new Point(260, 100)));
            _ = SendMessageW(shape.Handle, WM_LBUTTONUP, 0, PointOf(shape, new Point(260, 100)));
            Check(front.Pointers.Exists(p => p.Kind == PointerEventKind.Down) && front.Pointers.Exists(p => p.Kind == PointerEventKind.Up),
                $"its handler hears a press: {front.Pointers.Count} pointer events");
            var hit = new POINT { X = origin.Left + (int)(260 * scale), Y = origin.Top + (int)(100 * scale) };
            Check(WindowFromPoint(hit) == shape.Handle, "its transparent part is still the window, as on macOS");
        }
        finally
        {
            shape.Dispose();
            back.Dispose();
        }
    }

    /// <summary>
    /// A window that ignores the pointer, over another: what is under the pointer is the window behind it, for the
    /// system (another process asking, as the mouse would), and automation's pointer is refused.
    /// </summary>
    private async Task PointerPassesThrough(WinView view)
    {
        var behind = Shape(new ViewOptions { Title = "Cis window tests (under the pointer)", Size = new Size(240, 160), Borderless = true }, out var back, s_shapeGreen);
        var over = Shape(new ViewOptions { Title = "Cis window tests (ignoring the pointer)", Size = new Size(240, 160), Borderless = true, Transparent = true, IgnoresPointer = true },
            out var shape, s_shapeRed);
        try
        {
            var exStyle = GetWindowLongPtrW(shape.Handle, GWL_EXSTYLE);
            Check((exStyle & WS_EX_LAYERED) != 0 && (exStyle & WS_EX_TRANSPARENT) != 0, $"it is layered and transparent to hit testing: {exStyle:X}");
            var at = view.DesktopBounds!.Value.Position + new Point(60, 60);
            Check(back.TryMove(at) && shape.TryMove(at), "the two are put one over the other");
            _ = SetForegroundWindow(back.Handle);
            _ = SetWindowPos(shape.Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            await Until(() => behind.Frames > 0 && over.Frames > 0);
            var origin = ScreenOf(shape.Handle);
            var scale = shape.Metrics.Scale;
            var (x, y) = (origin.Left + (int)(120 * scale), origin.Top + (int)(80 * scale));
            await CheckScreen(x, y, s_shapeRed, "the window that ignores the pointer shows over the other");
            var point = new POINT { X = x, Y = y };
            Check(WindowFromPoint(point) == back.Handle, $"under the pointer is the window behind it: {WindowFromPoint(point):X}, it {shape.Handle:X}, behind {back.Handle:X}");
            var probed = ProbeWindowFromPoint(x, y);
            Check(probed is null || probed == back.Handle, $"for another process too: {probed:X}");
            if (probed is null) NotChecked("the window under the pointer as another process sees it: PowerShell couldn't be asked");
            Check(Throws<InvalidOperationException>(() => shape.SendMouse(PointerEventKind.Move, new Point(10, 10), PointerButtons.None, KeyModifiers.None, 0)),
                "automation's pointer is refused: the pointer passes through");
        }
        finally
        {
            shape.Dispose();
            back.Dispose();
        }
    }

    /// <summary>
    /// What window is at a point of the screen, asked by another process (PowerShell calling <c>WindowFromPoint</c>):
    /// null when it couldn't be asked.
    /// </summary>
    private static nint? ProbeWindowFromPoint(int x, int y)
    {
        var script = "Add-Type -Name P -Namespace W -MemberDefinition '[DllImport(\"user32.dll\")] public static extern System.IntPtr WindowFromPoint(System.Drawing.Point p);' " +
            "-ReferencedAssemblies System.Drawing; [W.P]::WindowFromPoint((New-Object System.Drawing.Point " + x + "," + y + ")).ToInt64()";
        try
        {
            using var process = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(30_000)) return null;
            return long.TryParse(output.Trim(), out var hwnd) ? (nint)hwnd : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Materials: a window's (Mica) under a framed window, a HUD's (Acrylic, dark) under a non-activating panel, as the
    /// DWM says it draws them; none before Windows 11 22H2, which says so. See-through either way.
    /// </summary>
    private async Task Materials(WinView view)
    {
        _ = Shape(new ViewOptions { Title = "Cis window tests (Mica)", Size = new Size(260, 160), Backdrop = WindowBackdrop.Window }, out var mica, s_shapeRed, leftHalf: true);
        _ = Shape(new ViewOptions { Title = "Cis window tests (HUD)", Size = new Size(260, 160), Kind = WindowKind.NonActivating, Backdrop = WindowBackdrop.Hud },
            out var hud, s_shapeRed, leftHalf: true);
        try
        {
            mica.TryMove(view.DesktopBounds!.Value.Position + new Point(20, 20));
            hud.TryMove(view.DesktopBounds!.Value.Position + new Point(300, 20));
            await Frames(2);
            if (!WinPlatform.HasBackdrops)
            {
                Check(mica.Backdrop == WindowBackdrop.None && hud.Backdrop == WindowBackdrop.None, "before Windows 11 22H2 there are no materials, and the views say so");
                NotChecked("materials: this Windows is older than 11 22H2");
                return;
            }
            Check(mica.Backdrop == WindowBackdrop.Window && mica.IsComposed && !mica.IsTransparent, $"the window shows its material, see-through, not asked to be transparent: {mica.Backdrop}");
            Check(BackdropType(mica) == Dwm.DWMSBT_MAINWINDOW, $"the DWM draws Mica under it: {BackdropType(mica)}");
            Check(hud.Backdrop == WindowBackdrop.Hud, $"the panel shows its material: {hud.Backdrop}");
            Check(BackdropType(hud) == Dwm.DWMSBT_TRANSIENTWINDOW, $"the DWM draws Acrylic under it: {BackdropType(hud)}");
            Check(DarkMode(hud), "dark, whatever the appearance");
        }
        finally
        {
            mica.Dispose();
            hud.Dispose();
        }
    }

    private static unsafe bool DarkMode(WinView view)
    {
        uint dark = 0;
        _ = Dwm.DwmGetWindowAttribute(view.Handle, Dwm.DWMWA_USE_IMMERSIVE_DARK_MODE, &dark, sizeof(uint));
        return dark != 0;
    }

    private static unsafe uint BackdropType(WinView view)
    {
        uint type = 0;
        _ = Dwm.DwmGetWindowAttribute(view.Handle, Dwm.DWMWA_SYSTEMBACKDROP_TYPE, &type, sizeof(uint));
        return type;
    }

    /// <summary>
    /// Panels: topmost tool windows, on neither the taskbar nor Alt+Tab, never minimized or in full screen. A utility
    /// panel hides while the app is in the background (another thread's window activated, which Windows takes for
    /// another app) and comes back with it; activating a non-activating panel takes the keyboard but leaves the app
    /// inactive, so the utility panel stays hidden.
    /// </summary>
    private async Task Panels(WinView view)
    {
        var utilityHandler = Shape(new ViewOptions { Title = "Cis window tests (utility)", Size = new Size(200, 120), Kind = WindowKind.Utility }, out var utility, s_shapeGreen);
        var overHandler = Shape(new ViewOptions { Title = "Cis window tests (over other apps)", Size = new Size(200, 120), Kind = WindowKind.NonActivating, Borderless = true },
            out var over, s_shapeRed);
        using var other = new OtherThreadWindow();
        try
        {
            utility.TryMove(view.DesktopBounds!.Value.Position + new Point(20, 20));
            over.TryMove(view.DesktopBounds!.Value.Position + new Point(240, 20));
            foreach (var (panel, name) in new[] { (utility, "utility"), (over, "non-activating") })
            {
                var exStyle = GetWindowLongPtrW(panel.Handle, GWL_EXSTYLE);
                Check((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_TOPMOST) != 0 && (exStyle & WS_EX_APPWINDOW) == 0,
                    $"the {name} panel is a topmost tool window, off the taskbar: {exStyle:X}");
                Check(panel.TrySetTopmost(false) && (GetWindowLongPtrW(panel.Handle, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0, $"the {name} panel stays topmost, asked not to be");
                Check(!panel.TrySetFullScreen(true) && !panel.TrySetMinimized(true), $"the {name} panel is neither put in full screen nor minimized");
            }

            _ = SetForegroundWindow(view.Handle);
            await Until(() => _platform!.IsActive);
            Check(IsWindowVisible(utility.Handle) != 0, "with the app active the utility panel shows");

            // Another thread's window activated: the app is in the background.
            if (!await other.Activate(this))
            {
                NotChecked("panels as the app goes to the background: another thread's window couldn't be activated");
                return;
            }
            await Until(() => !_platform!.IsActive);
            Check(IsWindowVisible(utility.Handle) == 0 && utility.IsHiddenWithApp && !utility.IsHidden, "in the background the utility panel hides, not hidden by the app");
            Check(!utilityHandler.Visible, "and its handler hears it is hidden");
            Check(IsWindowVisible(over.Handle) != 0, "the non-activating panel stays");

            _ = SetForegroundWindow(view.Handle);
            await Until(() => _platform!.IsActive);
            Check(IsWindowVisible(utility.Handle) != 0 && !utility.IsHiddenWithApp, "the app active again, the utility panel is back");
            Check(utilityHandler.Visible, "and its handler hears it");

            // The non-activating panel activated: it has the keyboard, but the app isn't active.
            if (!await other.Activate(this))
            {
                NotChecked("a non-activating panel taking the keyboard: another thread's window couldn't be activated");
                return;
            }
            await Until(() => !_platform!.IsActive);
            Check(over.TryActivate(), "the non-activating panel is activated");
            await Until(() => GetForegroundWindow() == over.Handle && overHandler.Focused);
            Check(!_platform!.IsActive, "it has the keyboard, and the app isn't active, as on macOS");
            Check(IsWindowVisible(utility.Handle) == 0, "so the utility panel stays hidden");
            _ = SetForegroundWindow(view.Handle);
            await Until(() => _platform!.IsActive && IsWindowVisible(utility.Handle) != 0);
        }
        finally
        {
            utility.Dispose();
            over.Dispose();
        }
    }

    /// <summary>
    /// A window owned by another: Windows' owned window, off the taskbar, above its owner; it moves with it, hides and
    /// shows with it, minimizes with it, and closes before it.
    /// </summary>
    private async Task Owned(WinView view)
    {
        var closings = new List<string>();
        var ownerHandler = Shape(new ViewOptions { Title = "Cis window tests (owner)", Size = new Size(260, 180) }, out var owner, s_shapeGreen);
        ownerHandler.OnClose = () => closings.Add("owner");
        WinView? owned = null;
        try
        {
            owner.TryMove(view.DesktopBounds!.Value.Position + new Point(30, 30));
            _ = SetForegroundWindow(owner.Handle);
            var ownedHandler = Shape(new ViewOptions { Title = "Cis window tests (owned)", Size = new Size(160, 100), Owner = owner }, out var ownedView, s_shapeRed);
            owned = ownedView;
            ownedHandler.OnClose = () => closings.Add("owned");
            await Until(() => ownedHandler.Frames > 0);

            Check(GetWindow(owned.Handle, GW_OWNER) == owner.Handle, "Windows has it owned by its owner");
            Check((GetWindowLongPtrW(owned.Handle, GWL_EXSTYLE) & WS_EX_APPWINDOW) == 0, "it has no taskbar button of its own");
            Check(owner.Owned.Contains(owned), "the owner lists it");
            var gone = (WinView)_platform!.CreateView(new ViewOptions { Title = "Cis window tests (closed owner)", Size = new Size(100, 60) }, new SecondWindow { Allow = true });
            gone.Dispose();
            Check(Throws<ObjectDisposedException>(() => _platform!.CreateView(new ViewOptions { Title = "x", Owner = gone }, new SecondWindow { Allow = true })),
                "a closed owner is refused");

            // Moved with the owner.
            var before = owned.DesktopBounds!.Value;
            var at = owner.DesktopBounds!.Value;
            Check(owner.TryMove(new Point(at.X + 20, at.Y + 30)), "the owner is moved");
            var after = owned.DesktopBounds!.Value;
            Check(MathF.Abs(after.X - before.X - 20) < 1 && MathF.Abs(after.Y - before.Y - 30) < 1, $"the owned window moves with it: {after}, was {before}");

            // Hidden and shown with the owner.
            Check(owner.TrySetHidden(true), "the owner is hidden");
            Check(IsWindowVisible(owned.Handle) == 0 && owned.IsHiddenWithOwner && !owned.IsHidden, "the owned window goes with it, not hidden itself");
            Check(owned.TrySetHidden(false) && IsWindowVisible(owned.Handle) == 0, "shown while its owner is hidden, it waits for the owner");
            Check(owner.TrySetHidden(false), "the owner is shown");
            Check(IsWindowVisible(owned.Handle) != 0 && !owned.IsHiddenWithOwner, "the owned window comes back with it");
            Check(owned.TrySetHidden(true) && owner.TrySetHidden(true) && owner.TrySetHidden(false), "hidden itself, its owner hidden and shown");
            Check(IsWindowVisible(owned.Handle) == 0, "it stays hidden");
            Check(owned.TrySetHidden(false) && IsWindowVisible(owned.Handle) != 0, "shown, it shows");

            // Minimized with the owner.
            Check(owner.TrySetMinimized(true), "the owner is minimized");
            await Until(() => owner.Placement is { IsMinimized: true });
            await Until(() => IsWindowVisible(owned.Handle) == 0);
            Check(!ownedHandler.Visible, "the owned window goes with the owner, its handler told");
            Check(owner.TrySetMinimized(false), "the owner is restored");
            await Until(() => owner.Placement is { IsMinimized: false } && IsWindowVisible(owned.Handle) != 0);
            await Until(() => ownedHandler.Visible);
            var still = owned.DesktopBounds!.Value;
            Check(MathF.Abs(still.X - after.X) < 1 && MathF.Abs(still.Y - after.Y) < 1, $"where it was: {still}, was {after}");

            // Closed before the owner.
            owner.Dispose();
            Check(closings is ["owned", "owner"], $"closing the owner closes the owned window first: {string.Join(", ", closings)}");
            Check(Throws<ObjectDisposedException>(() => owned.TryActivate()), "the owned window is closed");
        }
        finally
        {
            owned?.Dispose();
            owner.Dispose();
        }
    }

    /// <summary>
    /// A popup window: an owned pop-up window that never activates. Shown, and pressed with the real mouse, the owner
    /// stays the active window with the keyboard; it has no frame, no taskbar button, and isn't in Alt+Tab; placed while
    /// hidden it shows where it was put; and it moves and closes with its owner.
    /// </summary>
    private async Task PopupWindows(WinView view)
    {
        Check(Throws<ArgumentException>(() => _platform!.CreateView(new ViewOptions { Title = "x", Kind = WindowKind.Popup }, new SecondWindow { Allow = true })),
            "a popup window without an owner is refused");
        _ = SetForegroundWindow(view.Handle);
        await Until(() => GetForegroundWindow() == view.Handle);
        var popupHandler = Shape(new ViewOptions { Title = "Cis window tests (popup)", Size = new Size(1, 1), Kind = WindowKind.Popup, Owner = view, Transparent = true, Hidden = true },
            out var popup, s_shapeRed, leftHalf: true);
        try
        {
            var style = GetWindowLongPtrW(popup.Handle, GWL_STYLE);
            var exStyle = GetWindowLongPtrW(popup.Handle, GWL_EXSTYLE);
            Check((style & WS_POPUP) != 0 && (style & WS_CAPTION) == 0 && (style & WS_THICKFRAME) == 0, $"a pop-up window without a frame: {style:X}");
            Check((exStyle & WS_EX_NOACTIVATE) != 0 && (exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0, $"that doesn't activate, off the taskbar and Alt+Tab: {exStyle:X}");
            Check(GetWindow(popup.Handle, GW_OWNER) == view.Handle, "owned by its owner");
            Check(popup.IsTransparent, "see-through");

            // Placed while hidden, past the owner's right edge, as a menu reaching out of a small window, and shown.
            var owner = view.DesktopBounds!.Value;
            var wanted = new Rect(owner.Right - 40, owner.Y + 20, 140, 90);
            Check(popup.TryResize(wanted.Size) && popup.TryMove(wanted.Position), "the hidden popup window is sized and moved");
            Check(popup.TrySetHidden(false), "it is shown");
            await Until(() => popupHandler.Frames > 0);
            Check(IsWindowVisible(popup.Handle) != 0, "it is on screen");
            Check(popup.DesktopBounds is { } bounds && Near(bounds, wanted), $"where it was put, at the size asked for: {popup.DesktopBounds}, asked {wanted}");
            Check(GetForegroundWindow() == view.Handle && GetFocus() == view.Handle, "showing it leaves the owner active, with the keyboard");
            Check(SendMessageW(popup.Handle, WM_MOUSEACTIVATE, (nuint)view.Handle, HTCLIENT | ((nint)WM_LBUTTONDOWN << 16)) == MA_NOACTIVATE, "a press doesn't activate it");

            // Pressed with the real mouse: its handler hears it, and the owner keeps the keyboard.
            var origin = ScreenOf(popup.Handle);
            var scale = popup.Metrics.Scale;
            var (x, y) = (origin.Left + (int)(20 * scale), origin.Top + (int)(20 * scale));
            popupHandler.Pointers.Clear();
            var focusChanges = _focusChanges.Count;
            if (Native.MouseAt(x, y) && Native.MouseAt(x, y, Native.MOUSEEVENTF_LEFTDOWN) && Native.MouseAt(x, y, Native.MOUSEEVENTF_LEFTUP))
            {
                await Until(() => popupHandler.Pointers.Exists(p => p.Kind == PointerEventKind.Up));
                Check(popupHandler.Pointers.Exists(p => p.Kind == PointerEventKind.Down), "its handler hears the press");
                Check(GetForegroundWindow() == view.Handle && GetFocus() == view.Handle, $"the owner stays active, with the keyboard: the foreground {GetForegroundWindow():X}");
                Check(_focusChanges.Count == focusChanges, $"the owner's handler hears nothing of its keyboard: {string.Join(", ", _focusChanges)}");
                Check(!popupHandler.Focused, "nor does the popup's hear it has it");
                // The mouse goes back off the window, so it doesn't stand over the next steps.
                _ = Native.MouseAt(origin.Left - 200, origin.Top - 200);
            }
            else
            {
                NotChecked("a real press on a popup window: the system took no mouse input");
            }

            // Hidden, given another picture, size and place, as Cis.UI reuses one for another popup, and shown: it goes on
            // the screen only once it drew the new picture, not first with the last one at the new place.
            Check(popup.TrySetHidden(true) && IsWindowVisible(popup.Handle) == 0, "the popup window is hidden");
            popupHandler.Fill = s_shapeGreen;
            wanted = new Rect(owner.X + 30, owner.Bottom - 30, 100, 120);
            Check(popup.TryResize(wanted.Size) && popup.TryMove(wanted.Position), "it is sized and moved anew while hidden");
            popup.RequestFrame();
            var drawn = popupHandler.Frames;
            Check(popup.TrySetHidden(false) && !popup.IsHidden, "it is shown again");
            Check(IsWindowVisible(popup.Handle) == 0, "it isn't on the screen before it drew the frame asked for");
            await Until(() => IsWindowVisible(popup.Handle) != 0);
            Check(popupHandler.Visible && popupHandler.FramesWhenShown > drawn,
                $"it showed once that frame was drawn: {popupHandler.FramesWhenShown} frames when shown, {drawn} before");
            origin = ScreenOf(popup.Handle);
            await CheckScreen(origin.Left + (int)(20 * scale), origin.Top + (int)(60 * scale), s_shapeGreen, "it shows the new picture");
            Check(popup.DesktopBounds is { } again && Near(again, wanted), $"where it was put this time: {popup.DesktopBounds}, asked {wanted}");
            Check(GetForegroundWindow() == view.Handle, "showing it again leaves the owner active");

            Check(!popup.TryActivate(), "it isn't activated");
            Check(Throws<InvalidOperationException>(() => popup.TakeFocus()), "automation can't give it the keyboard either");
            Check(GetForegroundWindow() == view.Handle, "the owner is still the active window");
        }
        finally
        {
            popup.Dispose();
        }
        await PopupMovesAndClosesWithOwner(view);
        await PopupHiddenWhileOwnerIsMinimized(view);
    }

    /// <summary>A popup window moves with its owner, and closes before it.</summary>
    private async Task PopupMovesAndClosesWithOwner(WinView view)
    {
        var closings = new List<string>();
        var ownerHandler = Shape(new ViewOptions { Title = "Cis window tests (popup's owner)", Size = new Size(220, 160) }, out var owner, s_shapeGreen);
        ownerHandler.OnClose = () => closings.Add("owner");
        WinView? popup = null;
        try
        {
            owner.TryMove(view.DesktopBounds!.Value.Position + new Point(30, 30));
            var popupHandler = Shape(new ViewOptions { Title = "Cis window tests (popup of the owner)", Size = new Size(100, 60), Kind = WindowKind.Popup, Owner = owner, Transparent = true },
                out var made, s_shapeRed);
            popup = made;
            popupHandler.OnClose = () => closings.Add("popup");
            popup.TryMove(owner.DesktopBounds!.Value.Position + new Point(200, 140));
            await Until(() => popupHandler.Frames > 0);
            var before = popup.DesktopBounds!.Value;
            var at = owner.DesktopBounds!.Value;
            Check(owner.TryMove(new Point(at.X + 25, at.Y - 15)), "the owner is moved");
            var after = popup.DesktopBounds!.Value;
            Check(MathF.Abs(after.X - before.X - 25) < 1 && MathF.Abs(after.Y - before.Y + 15) < 1, $"the popup window moves with it: {after}, was {before}");
            owner.Dispose();
            Check(closings is ["popup", "owner"], $"closing the owner closes the popup window first: {string.Join(", ", closings)}");
        }
        finally
        {
            popup?.Dispose();
            owner.Dispose();
        }
    }

    /// <summary>
    /// Windows hides the windows of a minimized owner and shows them again as it is restored: one the app hid meanwhile
    /// (a menu closed because its window was minimized) stays hidden, and one it didn't comes back.
    /// </summary>
    private async Task PopupHiddenWhileOwnerIsMinimized(WinView view)
    {
        _ = Shape(new ViewOptions { Title = "Cis window tests (minimized owner)", Size = new Size(220, 160) }, out var owner, s_shapeGreen);
        WinView? popup = null;
        try
        {
            owner.TryMove(view.DesktopBounds!.Value.Position + new Point(30, 30));
            var popupHandler = Shape(new ViewOptions { Title = "Cis window tests (popup of the minimized)", Size = new Size(100, 60), Kind = WindowKind.Popup, Owner = owner, Transparent = true },
                out var made, s_shapeRed);
            popup = made;
            await Until(() => popupHandler.Frames > 0 && IsWindowVisible(made.Handle) != 0);

            Check(owner.TrySetMinimized(true), "the popup window's owner is minimized");
            await Until(() => IsIconic(owner.Handle) != 0 && IsWindowVisible(made.Handle) == 0);
            Check(owner.TrySetMinimized(false), "the popup window's owner is restored");
            await Until(() => IsIconic(owner.Handle) == 0 && IsWindowVisible(made.Handle) != 0);
            Check(IsWindowVisible(popup.Handle) != 0, "a popup window comes back with its owner");

            owner.TrySetMinimized(true);
            await Until(() => IsIconic(owner.Handle) != 0 && IsWindowVisible(made.Handle) == 0);
            Check(popup.TrySetHidden(true), "the popup window is hidden while its owner is minimized");
            owner.TrySetMinimized(false);
            await Until(() => IsIconic(owner.Handle) == 0);
            await Delay(TimeSpan.FromMilliseconds(300));
            Check(IsWindowVisible(popup.Handle) == 0, "a popup window hidden while its owner was minimized stays hidden as the owner is restored");
            Check(popup.TrySetHidden(false), "it is shown again");
            await Until(() => IsWindowVisible(made.Handle) != 0);
            Check(IsWindowVisible(popup.Handle) != 0, "it shows once the app shows it");
        }
        finally
        {
            popup?.Dispose();
            owner.Dispose();
        }
    }

    /// <summary>The client point <paramref name="at"/> of <paramref name="view"/> as a mouse message's <c>lParam</c>.</summary>
    private static nint PointOf(WinView view, Point at)
    {
        var scale = view.Metrics.Scale;
        return (nint)((uint)((int)(at.X * scale) & 0xFFFF) | ((long)(uint)((int)(at.Y * scale) & 0xFFFF) << 16));
    }

    /// <summary>Checks the screen's pixel at <paramref name="x"/>, <paramref name="y"/>, read again until it is <paramref name="expected"/> or a step's patience runs out.</summary>
    private async Task CheckScreen(int x, int y, Color expected, string what)
    {
        var rgba = expected.ToRgba32();
        var (er, eg, eb) = ((byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8));
        var clock = Stopwatch.StartNew();
        uint pixel;
        bool close;
        while (true)
        {
            _ = Dwm.DwmFlush();
            var screen = GetDC(0);
            pixel = Native.GetPixel(screen, x, y);
            _ = ReleaseDC(0, screen);
            var (r, g, b) = ((byte)pixel, (byte)(pixel >> 8), (byte)(pixel >> 16));
            close = pixel != Native.CLR_INVALID && Math.Abs(r - er) <= 3 && Math.Abs(g - eg) <= 3 && Math.Abs(b - eb) <= 3;
            if (close || clock.Elapsed >= s_patience) break;
            await Delay(TimeSpan.FromMilliseconds(20));
        }
        Check(close, $"{what}: the screen shows {(byte)pixel},{(byte)(pixel >> 8)},{(byte)(pixel >> 16)} at ({x}, {y}), not {er},{eg},{eb}");
    }

    /// <summary>
    /// A window of another thread of the process, with its own message loop: activating it is, for Windows, another app
    /// becoming active (<c>WM_ACTIVATEAPP</c> follows threads), which a test can do without another process.
    /// </summary>
    private sealed class OtherThreadWindow : IDisposable
    {
        private readonly Thread _thread;
        private readonly TaskCompletionSource<nint> _made = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private nint _hwnd;

        public OtherThreadWindow()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "Cis window tests: another thread's window" };
            _thread.Start();
        }

        private unsafe void Run()
        {
            fixed (char* className = "STATIC")
            fixed (char* title = "Cis window tests (another thread)")
            {
                var hwnd = CreateWindowExW(0, className, title, WS_OVERLAPPEDWINDOW | WS_VISIBLE, 40, 40, 300, 200, 0, 0, 0, 0);
                _made.SetResult(hwnd);
                if (hwnd == 0) return;
                MSG message;
                while (GetMessageW(&message, 0, 0, 0) > 0) _ = DispatchMessageW(&message);
            }
        }

        /// <summary>Activates the window, from the script's thread: whether it became the foreground window.</summary>
        public async Task<bool> Activate(WindowScript script)
        {
            _hwnd = await _made.Task;
            if (_hwnd == 0) return false;
            _ = SetForegroundWindow(_hwnd);
            var clock = Stopwatch.StartNew();
            while (GetForegroundWindow() != _hwnd && clock.Elapsed < s_patience) await script.Delay(TimeSpan.FromMilliseconds(20));
            return GetForegroundWindow() == _hwnd;
        }

        public unsafe void Dispose()
        {
            var hwnd = _made.Task.IsCompleted ? _made.Task.Result : 0;
            if (hwnd == 0) return;
            // Destroyed by its own thread, which ends its loop with it.
            _ = PostMessageW(hwnd, WM_CLOSE, 0, 0);
            _ = Native.PostThreadMessageW(GetWindowThreadProcessId(hwnd, null), WM_QUIT, 0, 0);
            _ = _thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>A window that draws a color (on its left half, or all of it) on nothing, recording what it hears.</summary>
    private sealed class ShapeWindow(Color fill, bool leftHalf) : IViewHandler
    {
        private readonly DrawingContext _context = new();

        public WinView? View { get; set; }

        public int Frames { get; private set; }

        public bool Visible { get; private set; } = true;

        public bool Focused { get; private set; }

        public Action? OnClose { get; set; }

        public List<PointerEvent> Pointers { get; } = [];

        /// <summary>The mouse's motion it was told while it had the pointer locked.</summary>
        public List<PointerMotion> Motions { get; } = [];

        /// <summary>How many times it was told the system took the pointer back.</summary>
        public int LocksEnded { get; private set; }

        public void OnPointerMotion(in PointerMotion motion) => Motions.Add(motion);

        public void OnPointerLockEnded() => LocksEnded++;

        public bool OnCloseRequested() => true;

        public void OnClosed() => OnClose?.Invoke();

        /// <summary>The color it draws.</summary>
        public Color Fill { get; set; } = fill;

        /// <summary>How many frames it had drawn when it was last told it shows.</summary>
        public int FramesWhenShown { get; private set; }

        public Rect? OnFrame(Scene target, in FrameTiming timing)
        {
            var size = View?.Metrics.Size ?? default;
            _context.FillRectangle(new Rect(0, 0, leftHalf ? size.Width / 2 : size.Width, size.Height), Fill);
            _context.FinishScene(target, Colors.Transparent);
            Frames++;
            return null;
        }

        public void OnMetricsChanged(in ViewMetrics metrics) => View?.RequestFrame();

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

        public WindowRegion HitTestWindow(Point position) => WindowRegion.Content;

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

        public void OnFocusChanged(bool focused) => Focused = focused;

        public void OnVisibilityChanged(bool visible)
        {
            Visible = visible;
            if (visible) FramesWhenShown = Frames;
        }

        public IAccessibilityTree? Accessibility => null;
    }
}
