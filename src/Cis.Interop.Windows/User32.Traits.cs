using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>Which captures of the screen have a window, and the edge the user sizes one by.</summary>
internal static unsafe partial class User32
{
    // SetWindowDisplayAffinity
    public const uint WDA_NONE = 0x0;

    /// <summary>In captures, a black rectangle.</summary>
    public const uint WDA_MONITOR = 0x1;

    /// <summary>Not in captures at all; from Windows 10 2004.</summary>
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetWindowDisplayAffinity(nint hwnd, uint* affinity);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetLayeredWindowAttributes(nint hwnd, uint* key, byte* alpha, uint* flags);

    /// <summary>The user is sizing the window: the edge (<c>WMSZ_</c>) and the rectangle it is about to have, which may be changed.</summary>
    public const uint WM_SIZING = 0x0214;

    public const nuint WMSZ_LEFT = 1;
    public const nuint WMSZ_RIGHT = 2;
    public const nuint WMSZ_TOP = 3;
    public const nuint WMSZ_TOPLEFT = 4;
    public const nuint WMSZ_TOPRIGHT = 5;
    public const nuint WMSZ_BOTTOM = 6;
    public const nuint WMSZ_BOTTOMLEFT = 7;
    public const nuint WMSZ_BOTTOMRIGHT = 8;
}
