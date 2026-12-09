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

    /// <summary>The sidebar's ground: a little off the shelf's, as the Mac's sidebars are.</summary>
    public static Color Sidebar(Theme theme) => IsDark(theme) ? Color.FromRgb(38, 37, 36) : Color.FromRgb(240, 238, 234);

    /// <summary>The shelf the covers stand on.</summary>
    public static Color Shelf(Theme theme) => IsDark(theme) ? Color.FromRgb(28, 28, 27) : Color.FromRgb(252, 251, 249);

    /// <summary>A card on the shelf, a book being read: a shade off the shelf.</summary>
    public static Color Card(Theme theme) => IsDark(theme) ? Color.FromRgb(40, 39, 37) : Color.FromRgb(243, 241, 236);

    /// <summary>The sidebar's row of the shelf shown.</summary>
    public static Color SidebarSelection(Theme theme) => IsDark(theme) ? new Color(1, 1, 1, 0.11f) : new Color(0, 0, 0, 0.08f);

    /// <summary>The blank a cover is drawn in until it is read.</summary>
    public static Color CoverBlank(Theme theme) => IsDark(theme) ? Color.FromRgb(52, 50, 48) : Color.FromRgb(230, 227, 221);

    /// <summary>A book's progress, and what is new: the system's blue.</summary>
    public static readonly Color Accent = Color.FromRgb(0, 122, 255);

    /// <summary>The track a progress bar runs in.</summary>
    public static Color Track(Theme theme) => IsDark(theme) ? new Color(1, 1, 1, 0.14f) : new Color(0, 0, 0, 0.1f);

    /// <summary>The cloths a cover is made in when a book has none: deep, bookish colors, one picked by the title.</summary>
    private static readonly Color[] s_cloths =
    [
        Color.FromRgb(46, 84, 74),
        Color.FromRgb(122, 38, 44),
        Color.FromRgb(36, 54, 92),
        Color.FromRgb(150, 104, 36),
        Color.FromRgb(88, 52, 92),
        Color.FromRgb(64, 72, 82),
        Color.FromRgb(28, 98, 104),
        Color.FromRgb(110, 72, 48),
    ];

    /// <summary>The cloth of a made cover for <paramref name="title"/>: the same title always gets the same one.</summary>
    public static Color Cloth(string title)
    {
        // FNV-1a over the title, so the pick doesn't change between runs (string hashes do).
        var hash = 2166136261u;
        foreach (var c in title) hash = (hash ^ c) * 16777619u;
        return s_cloths[hash % (uint)s_cloths.Length];
    }

    // A theme whose ground is darker than mid grey is a dark one (the system's, or one an app makes like it).
    private static bool IsDark(Theme theme) => theme.Background.R + theme.Background.G + theme.Background.B < 1.5f;
}
