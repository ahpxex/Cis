using Cis.Books.Library;
using Cis.Platform;
using Cis.UI;

namespace Cis.Books;

/// <summary>
/// The app's colors. Those that depend on the theme are methods of it, for <c>Themed</c>:
/// <c>foreground: Themed(Palette.Secondary)</c>.
/// </summary>
/// <remarks>
/// They follow what the user asks of contrast as the theme does. In a high contrast theme of the system's
/// (<see cref="Theme.HighContrastColors"/>) each defers to the theme's color for its role, as a browser's page does in
/// Windows' contrast themes: the shelf, the sidebar, the cards and the page are the system's window color, text its
/// text color, marks its highlight; only what is content (covers, the colors a highlight can be) keeps its own. Where the
/// user asks for more contrast (<see cref="Theme.HasIncreasedContrast"/>) they keep their look, made stronger to the
/// ratios <see cref="Theme.WithIncreasedContrast"/> gives the theme's own: text in a color of the app's at 4.5:1 and
/// marks at 3:1 on every surface it is drawn on, the page's quieter text at 7:1 and its lines at 3:1.
/// </remarks>
public static class Palette
{
    /// <summary>Text that tells of something gone wrong: the system's red.</summary>
    public static readonly Color Problem = Color.FromRgb(255, 59, 48);

    /// <summary>
    /// <see cref="Problem"/> as text in <paramref name="theme"/>: the theme's error color in a high contrast theme (its
    /// text color, the words saying what is wrong), and read at 4.5:1 where the user asks for more contrast.
    /// </summary>
    public static Color ProblemText(Theme theme) => theme.HighContrastColors is not null ? theme.Error : Stronger(theme, Problem, 4.5f);

    public static Color Secondary(Theme theme) => theme.SecondaryForeground;

    /// <summary>A page's bookmark ribbon: the system's red, as Apple Books marks one.</summary>
    public static readonly Color Bookmark = Color.FromRgb(255, 59, 48);

    /// <summary>
    /// <see cref="Bookmark"/> on the page in <paramref name="theme"/> (the reader's): the text color in a high contrast
    /// theme (the ribbon filled says it is marked), seen at 3:1 where the user asks for more contrast.
    /// </summary>
    public static Color BookmarkMark(Theme theme) => theme.HighContrastColors is not null ? theme.Foreground : Stronger(theme, Bookmark, 3f);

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

    /// <summary>
    /// The app's theme in the system's appearance: the framework's, with the system's blue for emphasis, so its
    /// controls (a slider, a check box, a progress bar) take the blue the app's own icons and marks are drawn in.
    /// </summary>
    public static Theme App(ColorScheme scheme) => scheme == ColorScheme.Dark ? s_dark : s_light;

    /// <summary>
    /// The app's theme in the system's appearance, for what the user asks of <paramref name="contrast"/>: the system's
    /// high contrast theme while one is on (its colors, whatever the appearance), the app's with more contrast while the
    /// user asks for more, else <see cref="App(ColorScheme)"/>.
    /// </summary>
    public static Theme App(ColorScheme scheme, ContrastPreference contrast) =>
        contrast.Colors is { } colors ? Theme.HighContrast(colors)
        : contrast.IsIncreased ? (scheme == ColorScheme.Dark ? s_darkIncreased : s_lightIncreased)
        : App(scheme);

    private static readonly Theme s_lightIncreased = Increased(s_light);

    private static readonly Theme s_darkIncreased = Increased(s_dark);

    /// <summary>
    /// <paramref name="app"/> with more contrast: its accent fitted to read as text and to carry white words
    /// (<see cref="Theme.WithAccent"/>), and its quiet colors made to read as <see cref="Theme.WithIncreasedContrast"/>
    /// makes them, on the app's own tones (the shelf, the cards, the sidebar) as on the theme's surfaces, which it keeps.
    /// </summary>
    private static Theme Increased(Theme app)
    {
        // The tones are further from the text than the theme's surfaces in either appearance (darker in the light, lighter
        // in the dark), so what reads on them reads on those too.
        var onTones = app with { Background = Shelf(app), Surface = Card(app), Muted = Sidebar(app) };
        var stronger = onTones.WithAccent(app.Accent).WithIncreasedContrast();
        return stronger with { Background = app.Background, Surface = app.Surface, Muted = app.Muted };
    }

    /// <summary>
    /// <paramref name="color"/> as an app's color is drawn in <paramref name="theme"/>: as it is, or, where the user asks
    /// for more contrast, reaching <paramref name="ratio"/> on the theme's surfaces and on the app's tones of the same
    /// lightness (the shelf, the cards, the sidebar), wherever in the app it is drawn.
    /// </summary>
    private static Color Stronger(Theme theme, Color color, float ratio)
    {
        if (!theme.HasIncreasedContrast) return color;
        var onTheme = theme.EnsureContrast(color, ratio);
        return (theme with { Background = Shelf(theme), Surface = Card(theme), Muted = Sidebar(theme) }).EnsureContrast(onTheme, ratio);
    }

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

    // The looks with more contrast: their quieter text at 7:1 and their lines at 3:1 on the page, its panels and its
    // buttons, links at 4.5:1, the tints of buttons under the pointer and pressed twice as deep.
    private static readonly PageColors s_paperIncreased = Increased(s_paper);
    private static readonly PageColors s_darkPaperIncreased = Increased(s_darkPaper);
    private static readonly PageColors s_sepiaIncreased = Increased(s_sepia);
    private static readonly PageColors s_nightIncreased = Increased(s_night);

    private static PageColors Increased(PageColors page)
    {
        var surfaces = Theme.Light with { Background = page.Ground, Surface = page.Panel, Muted = page.Fill, Foreground = page.Ink };
        return page with
        {
            Ink = surfaces.EnsureContrast(page.Ink, 7f),
            Chrome = surfaces.EnsureContrast(page.Chrome, 7f),
            Link = surfaces.EnsureContrast(page.Link, 4.5f),
            Border = surfaces.EnsureContrast(page.Border, 3f),
            FillHover = Color.Lerp(page.Fill, page.FillHover, 2),
            FillPressed = Color.Lerp(page.Fill, page.FillPressed, 2),
        };
    }

    /// <summary>
    /// The page's colors in <paramref name="look"/>, in a window of <paramref name="theme"/> (paper follows its light or
    /// dark): the system's colors in a high contrast theme, whatever the look (see <see cref="Look"/>), and stronger where
    /// the user asks for more contrast.
    /// </summary>
    public static PageColors Page(Theme theme, PageLook look) =>
        theme.HighContrastColors is { } colors ? HighContrastPage(colors) : Look(theme, look);

    /// <summary>
    /// The colors of <paramref name="look"/> itself, in a window of <paramref name="theme"/>, as the reading settings show
    /// each look to choose from: as <see cref="Page"/> has them but for a high contrast theme, which sets the page's
    /// colors itself, where it is the look's own (stronger, as the theme has more contrast).
    /// </summary>
    public static PageColors Look(Theme theme, PageLook look)
    {
        var stronger = theme.HasIncreasedContrast;
        return look switch
        {
            PageLook.Sepia => stronger ? s_sepiaIncreased : s_sepia,
            PageLook.Night => stronger ? s_nightIncreased : s_night,
            _ when IsDark(theme) => stronger ? s_darkPaperIncreased : s_darkPaper,
            _ => stronger ? s_paperIncreased : s_paper,
        };
    }

    /// <summary>
    /// The page in a high contrast theme's colors, as a reader shows a book in Windows' contrast themes: the window's
    /// color, its text, its links; panels and lines as the window and its text are, buttons in the button face.
    /// </summary>
    private static PageColors HighContrastPage(HighContrastColors colors) => new(colors.Window, colors.WindowText, colors.WindowText,
        colors.HotLight, colors.Window, colors.ButtonFace, colors.ButtonFace, colors.ButtonFace, colors.WindowText, colors.IsDark);

    /// <summary>
    /// The theme of the reading area, on its page: what the reader draws from a theme (an image not yet decoded, a
    /// rule, a button's fill) is then in the page's tones, not the window's whites and greys. In a high contrast theme
    /// the page is the window's (<see cref="Page"/>), and so is the theme, each role the system's color for it; where the
    /// user asks for more contrast, the lines, outlines and disabled text the page doesn't color itself read on the page
    /// and its panels as the theme makes them read on the window.
    /// </summary>
    public static Theme PaperTheme(Theme theme, PageColors page)
    {
        if (theme.HighContrastColors is not null) return theme;
        var paper = theme with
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
        if (!theme.HasIncreasedContrast) return paper;
        // The page's quieter surface is its panels, on which the same must read.
        paper = paper with { Muted = page.Panel };
        return paper with
        {
            ControlBorder = paper.EnsureContrast(paper.ControlBorder, 4.5f),
            DisabledForeground = paper.EnsureContrast(paper.DisabledForeground, 3f),
            ScrollThumb = paper.EnsureContrast(paper.ScrollThumb, 3f),
            Accent = paper.EnsureContrast(paper.Accent, 3f),
        };
    }

    /// <summary>
    /// The sidebar's ground: a little off the shelf's, as the Mac's sidebars are. In a high contrast theme, the window's,
    /// with a line between it and the shelf (<see cref="HasEdges"/>).
    /// </summary>
    public static Color Sidebar(Theme theme) =>
        theme.HighContrastColors is not null ? theme.Background : IsDark(theme) ? Color.FromRgb(38, 37, 36) : Color.FromRgb(240, 238, 234);

    /// <summary>The shelf the covers stand on: in a high contrast theme, the window's.</summary>
    public static Color Shelf(Theme theme) =>
        theme.HighContrastColors is not null ? theme.Background : IsDark(theme) ? Color.FromRgb(28, 28, 27) : Color.FromRgb(252, 251, 249);

    /// <summary>
    /// A card on the shelf, a book being read: a shade off the shelf. In a high contrast theme, the window's, edged
    /// (<see cref="CardEdge"/>).
    /// </summary>
    public static Color Card(Theme theme) =>
        theme.HighContrastColors is not null ? theme.Background : IsDark(theme) ? Color.FromRgb(40, 39, 37) : Color.FromRgb(243, 241, 236);

    /// <summary>
    /// Whether what only a tone sets apart (the sidebar from the shelf, a card on it, the contents beside the page) is
    /// edged with a line instead: in a high contrast theme, whose one background has no tones.
    /// </summary>
    public static bool HasEdges(Theme theme) => theme.HighContrastColors is not null;

    /// <summary>The width of a card's edge: a line of the theme's in a high contrast theme (<see cref="HasEdges"/>), none otherwise.</summary>
    public static float CardEdge(Theme theme) => HasEdges(theme) ? 1 : 0;

    /// <summary>The sidebar's row of the shelf shown.</summary>
    public static Color SidebarSelection(Theme theme) => IsDark(theme) ? new Color(1, 1, 1, 0.11f) : new Color(0, 0, 0, 0.08f);

    /// <summary>The blank a cover is drawn in until it is read: in a high contrast theme, the window's.</summary>
    public static Color CoverBlank(Theme theme) =>
        theme.HighContrastColors is not null ? theme.Background : IsDark(theme) ? Color.FromRgb(52, 50, 48) : Color.FromRgb(230, 227, 221);

    /// <summary>What is new, and the app's icons: the system's blue, as in the light theme (see <see cref="App(ColorScheme)"/>).</summary>
    public static readonly Color Accent = Color.FromRgb(0, 122, 255);

    /// <summary>
    /// <see cref="Accent"/> as text in <paramref name="theme"/> (a book's "NEW", a catalog's Get): the theme's text color
    /// in a high contrast theme, whose highlight is a fill with its own text on it, and read at 4.5:1 where the user asks
    /// for more contrast.
    /// </summary>
    public static Color AccentText(Theme theme) => theme.HighContrastColors is not null ? theme.Foreground : Stronger(theme, Accent, 4.5f);

    /// <summary>
    /// <see cref="Accent"/> as a mark that isn't text (an icon, the look chosen's ring, a download's stop square): the
    /// theme's highlight in a high contrast theme, seen at 3:1 where the user asks for more contrast.
    /// </summary>
    public static Color AccentMark(Theme theme) => theme.HighContrastColors is not null ? theme.Accent : Stronger(theme, Accent, 3f);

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
    /// and softer on a dark page, where it would glare. In a high contrast theme of <paramref name="theme"/>'s, the
    /// system's pairs instead, as nothing may lie under its text but its window color: the one gone to in its highlight,
    /// with the highlight's text on it as a selection; the others inverted, the window's color on its text color.
    /// </summary>
    public static TextHighlight SearchMark(Theme theme, PageColors page, TextRange range, bool chosen)
    {
        if (theme.HighContrastColors is { } colors)
        {
            return chosen ? new TextHighlight(range, colors.Highlight, colors.HighlightText) : new TextHighlight(range, colors.WindowText, colors.Window);
        }
        return new TextHighlight(range, page.Ground.R + page.Ground.G + page.Ground.B < 1.5f
            ? new Color(1f, 0.82f, 0.04f, chosen ? 0.45f : 0.22f)
            : new Color(1f, 0.8f, 0f, chosen ? 0.6f : 0.3f));
    }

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
    /// dark as the rest, and less so on a dark page, where it would glare. In a high contrast theme of
    /// <paramref name="theme"/>'s, whatever its color, the words inverted (the window's color on its text color), so they
    /// read as the user's theme pairs them and apart from a selection, which is in its highlight.
    /// </summary>
    public static TextHighlight HighlightMark(Theme theme, HighlightColor color, PageColors page, TextRange range)
    {
        if (theme.HighContrastColors is { } colors) return new TextHighlight(range, colors.WindowText, colors.Window);
        return new TextHighlight(range, Swatch(color).WithAlpha(page.Ground.R + page.Ground.G + page.Ground.B < 1.5f ? 0.3f : 0.42f));
    }

    private static bool IsDark(Theme theme) => theme.Background.R + theme.Background.G + theme.Background.B < 1.5f;
}
