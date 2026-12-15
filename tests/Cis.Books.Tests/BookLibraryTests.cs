using Cis.Books.Data;
using Cis.Books.Epub;
using Cis.Books.Library;
using Cis.Platform.Headless;

namespace Cis.Books.Tests;

/// <summary>The library: adding, keeping and removing books, and what is kept of the reading.</summary>
public sealed class BookLibraryTests : IDisposable
{
    private static readonly byte[] s_cover = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 1, 2, 3];

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-library-");
    private readonly HeadlessPlatform _platform = new(new HeadlessOptions { StartTime = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero) });

    private string LibraryFolder => Path.Combine(_folder.FullName, "Library");

    /// <summary>Runs the UI thread's work until <paramref name="task"/> is done, and gives its result.</summary>
    private T Wait<T>(Task<T> task)
    {
        _platform.RunUntil(task);
        return task.GetAwaiter().GetResult();
    }

    private void Wait(Task task)
    {
        _platform.RunUntil(task);
        task.GetAwaiter().GetResult();
    }

    private BookLibrary OpenLibrary() => Wait(BookLibrary.Open(LibraryFolder, _platform.Dispatcher));

    private string MakeBook(string title, params string[] authors)
    {
        var builder = new EpubBuilder { Title = title, Identifier = title, Cover = (s_cover, "image/png") };
        builder.Authors.Clear();
        builder.Authors.AddRange(authors);
        return builder.BuildFile(_folder.FullName, $"{title}.epub");
    }

    [Fact]
    public void A_book_added_is_kept_with_its_authors_and_cover_and_is_there_when_the_library_opens_again()
    {
        var library = OpenLibrary();
        Assert.Empty(library.Books.Peek());

        var moby = Wait(library.Import(MakeBook("Moby Dick", "Herman Melville")));
        var emma = Wait(library.Import(MakeBook("Emma", "Jane Austen", "A. N. Editor")));
        Assert.Equal([emma, moby], library.Books.Peek());
        Assert.Equal("Jane Austen, A. N. Editor", emma.Byline);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero), emma.Added);
        Assert.True(File.Exists(library.PathOf(emma)));
        Assert.StartsWith(LibraryFolder, library.PathOf(emma), StringComparison.Ordinal);
        Assert.Equal(s_cover, Wait(library.Cover(emma)));
        Wait(library.Close());

        var again = OpenLibrary();
        Assert.Equal([("Emma", "Jane Austen, A. N. Editor"), ("Moby Dick", "Herman Melville")],
            again.Books.Peek().Select(book => (book.Title, book.Byline)));
        Assert.True(again.Books.Peek()[0].HasCover);
        Wait(again.Close());
    }

    [Fact]
    public void A_preference_erased_is_left_nowhere_in_the_databases_files_and_the_others_are_kept()
    {
        var library = OpenLibrary();
        Wait(library.SavePreference("secret", "former@example.com"));
        Wait(library.SavePreference("secret", "member@example.com"));
        Wait(library.SavePreference("kept", "sepia"));
        // While the library is open, each value written is in its log.
        Assert.True(OnDisk("former@example.com"));
        Assert.True(OnDisk("member@example.com"));

        Wait(library.ErasePreference("secret"));
        Assert.False(OnDisk("former@example.com"));
        Assert.False(OnDisk("member@example.com"));
        Wait(library.Close());

        var again = OpenLibrary();
        Assert.False(again.Preferences.ContainsKey("secret"));
        Assert.Equal("sepia", again.Preferences["kept"]);
        Wait(again.Close());

        bool OnDisk(string text)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            return Directory.EnumerateFiles(LibraryFolder, "Library.sqlite*").Any(file => ReadShared(file).AsSpan().IndexOf(bytes) >= 0);
        }

        // Read beside SQLite, which has the files open for writing: on Windows an open must share writing to be let in.
        static byte[] ReadShared(string file)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
    }

    [Fact]
    public void Highlights_are_kept_in_reading_order_changed_replaced_and_go_with_their_book()
    {
        var library = OpenLibrary();
        var book = Wait(library.Import(MakeBook("Emma", "Jane Austen")));
        var later = Wait(library.AddHighlight(book, 1, 10, 20, HighlightColor.Blue, "", "later words", []));
        var earlier = Wait(library.AddHighlight(book, 0, 5, 9, HighlightColor.Yellow, "a note", "earlier", []));
        Assert.Equal([earlier, later], Wait(library.Highlights(book)));

        Wait(library.UpdateHighlight(later with { Color = HighlightColor.Purple, Note = "changed" }));
        // One taking another in replaces it, at once.
        var wider = Wait(library.AddHighlight(book, 0, 2, 12, HighlightColor.Pink, "a note", "wider", [earlier]));
        Wait(library.Close());

        var again = OpenLibrary();
        var kept = Wait(again.Highlights(book));
        Assert.Equal([(wider.Id, 0, 2, 12, HighlightColor.Pink, "a note"), (later.Id, 1, 10, 20, HighlightColor.Purple, "changed")],
            kept.Select(highlight => (highlight.Id, highlight.Part, highlight.Start, highlight.End, highlight.Color, highlight.Note)));
        Wait(again.RemoveHighlight(kept[0]));
        Assert.Single(Wait(again.Highlights(book)));
        Wait(again.Delete(again.Books.Peek()[0]));
        Assert.Empty(Wait(again.Highlights(book)));
        Wait(again.Close());
    }

    [Fact]
    public void The_same_file_added_twice_is_one_book()
    {
        var library = OpenLibrary();
        var path = MakeBook("Emma", "Jane Austen");
        var first = Wait(library.Import(path));
        var copy = Path.Combine(_folder.FullName, "copy of emma.epub");
        File.Copy(path, copy);
        Assert.Same(first, Wait(library.Import(copy)));
        // Two at once: still one.
        var other = MakeBook("Persuasion", "Jane Austen");
        var both = Wait(Task.WhenAll(library.Import(other), library.Import(other)));
        Assert.Same(both[0], both[1]);
        Assert.Equal(2, library.Books.Peek().Length);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(LibraryFolder, "Books")).Length);
        Wait(library.Close());
    }

    [Fact]
    public void Two_imports_of_one_file_give_one_book_whichever_comes_back_first()
    {
        var library = OpenLibrary();
        var record = new BookRecord("Emma", ["Jane Austen"], null, null, null, null, "Books/emma.epub", "hash", 1, null, DateTimeOffset.UnixEpoch, false);
        var stored = new TaskCompletionSource<(long, BookLibrary.Prepared?)>();
        var foundStored = new TaskCompletionSource<(long, BookLibrary.Prepared?)>();
        var storing = library.Apply(stored.Task);
        var finding = library.Apply(foundStored.Task);

        // The import that found the book stored comes back before the one that stored it: it waits for its book.
        foundStored.SetResult((7, null));
        Assert.False(finding.IsCompleted);
        stored.SetResult((7, new BookLibrary.Prepared(record, null, null, null)));
        var book = Wait(storing);
        Assert.Same(book, Wait(finding));
        Assert.Same(book, Assert.Single(library.Books.Peek()));
        Wait(library.Close());
    }

    [Fact]
    public void A_copy_an_import_never_finished_is_cleared_away_when_the_library_opens()
    {
        Wait(OpenLibrary().Close());
        var partial = Path.Combine(LibraryFolder, "Books", "0123abcd.epub.5f2c.partial");
        File.WriteAllText(partial, "half a book");
        var library = OpenLibrary();
        Assert.False(File.Exists(partial));
        Wait(library.Close());
    }

    [Fact]
    public void A_file_that_is_not_a_book_is_refused_and_leaves_nothing_behind()
    {
        var library = OpenLibrary();
        var fake = Path.Combine(_folder.FullName, "fake.epub");
        File.WriteAllText(fake, "<html>Please log in</html>");
        Assert.Throws<InvalidBookException>(() => Wait(library.Import(fake)));
        Assert.Empty(library.Books.Peek());
        Assert.Empty(Directory.GetFiles(Path.Combine(LibraryFolder, "Books")));
        Wait(library.Close());
    }

    [Fact]
    public void Where_the_reader_got_to_is_kept_with_marks_in_reading_order_and_deleting_a_book_takes_them_too()
    {
        var library = OpenLibrary();
        var book = Wait(library.Import(MakeBook("Emma", "Jane Austen")));
        Assert.Null(book.Position.Peek());

        var saved = library.SavePosition(book, new ReadingPosition(3, 1200), 0.25);
        // The book shows it at once; the database catches up.
        Assert.Equal((new ReadingPosition(3, 1200), 0.25), (book.Position.Peek(), book.Progress.Peek()));
        Wait(saved);
        _platform.AdvanceTime(TimeSpan.FromHours(1));
        Wait(library.MarkOpened(book));
        var later = Wait(library.AddBookmark(book, new ReadingPosition(5, 10), "Later on"));
        var earlier = Wait(library.AddBookmark(book, new ReadingPosition(1, 99), "Early on"));
        Assert.Equal([earlier, later], Wait(library.Bookmarks(book)));
        Wait(library.RemoveBookmark(later));
        Wait(library.Close());

        var again = OpenLibrary();
        var kept = Assert.Single(again.Books.Peek());
        Assert.Equal((new ReadingPosition(3, 1200), 0.25), (kept.Position.Peek(), kept.Progress.Peek()));
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 13, 0, 0, TimeSpan.Zero), kept.Opened.Peek());
        Assert.Equal(["Early on"], Wait(again.Bookmarks(kept)).Select(mark => mark.Excerpt));

        Wait(again.Delete(kept));
        Assert.Empty(again.Books.Peek());
        Assert.False(File.Exists(again.PathOf(kept)));
        Assert.Empty(Wait(again.Bookmarks(kept)));
        Assert.Null(Wait(again.Cover(kept)));
        Wait(again.Close());
    }

    [Fact]
    public void Positions_saved_one_after_another_are_stored_in_that_order()
    {
        var library = OpenLibrary();
        var book = Wait(library.Import(MakeBook("Emma", "Jane Austen")));
        var saves = new List<Task>();
        for (var i = 1; i <= 200; i++) saves.Add(library.SavePosition(book, new ReadingPosition(i / 10, i), i / 200.0));
        Wait(Task.WhenAll(saves));
        Wait(library.Close());

        var again = OpenLibrary();
        Assert.Equal(new ReadingPosition(20, 200), again.Books.Peek()[0].Position.Peek());
        Assert.Equal(1.0, again.Books.Peek()[0].Progress.Peek());
        Wait(again.Close());
    }

    [Fact]
    public void Closing_after_the_app_ended_writes_what_was_queued_without_the_ui_thread()
    {
        var library = OpenLibrary();
        var book = Wait(library.Import(MakeBook("Emma", "Jane Austen")));
        // Asked for, then the loop ends: nothing pumps the dispatcher again.
        _ = library.SavePosition(book, new ReadingPosition(3, 1234), 0.25);
        _ = library.AddBookmark(book, new ReadingPosition(3, 1000), "It is a truth");
        var imported = library.Import(MakeBook("Persuasion", "Jane Austen"));
        // Waited for as the program does after its loop ends: on this thread, without pumping the dispatcher.
        var closing = library.DisposeAsync().AsTask();
        Assert.True(SpinWait.SpinUntil(() => closing.IsCompleted, TimeSpan.FromSeconds(30)), "Closing never finished.");
        Assert.True(closing.IsCompletedSuccessfully);
        Assert.False(imported.IsCompleted); // Its result is applied on the UI thread, which no longer runs.
        Assert.Throws<ObjectDisposedException>(() =>
        {
            _ = library.SavePosition(book, new ReadingPosition(4, 0), 0.5);
        });

        var again = OpenLibrary();
        var books = again.Books.Peek();
        Assert.Equal(["Persuasion", "Emma"], books.Select(b => b.Title));
        Assert.Equal(new ReadingPosition(3, 1234), books[1].Position.Peek());
        Assert.Equal("It is a truth", Assert.Single(Wait(again.Bookmarks(books[1]))).Excerpt);
        Wait(again.Close());
    }

    [Fact]
    public void Positions_order_by_part_then_offset()
    {
        Assert.True(new ReadingPosition(1, 900) < new ReadingPosition(2, 0));
        Assert.True(new ReadingPosition(2, 5) > new ReadingPosition(2, 4));
        Assert.Equal(ReadingPosition.Start, new ReadingPosition(0, 0));
    }

    [Fact]
    public void A_library_from_a_newer_app_is_refused_rather_than_read_wrongly()
    {
        Directory.CreateDirectory(LibraryFolder);
        using (var db = SqliteConnection.Open(Path.Combine(LibraryFolder, "Library.sqlite")))
        {
            db.Execute($"PRAGMA user_version = {LibrarySchema.Version + 1}");
        }
        var opening = BookLibrary.Open(LibraryFolder, _platform.Dispatcher);
        Assert.Throws<InvalidOperationException>(() => Wait(opening));
    }

    [Fact]
    public void A_books_file_is_named_after_its_title_and_author_then_its_hash_and_never_names_another_place()
    {
        var hash = new string('a', 32) + new string('b', 32);
        Assert.Equal($"Emma - Jane Austen {hash[..16]}.epub", BookLibrary.FileNameFor("Emma", ["Jane Austen", "Someone"], hash));
        Assert.Equal($"Walden {hash[..16]}.epub", BookLibrary.FileNameFor("Walden", [], hash));
        // Separators, controls and invisible formatting become spaces; a leading dot goes; nothing left falls back to the hash.
        Assert.Equal($"a b c d e {hash[..16]}.epub", BookLibrary.FileNameFor("../a/b\\c:d\ne\u200B", [], hash));
        Assert.Equal($"{hash[..32]}.epub", BookLibrary.FileNameFor(" ..// ", [], hash));
        // Long titles are cut at a whole character, never splitting a surrogate pair.
        var name = BookLibrary.FileNameFor(string.Concat(Enumerable.Repeat("😀", 60)), [], hash);
        Assert.Equal(80 / 2, name.Split(' ')[0].EnumerateRunes().Count());
        Assert.DoesNotContain('/', BookLibrary.FileNameFor("Les Misérables / Tome I", ["Victor Hugo"], hash));
    }

    public void Dispose()
    {
        // The libraries' connections are closed by the tests; their files go with the folder.
        _folder.Delete(recursive: true);
    }
}
