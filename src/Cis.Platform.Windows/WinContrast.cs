using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// What the user asks of contrast on Windows (<see cref="IPlatformView.Contrast"/>): a contrast theme (Settings,
/// Accessibility, Contrast themes) or none. Windows has no more contrast short of a theme, so it is a theme with its
/// colors (the system colors while one is on), or the standard look.
/// </summary>
internal static class WinContrast
{
    /// <summary>Reads whether a contrast theme is on (<c>SPI_GETHIGHCONTRAST</c>) and, if so, its colors (<c>GetSysColor</c>).</summary>
    public static unsafe ContrastPreference Read()
    {
        var state = new HIGHCONTRASTW { cbSize = (uint)sizeof(HIGHCONTRASTW) };
        var on = SystemParametersInfoW(SPI_GETHIGHCONTRAST, state.cbSize, &state, 0) != 0 && (state.dwFlags & HCF_HIGHCONTRASTON) != 0;
        return From(on, static index => GetSysColor(index));
    }

    /// <summary>
    /// What the user asks of contrast, from whether a contrast theme is <paramref name="on"/> and the system colors
    /// (<paramref name="systemColor"/> gives each by its <c>GetSysColor</c> index, as a COLORREF), which are its
    /// colors while it is on and are not read otherwise.
    /// </summary>
    public static ContrastPreference From(bool on, Func<int, uint> systemColor)
    {
        if (!on) return ContrastPreference.Standard;
        Color Read(int index) => FromColorRef(systemColor(index));
        return ContrastPreference.HighContrast(new HighContrastColors(
            Window: Read(COLOR_WINDOW),
            WindowText: Read(COLOR_WINDOWTEXT),
            Highlight: Read(COLOR_HIGHLIGHT),
            HighlightText: Read(COLOR_HIGHLIGHTTEXT),
            HotLight: Read(COLOR_HOTLIGHT),
            GrayText: Read(COLOR_GRAYTEXT),
            ButtonFace: Read(COLOR_BTNFACE),
            ButtonText: Read(COLOR_BTNTEXT)));
    }

    /// <summary>A COLORREF (<c>0x00BBGGRR</c>) as an opaque color: system colors have no alpha, and the top byte is not one.</summary>
    public static Color FromColorRef(uint colorRef) =>
        Color.FromRgb((byte)(colorRef & 0xFF), (byte)((colorRef >> 8) & 0xFF), (byte)((colorRef >> 16) & 0xFF));
}
