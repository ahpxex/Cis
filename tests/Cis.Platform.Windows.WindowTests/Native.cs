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

    [LibraryImport("gdi32.dll")]
    public static partial uint GetPixel(nint hdc, int x, int y);

    [LibraryImport("gdi32.dll")]
    public static partial int PatBlt(nint hdc, int x, int y, int w, int h, uint rop);

    [LibraryImport("user32.dll")]
    public static partial int UpdateWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    public static partial int SetCursorPos(int x, int y);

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

    /// <summary>The calling thread's 256 key states, as <c>GetKeyState</c> reads them.</summary>
    [LibraryImport("user32.dll")]
    public static partial int GetKeyboardState(byte* lpKeyState);

    [LibraryImport("user32.dll")]
    public static partial int SetKeyboardState(byte* lpKeyState);
}
