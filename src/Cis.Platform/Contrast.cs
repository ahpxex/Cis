namespace Cis.Platform;

/// <summary>
/// The colors a high contrast theme of the system's dictates (on Windows, the contrast theme the user chose: High
/// Contrast Black, Night sky, Desert, or one of the user's own), named after the system colors Windows gives them
/// (<c>GetSysColor</c>). Apps draw with these alone while it is on, each for what it is named, so that what the user
/// chose for each role is what they see: text in <see cref="WindowText"/> on <see cref="Window"/>, never on another
/// color the theme didn't pair it with.
/// </summary>
/// <remarks>
/// The pairs a theme is made of read on each other, as the system's own controls draw them: <see cref="WindowText"/>,
/// <see cref="HotLight"/> and <see cref="GrayText"/> on <see cref="Window"/>, <see cref="HighlightText"/> on
/// <see cref="Highlight"/>, <see cref="ButtonText"/> on <see cref="ButtonFace"/>. Nothing else is promised: a theme
/// the user made may pair any colors, and the user chose them.
/// </remarks>
/// <param name="Window">The background of windows and of what is in them (<c>COLOR_WINDOW</c>).</param>
/// <param name="WindowText">Text, icons and the lines that edge things, on <see cref="Window"/> (<c>COLOR_WINDOWTEXT</c>).</param>
/// <param name="Highlight">Behind what is selected, and the fill of what is chosen or emphasized (<c>COLOR_HIGHLIGHT</c>).</param>
/// <param name="HighlightText">Text and icons on <see cref="Highlight"/> (<c>COLOR_HIGHLIGHTTEXT</c>).</param>
/// <param name="HotLight">Links, on <see cref="Window"/> (<c>COLOR_HOTLIGHT</c>).</param>
/// <param name="GrayText">Text of what is disabled, on <see cref="Window"/> (<c>COLOR_GRAYTEXT</c>).</param>
/// <param name="ButtonFace">The face of buttons and other controls (<c>COLOR_BTNFACE</c>).</param>
/// <param name="ButtonText">Text on <see cref="ButtonFace"/>, and the outline of controls (<c>COLOR_BTNTEXT</c>).</param>
public readonly record struct HighContrastColors(
    Color Window,
    Color WindowText,
    Color Highlight,
    Color HighlightText,
    Color HotLight,
    Color GrayText,
    Color ButtonFace,
    Color ButtonText)
{
    /// <summary>
    /// Whether the theme is dark: its <see cref="Window"/> darker than its <see cref="WindowText"/>, as High Contrast
    /// Black's and Night sky's are, and Desert's and High Contrast White's aren't.
    /// </summary>
    public bool IsDark => Window.RelativeLuminance < WindowText.RelativeLuminance;
}

/// <summary>
/// What the user asked of contrast, as a view reports it (<see cref="IPlatformView.Contrast"/>): the standard look, more
/// contrast than it has (on macOS, Increase contrast in the Accessibility settings), or a high contrast theme of the
/// system's, whose colors the app then draws with (on Windows, a contrast theme).
/// </summary>
/// <remarks>
/// More contrast where the system gives no colors means the app's own look made clearer: stronger edges on what can be
/// acted on and on what separates things, secondary text darker (or, dark, lighter), the focus ring solid. A theme of
/// the system's means its colors only (<see cref="Colors"/>), which always also counts as more contrast
/// (<see cref="IsIncreased"/>).
/// </remarks>
public readonly record struct ContrastPreference
{
    private ContrastPreference(bool isIncreased, HighContrastColors? colors)
    {
        IsIncreased = isIncreased;
        Colors = colors;
    }

    /// <summary>The standard look: the user asked for no more contrast than it has. The default value.</summary>
    public static ContrastPreference Standard => default;

    /// <summary>More contrast than the standard look has, without colors of the system's (macOS's Increase contrast).</summary>
    public static ContrastPreference Increased => new(true, null);

    /// <summary>A high contrast theme of the system's, with <paramref name="colors"/> (a Windows contrast theme).</summary>
    public static ContrastPreference HighContrast(HighContrastColors colors) => new(true, colors);

    /// <summary>Whether the user asked for more contrast than the standard look has: true too while <see cref="Colors"/> are given.</summary>
    public bool IsIncreased { get; }

    /// <summary>The colors of the system's high contrast theme the user turned on, which apps draw with; null while none is on.</summary>
    public HighContrastColors? Colors { get; }

    public override string ToString() => Colors is { } colors ? $"High contrast ({(colors.IsDark ? "dark" : "light")})" : IsIncreased ? "Increased" : "Standard";
}
