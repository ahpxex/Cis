using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The taskbar's notification area (<c>Shell_NotifyIconW</c>): an app's icons there, their tooltips, and the messages
/// a window of the app gets when the user clicks one; and the popup menus (<c>TrackPopupMenuEx</c>) an icon opens.
/// </summary>
internal static unsafe partial class NotifyIcon
{
    /// <summary>An icon of the notification area (<c>NOTIFYICONDATAW</c>): which window and id it is, and what of it to set.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        public fixed char szTip[128];
        public uint dwState;
        public uint dwStateMask;
        public fixed char szInfo[256];
        /// <summary>The version of the messages the icon sends (<see cref="NOTIFYICON_VERSION_4"/>), with <see cref="NIM_SETVERSION"/>.</summary>
        public uint uVersion;
        public fixed char szInfoTitle[64];
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    /// <summary>Which icon <see cref="Shell_NotifyIconGetRect"/> asks of (<c>NOTIFYICONIDENTIFIER</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NOTIFYICONIDENTIFIER
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public Guid guidItem;
    }

    /// <summary>Where the icon is on the desktop, in physical pixels: an HRESULT.</summary>
    [LibraryImport("shell32.dll")]
    public static partial int Shell_NotifyIconGetRect(NOTIFYICONIDENTIFIER* identifier, User32.RECT* rect);

    public const uint NIM_ADD = 0;
    public const uint NIM_MODIFY = 1;
    public const uint NIM_DELETE = 2;
    public const uint NIM_SETVERSION = 4;

    public const uint NIF_MESSAGE = 0x1;
    public const uint NIF_ICON = 0x2;
    public const uint NIF_TIP = 0x4;

    /// <summary>
    /// The tooltip shown as the standard one, which version 4 otherwise leaves to the app (<c>NIF_SHOWTIP</c>): as each
    /// change says, so one without it hides the tooltip from then on.
    /// </summary>
    public const uint NIF_SHOWTIP = 0x80;

    /// <summary>
    /// The messages of Windows Vista on: the event in the low word of <c>lParam</c>, the icon's id in its high word, and
    /// where the menu goes (the click, or the icon for the keyboard) in <c>wParam</c>.
    /// </summary>
    public const uint NOTIFYICON_VERSION_4 = 4;

    /// <summary>The icon was clicked, or chosen with the keyboard and the space bar (<c>NIN_SELECT</c>).</summary>
    public const uint NIN_SELECT = 0x400;

    /// <summary>The icon was chosen with the keyboard and Enter (<c>NIN_KEYSELECT</c>).</summary>
    public const uint NIN_KEYSELECT = 0x401;

    /// <summary>The icon's menu was asked for: right-clicked, or Shift+F10 or the menu key (<c>WM_CONTEXTMENU</c>).</summary>
    public const uint WM_CONTEXTMENU = 0x007B;

    /// <summary>Adds, changes or deletes an icon (<c>NIM_</c>); false if the shell refused, or isn't there.</summary>
    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
    public static partial int Shell_NotifyIconW(uint message, NOTIFYICONDATAW* data);

    /// <summary>The icons at <paramref name="index"/> in the file at <paramref name="path"/>: a large and a small one, each optional; how many were taken.</summary>
    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconExW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint ExtractIconExW(string path, int index, nint* large, nint* small, uint count);

    /// <summary>One of the system's icons (<c>IDI_</c>), with no module.</summary>
    [LibraryImport("user32.dll")]
    public static partial nint LoadIconW(nint instance, nint name);

    /// <summary>The default application icon (<c>IDI_APPLICATION</c>).</summary>
    public const int IDI_APPLICATION = 32512;

    // ---- popup menus ----------------------------------------------------------------------------------------

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll")]
    public static partial int DestroyMenu(nint menu);

    /// <summary>Appends an entry: <paramref name="flags"/> (<c>MF_</c>) say what kind, <paramref name="id"/> is its command or its submenu.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int AppendMenuW(nint menu, uint flags, nuint id, char* text);

    /// <summary>What a menu's entry is (MENUITEMINFOW): here, only its picture is set.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MENUITEMINFOW
    {
        public uint cbSize;
        public uint fMask;
        public uint fType;
        public uint fState;
        public uint wID;
        public nint hSubMenu;
        public nint hbmpChecked;
        public nint hbmpUnchecked;
        public nuint dwItemData;
        public char* dwTypeData;
        public uint cch;
        public nint hbmpItem;
    }

    /// <summary>The entry's picture (<c>hbmpItem</c>) is set: a 32-bit bitmap is drawn with its premultiplied alpha.</summary>
    public const uint MIIM_BITMAP = 0x80;

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int SetMenuItemInfoW(nint menu, uint item, int byPosition, MENUITEMINFOW* info);

    [LibraryImport("user32.dll")]
    public static partial int GetMenuItemCount(nint menu);

    /// <summary>How a menu looks (MENUINFO): here, only its style is set.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MENUINFO
    {
        public uint cbSize;
        public uint fMask;
        public uint dwStyle;
        public uint cyMax;
        public nint hbrBack;
        public uint dwContextHelpID;
        public nuint dwMenuData;
    }

    public const uint MIM_STYLE = 0x10;

    /// <summary>A check and a picture share their place: an entry shows its check, or else its picture.</summary>
    public const uint MNS_CHECKORBMP = 0x04000000;

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int SetMenuInfo(nint menu, MENUINFO* info);

    public const uint MF_STRING = 0x0;
    public const uint MF_GRAYED = 0x1;
    public const uint MF_CHECKED = 0x8;
    public const uint MF_POPUP = 0x10;
    public const uint MF_SEPARATOR = 0x800;

    /// <summary>
    /// Shows <paramref name="menu"/> at (<paramref name="x"/>, <paramref name="y"/>) in physical pixels and runs it until
    /// it is chosen from or dismissed, a modal loop on the calling thread; with <see cref="TPM_RETURNCMD"/>, answers the
    /// chosen entry's id, 0 for none.
    /// </summary>
    [LibraryImport("user32.dll")]
    public static partial int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, void* parameters);

    public const uint TPM_LEFTALIGN = 0x0;
    public const uint TPM_RIGHTALIGN = 0x8;
    public const uint TPM_BOTTOMALIGN = 0x20;
    public const uint TPM_RIGHTBUTTON = 0x2;
    public const uint TPM_NONOTIFY = 0x80;
    public const uint TPM_RETURNCMD = 0x100;

    /// <summary>Whether menus open to the left of where they're asked for (right-to-left, or the user's handedness): <c>SM_MENUDROPALIGNMENT</c>.</summary>
    public const int SM_MENUDROPALIGNMENT = 40;

    [LibraryImport("user32.dll")]
    public static partial int GetSystemMetrics(int index);

    /// <summary>Ends the menu a window's thread is tracking, sent to that window (<c>WM_CANCELMODE</c>).</summary>
    public const uint WM_CANCELMODE = 0x001F;
}
