using System.Globalization;
using Cis.Books.Data;
using Cis.Books.Library;
using Cis.Platform;
using Cis.Testing;
using Cis.UI;

namespace Cis.Books.Tests;

/// <summary>The app as a user sees it, on the headless platform.</summary>
public sealed class BooksAppTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-app-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    private string MakeBook(string title, string author)
    {
        var builder = new EpubBuilder { Title = title, Identifier = title };
        builder.Authors.Clear();
        builder.Authors.Add(author);
        return builder.BuildFile(_folder.FullName, $"{title}.epub");
    }

    [Fact]
    public void It_shows_its_icon_while_it_runs_and_its_icon_files_read_as_macOS_reads_them()
    {
        using (var ui = new BooksHarness(Library))
        {
            var icon = Assert.IsType<Graphics.Bitmap>(ui.Platform.ApplicationIcon);
            var png = Path.Combine(AppContext.BaseDirectory, "AppIcon.png");
            Assert.Equal(Graphics.PngDecoder.Decode(File.ReadAllBytes(png)).Pixels.ToArray(), icon.Pixels.ToArray());
            ui.WaitFor(ui.State.Opening);
        }
        AppIconFiles.Check(Path.Combine(AppContext.BaseDirectory, "AppIcon.icns"), Path.Combine(AppContext.BaseDirectory, "AppIcon.png"));
    }

    [Fact]
    public void Its_icon_file_for_Windows_reads_as_Windows_reads_it() => AppIconFiles.CheckIco(Path.Combine(AppContext.BaseDirectory, "AppIcon.ico"));

    [Fact]
    public void It_opens_the_library_in_the_background_and_shows_the_books_it_was_given()
    {
        using (var ui = new BooksHarness(Library, [MakeBook("Emma", "Jane Austen"), MakeBook("Moby Dick", "Herman Melville")]))
        {
            ui.WaitFor(ui.State.Opening);
            Assert.Equal(["Moby Dick", "Emma"], ui.Books());
            // Each book's button reads its title and authors.
            Assert.Contains(ui.Nodes(), node => node.Role == AccessibilityRole.Button && node.Label == "Moby Dick Herman Melville");
        }
        // Opened again, the library still has them.
        using var again = new BooksHarness(Library);
        again.WaitFor(again.State.Opening);
        Assert.Equal(["Moby Dick", "Emma"], again.Books());
    }

    [Fact]
    public void The_window_goes_no_smaller_than_its_minimum_and_everything_fits_there()
    {
        // Every frame is audited: nothing spills out of where it was put, in the library or in a book.
        using var ui = new BooksHarness(Library, [MakeBook("Emma", "Jane Austen")], size: new Size(200, 150));
        Assert.Equal(BooksWindow.MinSize, ui.View.Metrics.Size);
        ui.WaitFor(ui.State.Opening);
        Assert.Equal("It was a dark and stormy night.\n", ui.Find("Emma", AccessibilityRole.TextArea).Value);
        ui.Click("‹ Library");
        Assert.Equal(["Emma"], ui.Books());
        ui.View.Resize(new Size(100, 100));
        ui.Frames();
        Assert.Equal(BooksWindow.MinSize, ui.View.Metrics.Size);
    }

    [Fact]
    public void An_empty_library_says_so_and_a_file_that_is_not_a_book_is_told_of()
    {
        var fake = Path.Combine(_folder.FullName, "fake.epub");
        File.WriteAllText(fake, "not a book");
        using var ui = new BooksHarness(Library, [fake]);
        ui.WaitFor(ui.State.Opening);
        Assert.Empty(ui.Books());
        Assert.True(ui.Has("No Books Yet") && ui.Has("Add EPUB books or a folder of them, or open one with Books."));
        Assert.StartsWith("“fake.epub” couldn't be added", ui.State.Problem.Peek(), StringComparison.Ordinal);
        Assert.True(ui.Has(ui.State.Problem.Peek()!));
    }

    [Fact]
    public void A_library_that_cant_be_opened_says_why_where_the_shelf_would_be()
    {
        Directory.CreateDirectory(Library);
        using (var db = SqliteConnection.Open(Path.Combine(Library, "Library.sqlite")))
        {
            db.Execute($"PRAGMA user_version = {LibrarySchema.Version + 1}");
        }
        using var ui = new BooksHarness(Library);
        ui.WaitFor(ui.State.Opening);
        Assert.Null(ui.State.Library.Peek());
        var problem = ui.State.Problem.Peek();
        Assert.StartsWith($"The library in “{Library}” couldn't be opened: The library was made by a newer version", problem, StringComparison.Ordinal);
        Assert.True(ui.Has(problem!));
    }

    [Fact]
    public void A_book_the_app_is_opened_with_alone_is_added_and_opened_to_read()
    {
        using var ui = new BooksHarness(Library, [MakeBook("Emma", "Jane Austen")]);
        ui.WaitFor(ui.State.Opening);
        Assert.Equal("It was a dark and stormy night.\n", ui.Find("Emma", AccessibilityRole.TextArea).Value);
        ui.Click("‹ Library");
        Assert.Equal(["Emma"], ui.Books());
    }

    [Fact]
    public void A_book_opens_from_the_shelf_reads_on_into_its_next_part_and_reopens_where_the_reader_left_it()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 80).Select(i => $"<p>Paragraph {i} of the first part, which goes on for a while.</p>"));
        var file = new EpubBuilder { Title = "Parts", Identifier = "parts" }
            .Chapter("One", $"<h1>One</h1>{paragraphs}")
            .Chapter("Two", "<h1>Two</h1><p>Second part.</p>")
            .BuildFile(_folder.FullName, "parts.epub");
        ReadingPosition left;
        using (var ui = new BooksHarness(Library))
        {
            ui.WaitFor(ui.State.Opening);
            ui.Do(() => ui.State.Import(file));
            ui.Click("Parts", AccessibilityRole.ListItem);
            ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
            var session = ui.State.Reading.Peek()!;
            var page = ui.Find("Parts", AccessibilityRole.TextArea);
            Assert.StartsWith("One\n", page.Value, StringComparison.Ordinal);
            Assert.True(page.States.HasFlag(AccessibilityStates.Focused));
            Assert.Contains(ui.Nodes(), node => node.Label?.StartsWith("Page 1 of ", StringComparison.Ordinal) == true);

            // From the last page of the first part on into the second, and back to the end of the first.
            ui.Press(Key.End);
            Assert.True(ui.Press(Key.ArrowRight));
            ui.WaitFor(session.Moving);
            Assert.Equal(new ReadingPosition(1, 0), session.Position);
            Assert.StartsWith("Two\n", ui.Find("Parts", AccessibilityRole.TextArea).Value, StringComparison.Ordinal);
            Assert.Contains(ui.Nodes(), node => node.Label == "Page 1 of 1 · Last page in this chapter");
            ui.Press(Key.ArrowLeft);
            ui.WaitFor(session.Moving);
            Assert.Equal(0, session.Position!.Value.Part);
            Assert.Contains(ui.Nodes(), node => node.Label?.EndsWith("Last page in this chapter", StringComparison.Ordinal) == true);
            ui.Press(Key.ArrowLeft);
            left = session.Position!.Value;
            Assert.True(left.Offset > 0, $"{left}");

            ui.Click("‹ Library");
            Assert.Null(ui.State.Reading.Peek());
            Assert.Equal(["Parts"], ui.Books());
            ui.WaitFor(session.LastSave);
        }

        // Opened again in a window of another size, the book opens on the page holding the same place.
        using var again = new BooksHarness(Library, size: new Size(700, 900));
        again.WaitFor(again.State.Opening);
        Assert.Equal(left, Assert.Single(again.State.Library.Peek()!.Books.Peek()).Position.Peek());
        again.Click("Parts", AccessibilityRole.ListItem);
        again.WaitUntil(() => again.State.Reading.Peek()?.Shown.Peek() is not null);
        Assert.Equal(left, again.State.Reading.Peek()!.Position);
    }

    [Fact]
    public void The_place_the_reader_turned_to_is_kept_when_the_app_ends_before_it_was_saved()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 80).Select(i => $"<p>Paragraph {i}, which goes on for a while.</p>"));
        var file = new EpubBuilder { Title = "Pages", Identifier = "pages" }.Chapter("One", $"<h1>One</h1>{paragraphs}").BuildFile(_folder.FullName, "pages.epub");
        ReadingPosition left;
        using (var ui = new BooksHarness(Library))
        {
            ui.WaitFor(ui.State.Opening);
            ui.Do(() => ui.State.Import(file));
            var session = ui.OpenFromShelf("Pages");
            var saved = session.LastSave;
            ui.Press(Key.ArrowRight);
            left = session.Position!.Value;
            Assert.True(left.Offset > 0, $"{left}");
            Assert.Same(saved, session.LastSave); // still waiting for the reader to stay put

            // As the user quitting does, or macOS at log out, where the process exits once the app was told: by then the
            // book and the library have closed, the place written.
            Assert.True(ui.Platform.Exit());
            Assert.True(ui.View.IsClosed);
            Assert.True(session.DisposeAsync().AsTask().IsCompletedSuccessfully, "the book closed");
            Assert.True(ui.State.Library.Peek()!.DisposeAsync().AsTask().IsCompletedSuccessfully, "the library closed");
        }

        using var again = new BooksHarness(Library);
        again.WaitFor(again.State.Opening);
        Assert.Equal(left, Assert.Single(again.State.Library.Peek()!.Books.Peek()).Position.Peek());
    }

    /// <summary>A book of three parts: the first links into the last, which is long enough for many pages.</summary>
    private string LinkedBook()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 80).Select(i => $"<p>Paragraph {i} of the third part, which goes on for a while.</p>"));
        return new EpubBuilder { Title = "Linked", Identifier = "linked" }
            .Chapter("One", """<h1>One</h1><p>Read on <a href="chapter3.xhtml#later">later</a> in the book.</p>""")
            .Chapter("Two", "<h1>Two</h1><p>The middle.</p>")
            .Chapter("Three", $"""<h1>Three</h1>{paragraphs}<p id="later">Later on.</p>""")
            .BuildFile(_folder.FullName, "linked.epub");
    }

    /// <summary>Whether the text at <paramref name="offset"/> on the page is in sight.</summary>
    private static bool InSight(IAccessibilityNode page, int offset)
    {
        var text = page.Text!;
        var at = Math.Min(offset, text.Length - 1);
        var bounds = text.GetBounds(new TextRange(at, at + 1));
        return bounds.Y >= page.Bounds.Y && bounds.Bottom <= page.Bounds.Bottom;
    }

    [Fact]
    public void A_book_bound_right_to_left_turns_on_with_the_left_arrow_and_shows_its_first_page_on_the_right()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 80).Select(i => $"<p>Paragraph {i} of the first part, which goes on for a while.</p>"));
        var file = new EpubBuilder
        {
            Title = "Bound",
            Identifier = "bound",
            EditPackage = package => package.Replace("<spine>", "<spine page-progression-direction=\"rtl\">", StringComparison.Ordinal),
        }.Chapter("One", $"<h1>One</h1>{paragraphs}").Chapter("Two", "<h1>Two</h1><p>Second part.</p>").BuildFile(_folder.FullName, "bound.epub");
        using var ui = new BooksHarness(Library, [file], size: new Size(1400, 800));
        ui.WaitFor(ui.State.Opening);
        var session = ui.State.Reading.Peek()!;
        Assert.Equal(Epub.PageDirection.RightToLeft, session.PageDirection);
        // Two pages side by side, the first on the right: its heading is in the right half.
        var page = ui.Page("Bound");
        var heading = page.Text!.GetBounds(new TextRange(0, 3));
        Assert.True(heading.X > page.Bounds.X + (page.Bounds.Width / 2), $"The heading is at {heading.X} in {page.Bounds}.");

        Assert.True(ui.Press(Key.ArrowLeft));
        Assert.StartsWith("Page 3 of ", ui.Footer(), StringComparison.Ordinal);
        Assert.True(ui.Press(Key.ArrowRight));
        Assert.StartsWith("Page 1 of ", ui.Footer(), StringComparison.Ordinal);
        // Right from the first page is back past the start: there is nothing before the first part.
        ui.Press(Key.ArrowRight);
        Assert.StartsWith("Page 1 of ", ui.Footer(), StringComparison.Ordinal);
        Assert.Equal(0, session.Position!.Value.Part);
    }

    [Fact]
    public void Switching_to_a_scrolled_column_and_back_keeps_the_place_and_scrolling_past_a_part_reads_on()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 80).Select(i => $"<p>Paragraph {i} of the first part, which goes on for a while.</p>"));
        var file = new EpubBuilder { Title = "Parts", Identifier = "parts" }
            .Chapter("One", $"<h1>One</h1>{paragraphs}")
            .Chapter("Two", "<h1>Two</h1><p>Second part.</p>")
            .BuildFile(_folder.FullName, "parts.epub");
        using var ui = new BooksHarness(Library, [file]);
        ui.WaitFor(ui.State.Opening);
        var session = ui.State.Reading.Peek()!;
        ui.Press(Key.ArrowRight);
        ui.Press(Key.ArrowRight);
        var place = session.Offset.Peek();
        Assert.True(place > 0);
        Assert.StartsWith("Page 3 of ", ui.Footer(), StringComparison.Ordinal);

        ui.Click("Scroll", AccessibilityRole.RadioButton);
        Assert.Equal(ReadingMode.Scroll, ui.State.Mode.Peek());
        Assert.Equal(place, session.Offset.Peek());
        Assert.True(InSight(ui.Page("Parts"), place));

        // At the end of the column, a page further on is the next part; a page back from its start, the end of this one.
        ui.Press(Key.End);
        ui.Press(Key.Space);
        ui.WaitFor(session.Moving);
        Assert.Equal(new ReadingPosition(1, 0), session.Position);
        Assert.StartsWith("Two\n", ui.Page("Parts").Value, StringComparison.Ordinal);
        ui.Press(Key.PageUp);
        ui.WaitFor(session.Moving);
        Assert.Equal(0, session.Position!.Value.Part);
        var page = ui.Page("Parts");
        Assert.True(InSight(page, page.Text!.Length - 1));

        // Back on pages, the page shown is the one holding the place: the last.
        ui.Click("Pages", AccessibilityRole.RadioButton);
        Assert.Equal(ReadingMode.Paged, ui.State.Mode.Peek());
        Assert.EndsWith("Last page in this chapter", ui.Footer(), StringComparison.Ordinal);
        Assert.True(InSight(ui.Page("Parts"), ui.Page("Parts").Text!.Length - 1));
    }

    [Fact]
    public void The_pages_left_follow_the_window_between_one_page_and_two()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 60).Select(i => $"<p>Paragraph {i} of the only part, which goes on for a while.</p>"));
        var file = new EpubBuilder { Title = "Spread", Identifier = "spread" }.Chapter("One", $"<h1>One</h1>{paragraphs}").BuildFile(_folder.FullName, "spread.epub");
        // Two pages side by side, then one, each the same size (the column is at its widest either way): the count and
        // the page don't change, only how many are shown.
        using var ui = new BooksHarness(Library, [file], size: new Size(1600, 700));
        ui.WaitFor(ui.State.Opening);
        var count = int.Parse(ui.Footer().Split(' ')[3], CultureInfo.InvariantCulture);
        Assert.True(count >= 4, ui.Footer());
        Assert.Equal($"Page 1 of {count} · {count - 2} pages left in this chapter", ui.Footer());
        ui.View.Resize(new Size(800, 700));
        ui.Frames();
        Assert.Equal($"Page 1 of {count} · {count - 1} pages left in this chapter", ui.Footer());
        ui.View.Resize(new Size(1600, 700));
        ui.Frames();
        Assert.Equal($"Page 1 of {count} · {count - 2} pages left in this chapter", ui.Footer());
    }

    [Fact]
    public void The_contents_and_a_link_in_the_text_take_the_reader_where_they_point()
    {
        using var ui = new BooksHarness(Library, [LinkedBook()]);
        ui.WaitFor(ui.State.Opening);
        var session = ui.State.Reading.Peek()!;
        Assert.True(ui.Has("One"));

        ui.Click("Contents", AccessibilityRole.ToggleButton);
        Assert.Equal(["One", "Two", "Three"], ui.Nodes().Where(node => node.Role == AccessibilityRole.Button && node.Label is "One" or "Two" or "Three").Select(node => node.Label));
        ui.Click("Three", AccessibilityRole.Button);
        ui.WaitFor(session.Moving);
        Assert.Equal(new ReadingPosition(2, 0), session.Position);
        Assert.StartsWith("Three\n", ui.Page("Linked").Value, StringComparison.Ordinal);
        // The contents close once an entry is chosen; the toolbar names the one the reader is in.
        Assert.DoesNotContain(ui.Nodes(), node => node.Role == AccessibilityRole.Button && node.Label == "One");
        Assert.Equal(AccessibilityRole.Text, ui.Find("Three").Role);

        ui.Click("Contents", AccessibilityRole.ToggleButton);
        ui.Click("One", AccessibilityRole.Button);
        ui.WaitFor(session.Moving);
        Assert.Equal(new ReadingPosition(0, 0), session.Position);

        // A click on the link: to the part it names, on the page with the paragraph it points at.
        var text = ui.Page("Linked").Text!;
        var link = text.GetText(new TextRange(0, text.Length)).IndexOf("later", StringComparison.Ordinal);
        ui.Click(text.GetBounds(new TextRange(link, link + 5)).Center);
        ui.WaitFor(session.Moving);
        var page = ui.Page("Linked");
        var target = page.Value!.IndexOf("Later on.", StringComparison.Ordinal);
        Assert.Equal(new ReadingPosition(2, target), session.Position);
        Assert.True(InSight(page, target));
        Assert.EndsWith("Last page in this chapter", ui.Footer(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_book_whose_file_went_missing_or_was_damaged_is_told_of_and_the_shelf_stays()
    {
        using var ui = new BooksHarness(Library, [MakeBook("Emma", "Jane Austen"), MakeBook("Persuasion", "Jane Austen")]);
        ui.WaitFor(ui.State.Opening);
        var library = ui.State.Library.Peek()!;
        var books = library.Books.Peek();
        File.Delete(library.PathOf(books.Single(book => book.Title == "Emma")));
        var damaged = library.PathOf(books.Single(book => book.Title == "Persuasion"));
        File.WriteAllBytes(damaged, File.ReadAllBytes(damaged)[..200]);

        ui.Click("Emma", AccessibilityRole.ListItem);
        ui.WaitUntil(() => ui.State.Problem.Peek() is not null);
        Assert.StartsWith("“Emma” couldn't be opened", ui.State.Problem.Peek(), StringComparison.Ordinal);
        Assert.Null(ui.State.Reading.Peek());
        Assert.Equal(["Persuasion", "Emma"], ui.Books());

        ui.Click("Persuasion", AccessibilityRole.ListItem);
        ui.WaitUntil(() => ui.State.Problem.Peek()?.Contains("Persuasion", StringComparison.Ordinal) == true);
        Assert.StartsWith("“Persuasion” couldn't be opened", ui.State.Problem.Peek(), StringComparison.Ordinal);
        Assert.Null(ui.State.Reading.Peek());
        Assert.True(ui.Has(ui.State.Problem.Peek()!));
    }

    /// <summary>
    /// The toolbar names the contents' entry the reader is in, and the contents open scrolled to it, however far down a
    /// long list it is.
    /// </summary>
    [Fact]
    public void The_contents_open_at_the_entry_the_reader_is_in()
    {
        var builder = new EpubBuilder { Title = "Many Parts", Identifier = "many" };
        for (var i = 1; i <= 60; i++) builder.Chapter($"Chapter {i}", $"<h1>Chapter {i}</h1><p>The {i}th part, short.</p>");
        using var ui = new BooksHarness(Library, [builder.BuildFile(_folder.FullName, "many.epub")]);
        ui.WaitFor(ui.State.Opening);
        var session = ui.State.Reading.Peek()!;
        Assert.Equal("Chapter 1", session.Current.Peek()?.Title);

        ui.Click("Contents", AccessibilityRole.ToggleButton);
        var contents = ui.Find("Contents", AccessibilityRole.ScrollArea).Bounds;
        Assert.False(contents.Contains(ui.Find("Chapter 50", AccessibilityRole.Button).Bounds.Center), "The list is longer than the window.");
        ui.Click("Chapter 3", AccessibilityRole.Button);
        ui.WaitFor(session.Moving);
        // Turned on into the next part, the toolbar follows.
        Assert.Equal("Chapter 3", session.Current.Peek()?.Title);
        ui.Press(Key.ArrowRight);
        ui.WaitFor(session.Moving);
        Assert.Equal("Chapter 4", session.Current.Peek()?.Title);
        Assert.Equal(AccessibilityRole.Text, ui.Find("Chapter 4").Role);

        ui.Do(() =>
        {
            session.GoTo(session.Toc[49]);
            return session.Moving;
        });
        ui.Click("Contents", AccessibilityRole.ToggleButton);
        var row = ui.Find("Chapter 50", AccessibilityRole.Button).Bounds;
        Assert.True(row.Y >= contents.Y && row.Bottom <= contents.Bottom, $"{row} is not within the contents, {contents}.");
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void The_reader_is_set_on_paper_in_either_appearance(ColorScheme scheme)
    {
        var builder = new EpubBuilder { Title = "Pride and Prejudice", Identifier = "pride" }
            .Chapter("Chapter I", """
                <h1>Chapter I.</h1>
                <p>It is a truth universally acknowledged, that a single man in possession of a good fortune, must be in want of a wife.</p>
                <p>However little known the feelings or views of such a man may be on his first entering a neighbourhood, this truth is so well fixed in the minds of the surrounding families, that he is considered the rightful property of some one or other of their daughters.</p>
                <p>“My dear Mr. Bennet,” said his lady to him one day, “have you heard that Netherfield Park is let at last?”</p>
                <p>Mr. Bennet replied that he had not.</p>
                <p>“But it is,” returned she; “for Mrs. Long has just been here, and she told me all about it.”</p>
                <p>Mr. Bennet made no answer.</p>
                <p>“Do you not want to know who has taken it?” cried his wife impatiently.</p>
                <p>“<i>You</i> want to tell me, and I have no objection to hearing it.”</p>
                <p>This was invitation enough.</p>
                """)
            .Chapter("Chapter II", "<h1>Chapter II.</h1><p>Mr. Bennet was among the earliest of those who waited on Mr. Bingley.</p>")
            .Chapter("Chapter III", "<h1>Chapter III.</h1><p>Not all that Mrs. Bennet, however, with the assistance of her five daughters, could ask on the subject, was sufficient to draw from her husband any satisfactory description of Mr. Bingley.</p>");
        builder.Authors.Clear();
        builder.Authors.Add("Jane Austen");
        using var ui = new BooksHarness(Library, [builder.BuildFile(_folder.FullName, "pride.epub")], size: new Size(960, 640), colorScheme: scheme);
        ui.WaitFor(ui.State.Opening);
        ui.Click("Contents", AccessibilityRole.ToggleButton);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"reader-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
    }

    [Fact]
    public void A_pages_images_show_once_decoded_shrunk_to_the_pixels_they_show_at()
    {
        // A plate of one-pixel stripes, wider than the column: shrunk by averaging, each pixel is a blend of the stripes
        // it covers, never the pure dark or light that sampling single pixels leaves.
        var rgba = new byte[800 * 300 * 4];
        for (var y = 0; y < 300; y++)
        {
            for (var x = 0; x < 800; x++)
            {
                var i = ((y * 800) + x) * 4;
                var ink = x % 2 == 0 ? (byte)40 : (byte)230;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = y < 150 ? (ink, ink, ink, (byte)255) : ((byte)(x * 255 / 799), (byte)90, (byte)(255 - (y - 150)), (byte)255);
            }
        }
        var builder = new EpubBuilder { Title = "Plates", Identifier = "plates" }
            .Chapter("Plates", """
                <h1>Plate I.</h1>
                <p><img src="../images/plate.png" alt="Stripes over a gradient"/></p>
                <p>The plate above is shrunk to fit the column.</p>
                """);
        builder.Extra["OEBPS/images/plate.png"] = Png.Encode(800, 300, rgba);
        using var ui = new BooksHarness(Library, [builder.BuildFile(_folder.FullName, "plates.epub")], size: new Size(720, 560));
        ui.WaitFor(ui.State.Opening);
        var session = ui.State.Reading.Peek()!;
        ui.WaitUntil(() => session.Images.Running == 0 && session.Images.Waiting == 0 && session.Images.Bytes > 0);
        ui.Frames();
        // Decoded once, at the size the page draws it (here one pixel to a point).
        Assert.Equal(1, session.Images.Count);
        Assert.True(session.Images.Bytes < 800 * 300 * 4, $"The plate is kept at {session.Images.Bytes} bytes, not shrunk.");
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "reader-images");
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
