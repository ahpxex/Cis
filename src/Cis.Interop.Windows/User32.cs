using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The user32 functions the Windows backend needs: window classes and windows, the message loop, timers, DPI, the
/// mouse and keyboard, the cursor, monitors and painting.
/// </summary>
/// <remarks>
/// Every signature is blittable (BOOL is <c>int</c>, strings are <c>char*</c>), so calls go straight to the system with
/// no marshalling stub. Functions that set the last error say so (<c>SetLastError = true</c>): read it with
/// <see cref="Marshal.GetLastPInvokeError"/>.
/// </remarks>
internal static unsafe partial class User32
{
    // ---- messages ----------------------------------------------------------------------------------------

    public const uint WM_NULL = 0x0000;
    public const uint WM_CREATE = 0x0001;
    public const uint WM_DESTROY = 0x0002;
    public const uint WM_MOVE = 0x0003;
    public const uint WM_SIZE = 0x0005;
    public const uint WM_ACTIVATE = 0x0006;
    public const uint WM_SETFOCUS = 0x0007;
    public const uint WM_KILLFOCUS = 0x0008;
    public const uint WM_ENABLE = 0x000A;
    public const uint WM_SETTEXT = 0x000C;
    public const uint WM_PAINT = 0x000F;
    public const uint WM_CLOSE = 0x0010;
    public const uint WM_QUIT = 0x0012;
    public const uint WM_ERASEBKGND = 0x0014;
    public const uint WM_SHOWWINDOW = 0x0018;
    public const uint WM_SETTINGCHANGE = 0x001A;
    public const uint WM_ACTIVATEAPP = 0x001C;

    /// <summary>
    /// The session is to end (logging off, restarting, shutting down) or, with <see cref="ENDSESSION_CLOSEAPP"/>, an
    /// installer's Restart Manager closes the app: a top-level window answers whether it may (<c>WM_QUERYENDSESSION</c>).
    /// </summary>
    public const uint WM_QUERYENDSESSION = 0x0011;

    /// <summary>
    /// Whether the session ends after all (wParam nonzero) once every app was asked: the process may be ended as soon as
    /// the window returns (<c>WM_ENDSESSION</c>).
    /// </summary>
    public const uint WM_ENDSESSION = 0x0016;

    /// <summary>The app is closed for an installer, the session going on (<c>ENDSESSION_CLOSEAPP</c>, in lParam).</summary>
    public const nint ENDSESSION_CLOSEAPP = 0x00000001;

    /// <summary>The session ends whatever the app answers (<c>ENDSESSION_CRITICAL</c>, in lParam).</summary>
    public const nint ENDSESSION_CRITICAL = 0x40000000;

    /// <summary>The window's frame is drawn active (wParam 1) or inactive, as it is activated or deactivated (<c>WM_NCACTIVATE</c>).</summary>
    public const uint WM_NCACTIVATE = 0x0086;

    /// <summary>A press on an inactive window: its answer (<c>MA_</c>) says whether the press activates it (<c>WM_MOUSEACTIVATE</c>).</summary>
    public const uint WM_MOUSEACTIVATE = 0x0021;
    /// <summary>WM_MOUSEACTIVATE's answer: the press goes to the window, which isn't activated.</summary>
    public const int MA_NOACTIVATE = 3;

    /// <summary>The computer is going to sleep or woke, its power changed, or a power setting registered for changed (<c>WM_POWERBROADCAST</c>).</summary>
    public const uint WM_POWERBROADCAST = 0x0218;

    /// <summary>A device changed (<c>WM_DEVICECHANGE</c>), broadcast to top-level windows.</summary>
    public const uint WM_DEVICECHANGE = 0x0219;

    /// <summary>A device was added to or removed from the system (<see cref="WM_DEVICECHANGE"/>'s <c>wParam</c>).</summary>
    public const nuint DBT_DEVNODES_CHANGED = 0x0007;

    /// <summary>The session was locked, unlocked, disconnected or connected (<c>WM_WTSSESSION_CHANGE</c>), to a window registered for it.</summary>
    public const uint WM_WTSSESSION_CHANGE = 0x02B1;
    public const uint WM_SETCURSOR = 0x0020;
    public const uint WM_GETOBJECT = 0x003D;
    public const uint WM_GETMINMAXINFO = 0x0024;
    public const uint WM_WINDOWPOSCHANGED = 0x0047;
    public const uint WM_NCCREATE = 0x0081;
    public const uint WM_NCDESTROY = 0x0082;
    public const uint WM_NCCALCSIZE = 0x0083;
    public const uint WM_NCHITTEST = 0x0084;
    public const uint WM_NCMOUSEMOVE = 0x00A0;
    public const uint WM_NCLBUTTONDOWN = 0x00A1;
    public const uint WM_NCLBUTTONUP = 0x00A2;
    public const uint WM_NCLBUTTONDBLCLK = 0x00A3;
    public const uint WM_NCMOUSELEAVE = 0x02A2;
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public const uint WM_CHAR = 0x0102;
    public const uint WM_DEADCHAR = 0x0103;
    public const uint WM_SYSKEYDOWN = 0x0104;
    public const uint WM_SYSKEYUP = 0x0105;
    public const uint WM_SYSCHAR = 0x0106;
    public const uint WM_SYSDEADCHAR = 0x0107;
    public const uint WM_TIMER = 0x0113;
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_COMMAND = 0x0111;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint WM_LBUTTONDBLCLK = 0x0203;
    public const uint WM_RBUTTONDOWN = 0x0204;
    public const uint WM_RBUTTONUP = 0x0205;
    public const uint WM_RBUTTONDBLCLK = 0x0206;
    public const uint WM_MBUTTONDOWN = 0x0207;
    public const uint WM_MBUTTONUP = 0x0208;
    public const uint WM_MBUTTONDBLCLK = 0x0209;
    public const uint WM_MOUSEWHEEL = 0x020A;
    public const uint WM_XBUTTONDOWN = 0x020B;
    public const uint WM_XBUTTONUP = 0x020C;
    public const uint WM_XBUTTONDBLCLK = 0x020D;
    public const uint WM_MOUSEHWHEEL = 0x020E;
    public const uint WM_CAPTURECHANGED = 0x0215;
    public const uint WM_ENTERSIZEMOVE = 0x0231;
    public const uint WM_EXITSIZEMOVE = 0x0232;
    public const uint WM_ENTERMENULOOP = 0x0211;
    public const uint WM_EXITMENULOOP = 0x0212;
    public const uint WM_MOUSELEAVE = 0x02A3;
    public const uint WM_DPICHANGED = 0x02E0;
    public const uint WM_DISPLAYCHANGE = 0x007E;
    public const uint WM_THEMECHANGED = 0x031A;
    public const uint WM_DWMCOMPOSITIONCHANGED = 0x031E;
    public const uint WM_APP = 0x8000;

    // WM_SIZE's wParam
    public const nuint SIZE_RESTORED = 0;
    public const nuint SIZE_MINIMIZED = 1;
    public const nuint SIZE_MAXIMIZED = 2;

    // WM_ACTIVATE's wParam (low word)
    public const int WA_INACTIVE = 0;

    // WM_NCHITTEST's answers
    public const int HTCLIENT = 1;
    public const int HTCAPTION = 2;
    public const int HTMINBUTTON = 8;
    public const int HTMAXBUTTON = 9;
    public const int HTTOP = 12;
    public const int HTTOPLEFT = 13;
    public const int HTTOPRIGHT = 14;
    public const int HTCLOSE = 20;

    /// <summary>
    /// <c>WM_NCCALCSIZE</c>'s parameters when its wParam is true: the window's proposed new rectangle first, which the
    /// window replaces with its client area's, then the old window and client rectangles.
    /// </summary>
    public struct NCCALCSIZE_PARAMS
    {
        public RECT rgrc0;
        public RECT rgrc1;
        public RECT rgrc2;
        public nint lppos;
    }

    // ---- window classes and windows ---------------------------------------------------------------------

    public const uint CS_VREDRAW = 0x0001;
    public const uint CS_HREDRAW = 0x0002;
    public const uint CS_DBLCLKS = 0x0008;

    public const uint WS_OVERLAPPED = 0x00000000;
    public const uint WS_POPUP = 0x80000000;
    public const uint WS_CHILD = 0x40000000;
    public const uint WS_MINIMIZE = 0x20000000;
    public const uint WS_VISIBLE = 0x10000000;
    public const uint WS_DISABLED = 0x08000000;
    public const uint WS_CLIPCHILDREN = 0x02000000;
    public const uint WS_MAXIMIZE = 0x01000000;
    public const uint WS_CAPTION = 0x00C00000;
    public const uint WS_SYSMENU = 0x00080000;
    public const uint WS_THICKFRAME = 0x00040000;
    public const uint WS_MINIMIZEBOX = 0x00020000;
    public const uint WS_MAXIMIZEBOX = 0x00010000;
    public const uint WS_OVERLAPPEDWINDOW = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;

    public const uint WS_EX_TOPMOST = 0x00000008;
    /// <summary>With <see cref="WS_EX_LAYERED"/>, the window isn't hit: the pointer goes to what is under it.</summary>
    public const uint WS_EX_TRANSPARENT = 0x00000020;
    public const uint WS_EX_TOOLWINDOW = 0x00000080;
    public const uint WS_EX_APPWINDOW = 0x00040000;
    public const uint WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    public const uint WS_EX_LAYERED = 0x00080000;
    /// <summary>The window isn't activated by a press, nor shown on the taskbar unless <see cref="WS_EX_APPWINDOW"/> says so.</summary>
    public const uint WS_EX_NOACTIVATE = 0x08000000;

    public const int CW_USEDEFAULT = unchecked((int)0x80000000);

    /// <summary>The parent that makes a message-only window: one with no face, which only receives messages.</summary>
    public static readonly nint HWND_MESSAGE = -3;
    public static readonly nint HWND_TOP = 0;
    public static readonly nint HWND_TOPMOST = -1;
    public static readonly nint HWND_NOTOPMOST = -2;

    public const int GWLP_USERDATA = -21;
    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;

    public const int SW_HIDE = 0;
    public const int SW_SHOWNORMAL = 1;
    public const int SW_SHOWMINIMIZED = 2;
    public const int SW_SHOWMAXIMIZED = 3;
    public const int SW_SHOWNOACTIVATE = 4;
    public const int SW_SHOW = 5;
    public const int SW_MINIMIZE = 6;
    public const int SW_SHOWMINNOACTIVE = 7;
    public const int SW_SHOWNA = 8;
    public const int SW_RESTORE = 9;

    // What a WM_SHOWWINDOW says of the window's owner: restored, after it was minimized.
    public const int SW_PARENTOPENING = 3;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOOWNERZORDER = 0x0200;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;

        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public delegate* unmanaged<nint, uint, nuint, nint, nint> lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public char* lpszMenuName;
        public char* lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CREATESTRUCTW
    {
        public nint lpCreateParams;
        public nint hInstance;
        public nint hMenu;
        public nint hwndParent;
        public int cy;
        public int cx;
        public int y;
        public int x;
        public int style;
        public char* lpszName;
        public char* lpszClass;
        public uint dwExStyle;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    public const uint WPF_RESTORETOMAXIMIZED = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public uint length;
        public uint flags;
        public uint showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial ushort RegisterClassExW(WNDCLASSEXW* windowClass);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int UnregisterClassW(char* className, nint instance);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint CreateWindowExW(uint exStyle, char* className, char* windowName, uint style, int x, int y,
        int width, int height, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int DestroyWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial nint DefWindowProcW(nint hwnd, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint SetWindowLongPtrW(nint hwnd, int index, nint value);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint GetWindowLongPtrW(nint hwnd, int index);

    /// <summary>SetLayeredWindowAttributes: the whole of a layered window drawn at <c>alpha</c> (0 to 255).</summary>
    public const uint LWA_ALPHA = 0x2;

    /// <summary>Gives a layered window its opacity, so it is drawn as an ordinary window is (one not drawn with UpdateLayeredWindow).</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int SetWindowTextW(nint hwnd, char* text);

    [LibraryImport("user32.dll")]
    public static partial int ShowWindow(nint hwnd, int command);

    [LibraryImport("user32.dll")]
    public static partial int IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial int IsIconic(nint hwnd);

    /// <summary>How many characters <paramref name="hwnd"/>'s title has; 0 for none (or another process's that doesn't answer).</summary>
    [LibraryImport("user32.dll")]
    public static partial int GetWindowTextLengthW(nint hwnd);

    /// <summary>Writes <paramref name="hwnd"/>'s title, cut to <paramref name="capacity"/> characters with its terminator; returns how many were written.</summary>
    [LibraryImport("user32.dll")]
    public static partial int GetWindowTextW(nint hwnd, char* text, int capacity);

    /// <summary>Writes the name of <paramref name="hwnd"/>'s class; returns how many characters were written.</summary>
    [LibraryImport("user32.dll")]
    public static partial int GetClassNameW(nint hwnd, char* name, int capacity);

    /// <summary>The shell's desktop window: the desktop's own, behind every other.</summary>
    [LibraryImport("user32.dll")]
    public static partial nint GetShellWindow();

    [LibraryImport("user32.dll")]
    public static partial int IsZoomed(nint hwnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetWindowRect(nint hwnd, RECT* rect);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetClientRect(nint hwnd, RECT* rect);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int ClientToScreen(nint hwnd, POINT* point);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int ScreenToClient(nint hwnd, POINT* point);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetWindowPlacement(nint hwnd, WINDOWPLACEMENT* placement);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int SetWindowPlacement(nint hwnd, WINDOWPLACEMENT* placement);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int AdjustWindowRectExForDpi(RECT* rect, uint style, int menu, uint exStyle, uint dpi);

    [LibraryImport("user32.dll")]
    public static partial int SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    public static partial nint GetActiveWindow();

    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_KEYUP = 0x0002;

    /// <summary>A key as <see cref="SendInput"/> takes it (<c>INPUT</c> with its <c>KEYBDINPUT</c>), as large as the union's largest member makes it.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    public struct KEY_INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public ushort wVk;
        [FieldOffset(10)] public ushort wScan;
        [FieldOffset(12)] public uint dwFlags;
        [FieldOffset(16)] public uint time;
        [FieldOffset(24)] public nuint dwExtraInfo;
    }

    /// <summary>Puts keys in the system's input stream, as the keyboard would; how many it took (none where another process blocks input, or has more rights).</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint SendInput(uint count, KEY_INPUT* inputs, int size);

    /// <summary>Whether a key is down now, whatever the messages read so far say: the high bit.</summary>
    [LibraryImport("user32.dll")]
    public static partial short GetAsyncKeyState(int virtualKey);

    [LibraryImport("user32.dll")]
    public static partial nint SetFocus(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial nint GetFocus();

    [LibraryImport("user32.dll")]
    public static partial int IsWindow(nint hwnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint SetParent(nint hwnd, nint parent);

    [LibraryImport("user32.dll")]
    public static partial int IsChild(nint parent, nint hwnd);

    /// <summary>Keeps a window's drawing and hit testing to a region (which it owns from then on); 0 for all of it.</summary>
    [LibraryImport("user32.dll")]
    public static partial int SetWindowRgn(nint hwnd, nint region, int redraw);

    // ---- events of windows (WinEvents) -------------------------------------------------------------------

    /// <summary>The DWM cloaked a window: it is shown, but none of it is drawn (another virtual desktop, an app's own cloaking).</summary>
    public const uint EVENT_OBJECT_CLOAKED = 0x8017;

    public const uint EVENT_OBJECT_UNCLOAKED = 0x8018;

    public const int OBJID_WINDOW = 0;

    /// <summary>The hook's callback is called on the hooking thread, from its message loop, not in the process the event is of.</summary>
    public const uint WINEVENT_OUTOFCONTEXT = 0;

    /// <summary>
    /// Calls <paramref name="callback"/> with the events from <paramref name="eventMin"/> to <paramref name="eventMax"/>
    /// of the process and thread given (0 for any); with <see cref="WINEVENT_OUTOFCONTEXT"/>, on this thread as its
    /// message loop runs. The callback's arguments: the hook, the event, the window, the object, the child, the thread
    /// and the time.
    /// </summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint SetWinEventHook(uint eventMin, uint eventMax, nint module,
        delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> callback, uint processId, uint threadId, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int UnhookWinEvent(nint hook);

    /// <summary>Calls <paramref name="callback"/> with each top-level window, front to back, until it returns 0.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint data);

    /// <summary>The thread that made <paramref name="hwnd"/>, and its process in <paramref name="processId"/>.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint GetWindowThreadProcessId(nint hwnd, uint* processId);

    public const uint GW_OWNER = 4;
    public const uint GW_HWNDNEXT = 2;
    public const uint GW_CHILD = 5;

    /// <summary>The first message number of a window class's own messages.</summary>
    public const uint WM_USER = 0x0400;

    /// <summary>Lets <paramref name="hwnd"/> take the mouse and keyboard, or not (a window under a modal dialog doesn't); nonzero if it was disabled.</summary>
    [LibraryImport("user32.dll")]
    public static partial int EnableWindow(nint hwnd, int enable);

    [LibraryImport("user32.dll")]
    public static partial int IsWindowEnabled(nint hwnd);

    /// <summary>Calls <paramref name="callback"/> with each top-level window of thread <paramref name="threadId"/>, until it answers 0.</summary>
    [LibraryImport("user32.dll")]
    public static partial int EnumThreadWindows(uint threadId, delegate* unmanaged<nint, nint, int> callback, nint data);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint GetWindow(nint hwnd, uint command);

    /// <summary>A dialog's controls were made and it is about to show (<c>WM_INITDIALOG</c>).</summary>
    public const uint WM_INITDIALOG = 0x0110;

    /// <summary>Lets process <paramref name="processId"/> bring a window of its own to the front, as the foreground process may.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int AllowSetForegroundWindow(uint processId);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int InvalidateRect(nint hwnd, RECT* rect, int erase);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int ValidateRect(nint hwnd, RECT* rect);

    // ---- the message loop --------------------------------------------------------------------------------

    public const uint PM_NOREMOVE = 0x0000;
    public const uint PM_REMOVE = 0x0001;

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetMessageW(MSG* message, nint hwnd, uint filterMin, uint filterMax);

    [LibraryImport("user32.dll")]
    public static partial int PeekMessageW(MSG* message, nint hwnd, uint filterMin, uint filterMax, uint remove);

    /// <summary>For <see cref="MsgWaitForMultipleObjectsEx"/>: a message another thread sent (<c>SendMessage</c>) is waiting.</summary>
    public const uint QS_SENDMESSAGE = 0x0040;

    /// <summary>For <see cref="PeekMessageW"/>: handles only the messages other threads sent, nothing posted.</summary>
    public const uint PM_QS_SENDMESSAGE = QS_SENDMESSAGE << 16;

    /// <summary>For <see cref="MsgWaitForMultipleObjectsEx"/>: wakes for messages already in the queue too, not only new ones.</summary>
    public const uint MWMO_INPUTAVAILABLE = 0x0004;

    /// <summary>
    /// Waits for one of <paramref name="handles"/> to be signaled or for the messages <paramref name="wakeMask"/> names:
    /// <c>WAIT_OBJECT_0</c> plus the handle's index, <c>WAIT_OBJECT_0</c> plus <paramref name="count"/> for a message,
    /// <c>0xFFFFFFFF</c> on failure.
    /// </summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint MsgWaitForMultipleObjectsEx(uint count, nint* handles, uint milliseconds, uint wakeMask, uint flags);

    [LibraryImport("user32.dll")]
    public static partial int TranslateMessage(MSG* message);

    [LibraryImport("user32.dll")]
    public static partial nint DispatchMessageW(MSG* message);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int PostMessageW(nint hwnd, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    public static partial nint SendMessageW(nint hwnd, uint message, nuint wParam, nint lParam);

    // SendMessageTimeoutW's flags.
    public const uint SMTO_ABORTIFHUNG = 0x0002;

    /// <summary>
    /// Sends a message to a window of another thread and waits for its answer up to <paramref name="timeout"/>
    /// milliseconds (not at all while that thread seems hung); 0 when it timed out or the window is gone.
    /// </summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint SendMessageTimeoutW(nint hwnd, uint message, nuint wParam, nint lParam, uint flags, uint timeout, nuint* result);

    [LibraryImport("user32.dll")]
    public static partial void PostQuitMessage(int exitCode);

    /// <summary>The time a message was posted, in milliseconds of <c>GetTickCount</c> (a 32-bit count that wraps).</summary>
    [LibraryImport("user32.dll")]
    public static partial int GetMessageTime();

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nuint SetTimer(nint hwnd, nuint id, uint milliseconds, nint timerProc);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int KillTimer(nint hwnd, nuint id);

    // ---- DPI ---------------------------------------------------------------------------------------------

    /// <summary>DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2.</summary>
    public static readonly nint DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4;

    /// <summary>The DPI at which one logical unit is one pixel.</summary>
    public const uint USER_DEFAULT_SCREEN_DPI = 96;

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int SetProcessDpiAwarenessContext(nint value);

    [LibraryImport("user32.dll")]
    public static partial nint GetThreadDpiAwarenessContext();

    [LibraryImport("user32.dll")]
    public static partial nint GetWindowDpiAwarenessContext(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial int AreDpiAwarenessContextsEqual(nint a, nint b);

    [LibraryImport("user32.dll")]
    public static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial uint GetDpiForSystem();

    [LibraryImport("user32.dll")]
    public static partial int GetSystemMetricsForDpi(int index, uint dpi);

    // ---- a window's icon ---------------------------------------------------------------------------------

    /// <summary>Sets a window's icon (<c>WM_SETICON</c>): <c>wParam</c> which, <c>lParam</c> the icon (0: none, the class's).</summary>
    public const uint WM_SETICON = 0x0080;

    /// <summary>Asks a window's icon (<c>WM_GETICON</c>): <c>wParam</c> which; answers the icon set, 0 if none.</summary>
    public const uint WM_GETICON = 0x007F;

    /// <summary>The small icon: the title bar's, and the taskbar's where it is small.</summary>
    public const nuint ICON_SMALL = 0;

    /// <summary>The large icon: Alt+Tab's, and the taskbar's.</summary>
    public const nuint ICON_BIG = 1;

    /// <summary>The width of a large icon (<c>SM_CXICON</c>).</summary>
    public const int SM_CXICON = 11;

    /// <summary>The image of an icon group (<c>GRPICONDIR</c>) that best fits <paramref name="width"/> × <paramref name="height"/>: its resource id, 0 if none.</summary>
    [LibraryImport("user32.dll")]
    public static partial int LookupIconIdFromDirectoryEx(byte* directory, int icon, int width, int height, uint flags);

    /// <summary>
    /// An icon from an icon image's resource bytes (<paramref name="version"/> <c>0x00030000</c>), scaled to
    /// <paramref name="width"/> × <paramref name="height"/>; 0 on failure. Destroyed with <c>DestroyIcon</c>.
    /// </summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint CreateIconFromResourceEx(byte* bits, uint size, int icon, uint version, int width, int height, uint flags);

    // ---- mouse -------------------------------------------------------------------------------------------

    public const int SM_CYCAPTION = 4;

    /// <summary>The width of a small icon (<c>SM_CXSMICON</c>): the taskbar's overlay icon.</summary>
    public const int SM_CXSMICON = 49;
    public const int SM_CYSIZEFRAME = 33;
    public const int SM_CXPADDEDBORDER = 92;

    public const int SM_CXDOUBLECLK = 36;
    public const int SM_CYDOUBLECLK = 37;
    public const int SM_SWAPBUTTON = 23;

    public const uint TME_LEAVE = 0x00000002;
    public const uint TME_NONCLIENT = 0x00000010;
    public const uint TME_CANCEL = 0x80000000;

    // The low word of a mouse message's wParam: the buttons and modifiers down.
    public const uint MK_LBUTTON = 0x0001;
    public const uint MK_RBUTTON = 0x0002;
    public const uint MK_SHIFT = 0x0004;
    public const uint MK_CONTROL = 0x0008;
    public const uint MK_MBUTTON = 0x0010;
    public const uint MK_XBUTTON1 = 0x0020;
    public const uint MK_XBUTTON2 = 0x0040;

    public const int XBUTTON1 = 0x0001;
    public const int XBUTTON2 = 0x0002;

    /// <summary>One notch of a mouse wheel in <c>WM_MOUSEWHEEL</c>'s delta.</summary>
    public const int WHEEL_DELTA = 120;

    [StructLayout(LayoutKind.Sequential)]
    public struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public nint hwndTrack;
        public uint dwHoverTime;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int TrackMouseEvent(TRACKMOUSEEVENT* track);

    [LibraryImport("user32.dll")]
    public static partial nint SetCapture(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial int ReleaseCapture();

    [LibraryImport("user32.dll")]
    public static partial nint GetCapture();

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetCursorPos(POINT* point);

    /// <summary>The window at a point of the screen.</summary>
    [LibraryImport("user32.dll")]
    public static partial nint WindowFromPoint(POINT point);

    [LibraryImport("user32.dll")]
    public static partial uint GetDoubleClickTime();

    // ---- cursors -----------------------------------------------------------------------------------------

    public const int IDC_ARROW = 32512;
    public const int IDC_IBEAM = 32513;
    public const int IDC_WAIT = 32514;
    public const int IDC_CROSS = 32515;
    public const int IDC_SIZENWSE = 32642;
    public const int IDC_SIZENESW = 32643;
    public const int IDC_SIZEWE = 32644;
    public const int IDC_SIZENS = 32645;
    public const int IDC_SIZEALL = 32646;
    public const int IDC_NO = 32648;
    public const int IDC_HAND = 32649;
    public const int IDC_APPSTARTING = 32650;
    public const int IDC_HELP = 32651;

    /// <summary>One of the system's cursors, by its <c>IDC_</c> number; shared, never destroyed.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint LoadCursorW(nint instance, nint name);

    [LibraryImport("user32.dll")]
    public static partial nint SetCursor(nint cursor);

    // ---- keyboard ----------------------------------------------------------------------------------------

    public const int VK_BACK = 0x08;
    public const int VK_TAB = 0x09;
    public const int VK_RETURN = 0x0D;
    public const int VK_SHIFT = 0x10;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12;
    public const int VK_CAPITAL = 0x14;
    public const int VK_ESCAPE = 0x1B;
    public const int VK_SPACE = 0x20;
    public const int VK_PROCESSKEY = 0xE5;
    public const int VK_PACKET = 0xE7;
    public const int VK_LWIN = 0x5B;
    public const int VK_OEM_PERIOD = 0xBE;
    public const int VK_RWIN = 0x5C;
    public const int VK_NUMPAD0 = 0x60;
    public const int VK_DECIMAL = 0x6E;
    public const int VK_LSHIFT = 0xA0;
    public const int VK_LCONTROL = 0xA2;
    public const int VK_LMENU = 0xA4;

    /// <summary><c>ToUnicodeEx</c>'s flag that leaves the keyboard's state (a pending dead key) as it is: Windows 10 1607 on.</summary>
    public const uint TOUNICODE_NO_STATE_CHANGE = 0x4;

    public const uint MAPVK_VK_TO_CHAR = 2;
    public const uint MAPVK_VSC_TO_VK_EX = 3;
    public const uint MAPVK_VK_TO_VSC_EX = 4;

    [LibraryImport("user32.dll")]
    public static partial short GetKeyState(int virtualKey);

    [LibraryImport("user32.dll")]
    public static partial nint GetKeyboardLayout(uint threadId);

    [LibraryImport("user32.dll")]
    public static partial uint MapVirtualKeyExW(uint code, uint mapType, nint layout);

    [LibraryImport("user32.dll")]
    public static partial int ToUnicodeEx(uint virtualKey, uint scanCode, byte* keyState, char* buffer, int bufferLength,
        uint flags, nint layout);

    // ---- monitors ----------------------------------------------------------------------------------------

    public const uint MONITOR_DEFAULTTONULL = 0;
    public const uint MONITOR_DEFAULTTOPRIMARY = 1;
    public const uint MONITOR_DEFAULTTONEAREST = 2;

    public const uint MONITORINFOF_PRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        public fixed char szDevice[32];
    }

    [LibraryImport("user32.dll")]
    public static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("user32.dll")]
    public static partial nint MonitorFromPoint(POINT point, uint flags);

    [LibraryImport("user32.dll")]
    public static partial nint MonitorFromRect(RECT* rect, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetMonitorInfoW(nint monitor, MONITORINFOEXW* info);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int EnumDisplayMonitors(nint hdc, RECT* clip, delegate* unmanaged<nint, nint, RECT*, nint, int> callback, nint data);

    public const uint ENUM_CURRENT_SETTINGS = unchecked((uint)-1);

    /// <summary>The display settings of a device (<c>DEVMODEW</c>), of which the backend reads only the refresh rate.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct DEVMODEW
    {
        public fixed char dmDeviceName[32];
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        // The union of the printer fields and the display's position, orientation and fixed output.
        public fixed byte dmUnion[16];
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        public fixed char dmFormName[32];
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [LibraryImport("user32.dll")]
    public static partial int EnumDisplaySettingsW(char* deviceName, uint mode, DEVMODEW* devMode);

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAY_DEVICEW
    {
        public uint cb;
        public fixed char DeviceName[32];
        public fixed char DeviceString[128];
        public uint StateFlags;
        public fixed char DeviceID[128];
        public fixed char DeviceKey[128];
    }

    [LibraryImport("user32.dll")]
    public static partial int EnumDisplayDevicesW(char* device, uint index, DISPLAY_DEVICEW* displayDevice, uint flags);

    // ---- painting ----------------------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    public struct PAINTSTRUCT
    {
        public nint hdc;
        public int fErase;
        public RECT rcPaint;
        public int fRestore;
        public int fIncUpdate;
        public fixed byte rgbReserved[32];
    }

    [LibraryImport("user32.dll")]
    public static partial nint BeginPaint(nint hwnd, PAINTSTRUCT* paint);

    [LibraryImport("user32.dll")]
    public static partial int EndPaint(nint hwnd, PAINTSTRUCT* paint);

    [LibraryImport("user32.dll")]
    public static partial nint GetDC(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial int ReleaseDC(nint hwnd, nint hdc);

    // ---- the clipboard -----------------------------------------------------------------------------------

    public const uint CF_UNICODETEXT = 13;

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int OpenClipboard(nint owner);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int CloseClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int EmptyClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint GetClipboardData(uint format);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint SetClipboardData(uint format, nint data);

    [LibraryImport("user32.dll")]
    public static partial int IsClipboardFormatAvailable(uint format);

    /// <summary>The clipboard format registered under <paramref name="name"/> (0xC000 to 0xFFFF), the same in every app of the session; 0 on failure.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint RegisterClipboardFormatW(char* name);

    /// <summary>Writes the name a registered format has into <paramref name="name"/>; its length, 0 for a predefined format.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetClipboardFormatNameW(uint format, char* name, int capacity);

    // ---- system ------------------------------------------------------------------------------------------

    public const uint MB_OK = 0x00000000;

    [LibraryImport("user32.dll")]
    public static partial int MessageBeep(uint type);

    public const uint SPI_GETWHEELSCROLLLINES = 0x0068;
    public const uint SPI_GETWHEELSCROLLCHARS = 0x006C;
    public const uint SPI_GETCLIENTAREAANIMATION = 0x1042;

    /// <summary>
    /// The user turned Animation effects on or off: the action a <see cref="WM_SETTINGCHANGE"/> broadcast then carries
    /// as its <c>wParam</c> (seen when the Settings app switches it).
    /// </summary>
    public const uint SPI_SETCLIENTAREAANIMATION = 0x1043;

    /// <summary>The fonts of the window frame and of message boxes: <see cref="NONCLIENTMETRICSW"/>, its size given in <c>cbSize</c> and the parameter.</summary>
    public const uint SPI_GETNONCLIENTMETRICS = 0x0029;

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int SystemParametersInfoW(uint action, uint param, void* value, uint winIni);

    /// <summary>A GDI font: its size, weight, style and face name (LOGFONTW).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct LOGFONTW
    {
        public int lfHeight;
        public int lfWidth;
        public int lfEscapement;
        public int lfOrientation;
        public int lfWeight;
        public byte lfItalic;
        public byte lfUnderline;
        public byte lfStrikeOut;
        public byte lfCharSet;
        public byte lfOutPrecision;
        public byte lfClipPrecision;
        public byte lfQuality;
        public byte lfPitchAndFamily;
        public fixed char lfFaceName[32];
    }

    /// <summary>The sizes and fonts of the non-client area (NONCLIENTMETRICSW, with the padded border Vista added).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NONCLIENTMETRICSW
    {
        public uint cbSize;
        public int iBorderWidth;
        public int iScrollWidth;
        public int iScrollHeight;
        public int iCaptionWidth;
        public int iCaptionHeight;
        public LOGFONTW lfCaptionFont;
        public int iSmCaptionWidth;
        public int iSmCaptionHeight;
        public LOGFONTW lfSmCaptionFont;
        public int iMenuWidth;
        public int iMenuHeight;
        public LOGFONTW lfMenuFont;
        public LOGFONTW lfStatusFont;

        /// <summary>The font of message boxes, which is the system's interface font.</summary>
        public LOGFONTW lfMessageFont;
        public int iPaddedBorderWidth;
    }

    /// <summary>The low 16 bits of a message parameter, as a signed number (a coordinate).</summary>
    public static int SignedLow(nint value) => (short)(value & 0xFFFF);

    /// <summary>The high 16 bits of the low 32 of a message parameter, as a signed number (a coordinate, a wheel delta).</summary>
    public static int SignedHigh(nint value) => (short)((value >> 16) & 0xFFFF);

    // WM_POWERBROADCAST's events (wParam).
    public const uint PBT_APMSUSPEND = 0x0004;
    public const uint PBT_APMRESUMESUSPEND = 0x0007;
    public const uint PBT_APMPOWERSTATUSCHANGE = 0x000A;
    public const uint PBT_APMRESUMEAUTOMATIC = 0x0012;
    public const uint PBT_POWERSETTINGCHANGE = 0x8013;

    /// <summary>What a registered power setting is now (<c>POWERBROADCAST_SETTING</c>), its data following the length.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct POWERBROADCAST_SETTING
    {
        public Guid PowerSetting;
        public uint DataLength;
        public uint Data;
    }

    /// <summary>Whether the console's screens are on (<c>GUID_CONSOLE_DISPLAY_STATE</c>): 0 off, 1 on, 2 dimmed.</summary>
    public static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new(0x6FE69556, 0x704A, 0x47A0, 0x8F, 0x24, 0xC2, 0x8D, 0x93, 0x6F, 0xDA, 0x47);

    /// <summary>The battery's charge, in percent (<c>GUID_BATTERY_PERCENTAGE_REMAINING</c>).</summary>
    public static readonly Guid GUID_BATTERY_PERCENTAGE_REMAINING = new(0xA7AD8041, 0xB45A, 0x4CAE, 0x87, 0xA3, 0xEE, 0xCB, 0xB4, 0x68, 0xA9, 0xE1);

    /// <summary>Whether the battery saver (on Windows 11, the energy saver) is on, 0 or 1 (<c>GUID_POWER_SAVING_STATUS</c>).</summary>
    public static readonly Guid GUID_POWER_SAVING_STATUS = new(0xE00958C0, 0xC213, 0x4ACE, 0xAC, 0x77, 0xFE, 0xCC, 0xED, 0x2E, 0xEE, 0xA5);

    /// <summary>
    /// The energy saver since Windows 11 24H2, which a computer without a battery has too: 0 off, 1 standard, 2 high savings
    /// (<c>GUID_ENERGY_SAVER_STATUS</c>); earlier ones never tell it.
    /// </summary>
    public static readonly Guid GUID_ENERGY_SAVER_STATUS = new(0x550E8400, 0xE29B, 0x41D4, 0xA7, 0x16, 0x44, 0x66, 0x55, 0x44, 0x00, 0x00);

    [StructLayout(LayoutKind.Sequential)]
    public struct LASTINPUTINFO
    {
        public uint cbSize;

        /// <summary>When the last input came, in <c>GetTickCount</c>'s milliseconds.</summary>
        public uint dwTime;
    }

    /// <summary>When the session's last input came.</summary>
    [LibraryImport("user32.dll")]
    public static partial int GetLastInputInfo(LASTINPUTINFO* info);

    /// <summary>What powers the computer: 0 the mains, 1 the battery, 2 a UPS (<c>GUID_ACDC_POWER_SOURCE</c>).</summary>
    public static readonly Guid GUID_ACDC_POWER_SOURCE = new(0x5D3E9A59, 0xE9D5, 0x4B00, 0xA6, 0xBD, 0xFF, 0x34, 0xFF, 0x51, 0x65, 0x48);

    /// <summary>To a window: the notification is a <see cref="WM_POWERBROADCAST"/> (<c>DEVICE_NOTIFY_WINDOW_HANDLE</c>).</summary>
    public const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0;

    /// <summary>
    /// Has <paramref name="recipient"/> told of the power setting <paramref name="setting"/> as it changes (and once now,
    /// what it is), until <see cref="UnregisterPowerSettingNotification"/>; 0 if it couldn't.
    /// </summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint RegisterPowerSettingNotification(nint recipient, Guid* setting, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int UnregisterPowerSettingNotification(nint handle);

    /// <summary>A hot key was pressed (<c>WM_HOTKEY</c>): its id in wParam.</summary>
    public const uint WM_HOTKEY = 0x0312;

    // A hot key's modifiers (RegisterHotKey's fsModifiers).
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;

    /// <summary>Holding the keys down presses the hot key once, not again as the key repeats (<c>MOD_NOREPEAT</c>).</summary>
    public const uint MOD_NOREPEAT = 0x4000;

    /// <summary>Another hot key of the keys is registered already, by this process or another (<c>ERROR_HOTKEY_ALREADY_REGISTERED</c>).</summary>
    public const int ERROR_HOTKEY_ALREADY_REGISTERED = 1409;

    /// <summary>
    /// Has <paramref name="window"/> told of the key <paramref name="virtualKey"/> pressed with
    /// <paramref name="modifiers"/>, whichever app is in front, which then doesn't see it (<see cref="WM_HOTKEY"/> with
    /// <paramref name="id"/>); false with the last error set if it couldn't.
    /// </summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int RegisterHotKey(nint window, int id, uint modifiers, uint virtualKey);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int UnregisterHotKey(nint window, int id);

    // ---- the user's input settings -----------------------------------------------------------------------

    /// <summary>
    /// How long the caret shows, and then hides, as it blinks, in milliseconds (Keyboard in Control Panel, Cursor blink
    /// rate); <c>INFINITE</c> when it doesn't blink, 0 on failure.
    /// </summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint GetCaretBlinkTime();

    /// <summary>How far, in pixels either side of a press, the pointer moves before a drag begins, across (<c>SM_CXDRAG</c>).</summary>
    public const int SM_CXDRAG = 68;

    /// <summary>The same, down (<c>SM_CYDRAG</c>).</summary>
    public const int SM_CYDRAG = 69;

    /// <summary>How long, in milliseconds, the pointer rests for it to hover (<c>SPI_GETMOUSEHOVERTIME</c>, a <c>UINT</c>).</summary>
    public const uint SPI_GETMOUSEHOVERTIME = 0x0066;

    /// <summary>How long, in milliseconds, the pointer rests on a menu item before its submenu opens (<c>SPI_GETMENUSHOWDELAY</c>, a <c>DWORD</c>).</summary>
    public const uint SPI_GETMENUSHOWDELAY = 0x006A;

    /// <summary>The keyboard's repeat delay, 0 (about 250 milliseconds) to 3 (about a second) (<c>SPI_GETKEYBOARDDELAY</c>, an <c>int</c>).</summary>
    public const uint SPI_GETKEYBOARDDELAY = 0x0016;

    /// <summary>
    /// The keyboard's repeat rate, 0 (about 2.5 repeats a second) to 31 (about 30) (<c>SPI_GETKEYBOARDSPEED</c>, a
    /// <c>DWORD</c>).
    /// </summary>
    public const uint SPI_GETKEYBOARDSPEED = 0x000A;

    /// <summary>Whether access keys are always underlined (Underline access keys; <c>SPI_GETKEYBOARDCUES</c>, a <c>BOOL</c>).</summary>
    public const uint SPI_GETKEYBOARDCUES = 0x100A;
}
