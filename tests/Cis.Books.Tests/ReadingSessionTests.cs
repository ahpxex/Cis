using Cis.Books.Epub;
using Cis.Books.Imaging;
using Cis.Books.Library;
using Cis.Books.Reading;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.Text;

namespace Cis.Books.Tests;

/// <summary>A book open to read, without a window: moving through its parts, following links, keeping the place.</summary>
public sealed class ReadingSessionTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-reading-");
    private readonly HeadlessPlatform _platform = new(new HeadlessOptions { StartTime = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero) });
    private readonly List<BookLibrary> _libraries = [];

    private string LibraryFolder => Path.Combine(_folder.FullName, "Library");

    /// <summary>
    /// A book of six parts: the first links to the others; the second is notes, outside the reading order; the third
    /// is damaged; the fourth has nothing in it; the fifth is long; the sixth is short.
    /// </summary>
    private string MakeBook()
    {
        var long_ = string.Concat(Enumerable.Range(1, 60).Select(i => $"<p>Paragraph {i} of the fifth part, long enough to fill a good part of a line.</p>"));
        var builder = new EpubBuilder { Title = "Parts", Identifier = "parts" }
            .Chapter("One", """<h1>One</h1><p>See <a href="chapter5.xhtml#later">later</a>, <a href="chapter2.xhtml#n1">a note</a>, <a href="#here">here</a>, <a href="https://example.com/">out</a> or <a href="missing.xhtml">nowhere</a>.</p><p id="here">Here.</p>""")
            .Chapter("Notes", """<p id="n1">A note.</p>""")
            .Chapter("Broken", "<p>Unclosed")
            .Chapter("Empty", "")
            .Chapter("Five", $"""<h1 id="five">Five</h1>{long_}<p id="later">Later on.</p>""")
            .Chapter("Six", "<p>The end.</p>");
        builder.EditPackage = package => package.Replace("""<itemref idref="ch2"/>""", """<itemref idref="ch2" linear="no"/>""", StringComparison.Ordinal);
        builder.EditText = (path, text) => path.EndsWith("chapter3.xhtml", StringComparison.Ordinal) ? text.Replace("</p>", "", StringComparison.Ordinal) : text;
        return builder.BuildFile(_folder.FullName, "parts.epub");
    }

    private T Wait<T>(Task<T> task)
    {
        _platform.RunUntil(() => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    private void Wait(Task task)
    {
        _platform.RunUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private BookLibrary OpenLibrary()
    {
        var library = Wait(BookLibrary.Open(LibraryFolder, _platform.Dispatcher));
        _libraries.Add(library);
        return library;
    }

    private (BookLibrary Library, Book Book) LibraryWithBook()
    {
        var library = OpenLibrary();
        return (library, Wait(library.Import(MakeBook())));
    }

    private ReadingSession Open(BookLibrary library, Book book)
    {
        var session = Wait(ReadingSession.Open(library, book, BookFonts.Library, new FlowSettings(), _platform.Dispatcher));
        Wait(session.Opening);
        return session;
    }

    /// <summary>
    /// Does <paramref name="action"/> on the UI thread, as the app's events do (where the code after an <c>await</c>
    /// carries on), and waits for it.
    /// </summary>
    private void Do(Action action) => Wait(_platform.Dispatcher.InvokeAsync(action));

    private T Do<T>(Func<T> func) => Wait(_platform.Dispatcher.InvokeAsync(func));

    /// <summary>
    /// Closes <paramref name="session"/> on the UI thread, as the app does, and waits for it. Called from the test
    /// thread outside the dispatcher instead, the save it starts would carry on after its <c>await</c> on the test
    /// framework's context, finishing where the dispatcher can't see it.
    /// </summary>
    private void Close(ReadingSession session) => Wait(Do(session.Close));

    /// <summary>Turns past the end of the part shown (or before its start), and waits for the move.</summary>
    private void Turn(ReadingSession session, int direction)
    {
        Do(() => session.TurnPast(direction));
        Wait(session.Moving);
    }

    /// <summary>Follows the link at <paramref name="offset"/>, if there is one, and waits for the move.</summary>
    private bool Follow(ReadingSession session, int offset)
    {
        var followed = Do(() => session.FollowLinkAt(offset));
        Wait(session.Moving);
        return followed;
    }

    private void GoTo(ReadingSession session, TocEntry entry)
    {
        Do(() => session.GoTo(entry));
        Wait(session.Moving);
    }

    [Fact]
    public void Turning_past_a_part_goes_through_the_reading_order_passing_over_parts_that_cannot_be_shown()
    {
        var (library, book) = LibraryWithBook();
        var session = Open(library, book);
        Assert.Equal(new ReadingPosition(0, 0), session.Position);
        Assert.StartsWith("One\n", session.Shown.Peek()!.Chapter.Document.Text, StringComparison.Ordinal);
        Assert.False(session.Loading.Peek());

        // On past the notes (not in the reading order), the damaged part and the empty one, to the start of the fifth.
        Turn(session, 1);
        Assert.Equal(new ReadingPosition(4, 0), session.Position);
        Turn(session, 1);
        Assert.Equal(new ReadingPosition(5, 0), session.Position);
        // Past the end of the book: it stays.
        Turn(session, 1);
        Assert.Equal(new ReadingPosition(5, 0), session.Position);
        // Back, to the end of each part before.
        Turn(session, -1);
        Assert.Equal(new ReadingPosition(4, session.Shown.Peek()!.Chapter.Document.Text.Length), session.Position);
        Turn(session, -1);
        var first = session.Shown.Peek()!;
        Assert.Equal(new ReadingPosition(0, first.Chapter.Document.Text.Length), session.Position);
        Turn(session, -1);
        Assert.Equal(0, session.Position!.Value.Part);
        Assert.Null(session.Problem.Peek());
        Close(session);
    }

    [Fact]
    public void Set_otherwise_the_part_shown_is_laid_out_again_at_the_same_place_and_its_neighbors_made_again()
    {
        var (library, book) = LibraryWithBook();
        var session = Open(library, book);
        Wait(session.MakingNeighbors);
        var before = session.Shown.Peek()!;
        var middle = before.Chapter.Document.Text.Length / 2;
        Do(() => session.Offset.Value = middle);

        var larger = new FlowSettings { Size = 30 };
        Do(() => session.Restyle(larger));
        // Until it is laid out again, the part stays shown as it was.
        Assert.Same(before, session.Shown.Peek());
        Wait(session.Moving);
        var after = session.Shown.Peek()!;
        Assert.NotSame(before.Layout, after.Layout);
        Assert.Same(larger, after.Layout.Settings);
        Assert.Equal(new ReadingPosition(before.Part, middle), session.Position);
        // The parts either side are set the new way too.
        Wait(session.MakingNeighbors);
        Turn(session, 1);
        Assert.Same(larger, session.Shown.Peek()!.Layout.Settings);

        // Set the same way again, nothing is laid out.
        var shown = session.Shown.Peek();
        Do(() => session.Restyle(larger));
        Assert.Same(shown, session.Shown.Peek());
        Close(session);
    }

    [Fact]
    public void The_parts_either_side_are_made_ready_so_turning_into_them_is_immediate_and_a_held_turn_moves_once()
    {
        var (library, book) = LibraryWithBook();
        var session = Open(library, book);
        // Turning twice before the first turn is done turns once: a key held down doesn't skip parts.
        Do(() =>
        {
            session.TurnPast(1);
            Assert.False(session.Moving.IsCompleted);
            session.TurnPast(1);
        });
        Wait(session.Moving);
        Assert.Equal(4, session.Position!.Value.Part);

        // Once the parts either side are ready (past those that can't be shown), turning into them is done at once.
        Wait(session.MakingNeighbors);
        Do(() =>
        {
            session.TurnPast(-1);
            Assert.True(session.Moving.IsCompleted);
        });
        Assert.Equal(0, session.Position!.Value.Part);
        Wait(session.MakingNeighbors);
        Do(() =>
        {
            session.TurnPast(1);
            Assert.True(session.Moving.IsCompleted);
        });
        Assert.Equal(4, session.Position!.Value.Part);
        Close(session);
    }

    [Fact]
    public void Links_go_to_their_part_and_place_in_it_and_those_out_of_the_book_or_to_parts_it_has_not_are_left_alone()
    {
        var (library, book) = LibraryWithBook();
        var session = Open(library, book);
        var chapter = session.Shown.Peek()!.Chapter;
        int At(string text) => chapter.Document.Text.IndexOf(text, StringComparison.Ordinal);

        Assert.False(Follow(session, At("See")));
        Assert.False(Follow(session, At("out")));
        Assert.False(Follow(session, At("nowhere")));
        // Only links into the book's parts can be followed: they are those the reader is given.
        Assert.Equal(chapter.Links.Length - 2, chapter.Links.Count(session.CanFollow));
        Assert.False(session.CanFollow(chapter.LinkAt(At("out"))!.Value));
        Assert.False(session.CanFollow(chapter.LinkAt(At("nowhere"))!.Value));
        var here = chapter.LinkAt(At("here,"))!.Value;
        Assert.False(Do(() => session.FollowLink(here.Start, here.End + 1)));
        // Within the part: at once.
        Assert.True(Do(() => session.FollowLink(here.Start, here.End)));
        Assert.Equal(At("Here."), session.Offset.Peek());
        // To the notes, which turning passes over but a link reaches.
        Assert.True(Follow(session, At("a note")));
        Assert.Equal(new ReadingPosition(1, 0), session.Position);
        Assert.StartsWith("A note.", session.Shown.Peek()!.Chapter.Document.Text, StringComparison.Ordinal);
        // Turning on from the notes goes on in the reading order after them.
        Turn(session, 1);
        Assert.Equal(4, session.Position!.Value.Part);
        Do(() => session.Offset.Value = 0);

        GoTo(session, session.Toc[0]);
        Assert.True(Follow(session, At("later")));
        var five = session.Shown.Peek()!.Chapter;
        Assert.Equal(new ReadingPosition(4, five.OffsetOf("later")!.Value), session.Position);
        Assert.Equal("Five", session.EntryAt(session.Shown.Peek()!, session.Offset.Peek())?.Title);
        Assert.Equal("Five", session.Current.Peek()?.Title);
        Close(session);
    }

    [Fact]
    public void A_move_asked_for_while_another_is_made_supersedes_it()
    {
        var (library, book) = LibraryWithBook();
        var session = Open(library, book);
        Do(() =>
        {
            session.TurnPast(1);
            // Before that turn is done, the contents' last entry, then its first: the first part, where the reader is.
            session.GoTo(session.Toc[^1]);
            session.GoTo(session.Toc[0]);
        });
        Wait(session.Moving);
        Assert.Equal(new ReadingPosition(0, 0), session.Position);
        Close(session);
    }

    [Fact]
    public void The_place_is_saved_a_moment_after_the_reader_stops_and_at_once_on_closing_and_reopens_there()
    {
        var (library, book) = LibraryWithBook();
        var session = Open(library, book);
        // Opening saves nothing.
        _platform.AdvanceTime(ReadingSession.SaveDelay * 2);
        Assert.Null(book.Position.Peek());

        Turn(session, 1);
        Do(() => session.Offset.Value = 1200);
        _platform.AdvanceTime(ReadingSession.SaveDelay / 2);
        Do(() => session.Offset.Value = 1500);
        _platform.AdvanceTime(ReadingSession.SaveDelay / 2);
        Assert.Null(book.Position.Peek());
        _platform.AdvanceTime(ReadingSession.SaveDelay / 2);
        Wait(session.LastSave);
        Assert.Equal(new ReadingPosition(4, 1500), book.Position.Peek());
        Assert.InRange(book.Progress.Peek(), 0.2, 1);

        Do(() => session.Offset.Value = 1800);
        Close(session);
        Wait(session.LastSave);
        Assert.Equal(new ReadingPosition(4, 1800), book.Position.Peek());
        Wait(library.Close());

        // Opened again, the library has the place, and the book opens there.
        var again = OpenLibrary();
        var stored = Assert.Single(again.Books.Peek());
        Assert.Equal(new ReadingPosition(4, 1800), stored.Position.Peek());
        var reopened = Open(again, stored);
        Assert.Equal(new ReadingPosition(4, 1800), reopened.Position);
        Close(reopened);
    }

    [Fact]
    public void Closing_while_the_book_opens_keeps_the_place_it_had_and_a_place_past_a_parts_end_is_its_end()
    {
        var (library, book) = LibraryWithBook();
        Wait(library.SavePosition(book, new ReadingPosition(0, 1_000_000), 0.1));
        var session = Wait(ReadingSession.Open(library, book, BookFonts.Library, new FlowSettings(), _platform.Dispatcher));
        Close(session);
        _platform.AdvanceTime(ReadingSession.SaveDelay * 2);
        _platform.RunPending();
        Assert.Equal(new ReadingPosition(0, 1_000_000), book.Position.Peek());
        Assert.Null(session.Shown.Peek());

        var opened = Open(library, book);
        Assert.Equal(new ReadingPosition(0, opened.Shown.Peek()!.Chapter.Document.Text.Length), opened.Position);
        Close(opened);
    }

    [Fact]
    public void A_book_of_which_nothing_can_be_shown_says_so()
    {
        var library = OpenLibrary();
        var builder = new EpubBuilder { Title = "Nothing", Identifier = "nothing" }.Chapter("Empty", "").Chapter("Script", "<script>x</script>");
        var book = Wait(library.Import(builder.BuildFile(_folder.FullName, "nothing.epub")));
        var session = Open(library, book);
        Assert.Null(session.Shown.Peek());
        Assert.Equal("Nothing in “Nothing” can be shown.", session.Problem.Peek());
        Assert.False(session.Loading.Peek());
        Do(() => session.TurnPast(1));
        Assert.Null(session.Position);
        Close(session);
    }

    /// <summary>
    /// Books from the web, if a folder of them is given in CIS_BOOKS_CORPUS: each is read from its start to its end,
    /// part by part, in no more turns than it has parts, and back.
    /// </summary>
    [Fact]
    public void Real_books_read_from_start_to_end_if_a_folder_of_them_is_given()
    {
        var folder = Environment.GetEnvironmentVariable("CIS_BOOKS_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "CIS_BOOKS_CORPUS names no folder of books.");
        var library = OpenLibrary();
        foreach (var file in Directory.GetFiles(folder!, "*.epub"))
        {
            var book = Wait(library.Import(file));
            var session = Open(library, book);
            Assert.NotNull(session.Shown.Peek());
            var parts = new List<int> { session.Position!.Value.Part };
            for (var turns = 0; ; turns++)
            {
                Assert.True(turns <= session.Spine.Length, $"{book.Title}: more turns than parts.");
                var before = session.Position!.Value;
                Turn(session, 1);
                if (session.Position == before) break;
                parts.Add(session.Position!.Value.Part);
            }
            // Every part in the reading order that has something to show was shown, in order.
            Assert.Equal(parts.Order(), parts);
            Assert.Null(session.Problem.Peek());
            for (var turns = 0; turns < parts.Count - 1; turns++) Turn(session, -1);
            Assert.Equal(parts[0], session.Position!.Value.Part);
            Close(session);
        }
    }

    [Fact]
    public void The_books_images_are_read_from_it_shrunk_to_the_size_asked_for_and_ones_that_cant_be_shown_are_missing()
    {
        var rgba = new byte[300 * 200 * 4];
        for (var i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (20, 120, 220, 255);
        var builder = new EpubBuilder { Title = "Plates", Identifier = "plates" }
            .Chapter("Plates", """<p><img src="../images/plate.png" alt="A plate"/></p><p><img src="../images/torn.png" alt="Torn"/></p><p><img src="../images/absent.png" alt="Gone"/></p>""");
        builder.Extra["OEBPS/images/plate.png"] = Png.Encode(300, 200, rgba);
        builder.Extra["OEBPS/images/torn.png"] = Png.Encode(300, 200, rgba)[..60];
        var library = OpenLibrary();
        var session = Open(library, Wait(library.Import(builder.BuildFile(_folder.FullName, "plates.epub"))));
        var sources = session.Shown.Peek()!.Chapter.Document.Blocks.OfType<ImageBlock>().Select(block => block.Image).ToList();
        Assert.Equal(["A plate", "Torn", "Gone"], sources.Select(source => source.Description));
        // Its size came from its header, so the page leaves room for it before it is decoded.
        Assert.Equal((300, 200), (sources[0].PixelWidth, sources[0].PixelHeight));

        Picture Loaded(ImageSource source, int width, int height)
        {
            _platform.RunUntil(() => session.Images.Get(source.Source, source.Source, width, height).Status != PictureStatus.Loading);
            return session.Images.Get(source.Source, source.Source, width, height);
        }
        var plate = Loaded(sources[0], 150, 150).Bitmap!;
        Assert.Equal((150, 100), (plate.Width, plate.Height));
        Assert.Equal([20, 120, 220, 255], plate.Pixels[..4].ToArray());
        Assert.Equal(Picture.Missing, Loaded(sources[1], 150, 150));
        Assert.Equal(Picture.Missing, Loaded(sources[2], 150, 150));

        // Closed, it reads no more of the book.
        Wait(session.Close());
        Assert.Equal(PictureStatus.Loading, session.Images.Get(sources[0].Source, sources[0].Source, 40, 40).Status);
        _platform.RunPending();
        Assert.Equal(0, session.Images.Running);
    }

    public void Dispose()
    {
        foreach (var library in _libraries) Wait(library.Close());
        _folder.Delete(recursive: true);
    }
}
