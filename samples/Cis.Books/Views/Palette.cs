using Cis.Books.Library;
using Cis.Platform;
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

    /// <summary>A page's bookmark ribbon: the system's red, as Apple Books marks one.</summary>
    public static readonly Color Bookmark = Color.FromRgb(255, 59, 48);

    private static readonly Theme s_light = Theme.Light with
    {
        Accent = Color.FromRgb(0, 122, 255),
        FocusRing = Color.FromRgba(0, 122, 255, 140),
        Selection = Color.FromRgba(0, 122, 255, 64),
    };

    private static readonly Theme s_dark = Theme.Dark with
    {
        Accent = Color.FromRgb(10, 132, 255),
        FocusRing = Color.FromRgba(10, 132, 255, 160),
        Selection = Color.FromRgba(10, 132, 255, 90),
    };

    // The same, for a window whose own parts (its buttons) are drawn the other way, over a page of the other kind.
    private static readonly Theme s_lightUnderDark = s_light with { ColorScheme = ColorScheme.Dark };

    private static readonly Theme s_darkUnderLight = s_dark with { ColorScheme = ColorScheme.Light };

    /// <summary>
    /// The app's theme in the system's appearance: the framework's, with the system's blue for emphasis, so its
    /// controls (a slider, a check box, a progress bar) take the blue the app's own icons and marks are drawn in.
    /// </summary>
    public static Theme App(ColorScheme scheme) => scheme == ColorScheme.Dark ? s_dark : s_light;

    /// <summary>
    /// The app's theme in the system's appearance, with the system drawing the window's own parts (its buttons, over
    /// the page while a book is read) as <paramref name="window"/> says.
    /// </summary>
    public static Theme App(ColorScheme scheme, ColorScheme window) => (scheme, window) switch
    {
        (ColorScheme.Dark, ColorScheme.Light) => s_darkUnderLight,
        (ColorScheme.Light, ColorScheme.Dark) => s_lightUnderDark,
        _ => App(scheme),
    };

    /// <summary>The colors of the page a book is read on, and of what is around it.</summary>
    /// <param name="Ground">The page.</param>
    /// <param name="Ink">A book's text.</param>
    /// <param name="Chrome">The text of the reader's own controls and notes around the page: quieter than the book's.</param>
    /// <param name="Link">A link in a book's text.</param>
    /// <param name="Panel">The panels beside the page (the contents) and over it (the reading settings).</param>
    public readonly record struct PageColors(Color Ground, Color Ink, Color Chrome, Color Link, Color Panel,
        Color Fill, Color FillHover, Color FillPressed, Color Border, bool Dark);

    // White paper: a warm white and soft black.
    private static readonly PageColors s_paper = new(Color.FromRgb(253, 252, 249), Color.FromRgb(33, 31, 28), Color.FromRgb(132, 127, 119),
        Color.FromRgb(36, 99, 181), Color.FromRgb(244, 242, 237), Color.FromRgb(241, 238, 231), Color.FromRgb(234, 230, 221),
        Color.FromRgb(226, 221, 210), Color.FromRgb(221, 216, 205), Dark: false);

    // Dark paper: a warm near-black that doesn't glare, and a warm grey.
    private static readonly PageColors s_darkPaper = new(Color.FromRgb(28, 27, 26), Color.FromRgb(222, 218, 210), Color.FromRgb(146, 141, 133),
        Color.FromRgb(124, 170, 230), Color.FromRgb(36, 35, 33), Color.FromRgb(42, 40, 38), Color.FromRgb(51, 48, 45),
        Color.FromRgb(59, 56, 52), Color.FromRgb(62, 58, 53), Dark: true);

    // Sepia: cream paper and brown ink.
    private static readonly PageColors s_sepia = new(Color.FromRgb(248, 240, 223), Color.FromRgb(72, 54, 36), Color.FromRgb(148, 124, 96),
        Color.FromRgb(146, 82, 30), Color.FromRgb(240, 230, 210), Color.FromRgb(240, 230, 208), Color.FromRgb(233, 221, 196),
        Color.FromRgb(225, 211, 183), Color.FromRgb(222, 207, 178), Dark: false);

    // Night: grey text on black.
    private static readonly PageColors s_night = new(Color.FromRgb(12, 12, 12), Color.FromRgb(176, 176, 176), Color.FromRgb(112, 112, 112),
        Color.FromRgb(118, 150, 200), Color.FromRgb(26, 26, 26), Color.FromRgb(32, 32, 32), Color.FromRgb(40, 40, 40),
        Color.FromRgb(48, 48, 48), Color.FromRgb(50, 50, 50), Dark: true);

    /// <summary>The page's colors in <paramref name="look"/>, in a window of <paramref name="theme"/> (paper follows its light or dark).</summary>
    public static PageColors Page(Theme theme, PageLook look) => look switch
    {
        PageLook.Sepia => s_sepia,
        PageLook.Night => s_night,
        _ => IsDark(theme) ? s_darkPaper : s_paper,
    };

    /// <summary>
    /// The theme of the reading area, on its page: what the reader draws from a theme (an image not yet decoded, a
    /// rule, a button's fill) is then in the page's tones, not the window's whites and greys.
    /// </summary>
    public static Theme PaperTheme(Theme theme, PageColors page) => theme with
    {
        ColorScheme = page.Dark ? ColorScheme.Dark : ColorScheme.Light,
        Background = page.Ground,
        Surface = page.Ground,
        Foreground = page.Ink,
        SecondaryForeground = page.Chrome,
        ControlFill = page.Fill,
        ControlFillHover = page.FillHover,
        ControlFillPressed = page.FillPressed,
        Border = page.Border,
    };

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

    /// <summary>What is new, and the app's icons: the system's blue, as in the light theme (see <see cref="App(ColorScheme)"/>).</summary>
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
    /// <summary>
    /// A search's places on <paramref name="page"/>: a marker's yellow behind the words, stronger for the one gone to,
    /// and softer on a dark page, where it would glare.
    /// </summary>
    public static Color SearchMark(PageColors page, bool chosen) => page.Ground.R + page.Ground.G + page.Ground.B < 1.5f
        ? new Color(1f, 0.82f, 0.04f, chosen ? 0.45f : 0.22f)
        : new Color(1f, 0.8f, 0f, chosen ? 0.6f : 0.3f);

    /// <summary>A highlight's color as a swatch: the marker's ink itself.</summary>
    public static Color Swatch(HighlightColor color) => color switch
    {
        HighlightColor.Green => Color.FromRgb(111, 207, 96),
        HighlightColor.Blue => Color.FromRgb(96, 168, 250),
        HighlightColor.Pink => Color.FromRgb(246, 112, 160),
        HighlightColor.Purple => Color.FromRgb(178, 130, 236),
        _ => Color.FromRgb(255, 208, 0),
    };

    /// <summary>
    /// A highlight behind a book's words on <paramref name="page"/>: its swatch, see-through so the words stay as
    /// dark as the rest, and less so on a dark page, where it would glare.
    /// </summary>
    public static Color HighlightMark(HighlightColor color, PageColors page)
    {
        return Swatch(color).WithAlpha(page.Ground.R + page.Ground.G + page.Ground.B < 1.5f ? 0.3f : 0.42f);
    }

    private static bool IsDark(Theme theme) => theme.Background.R + theme.Background.G + theme.Background.B < 1.5f;
}
