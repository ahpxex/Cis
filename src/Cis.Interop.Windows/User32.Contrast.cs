using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

// High contrast: whether the user turned a contrast theme on (SPI_GETHIGHCONTRAST), and its colors, which are the
// system colors while it is on (GetSysColor). Turning one on, off or choosing another broadcasts WM_SETTINGCHANGE with
// SPI_SETHIGHCONTRAST and WM_SYSCOLORCHANGE to the top-level windows.
internal static unsafe partial class User32
{
    /// <summary>The system colors changed: sent to every top-level window, after the new colors are in place.</summary>
    public const uint WM_SYSCOLORCHANGE = 0x0015;

    /// <summary>Whether a contrast theme is on, and its name: a <see cref="HIGHCONTRASTW"/>, its size given in <c>cbSize</c> and the parameter.</summary>
    public const uint SPI_GETHIGHCONTRAST = 0x0042;

    /// <summary>
    /// A contrast theme was turned on or off, or another chosen: the action a <see cref="WM_SETTINGCHANGE"/> broadcast
    /// then carries as its <c>wParam</c>.
    /// </summary>
    public const uint SPI_SETHIGHCONTRAST = 0x0043;

    /// <summary>The flag of <see cref="HIGHCONTRASTW.dwFlags"/> set while a contrast theme is on.</summary>
    public const uint HCF_HIGHCONTRASTON = 0x00000001;

    /// <summary>The high contrast feature's state (HIGHCONTRASTW).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct HIGHCONTRASTW
    {
        public uint cbSize;
        public uint dwFlags;
        public char* lpszDefaultScheme;
    }

    // The system colors a contrast theme sets (GetSysColor's indices).
    public const int COLOR_WINDOW = 5;
    public const int COLOR_MENUTEXT = 7;
    public const int COLOR_WINDOWTEXT = 8;
    public const int COLOR_HIGHLIGHT = 13;
    public const int COLOR_HIGHLIGHTTEXT = 14;
    public const int COLOR_BTNFACE = 15;
    public const int COLOR_GRAYTEXT = 17;
    public const int COLOR_BTNTEXT = 18;
    public const int COLOR_HOTLIGHT = 26;

    /// <summary>A system color, as a COLORREF: 0x00BBGGRR.</summary>
    [LibraryImport("user32.dll")]
    public static partial uint GetSysColor(int index);
}
