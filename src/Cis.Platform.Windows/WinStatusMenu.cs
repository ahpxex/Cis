using Cis.Graphics;
using Cis.Interop.Windows;
using Cis.Threading;
using static Cis.Interop.Windows.NotifyIcon;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// A notification icon's menu (<see cref="WinStatusItem"/>) shown as the system's popup menu, as the notification
/// area's are: <c>TrackPopupMenuEx</c> on a thread of its own, which owns the menu and a hidden window for it, so the
/// UI thread runs no nested loop meanwhile (as with the dialogs); the entry chosen comes back as posted work.
/// </summary>
/// <remarks>
/// <para>
/// The menu is made as it opens from the entries shown then: their text (a <c>&amp;</c> doubled, as the system reads
/// one as an access key), icons, checks (in an icon's place) and disabled entries, separators and submenus. A command is chosen by its entry's
/// command once the menu has closed, if it is still there, shown and enabled.
/// </para>
/// <para>
/// The hidden window is made the foreground one before the menu opens and is sent a message after it closes, as the
/// system's menus need of a notification icon's (else the menu doesn't close when the user clicks elsewhere, and the
/// next opens only on the second click). The menu is the system's light or dark one as Windows draws it for a program
/// of its own: a popup menu of the system follows the dark mode only for programs that ask in ways Windows doesn't
/// document.
/// </para>
/// </remarks>
internal sealed unsafe class WinStatusMenu : WindowTarget
{
    /// <summary>An entry of the menu as it opens: its text, <c>MF_</c> flags, the id it answers with, its submenu's entries, and its icon.</summary>
    private sealed record Entry(string Text, uint Flags, int Id, Entry[]? Submenu, Bitmap? Icon = null);

    private readonly Thread _thread;
    private volatile bool _closing;

    private WinStatusMenu(Entry[] entries, int x, int y, Dispatcher dispatcher, Action<int> closed)
    {
        _thread = new Thread(() =>
        {
            var chosen = Run(entries, x, y);
            dispatcher.Post(() => closed(chosen));
        })
        { IsBackground = true, Name = "Cis notification icon menu" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>
    /// Opens <paramref name="menu"/> at (<paramref name="x"/>, <paramref name="y"/>), physical pixels on the desktop;
    /// <paramref name="closed"/> gets the command chosen (null if none) on the UI thread once it closed. Null when the
    /// menu has no entry shown.
    /// </summary>
    internal static WinStatusMenu? Open(WinShellMenu menu, int x, int y, Dispatcher dispatcher, Action<WinShellMenuItem?> closed)
    {
        var commands = new List<WinShellMenuItem>();
        var entries = Entries(menu, commands);
        if (entries.Length == 0) return null;
        // The command, if it is still there, shown and enabled once the menu closed.
        return new WinStatusMenu(entries, x, y, dispatcher, id => closed(id is > 0 && id <= commands.Count ? menu.Find(commands[id - 1].Id) : null));
    }

    /// <summary>Whether <paramref name="menu"/> has an entry the menu would show.</summary>
    internal static bool HasEntries(WinShellMenu menu) => Entries(menu, []).Length > 0;

    /// <summary>The menu window, while it is open (for the window tests, which press its keys): 0 before and after.</summary>
    internal nint MenuOwner => Handle;

    /// <summary>Closes the menu, choosing nothing; waits for its thread (at most a few seconds) when <paramref name="wait"/>.</summary>
    internal void Close(bool wait)
    {
        _closing = true;
        if (Handle != 0) _ = PostMessageW(Handle, WM_CANCELMODE, 0, 0);
        if (wait) _ = _thread.Join(TimeSpan.FromSeconds(5));
    }

    protected internal override nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam) => DefWindowProcW(hwnd, message, wParam, lParam);

    private int Run(Entry[] entries, int x, int y)
    {
        WindowClass.Create(this, "Cis notification icon menu", WS_POPUP, WS_EX_TOOLWINDOW, 0, 0, 0, 0, 0);
        var owner = Handle;
        if (owner == 0) return 0;
        var bitmaps = new List<nint>();
        var menu = Build(entries, bitmaps);
        try
        {
            if (menu == 0 || _closing) return 0;
            _ = SetForegroundWindow(owner);
            var align = GetSystemMetrics(SM_MENUDROPALIGNMENT) != 0 ? TPM_RIGHTALIGN : TPM_LEFTALIGN;
            var chosen = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN | align, x, y, owner, null);
            _ = PostMessageW(owner, WM_NULL, 0, 0);
            return _closing ? 0 : chosen;
        }
        finally
        {
            if (menu != 0) _ = DestroyMenu(menu);
            // A menu doesn't destroy its entries' pictures.
            foreach (var bitmap in bitmaps) _ = Gdi32.DeleteObject(bitmap);
            _ = DestroyWindow(owner);
        }
    }

    /// <summary>
    /// A popup menu of <paramref name="entries"/>, its submenus with it; 0 if the system made none. The pictures of its
    /// entries are added to <paramref name="bitmaps"/>, for the caller to delete once the menu is gone.
    /// </summary>
    private static nint Build(Entry[] entries, List<nint> bitmaps)
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return 0;
        var look = new MENUINFO { cbSize = (uint)sizeof(MENUINFO), fMask = MIM_STYLE, dwStyle = MNS_CHECKORBMP };
        _ = SetMenuInfo(menu, &look);
        foreach (var entry in entries)
        {
            var id = (nuint)entry.Id;
            if (entry.Submenu is { } submenu)
            {
                var sub = Build(submenu, bitmaps);
                if (sub == 0) continue;
                id = (nuint)sub;
            }
            int added;
            fixed (char* text = entry.Text)
                added = AppendMenuW(menu, entry.Flags, id, (entry.Flags & MF_SEPARATOR) != 0 ? null : text);
            // A submenu the menu didn't take is the caller's to destroy; taken, it goes with the menu.
            if (added == 0 && entry.Submenu is not null) _ = DestroyMenu((nint)id);
            if (added == 0 || entry.Icon is not { } icon) continue;
            var bitmap = MenuBitmap(icon, GetSysColor((entry.Flags & MF_GRAYED) != 0 ? COLOR_GRAYTEXT : COLOR_MENUTEXT));
            if (bitmap == 0) continue;
            bitmaps.Add(bitmap);
            var info = new MENUITEMINFOW { cbSize = (uint)sizeof(MENUITEMINFOW), fMask = MIIM_BITMAP, hbmpItem = bitmap };
            _ = SetMenuItemInfoW(menu, (uint)(GetMenuItemCount(menu) - 1), 1, &info);
        }
        return menu;
    }

    /// <summary>
    /// <paramref name="template"/>'s coverage (its alpha) in <paramref name="color"/> (a COLORREF, 0x00BBGGRR) as a menu
    /// draws an entry's picture: a 32-bit bitmap, premultiplied, the size of the system's small icons.
    /// </summary>
    internal static nint MenuBitmap(Bitmap template, uint color)
    {
        if (template is not { Width: > 0, Height: > 0 }) return 0;
        var size = GetSystemMetricsForDpi(SM_CXSMICON, GetDpiForSystem());
        if (size <= 0) size = 16;
        var header = new Gdi32.BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(Gdi32.BITMAPINFOHEADER),
            biWidth = size,
            biHeight = -size,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = Gdi32.BI_RGB,
        };
        void* bits;
        var bitmap = Gdi32.CreateDIBSection(0, &header, Gdi32.DIB_RGB_COLORS, &bits, 0, 0);
        if (bitmap == 0) return 0;
        var coverage = BitmapScaler.FitAlpha(template, size);
        var pixels = new Span<uint>(bits, size * size);
        for (var i = 0; i < pixels.Length; i++)
        {
            uint alpha = coverage[i];
            var red = ((color & 0xFF) * alpha + 127) / 255;
            var green = (((color >> 8) & 0xFF) * alpha + 127) / 255;
            var blue = (((color >> 16) & 0xFF) * alpha + 127) / 255;
            pixels[i] = blue | (green << 8) | (red << 16) | (alpha << 24);
        }
        return bitmap;
    }

    /// <summary>
    /// The entries <paramref name="menu"/> shows: those shown, separators only between others, a submenu only with
    /// entries of its own. A command's id is one more than its place in <paramref name="commands"/>, where it is added:
    /// the menu's own, from 1, as a <c>TPM_RETURNCMD</c> menu answers with a 16-bit id, which the commands' ids for the
    /// run outgrow.
    /// </summary>
    private static Entry[] Entries(WinShellMenu menu, List<WinShellMenuItem> commands)
    {
        var entries = new List<Entry>();
        foreach (var item in menu.Items)
        {
            if (!item.IsVisible) continue;
            var text = item.Text.Replace("&", "&&", StringComparison.Ordinal);
            var flags = (item.IsEnabled ? MF_STRING : MF_GRAYED) | (item.IsChecked ? MF_CHECKED : 0);
            switch (item.Kind)
            {
                case NativeMenuItemKind.Command when commands.Count < 0xFFFF:
                    commands.Add(item);
                    entries.Add(new Entry(text, flags, commands.Count, null, item.Icon));
                    break;
                case NativeMenuItemKind.Separator when entries.Count > 0 && (entries[^1].Flags & MF_SEPARATOR) == 0:
                    entries.Add(new Entry("", MF_SEPARATOR, 0, null));
                    break;
                case NativeMenuItemKind.Submenu when item.Submenu is WinShellMenu submenu && Entries(submenu, commands) is { Length: > 0 } inner:
                    entries.Add(new Entry(text, flags | MF_POPUP, 0, inner, item.Icon));
                    break;
            }
        }
        if (entries.Count > 0 && (entries[^1].Flags & MF_SEPARATOR) != 0) entries.RemoveAt(entries.Count - 1);
        return [.. entries];
    }
}
