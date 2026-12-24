using Cis.Graphics;
using static Cis.Interop.Windows.NotifyIcon;
using static Cis.Interop.Windows.Taskbar;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// A status item as a notification icon: added to the notification area with its tooltip and icon; its messages as
/// Explorer sends them press it (the app told, without a menu) or open its menu, the system's popup menu on a thread of
/// its own, chosen from with the keyboard, dismissed with Esc, or closed with the item; added again when Explorer starts
/// again; and gone from the notification area once the platform stopped.
/// </summary>
internal sealed partial class WindowScript
{
    private (nint Window, uint Id)? _leftStatusItem;

    private async Task NotificationIcon()
    {
        Step("notification icon");
        var platform = (WinPlatform)_platform!;
        Check(platform.SupportsStatusItems, "the platform keeps status items");
        var presses = 0;
        var told = new List<StatusItemPress>();
        var item = (WinStatusItem)platform.CreateStatusItem(press =>
        {
            presses++;
            told.Add(press);
        });
        var shown = item.IsShown;
        if (!shown) NotChecked("the notification icon in the notification area: the shell took none (no taskbar here)");
        item.Text = "5";
        item.ToolTip = "Due Today";
        Check(item.ToolTipShown == "Due Today: 5", $"the tooltip is the one given, then the text: {item.ToolTipShown}");
        var drawn = item.IconsDrawn;
        item.Icon = Bitmap.Create(32, 32, 0, static (pixels, _) =>
        {
            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 32; x++) pixels[(((y * 32) + x) * 4) + 3] = (byte)((((x - 15.5) * (x - 15.5)) + ((y - 15.5) * (y - 15.5)) < 196) ? 255 : 0);
            }
        });
        Check(item.IconsDrawn == drawn + 1, $"the icon was drawn for the notification area: {item.IconsDrawn - drawn} times");
        if (shown) Check(item.IsShown, "and the shell took the changes");
        Check(item.ShowsToolTip, "the tooltip still shows with a new icon: a change that doesn't say so hides it");

        // Explorer's messages, as version 4 sends them: the event and the icon's id, and where.
        var (x, y) = (1200, 1000);
        void Send(uint kind) => _ = SendMessageW(platform.SinkHandle, WinPlatform.StatusItemMessage, (nuint)(uint)((y << 16) | x), (nint)((item.Id << 16) | kind));
        Send(NIN_SELECT);
        Send(NIN_KEYSELECT);
        Send(WM_CONTEXTMENU);
        Send(0x0200); // WM_MOUSEMOVE over it: nothing
        Check(presses == 3, $"without a menu a click, the keyboard and the menu key press it, a move doesn't: {presses} presses");
        Check(told is [{ Button: PointerButtons.Primary }, { Button: PointerButtons.Primary }, { Button: PointerButtons.Secondary }], $"each with its button: {string.Join(", ", told)}");

        // A double click as the shell tells it, the release after it selecting the icon again; and the middle button.
        told.Clear();
        Send(WM_LBUTTONDOWN);
        Send(NIN_SELECT);
        Send(WM_LBUTTONDBLCLK);
        Send(NIN_SELECT);
        Send(WM_MBUTTONUP);
        Check(told.SequenceEqual([new(PointerButtons.Primary), new(PointerButtons.Primary, 2), new(PointerButtons.Middle)]),
            $"a double click is a press and its second click, the middle button its own: {string.Join(", ", told)}");
        Send(WM_LBUTTONDOWN);
        Send(NIN_SELECT);
        Check(told.Count == 4, "and a click after it is a press again");
        presses = 3;
        if (shown)
        {
            var bounds = item.Bounds;
            Check(bounds is { Width: > 4, Height: > 4 } at && platform.Screens.Any(screen => screen.Bounds.Intersects(at)), $"the shell says where it is: {bounds}");
        }
        Check(!item.TakesDrops, "the notification area takes no drops");

        var chosen = new List<string>();
        var open = (WinShellMenuItem)item.Menu.Insert(0, NativeMenuItemKind.Command, () => chosen.Add("Open"));
        open.Text = "Open & Show";
        _ = item.Menu.Insert(1, NativeMenuItemKind.Separator);
        var disabled = (WinShellMenuItem)item.Menu.Insert(2, NativeMenuItemKind.Command, () => chosen.Add("Disabled"));
        disabled.Text = "Disabled";
        disabled.IsEnabled = false;
        var more = (WinShellMenuItem)item.Menu.Insert(3, NativeMenuItemKind.Submenu);
        more.Text = "More";
        _ = more.Submenu!.Insert(0, NativeMenuItemKind.Command, () => chosen.Add("Inner")).Text = "Inner";

        // With a menu, a click opens it: chosen with the keyboard (the first entry, then Enter).
        Send(NIN_SELECT);
        Check(presses == 3, $"with a menu the app isn't told of the press: {presses}");
        var menu = await PopupMenu(item);
        if (menu == 0)
        {
            Fail("the notification icon's menu opened");
            item.Dispose();
            return;
        }
        _ = PostMessageW(menu, WM_KEYDOWN, 0x28, 0); // Down
        _ = PostMessageW(menu, WM_KEYDOWN, VK_RETURN, 0);
        await Until(() => item.OpenMenu is null);
        await Until(() => chosen.Count > 0);
        Check(chosen is ["Open"], $"the command chosen ran once the menu closed: {string.Join(", ", chosen)}");
        Check(IsWindow(menu) == 0 || IsWindowVisible(menu) == 0, "and the menu is gone");

        // A menu for the secondary button leaves the primary one to the app.
        item.MenuOpensOn = StatusItemMenuPress.Secondary;
        Send(NIN_SELECT);
        Check(presses == 4 && item.OpenMenu is null, $"with a menu for the secondary button, a click tells the app: {presses}");
        presses = 3;

        // Dismissed with Esc: nothing chosen.
        Send(WM_CONTEXTMENU);
        menu = await PopupMenu(item);
        Check(menu != 0, "the menu key opens the menu again");
        _ = PostMessageW(menu, WM_KEYDOWN, VK_ESCAPE, 0);
        await Until(() => item.OpenMenu is null);
        await Frames(2);
        Check(chosen is ["Open"] && presses == 3, $"Esc closed it, choosing nothing: {string.Join(", ", chosen)}, {presses} presses");

        // Explorer starting again: the icon is added to its notification area again.
        var again = item.IconsDrawn;
        _ = SendMessageW(platform.SinkHandle, WinPlatform.TaskbarCreatedMessage, 0, 0);
        Check(item.IconsDrawn == again + 1 && item.IsShown == shown, $"when the taskbar starts again the icon is added again: shown {item.IsShown}");

        // Removed with its menu open: the menu closes and nothing is chosen.
        item.MenuOpensOn = StatusItemMenuPress.Any;
        Send(NIN_KEYSELECT);
        menu = await PopupMenu(item);
        Check(menu != 0, "Enter on the icon opens the menu");
        item.Dispose();
        item.Dispose();
        await Until(() => IsWindow(menu) == 0 || IsWindowVisible(menu) == 0);
        await Frames(2);
        Check(IsWindow(menu) == 0 || IsWindowVisible(menu) == 0, "removed, its menu closed");
        Check(chosen is ["Open"], $"and nothing was chosen: {string.Join(", ", chosen)}");
        Check(!platform.StatusItems.Contains(item), "the platform lets go of the item removed");
        Send(NIN_SELECT);
        Check(presses == 3 && item.OpenMenu is null, "a message for a removed icon does nothing");

        // One left for the platform to remove as it stops (checked after the run).
        var left = (WinStatusItem)platform.CreateStatusItem(null);
        left.ToolTip = "Left for the platform";
        _leftStatusItem = left.IsShown ? (platform.SinkHandle, left.Id) : null;
    }

    /// <summary>The popup menu window <paramref name="item"/> opened, once it shows: 0 if none showed in time.</summary>
    private async Task<nint> PopupMenu(WinStatusItem item)
    {
        nint found = 0;
        await Until(() => (found = item.OpenMenu is { MenuOwner: not 0 } ? VisibleMenuWindow() : 0) != 0);
        return found;
    }

    /// <summary>A popup menu window of this process's that shows (class <c>#32768</c>); 0 if none does.</summary>
    private static unsafe nint VisibleMenuWindow()
    {
        nint window = 0;
        while ((window = FindWindowExW(0, window, "#32768", null)) != 0)
        {
            uint process;
            _ = GetWindowThreadProcessId(window, &process);
            if (process == (uint)Environment.ProcessId && IsWindowVisible(window) != 0) return window;
        }
        return 0;
    }

    /// <summary>After the run: the status item left was removed from the notification area as the platform stopped.</summary>
    private unsafe void CheckStatusItemGone()
    {
        if (_leftStatusItem is not var (window, id)) return;
        var data = new NOTIFYICONDATAW { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = window, uID = id, uFlags = NIF_TIP };
        Check(Shell_NotifyIconW(NIM_MODIFY, &data) == 0, "the platform removed the notification icon left as it stopped");
        _leftStatusItem = null;
    }
}
