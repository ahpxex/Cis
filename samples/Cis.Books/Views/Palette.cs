using Cis.UI;

namespace Cis.Books;

/// <summary>
/// The app's colors. Those that depend on the theme are methods of it, for <c>Themed</c>:
/// <c>foreground: Themed(Palette.Secondary)</c>.
/// </summary>
public static class Palette
{
    /// <summary>Text that tells of something gone wrong: the system's red.</summary>
    public static readonly Color Problem = Color.FromRgb(255, 59, 48);

    public static Color Secondary(Theme theme) => theme.SecondaryForeground;

    /// <summary>The page a book is read on: a warm white, or by night a warm near-black that doesn't glare.</summary>
    public static Color Paper(Theme theme) => IsDark(theme) ? Color.FromRgb(28, 27, 26) : Color.FromRgb(253, 252, 249);

    /// <summary>A book's text: soft black on the paper, or a warm grey on the dark one.</summary>
    public static Color Ink(Theme theme) => IsDark(theme) ? Color.FromRgb(222, 218, 210) : Color.FromRgb(33, 31, 28);

    /// <summary>The text of the reader's own controls and notes around the page: quieter than the book's.</summary>
    public static Color Chrome(Theme theme) => IsDark(theme) ? Color.FromRgb(146, 141, 133) : Color.FromRgb(132, 127, 119);

    /// <summary>A link in a book's text.</summary>
    public static Color Link(Theme theme) => IsDark(theme) ? Color.FromRgb(124, 170, 230) : Color.FromRgb(36, 99, 181);

    /// <summary>The panel of the contents beside the page.</summary>
    public static Color Panel(Theme theme) => IsDark(theme) ? Color.FromRgb(36, 35, 33) : Color.FromRgb(244, 242, 237);

    /// <summary>
    /// The theme of the reading area: the system's light or dark one, on paper. What the reader draws from a theme
    /// (an image not yet decoded, a rule, a button's fill) is then in the paper's tones, not the
    /// window's whites and greys.
    /// </summary>
    public static Theme PaperTheme(Theme theme)
    {
        var dark = IsDark(theme);
        return theme with
        {
            Background = Paper(theme),
            Surface = Paper(theme),
            Foreground = Ink(theme),
            SecondaryForeground = Chrome(theme),
            ControlFill = dark ? Color.FromRgb(42, 40, 38) : Color.FromRgb(241, 238, 231),
            ControlFillHover = dark ? Color.FromRgb(51, 48, 45) : Color.FromRgb(234, 230, 221),
            ControlFillPressed = dark ? Color.FromRgb(59, 56, 52) : Color.FromRgb(226, 221, 210),
            Border = dark ? Color.FromRgb(62, 58, 53) : Color.FromRgb(221, 216, 205),
        };
    }

    // A theme whose ground is darker than mid grey is a dark one (the system's, or one an app makes like it).
    private static bool IsDark(Theme theme) => theme.Background.R + theme.Background.G + theme.Background.B < 1.5f;
}
