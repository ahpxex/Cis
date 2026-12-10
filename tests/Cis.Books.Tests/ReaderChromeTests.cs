using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;

namespace Cis.Books.Tests;

/// <summary>
/// The reader's title and toolbar, which show while the pointer moves and go once the reader settles to read, unless
/// something holds them.
/// </summary>
public sealed class ReaderChromeTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-chrome-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    [Fact]
    public void They_go_once_the_pointer_is_still_and_come_back_when_it_moves()
    {
        var platform = new HeadlessPlatform();
        using var bar = new ReaderChrome(platform.Dispatcher, () => false);
        Assert.True(bar.Shown.Peek());
        platform.AdvanceTime(ReaderChrome.IdleDelay - TimeSpan.FromMilliseconds(1));
        Assert.True(bar.Shown.Peek());
        platform.AdvanceTime(TimeSpan.FromMilliseconds(1));
        Assert.False(bar.Shown.Peek());

        // Each move puts the going off.
        bar.PointerMoved();
        Assert.True(bar.Shown.Peek());
        platform.AdvanceTime(ReaderChrome.IdleDelay / 2);
        bar.PointerMoved();
        platform.AdvanceTime(ReaderChrome.IdleDelay / 2);
        Assert.True(bar.Shown.Peek());
        platform.AdvanceTime(ReaderChrome.IdleDelay / 2);
        Assert.False(bar.Shown.Peek());

        // Moving on in the book puts them away at once.
        bar.PointerMoved();
        bar.ReaderMoved();
        Assert.False(bar.Shown.Peek());
    }

    [Fact]
    public void The_pointer_over_them_the_keyboard_on_a_button_or_a_panel_open_holds_them()
    {
        var platform = new HeadlessPlatform();
        var panelOpen = false;
        using var bar = new ReaderChrome(platform.Dispatcher, () => panelOpen);

        bar.PointerOver(true);
        platform.AdvanceTime(ReaderChrome.IdleDelay * 3);
        bar.ReaderMoved();
        Assert.True(bar.Shown.Peek());
        // Let go, they go when they look again.
        bar.PointerOver(false);
        platform.AdvanceTime(ReaderChrome.IdleDelay);
        Assert.False(bar.Shown.Peek());

        // Tab to a button shows them, and they stay while it has the keyboard.
        bar.Focused(true);
        Assert.True(bar.Shown.Peek());
        platform.AdvanceTime(ReaderChrome.IdleDelay * 3);
        Assert.True(bar.Shown.Peek());
        bar.Focused(false);
        platform.AdvanceTime(ReaderChrome.IdleDelay);
        Assert.False(bar.Shown.Peek());

        panelOpen = true;
        bar.PointerMoved();
        platform.AdvanceTime(ReaderChrome.IdleDelay * 3);
        bar.ReaderMoved();
        Assert.True(bar.Shown.Peek());
        panelOpen = false;
        platform.AdvanceTime(ReaderChrome.IdleDelay);
        Assert.False(bar.Shown.Peek());
    }

    /// <summary>
    /// In the app: the toolbar fades away once the reader settles to the page, leaving its space so the page stays put,
    /// and fades back when the pointer moves; its buttons stay where assistive technology finds them.
    /// </summary>
    [Fact]
    public void The_toolbar_fades_away_over_the_page_and_back_when_the_pointer_moves()
    {
        var builder = new EpubBuilder { Title = "Parts", Identifier = "parts" }
            .Chapter("One", "<h1>One</h1>" + string.Concat(Enumerable.Range(1, 30).Select(i => $"<p>Paragraph {i}, which goes on for a while.</p>")));
        using var ui = new BooksHarness(Library, [builder.BuildFile(_folder.FullName, "parts.epub")]);
        ui.WaitFor(ui.State.Opening);
        var shown = ui.View.Pixels.ToArray();
        var text = ui.Page("Parts").Bounds;

        ui.Platform.AdvanceTime(ReaderChrome.IdleDelay);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "reader-toolbar-gone-light");
        Assert.Equal(text, ui.Page("Parts").Bounds);
        Assert.True(ui.Has("Contents"));

        ui.MovePointer(text.Center);
        Assert.Equal(shown, ui.View.Pixels.ToArray());

        // A page turned by the keyboard is the reader reading on: it goes at once.
        ui.Press(Key.ArrowRight);
        Assert.False(ToolbarShows(ui));

        // Tab to one of its buttons brings it back, and it stays while the button has the keyboard.
        for (var i = 0; i < 20 && !IsToolbarButtonFocused(ui); i++) ui.Press(Key.Tab);
        Assert.True(IsToolbarButtonFocused(ui));
        Assert.True(ToolbarShows(ui));
        ui.Platform.AdvanceTime(ReaderChrome.IdleDelay * 2);
        ui.Frames();
        Assert.True(ToolbarShows(ui));
    }

    /// <summary>
    /// Once the toolbar has faded, a reader left to read asks for no frames: the clock of the fade stops with it, and
    /// nothing says it asks for them.
    /// </summary>
    [Fact]
    public void A_reader_left_to_read_asks_for_no_frames()
    {
        var builder = new EpubBuilder { Title = "Parts", Identifier = "parts" }
            .Chapter("One", "<h1>One</h1><p>A paragraph.</p>");
        using var ui = new BooksHarness(Library, [builder.BuildFile(_folder.FullName, "parts.epub")]);
        ui.WaitFor(ui.State.Opening);
        ui.Platform.AdvanceTime(ReaderChrome.IdleDelay);
        ui.Frames();
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1));
        ui.Frames();
        Assert.False(ui.View.IsFrameRequested, ui.App.MainWindow!.DescribeFrameRequests());
        Assert.DoesNotContain("Clock", ui.App.MainWindow!.DescribeFrameRequests(), StringComparison.Ordinal);
    }

    /// <summary>
    /// The reader runs up under the window's overlaid title bar, and a press there, on the book's title or the paper
    /// beside it, moves the window whether the toolbar shows or has faded; the toolbar just below takes its presses. The
    /// library's top moves it as well.
    /// </summary>
    [Fact]
    public void The_top_of_the_reader_moves_the_window()
    {
        var builder = new EpubBuilder { Title = "Parts", Identifier = "parts" }
            .Chapter("One", "<h1>One</h1><p>A paragraph.</p>");
        using var ui = new BooksHarness(Library, [builder.BuildFile(_folder.FullName, "parts.epub")]);
        ui.WaitFor(ui.State.Opening);
        var top = ui.View.Metrics.SafeArea.Top;
        Assert.True(top > 0);
        var title = ui.Find("Parts", AccessibilityRole.Text).Bounds;
        Assert.True(title.Bottom <= top + 1);

        ui.Click(title.Center);
        ui.Click(new Point(ui.View.Metrics.Size.Width - 40, top / 2));
        Assert.Equal(2, ui.View.TitleBarPresses);

        // Over the page, the toolbar fades; the title bar is there all the same.
        ui.MovePointer(ui.Page("Parts").Bounds.Center);
        ui.Platform.AdvanceTime(ReaderChrome.IdleDelay);
        ui.Frames();
        Assert.False(ToolbarShows(ui));
        ui.Click(title.Center);
        Assert.Equal(3, ui.View.TitleBarPresses);

        ui.Click("‹ Library", AccessibilityRole.Button);
        Assert.Equal(3, ui.View.TitleBarPresses);
        Assert.Null(ui.State.Reading.Peek());

        // Back in the library, the top of the sidebar and of the shelf move it too.
        ui.Frames();
        ui.Click(new Point(60, top / 2));
        ui.Click(new Point(ui.View.Metrics.Size.Width - 40, top / 2));
        Assert.Equal(5, ui.View.TitleBarPresses);
    }

    /// <summary>Whether anything shows over the paper in the toolbar's rows, the window's top 90 points.</summary>
    private static bool ToolbarShows(BooksHarness ui)
    {
        var pixels = ui.View.Pixels;
        var rows = (int)(90 * ui.View.Metrics.Scale);
        for (var i = 4; i < rows * ui.View.PixelWidth * 4; i += 4)
        {
            if (pixels[i] != pixels[0] || pixels[i + 1] != pixels[1] || pixels[i + 2] != pixels[2]) return true;
        }
        return false;
    }

    private static bool IsToolbarButtonFocused(BooksHarness ui) =>
        ui.Nodes().Any(node => node.Role == AccessibilityRole.Button && (node.States & AccessibilityStates.Focused) != 0 && node.Bounds.Bottom <= 90);

    public void Dispose() => _folder.Delete(recursive: true);
}
