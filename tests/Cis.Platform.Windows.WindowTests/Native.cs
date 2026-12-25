using System.Runtime.InteropServices;
using User32Point = Cis.Interop.Windows.User32.POINT;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>The system calls the checks make themselves, which the backend has no use for.</summary>
internal static unsafe partial class Native
{
    /// <summary>A color as GDI gives it: red in the low byte, then green, then blue; <see cref="CLR_INVALID"/> outside the clip.</summary>
    public const uint CLR_INVALID = 0xFFFFFFFF;

    /// <summary>A raster operation that fills with black.</summary>
    public const uint BLACKNESS = 0x00000042;

    /// <summary>A multithreaded COM apartment (COINIT_MULTITHREADED).</summary>
    public const uint COINIT_MULTITHREADED = 0x0;

    [LibraryImport("ole32.dll")]
    public static partial int CoInitializeEx(nint reserved, uint flags);

    [LibraryImport("ole32.dll")]
    public static partial void CoUninitialize();

    /// <summary>A top-level window by its exact title (a null class matches any).</summary>
    [LibraryImport("user32.dll")]
    public static partial nint FindWindowW(char* className, char* windowName);

    [LibraryImport("gdi32.dll")]
    public static partial uint GetPixel(nint hdc, int x, int y);

    [LibraryImport("gdi32.dll")]
    public static partial int PatBlt(nint hdc, int x, int y, int w, int h, uint rop);

    /// <summary>PrintWindow copies the client area only (PW_CLIENTONLY).</summary>
    public const uint PW_CLIENTONLY = 0x1;

    /// <summary>
    /// PrintWindow copies what the compositor shows of the window (PW_RENDERFULLCONTENT), a swap chain's frames
    /// included, rather than asking the window to paint.
    /// </summary>
    public const uint PW_RENDERFULLCONTENT = 0x2;

    [LibraryImport("user32.dll")]
    public static partial int PrintWindow(nint hwnd, nint hdc, uint flags);

    [LibraryImport("gdi32.dll")]
    public static partial nint CreateCompatibleDC(nint hdc);

    [LibraryImport("gdi32.dll")]
    public static partial nint CreateCompatibleBitmap(nint hdc, int width, int height);

    [LibraryImport("gdi32.dll")]
    public static partial nint SelectObject(nint hdc, nint obj);

    [LibraryImport("gdi32.dll")]
    public static partial int DeleteObject(nint obj);

    [LibraryImport("gdi32.dll")]
    public static partial int DeleteDC(nint hdc);

    [LibraryImport("user32.dll")]
    public static partial int UpdateWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    public static partial int SetCursorPos(int x, int y);

    [LibraryImport("user32.dll")]
    public static partial nint GetCursor();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetCursorPos(out User32Point point);

    public const uint INPUT_MOUSE = 0;
    public const uint INPUT_KEYBOARD = 1;
    public const uint MOUSEEVENTF_MOVE = 0x0001;
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
    public const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    public const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const int SM_XVIRTUALSCREEN = 76;
    public const int SM_YVIRTUALSCREEN = 77;
    public const int SM_CXVIRTUALSCREEN = 78;
    public const int SM_CYVIRTUALSCREEN = 79;

    /// <summary>One input as <see cref="SendInput"/> takes it, a mouse's or a key's (the union's two members this needs).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    public struct INPUT
    {
        [FieldOffset(0)] public uint type;
        // MOUSEINPUT: dx, dy, mouseData, dwFlags, time, dwExtraInfo.
        [FieldOffset(8)] public int dx;
        [FieldOffset(12)] public int dy;
        [FieldOffset(20)] public uint mouseFlags;
        // KEYBDINPUT: wVk, wScan, dwFlags, time, dwExtraInfo.
        [FieldOffset(8)] public ushort wVk;
        [FieldOffset(12)] public uint keyFlags;
    }

    /// <summary>Puts inputs in the system's input stream, as the mouse and keyboard would; how many it took.</summary>
    [LibraryImport("user32.dll")]
    public static partial uint SendInput(uint count, INPUT* inputs, int size);

    [LibraryImport("user32.dll")]
    public static partial int GetSystemMetrics(int index);

    /// <summary>Posts a message to a thread's queue, not to a window's.</summary>
    [LibraryImport("user32.dll")]
    public static partial int PostThreadMessageW(uint thread, uint message, nuint wParam, nint lParam);

    /// <summary>Whether a key (or mouse button) is down now: the high bit.</summary>
    [LibraryImport("user32.dll")]
    public static partial short GetAsyncKeyState(int virtualKey);

    /// <summary>A mouse input moving the real pointer to <paramref name="x"/>, <paramref name="y"/> (screen pixels), with <paramref name="flags"/> (a button) too.</summary>
    public static bool MouseAt(int x, int y, uint flags = 0)
    {
        var left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var width = Math.Max(2, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        var height = Math.Max(2, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            // Absolute coordinates over the virtual desktop are 0 to 65535 from its first pixel to its last.
            dx = (int)Math.Round((x - left) * 65535.0 / (width - 1)),
            dy = (int)Math.Round((y - top) * 65535.0 / (height - 1)),
            mouseFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK | flags,
        };
        return SendInput(1, &input, sizeof(INPUT)) == 1;
    }

    /// <summary>A mouse input of <paramref name="dx"/>, <paramref name="dy"/> counts from where it was, as a mouse's own is.</summary>
    public static bool MouseBy(int dx, int dy)
    {
        var input = new INPUT { type = INPUT_MOUSE, dx = dx, dy = dy, mouseFlags = MOUSEEVENTF_MOVE };
        return SendInput(1, &input, sizeof(INPUT)) == 1;
    }

    /// <summary>A key pressed and let go, as the keyboard would.</summary>
    public static bool KeyPress(ushort virtualKey)
    {
        var inputs = stackalloc INPUT[2];
        inputs[0] = new INPUT { type = INPUT_KEYBOARD, wVk = virtualKey };
        inputs[1] = new INPUT { type = INPUT_KEYBOARD, wVk = virtualKey, keyFlags = KEYEVENTF_KEYUP };
        return SendInput(2, inputs, sizeof(INPUT)) == 2;
    }

    /// <summary>Keys pressed in order and let go in the reverse order, as fingers on a shortcut would.</summary>
    public static bool KeysPressed(params ReadOnlySpan<ushort> virtualKeys)
    {
        var count = virtualKeys.Length * 2;
        var inputs = stackalloc INPUT[count];
        for (var i = 0; i < virtualKeys.Length; i++)
        {
            inputs[i] = new INPUT { type = INPUT_KEYBOARD, wVk = virtualKeys[i] };
            inputs[count - 1 - i] = new INPUT { type = INPUT_KEYBOARD, wVk = virtualKeys[i], keyFlags = KEYEVENTF_KEYUP };
        }
        return SendInput((uint)count, inputs, sizeof(INPUT)) == count;
    }

    [LibraryImport("user32.dll")]
    public static partial nint WindowFromPoint(User32Point point);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextW(nint hWnd, char* lpString, int nMaxCount);

    /// <summary>A window's title, for messages.</summary>
    public static string TitleOf(nint hwnd)
    {
        var buffer = stackalloc char[256];
        var length = GetWindowTextW(hwnd, buffer, 256);
        return new string(buffer, 0, Math.Max(0, length));
    }

    [LibraryImport("user32.dll")]
    public static partial nint GetParent(nint hWnd);

    [LibraryImport("user32.dll")]
    public static partial int GetDlgCtrlID(nint hWnd);

    [LibraryImport("user32.dll")]
    private static partial int GetClassNameW(nint hWnd, char* lpClassName, int nMaxCount);

    /// <summary>A window's class name ("#32770" for a dialog).</summary>
    public static string ClassOf(nint hwnd)
    {
        var buffer = stackalloc char[256];
        var length = GetClassNameW(hwnd, buffer, 256);
        return new string(buffer, 0, Math.Max(0, length));
    }

    [LibraryImport("user32.dll")]
    private static partial int EnumChildWindows(nint hWndParent, delegate* unmanaged<nint, nint, int> lpEnumFunc, nint lParam);

    /// <summary>The windows inside <paramref name="hwnd"/>, at every depth.</summary>
    public static List<nint> Descendants(nint hwnd)
    {
        var found = new List<nint>();
        var handle = GCHandle.Alloc(found);
        try
        {
            _ = EnumChildWindows(hwnd, &CollectChild, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return found;
    }

    [UnmanagedCallersOnly]
    private static int CollectChild(nint hwnd, nint data)
    {
        ((List<nint>)GCHandle.FromIntPtr(data).Target!).Add(hwnd);
        return 1;
    }

    private const uint CB_GETCOUNT = 0x0146;
    private const uint CB_GETLBTEXT = 0x0148;
    private const uint CB_GETLBTEXTLEN = 0x0149;

    /// <summary>The items of the combo box <paramref name="hwnd"/>, as it lists them.</summary>
    public static List<string> ComboItems(nint hwnd)
    {
        var items = new List<string>();
        var count = (int)Interop.Windows.User32.SendMessageW(hwnd, CB_GETCOUNT, 0, 0);
        for (var i = 0; i < count; i++)
        {
            var length = (int)Interop.Windows.User32.SendMessageW(hwnd, CB_GETLBTEXTLEN, (nuint)i, 0);
            if (length < 0) continue;
            var buffer = new char[length + 1];
            fixed (char* chars = buffer)
            {
                var got = (int)Interop.Windows.User32.SendMessageW(hwnd, CB_GETLBTEXT, (nuint)i, (nint)chars);
                items.Add(new string(chars, 0, Math.Max(0, got)));
            }
        }
        return items;
    }

    /// <summary>Sets a window's text, across threads (<c>WM_SETTEXT</c>), as typing it all would.</summary>
    public static void SetText(nint hwnd, string text)
    {
        const uint WM_SETTEXT = 0x000C;
        fixed (char* chars = text) _ = Interop.Windows.User32.SendMessageW(hwnd, WM_SETTEXT, 0, (nint)chars);
    }

    /// <summary>A window's text however long, asked across threads (<c>WM_GETTEXT</c>).</summary>
    public static string TextOf(nint hwnd)
    {
        const uint WM_GETTEXT = 0x000D, WM_GETTEXTLENGTH = 0x000E;
        var length = (int)Interop.Windows.User32.SendMessageW(hwnd, WM_GETTEXTLENGTH, 0, 0);
        var buffer = new char[length + 1];
        fixed (char* chars = buffer)
        {
            var got = (int)Interop.Windows.User32.SendMessageW(hwnd, WM_GETTEXT, (nuint)buffer.Length, (nint)chars);
            return new string(chars, 0, Math.Max(0, got));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct STARTUPINFOW
    {
        public uint cb;
        public char* lpReserved;
        public char* lpDesktop;
        public char* lpTitle;
        public uint dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
        public uint dwFlags;
        public ushort wShowWindow;
        public ushort cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    /// <summary>The <see cref="STARTUPINFOW.dwFlags"/> bit saying <see cref="STARTUPINFOW.wShowWindow"/> is given.</summary>
    public const uint STARTF_USESHOWWINDOW = 0x1;

    [LibraryImport("kernel32.dll")]
    public static partial void GetStartupInfoW(STARTUPINFOW* info);

    [LibraryImport("user32.dll")]
    public static partial nint GetProcessWindowStation();

    [LibraryImport("user32.dll")]
    public static partial int GetUserObjectInformationW(nint handle, int index, void* info, uint length, uint* needed);

    /// <summary>Whether this process's window station is one a user sees (WSF_VISIBLE), as a desktop session's is.</summary>
    public static bool IsWindowStationVisible()
    {
        var flags = stackalloc uint[3];
        uint needed;
        return GetUserObjectInformationW(GetProcessWindowStation(), 1, flags, 12, &needed) == 0 || (flags[2] & 1) != 0;
    }

    /// <summary>
    /// How this process was started and where its windows go, for a run whose window can't be seen: the show command
    /// its launcher gave, its desktop, and whether its window station is one a user sees.
    /// </summary>
    public static string DescribeProcess()
    {
        var startup = new STARTUPINFOW { cb = (uint)sizeof(STARTUPINFOW) };
        GetStartupInfoW(&startup);
        var show = (startup.dwFlags & STARTF_USESHOWWINDOW) != 0 ? $"show command {startup.wShowWindow} from its launcher" : "no show command from its launcher";
        var desktop = startup.lpDesktop is null ? "(none)" : new string(startup.lpDesktop);
        // UOI_FLAGS: USEROBJECTFLAGS { fInherit, fReserved, dwFlags }, WSF_VISIBLE = 1.
        var flags = stackalloc uint[3];
        uint needed;
        var visible = GetUserObjectInformationW(GetProcessWindowStation(), 1, flags, 12, &needed) != 0 ? ((flags[2] & 1) != 0 ? "a visible window station" : "a window station no one sees") : "a window station it can't ask";
        return $"{show}, desktop '{desktop}', {visible}";
    }

    /// <summary>The calling thread's 256 key states, as <c>GetKeyState</c> reads them.</summary>
    [LibraryImport("user32.dll")]
    public static partial int GetKeyboardState(byte* lpKeyState);

    [LibraryImport("user32.dll")]
    public static partial int SetKeyboardState(byte* lpKeyState);
    /// <summary>Replaces a window's procedure (<c>GWLP_WNDPROC</c>, -4), giving the one it had.</summary>
    [LibraryImport("user32.dll")]
    public static partial nint SetWindowLongPtrW(nint hWnd, int index, nint value);

    [LibraryImport("user32.dll")]
    public static partial nint CallWindowProcW(nint previous, nint hWnd, uint message, nuint wParam, nint lParam);

    /// <summary>Ends the menu loop the thread is in.</summary>
    [LibraryImport("user32.dll")]
    public static partial int EndMenu();
}
