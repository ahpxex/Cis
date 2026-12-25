using Cis.Books.Library;
using Cis.Platform;
using Cis.Testing;

namespace Cis.Books.Tests;

/// <summary>The library's shelves as the user sees them: which books each holds, in what order, their covers, and adding books.</summary>
public sealed class LibraryViewTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-shelves-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    /// <summary>A PNG of one color, <paramref name="width"/> × <paramref name="height"/>.</summary>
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

    private static Book BookTitled(BooksHarness ui, string title) => ui.State.Library.Peek()!.Books.Peek().Single(b => b.Title == title);

    /// <summary>Opens <paramref name="title"/> a minute later and records where the reader got to, as reading it would.</summary>
    private static void Read(BooksHarness ui, string title, double progress)
    {
        ui.Platform.AdvanceTime(TimeSpan.FromMinutes(1));
        var library = ui.State.Library.Peek()!;
        var book = BookTitled(ui, title);
        ui.Do(() => Task.WhenAll(library.MarkOpened(book), library.SavePosition(book, new ReadingPosition(1, 10), progress)));
    }

    [Fact]
    public void Each_shelf_holds_its_books_and_the_sidebar_counts_them()
    {
        using var ui = new BooksHarness(Library,
            [MakeBook("Emma", "Jane Austen"), MakeBook("Moby Dick", "Herman Melville"), MakeBook("Walden", "Henry David Thoreau")]);
        ui.WaitFor(ui.State.Opening);
        Read(ui, "Emma", 0.4);
        Read(ui, "Walden", 1);

        Assert.Equal(["Walden", "Emma", "Moby Dick"], ui.Books());
        // Each shelf is read with how many books are on it; the catalogs with none coming, as they are.
        Assert.Equal(["Reading Now, 1", "All Books, 3", "Finished, 1", "Project Gutenberg", "Standard Ebooks"], ui.Places());
        // The status under each cover reads after its title.
        Assert.True(ui.Has("40% read"));
        Assert.True(ui.Has("New"));
        Assert.True(ui.Has("Finished"));

        ui.Show("Reading Now");
        Assert.Equal(["Emma"], ui.Books());
        ui.Show("Finished");
        Assert.Equal(["Walden"], ui.Books());
        Assert.True(ui.Has("1 book"));

        // Nothing finished yet: the shelf says what it is for.
        Read(ui, "Walden", 0.5);
        Assert.Empty(ui.Books());
        Assert.True(ui.Has("Books you read to the end show here."));
        Assert.Equal(["Reading Now, 2", "All Books, 3", "Finished"], ui.Places()[..3]);
        ui.Show("All Books");
        Assert.True(ui.Has("3 books"));
    }

    [Fact]
    public void The_library_is_in_the_order_chosen_titles_without_their_articles_and_authors_by_last_name()
    {
        using var ui = new BooksHarness(Library,
        [
            MakeBook("The Waves", "Virginia Woolf"),
            MakeBook("A Room with a View", "E. M. Forster"),
            MakeBook("Middlemarch", "George Eliot"),
            MakeBook("Persuasion", "Austen, Jane"),
        ]);
        ui.WaitFor(ui.State.Opening);
        Assert.Equal(["Persuasion", "Middlemarch", "A Room with a View", "The Waves"], ui.Books());
        ui.SortBy("Title");
        Assert.Equal(["Middlemarch", "Persuasion", "A Room with a View", "The Waves"], ui.Books());
        ui.SortBy("Author");
        Assert.Equal(["Persuasion", "Middlemarch", "A Room with a View", "The Waves"], ui.Books());
        // Opening a book brings it to the front of the most recent.
        ui.SortBy("Recent");
        ui.OpenFromShelf("The Waves");
        ui.Click("‹ Library");
        Assert.Equal("The Waves", ui.Books()[0]);
    }

    [Fact]
    public void Books_are_added_from_the_files_the_user_picks_and_nothing_when_they_cancel()
    {
        using var ui = new BooksHarness(Library);
        ui.WaitFor(ui.State.Opening);
        Assert.True(ui.Has("No Books Yet") && ui.Has("Add EPUB books or a folder of them, or open one with Books."));

        ui.Click("Add Books");
        var request = ui.View.OpenFileRequest!;
        Assert.True(request.AllowMultiple);
        Assert.Equal(["epub"], Assert.Single(request.FileTypes).Extensions);
        ui.View.CancelDialog();
        ui.Frames();
        Assert.Empty(ui.Books());

        ui.Show("Finished");
        ui.Click("Add Books");
        ui.View.AnswerOpenFiles(MakeBook("Emma", "Jane Austen"), MakeBook("Walden", "Henry David Thoreau"));
        ui.WaitUntil(() => ui.State.Library.Peek()!.Books.Peek().Length == 2);
        // What was added shows: the library is shown.
        Assert.Equal(Shelf.Library, ui.State.Shelf.Peek());
        Assert.Equal(["Walden", "Emma"], ui.Books());

        // A file a system hands out without a path is added from a copy.
        ui.Click("Add Books");
        var bytes = File.ReadAllBytes(MakeBook("Persuasion", "Jane Austen"));
        ui.View.AnswerOpenFiles(new PickedFile("Persuasion.epub", () => new MemoryStream(bytes)));
        ui.WaitUntil(() => ui.State.Library.Peek()!.Books.Peek().Length == 3);
        Assert.Equal("Persuasion", ui.Books()[0]);
        // The copy went once it was added.
        Assert.DoesNotContain(Directory.GetFiles(Path.GetTempPath(), "cis-books-*.epub"), f => File.GetCreationTimeUtc(f) > DateTime.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public void Books_are_added_from_a_folder_the_user_picks_and_the_folders_in_it()
    {
        var picked = Directory.CreateDirectory(Path.Combine(_folder.FullName, "Shelf"));
        var inner = Directory.CreateDirectory(Path.Combine(picked.FullName, "Austen"));
        File.Move(MakeBook("Emma", "Jane Austen"), Path.Combine(inner.FullName, "Emma.EPUB"));
        File.Move(MakeBook("Walden", "Henry David Thoreau"), Path.Combine(picked.FullName, "Walden.epub"));
        // Neither a hidden file nor one of another kind is a book to add. A name starting with a dot hides a file on
        // macOS and Linux; on Windows the file's Hidden attribute does.
        var hidden = Path.Combine(picked.FullName, ".Hidden.epub");
        File.Move(MakeBook("Hidden", "Nobody"), hidden);
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        File.WriteAllText(Path.Combine(picked.FullName, "notes.txt"), "not a book");
        var empty = Directory.CreateDirectory(Path.Combine(_folder.FullName, "Empty"));

        using var ui = new BooksHarness(Library);
        ui.WaitFor(ui.State.Opening);
        Assert.True(ui.Has("Add a Folder…"));
        ui.Click("Add a Folder of Books");
        Assert.Equal("Add a Folder of Books", ui.View.OpenFolderRequest?.Title);
        ui.View.CancelDialog();
        ui.Frames();
        Assert.Empty(ui.Books());

        ui.Click("Add a Folder of Books");
        ui.View.AnswerFolder(empty.FullName);
        ui.WaitUntil(() => ui.State.Problem.Peek() is not null);
        Assert.Equal("“Empty” has no EPUB books in it.", ui.State.Problem.Peek());
        Assert.Empty(ui.Books());

        ui.Show("Finished");
        ui.Click("Add a Folder of Books");
        // Several at once: each one's books, those of the one with none none.
        ui.View.AnswerFolder(empty.FullName, picked.FullName);
        ui.WaitUntil(() => ui.State.Library.Peek()!.Books.Peek().Length == 2);
        Assert.Equal(Shelf.Library, ui.State.Shelf.Peek());
        Assert.Equal(["Walden", "Emma"], ui.Books());
    }

    [Fact]
    public void The_shelf_shows_each_books_cover_or_one_made_for_it_in_either_appearance()
    {
        foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
        {
            var folder = Path.Combine(_folder.FullName, $"Library-{scheme}");
            using var ui = new BooksHarness(folder,
            [
                MakeBook("Bare", "Ann Onymous"),
                MakeBook("Wide Cover", "Ed Itor", Solid(300, 200, 40, 90, 160)),
                MakeBook("Tall Cover", "Wren Writer", Solid(200, 300, 180, 60, 40)),
            ], size: new Size(820, 560), colorScheme: scheme);
            ui.WaitFor(ui.State.Opening);
            Read(ui, "Tall Cover", 0.25);
            var covers = ui.State.Covers!;
            ui.WaitUntil(() => covers.Running == 0 && covers.Bytes > 0);
            Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"shelf-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
        }
    }

    [Fact]
    public void A_search_finds_books_by_title_or_author_whatever_the_case_or_accents_until_it_is_cleared()
    {
        using var ui = new BooksHarness(Library,
        [
            MakeBook("Emma", "Jane Austen"),
            MakeBook("Persuasion", "Austen, Jane"),
            MakeBook("Wuthering Heights", "Emily Brontë"),
            MakeBook("Moby Dick", "Herman Melville"),
        ]);
        ui.WaitFor(ui.State.Opening);
        ui.SortBy("Title");

        ui.Click("Search Library");
        ui.View.SendText("AUSTEN");
        ui.Frames();
        Assert.Equal(["Emma", "Persuasion"], ui.Books());
        Assert.True(ui.Has("Results for “AUSTEN”"));
        Assert.True(ui.Has("2 books"));

        ui.Press(Key.Escape);
        Assert.Equal("", ui.State.Search.Peek());
        Assert.Equal(["Emma", "Moby Dick", "Persuasion", "Wuthering Heights"], ui.Books());

        // Accents need not be typed; every word must be found, in the title or an author.
        ui.View.SendText("bronte");
        ui.Frames();
        Assert.Equal(["Wuthering Heights"], ui.Books());
        ui.Press(Key.Escape);
        ui.View.SendText("jane emma");
        ui.Frames();
        Assert.Equal(["Emma"], ui.Books());
        ui.View.SendText("s");
        ui.Frames();
        Assert.Empty(ui.Books());
        Assert.True(ui.Has("No books in your library"));

        // Choosing a shelf puts the search away.
        ui.Show("Reading Now");
        Assert.Equal("", ui.State.Search.Peek());
        Assert.True(ui.Has("Books you start reading show here."));
    }

    [Theory]
    [InlineData("Brontë", "bronte", true)]
    [InlineData("Ｅｍｍａ", "emma", true)]
    [InlineData("Emma", "emma austen", false)]
    [InlineData("Emma", "   ", true)]
    public void A_book_matches_when_each_word_is_in_its_title_or_an_author(string title, string query, bool matches)
    {
        var book = new Book(1, new BookRecord(title, ["Jane Eyre"], null, null, null, null, "file.epub", "hash", 0, null, DateTimeOffset.UnixEpoch, false));
        Assert.Equal(matches, LibrarySearch.Matches(book, LibrarySearch.Words(query)));
    }

    [Fact]
    public void The_search_page_looks_right()
    {
        using var ui = new BooksHarness(Library, [MakeBook("Emma", "Jane Austen"), MakeBook("Persuasion", "Jane Austen"), MakeBook("Walden", "Henry David Thoreau")]);
        ui.WaitFor(ui.State.Opening);
        ui.Click("Search Library");
        ui.View.SendText("austen");
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "search-light");
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
