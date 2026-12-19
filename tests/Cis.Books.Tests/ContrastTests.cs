using Cis.Books.Library;
using Cis.Books.Reading;
using Cis.Platform;
using Cis.Testing;
using Cis.UI;

namespace Cis.Books.Tests;

/// <summary>
/// What the user asks of contrast: the library and the page in a high contrast theme's colors (the system's, whatever
/// the look), the app's look made stronger where the user asks for more, and the window following the setting as it
/// changes.
/// </summary>
public sealed class ContrastTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-contrast-");

    private static readonly HighContrastColors s_black = ContrastThemes.Black;

    private string Library => Path.Combine(_folder.FullName, "Library");

    private static byte[] Solid(int width, int height, byte r, byte g, byte b)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (r, g, b, 255);
        return Png.Encode(width, height, rgba);
    }

    private string MakeBook(string title, string author, byte[]? cover = null)
    {
        var builder = new EpubBuilder { Title = title, Identifier = title, Cover = cover is null ? null : (cover, "image/png") };
        builder.Authors.Clear();
        builder.Authors.Add(author);
        return builder.BuildFile(_folder.FullName, $"{title}.epub");
    }

    /// <summary>A book of a few paragraphs with a word to search for in them, and a link from one part to the next.</summary>
    private string MakeReadingBook()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 6).Select(i => $"<p>At the cafe, morning {i}: the rain fell for {i} hours, and the street was quiet.</p>"));
        return new EpubBuilder { Title = "Cafes", Identifier = "cafes" }
            .Chapter("One", $"<h1>One</h1>{paragraphs}<p>Then <a href=\"chapter2.xhtml\">the second part</a> begins.</p>")
            .Chapter("Two", "<h1>Two</h1><p>Second part.</p>")
            .BuildFile(_folder.FullName, "cafes.epub");
    }

    private static void Read(BooksHarness ui, string title, double progress)
    {
        ui.Platform.AdvanceTime(TimeSpan.FromMinutes(1));
        var library = ui.State.Library.Peek()!;
        var book = library.Books.Peek().Single(b => b.Title == title);
        ui.Do(() => Task.WhenAll(library.MarkOpened(book), library.SavePosition(book, new ReadingPosition(1, 10), progress)));
    }

    /// <summary>
    /// The library in High Contrast Black: the sidebar, the shelf and the cards in the system's window color (the sidebar
    /// set apart by a line, the cards edged), the shelf chosen in the system's highlight with its text, the words in its
    /// text color, a new book's mark too; covers keep their own colors.
    /// </summary>
    [Fact]
    public void The_library_in_a_high_contrast_theme() => LibrarySnapshots(ContrastPreference.HighContrast(s_black), "high-contrast-black");

    /// <summary>The library with more contrast (macOS's Increase contrast): the app's tones, its quieter words and its marks stronger.</summary>
    [Fact]
    public void The_library_with_more_contrast() => LibrarySnapshots(ContrastPreference.Increased, "increased-contrast-light");

    private void LibrarySnapshots(ContrastPreference contrast, string name)
    {
        using var ui = new BooksHarness(Library,
        [
            MakeBook("Bare", "Ann Onymous"),
            MakeBook("Wide Cover", "Ed Itor", Solid(300, 200, 40, 90, 160)),
            MakeBook("Tall Cover", "Wren Writer", Solid(200, 300, 180, 60, 40)),
        ], size: new Size(820, 560), contrast: contrast);
        ui.WaitFor(ui.State.Opening);
        Read(ui, "Tall Cover", 0.25);
        var covers = ui.State.Covers!;
        ui.WaitUntil(() => covers.Running == 0 && covers.Bytes > 0);
        Assert.Same(Palette.App(ColorScheme.Light, contrast), ui.Ui.Window.Theme);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"shelf-{name}");

        ui.Show("Reading Now");
        ui.WaitUntil(() => covers.Running == 0);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"reading-now-{name}");
    }

    /// <summary>
    /// A book read in High Contrast Black: the page in the system's colors whatever the look chosen (the night's here),
    /// its link in the system's link color, a highlight inverted (the window's color on its text's), the search's places
    /// inverted and the one gone to in the system's highlight with its text, as a selection is.
    /// </summary>
    [Fact]
    public void A_page_in_a_high_contrast_theme_is_in_the_systems_colors_with_its_marks_in_its_pairs()
    {
        PageSnapshot(ContrastPreference.HighContrast(s_black), PageLook.Night, "reader-high-contrast-black", reader =>
        {
            Assert.Equal(s_black.Window, reader.Theme.Background);
            Assert.Contains(reader.Highlights, h => h.Brush == s_black.Highlight && h.Foreground == s_black.HighlightText);
            Assert.Contains(reader.Highlights, h => h.Brush == s_black.WindowText && h.Foreground == s_black.Window);
        });
    }

    /// <summary>A sepia page with more contrast: its quieter words and lines stronger, its marks as they are, the text reading through them.</summary>
    [Fact]
    public void A_page_with_more_contrast_keeps_its_look_stronger()
    {
        PageSnapshot(ContrastPreference.Increased, PageLook.Sepia, "reader-increased-contrast-sepia", reader =>
        {
            Assert.NotEmpty(reader.Highlights);
            Assert.All(reader.Highlights, h => Assert.Null(h.Foreground));
        });
    }

    /// <summary>
    /// The page of a short book read in <paramref name="look"/> with <paramref name="contrast"/>, matched to
    /// <paramref name="snapshot"/>: words highlighted, and the search open on a word, its third place gone to; then
    /// <paramref name="check"/>s its reader.
    /// </summary>
    private void PageSnapshot(ContrastPreference contrast, PageLook look, string snapshot, Action<FlowDocumentReader> check)
    {
        using var ui = new BooksHarness(Library, [MakeReadingBook()], contrast: contrast);
        ui.WaitFor(ui.State.Opening);
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        ui.State.Preferences.Look.Value = look;
        var session = ui.State.Reading.Peek()!;
        var text = ui.Page("Cafes").Text!;
        var marked = text.GetText(new TextRange(0, text.Length)).IndexOf("morning 2", StringComparison.Ordinal);
        ui.Do(() => session.AddHighlight(marked, marked + "morning 2".Length, HighlightColor.Green));

        ui.Click("Search Book", AccessibilityRole.Button);
        ui.View.SendText("rain");
        ui.Frames();
        ui.Platform.AdvanceTime(BookSearch.TypingPause);
        ui.WaitUntil(() => !session.Search.Searching.Peek());
        var third = session.Search.Hits.Peek()[2];
        ui.Click($"One: {third.Before}{third.Match}{third.After}");
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, snapshot);
        check(Reader(ui));
    }

    /// <summary>
    /// The window follows the setting as the user changes it, a book open: the system's high contrast theme over the
    /// app's (and over its page's look), the app's with more contrast, and its standard look again.
    /// </summary>
    [Fact]
    public void The_window_and_the_page_follow_the_contrast_the_user_asks_for_as_it_changes()
    {
        using var ui = new BooksHarness(Library, [MakeReadingBook()]);
        ui.WaitFor(ui.State.Opening);
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        ui.State.Preferences.Look.Value = PageLook.Sepia;
        ui.Frames();
        var window = ui.Ui.Window;
        var reader = Reader(ui);
        var sepia = Palette.Look(Palette.App(ColorScheme.Light), PageLook.Sepia);
        Assert.Same(Palette.App(ColorScheme.Light), window.Theme);
        Assert.Equal(sepia.Ground, reader.Theme.Background);
        Assert.Equal(ColorScheme.Light, ui.View.Appearance);

        ui.View.SetContrast(ContrastPreference.HighContrast(s_black));
        ui.Frames();
        Assert.Same(Theme.HighContrast(s_black), window.Theme);
        Assert.Same(window.Theme, reader.Theme);
        // The system draws its own parts as its theme has them, not as the look would.
        Assert.Equal(ColorScheme.Dark, ui.View.Appearance);

        ui.View.SetContrast(ContrastPreference.Increased);
        ui.Frames();
        Assert.Same(Palette.App(ColorScheme.Light, ContrastPreference.Increased), window.Theme);
        Assert.True(window.Theme.HasIncreasedContrast);
        Assert.Null(window.Theme.HighContrastColors);
        var stronger = Palette.Look(window.Theme, PageLook.Sepia);
        Assert.Equal(sepia.Ground, reader.Theme.Background);
        Assert.Equal(stronger.Chrome, reader.Theme.SecondaryForeground);
        Assert.NotEqual(sepia.Chrome, stronger.Chrome);

        ui.View.SetContrast(ContrastPreference.Standard);
        ui.Frames();
        Assert.Same(Palette.App(ColorScheme.Light), window.Theme);
        Assert.Equal(sepia.Chrome, reader.Theme.SecondaryForeground);
    }

    /// <summary>
    /// With more contrast, each look's quieter text reads at 7:1 on the page, its panels and its buttons, its lines are
    /// seen at 3:1 and its links read at 4.5:1; the app's colors drawn as text read at 4.5:1 and as marks at 3:1 on the
    /// shelf, the cards, the sidebar and the theme's surfaces; the accent carries white words.
    /// </summary>
    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void With_more_contrast_the_apps_own_colors_reach_the_themes_ratios(ColorScheme scheme)
    {
        var theme = Palette.App(scheme, ContrastPreference.Increased);
        Assert.True(theme.HasIncreasedContrast);
        foreach (var look in Enum.GetValues<PageLook>())
        {
            var page = Palette.Page(theme, look);
            foreach (var surface in new[] { page.Ground, page.Panel, page.Fill })
            {
                Reads(page.Ink, surface, 7, $"{look}'s ink");
                Reads(page.Chrome, surface, 7, $"{look}'s chrome");
                Reads(page.Border, surface, 3, $"{look}'s lines");
            }
            Reads(page.Link, page.Ground, 4.5f, $"{look}'s links");
            var paper = Palette.PaperTheme(theme, page);
            foreach (var surface in new[] { page.Ground, page.Panel })
            {
                Reads(Palette.ProblemText(paper), surface, 4.5f, $"a problem on the {look} page");
                Reads(Palette.AccentText(paper), surface, 4.5f, $"the accent as text on the {look} page");
                Reads(Palette.BookmarkMark(paper), surface, 3, $"the bookmark on the {look} page");
                Reads(paper.ControlBorder, surface, 4.5f, $"outlines on the {look} page");
                Reads(paper.DisabledForeground, surface, 3, $"disabled text on the {look} page");
                Reads(surface.Over(paper.ScrollThumb), surface, 3, $"the scroll thumb on the {look} page");
            }
        }
        foreach (var surface in new[] { theme.Background, theme.Surface, theme.Muted, Palette.Shelf(theme), Palette.Card(theme), Palette.Sidebar(theme) })
        {
            Reads(Palette.ProblemText(theme), surface, 4.5f, "a problem");
            Reads(Palette.AccentText(theme), surface, 4.5f, "the accent as text");
            Reads(Palette.AccentMark(theme), surface, 3, "the accent as a mark");
            Reads(theme.Accent, surface, 4.5f, "the theme's accent");
            Reads(theme.SecondaryForeground, surface, 7, "secondary text");
            Reads(theme.ControlBorder, surface, 4.5f, "outlines");
            Reads(theme.Border, surface, 3, "lines");
        }
        Reads(theme.AccentForeground, theme.Accent, scheme == ColorScheme.Dark ? 3 : 4.5f, "words on the accent");

        // The standard look stays as it was.
        Assert.Same(Palette.App(scheme), Palette.App(scheme, ContrastPreference.Standard));
        Assert.Equal(Palette.Problem, Palette.ProblemText(Palette.App(scheme)));
        Assert.Equal(Palette.Accent, Palette.AccentText(Palette.App(scheme)));
    }

    /// <summary>In a high contrast theme every look's page is the system's, while the looks to choose from stay their own.</summary>
    [Fact]
    public void In_a_high_contrast_theme_every_look_is_the_systems_page()
    {
        var theme = Palette.App(ColorScheme.Light, ContrastPreference.HighContrast(ContrastThemes.White));
        foreach (var look in Enum.GetValues<PageLook>())
        {
            var page = Palette.Page(theme, look);
            Assert.Equal((ContrastThemes.White.Window, ContrastThemes.White.WindowText, ContrastThemes.White.HotLight), (page.Ground, page.Ink, page.Link));
            Assert.Same(theme, Palette.PaperTheme(theme, page));
        }
        Assert.Equal(Palette.Look(Palette.App(ColorScheme.Light), PageLook.Night), Palette.Look(Palette.App(ColorScheme.Light, ContrastPreference.Standard), PageLook.Night));
        Assert.NotEqual(ContrastThemes.White.Window, Palette.Look(theme, PageLook.Sepia).Ground);
        Assert.Equal(theme.Error, Palette.ProblemText(theme));
        Assert.Equal(theme.Foreground, Palette.AccentText(theme));
        Assert.Equal(theme.Background, Palette.Shelf(theme));
    }

    private static void Reads(Color over, Color under, float least, string what)
    {
        var ratio = Color.ContrastRatio(over, under);
        Assert.True(ratio >= least, $"{what}: {over} on {under}, {ratio:0.00}");
    }

    private static FlowDocumentReader Reader(BooksHarness ui) => Descendants(ui.Ui.Window.Content!).OfType<FlowDocumentReader>().Single();

    private static IEnumerable<Element> Descendants(Element element)
    {
        for (var i = 0; i < element.ChildCount; i++)
        {
            var child = element.GetChild(i);
            yield return child;
            foreach (var below in Descendants(child)) yield return below;
        }
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
