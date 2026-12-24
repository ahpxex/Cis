using Cis.Books.Imaging;
using Cis.Books.Library;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;

namespace Cis.Books.Tests;

/// <summary>The shelf's covers: read, decoded and shrunk off the UI thread, a few at a time, the newest first, and kept to a budget.</summary>
public sealed class CoversTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-covers-");
    private readonly HeadlessPlatform _platform = new(new HeadlessOptions { StartTime = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero) });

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

    private BookLibrary OpenLibrary() => Wait(BookLibrary.Open(Path.Combine(_folder.FullName, "Library"), _platform.Dispatcher));

    /// <summary>A PNG of one color, <paramref name="width"/> × <paramref name="height"/>.</summary>
    private static byte[] Solid(int width, int height, byte r, byte g, byte b)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (r, g, b, 255);
        return Png.Encode(width, height, rgba);
    }

    private Book Add(BookLibrary library, string title, (byte[] Data, string MediaType)? cover)
    {
        var builder = new EpubBuilder { Title = title, Identifier = title, Cover = cover };
        return Wait(library.Import(builder.BuildFile(_folder.FullName, $"{title}.epub")));
    }

    /// <summary>Runs the UI thread's work until <paramref name="book"/>'s cover is no longer loading, and gives it.</summary>
    private Picture Loaded(Covers covers, Book book, int width, int height)
    {
        _platform.RunUntil(() => covers.Get(book, width, height).Status != PictureStatus.Loading);
        return covers.Get(book, width, height);
    }

    [Fact]
    public void A_cover_is_shrunk_to_fit_the_size_asked_for_keeping_its_proportions_and_what_reads_it_follows()
    {
        var library = OpenLibrary();
        var book = Add(library, "Tall", (Solid(400, 600, 200, 30, 40), "image/png"));
        var small = Add(library, "Small", (Solid(40, 60, 10, 20, 30), "image/png"));
        var covers = new Covers(library, _platform.Dispatcher);

        // A binding that reads it is told when it is ready.
        var seen = new List<PictureStatus>();
        using var effect = new Effect(() => seen.Add(covers.Get(book, 100, 100).Status));
        Assert.Equal([PictureStatus.Loading], seen);
        _platform.RunUntil(() => seen.Count == 2);
        Assert.Equal([PictureStatus.Loading, PictureStatus.Ready], seen);

        var cover = covers.Get(book, 100, 100).Bitmap!;
        Assert.Equal((67, 100), (cover.Width, cover.Height));
        Assert.Equal([200, 30, 40, 255], cover.Pixels[..4].ToArray());
        // Another size is another cover; one smaller than the size asked for is kept at its own.
        Assert.Equal((200, 300), (Loaded(covers, book, 200, 300).Bitmap!.Width, covers.Get(book, 200, 300).Bitmap!.Height));
        Assert.Equal((40, 60), (Loaded(covers, small, 100, 100).Bitmap!.Width, covers.Get(small, 100, 100).Bitmap!.Height));
        Wait(library.Close());
    }

    [Fact]
    public void A_book_without_a_cover_or_with_one_that_cant_be_decoded_has_it_missing_and_isnt_read_again()
    {
        var library = OpenLibrary();
        var none = Add(library, "Bare", null);
        var broken = Add(library, "Broken", ([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 1, 2, 3], "image/png"));
        var svg = Add(library, "Drawn", ("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 2 3\"/>"u8.ToArray(), "image/svg+xml"));
        var covers = new Covers(library, _platform.Dispatcher);

        Assert.Equal(Picture.Missing, covers.Get(none, 100, 100));
        Assert.Equal(0, covers.Running);
        Assert.Equal(Picture.Missing, Loaded(covers, broken, 100, 100));
        // One that is drawn has a size of its own to fit.
        Assert.Equal((67, 100), Loaded(covers, svg, 100, 100).Bitmap is { } drawn ? (drawn.Width, drawn.Height) : default);
        // Asked again, it is known.
        Assert.Equal(Picture.Missing, covers.Get(broken, 100, 100));
        _platform.RunPending();
        Assert.Equal(0, covers.Running);
        Wait(library.Close());
    }

    [Fact]
    public void Covers_are_read_a_few_at_a_time_the_newest_asked_for_first()
    {
        var library = OpenLibrary();
        var books = Enumerable.Range(0, 6).Select(i => Add(library, $"Book {i}", (Solid(20, 30, (byte)(i * 40), 0, 0), "image/png"))).ToList();
        var covers = new Covers(library, _platform.Dispatcher, concurrency: 1);

        var order = new List<string>();
        var effects = books.Select(book => new Effect(() =>
        {
            if (covers.Get(book, 10, 15).Status == PictureStatus.Ready) order.Add(book.Title);
        })).ToList();
        var most = 0;
        _platform.RunUntil(() =>
        {
            most = Math.Max(most, covers.Running);
            return order.Count == books.Count;
        });
        Assert.Equal(1, most);
        // The last asked for first; then, of those left, again the last.
        Assert.Equal(["Book 5", "Book 4", "Book 3", "Book 2", "Book 1", "Book 0"], order);
        foreach (var effect in effects) effect.Dispose();
        Wait(library.Close());
    }

    [Fact]
    public void Past_so_many_waiting_the_ones_asked_for_longest_ago_are_dropped_and_asked_for_again_while_shown()
    {
        var library = OpenLibrary();
        var books = Enumerable.Range(0, 8).Select(i => Add(library, $"Book {i}", (Solid(20, 30, 0, (byte)(i * 30), 0), "image/png"))).ToList();
        var covers = new Covers(library, _platform.Dispatcher, concurrency: 1, maxWaiting: 3);

        // All eight are shown: those dropped are asked for again, so in the end every one is there.
        var effects = books.Select(book => new Effect(() => covers.Get(book, 10, 15))).ToList();
        _platform.RunUntil(() => books.All(book => covers.Get(book, 10, 15).Status == PictureStatus.Ready));
        foreach (var effect in effects) effect.Dispose();

        // Shown once and then not: dropped and left, not read.
        var later = Enumerable.Range(0, 6).Select(i => Add(library, $"Later {i}", (Solid(20, 30, 0, 0, (byte)(i * 30)), "image/png"))).ToList();
        foreach (var book in later) _ = covers.Get(book, 10, 15);
        var cover = 10 * 15 * 4;
        // The three asked for last are read; the three before them were dropped while waiting.
        _platform.RunUntil(() => covers.Bytes == (books.Count + 3) * cover);
        _platform.RunPending();
        Assert.Equal(0, covers.Running);
        Assert.Equal((books.Count + 3) * cover, covers.Bytes);
        Assert.Equal(PictureStatus.Ready, covers.Get(later[^1], 10, 15).Status);
        Wait(library.Close());
    }

    [Fact]
    public void Covers_past_the_budget_are_let_go_the_one_seen_longest_ago_first_and_read_again_when_asked_for()
    {
        var library = OpenLibrary();
        var books = Enumerable.Range(0, 3).Select(i => Add(library, $"Book {i}", (Solid(10, 10, (byte)(i * 80), 0, 0), "image/png"))).ToList();
        // Room for two 10 × 10 covers.
        var covers = new Covers(library, _platform.Dispatcher, budget: 2 * 10 * 10 * 4);
        Assert.Equal(PictureStatus.Ready, Loaded(covers, books[0], 10, 10).Status);
        Assert.Equal(PictureStatus.Ready, Loaded(covers, books[1], 10, 10).Status);
        // The second is shown, then the first is seen again: the second was seen longest ago, and is the one let go.
        var lost = new List<PictureStatus>();
        using var watch = new Effect(() => lost.Add(covers.Get(books[1], 10, 10).Status));
        _ = covers.Get(books[0], 10, 10);
        Assert.Equal(PictureStatus.Ready, Loaded(covers, books[2], 10, 10).Status);
        Assert.Equal(2 * 10 * 10 * 4, covers.Bytes);
        // What showed it heard it go, asked again, and has it again.
        _platform.RunUntil(() => lost.Count >= 3);
        Assert.Equal([PictureStatus.Ready, PictureStatus.Loading, PictureStatus.Ready], lost[..3]);
        Assert.True(covers.Bytes <= 2 * 10 * 10 * 4);
        Wait(library.Close());
    }

    [Fact]
    public void A_deleted_books_cover_is_forgotten_and_a_book_given_its_row_afterwards_shows_its_own()
    {
        var library = OpenLibrary();
        var first = Add(library, "First", (Solid(10, 10, 255, 0, 0), "image/png"));
        var covers = new Covers(library, _platform.Dispatcher);
        Assert.Equal([255, 0, 0, 255], Loaded(covers, first, 10, 10).Bitmap!.Pixels[..4].ToArray());

        Wait(library.Delete(first));
        covers.Forget(first);
        Assert.Equal(0, covers.Bytes);
        var second = Add(library, "Second", (Solid(10, 10, 0, 0, 255), "image/png"));
        // The database gives the new book the deleted one's row.
        Assert.Equal(first.Id, second.Id);
        Assert.Equal([0, 0, 255, 255], Loaded(covers, second, 10, 10).Bitmap!.Pixels[..4].ToArray());

        // Forgotten while being read: what was read is dropped.
        var third = Add(library, "Third", (Solid(10, 10, 0, 255, 0), "image/png"));
        _ = covers.Get(third, 10, 10);
        _platform.RunPending();
        covers.Forget(third);
        _platform.RunUntil(() => covers.Running == 0);
        Assert.Equal(400, covers.Bytes);
        Wait(library.Close());
    }

    [Fact]
    public void Once_closed_nothing_more_is_read_and_what_was_under_way_is_dropped()
    {
        var library = OpenLibrary();
        var book = Add(library, "Book", (Solid(10, 10, 1, 2, 3), "image/png"));
        var covers = new Covers(library, _platform.Dispatcher);
        _ = covers.Get(book, 10, 10);
        _platform.RunPending();
        covers.Close();
        Wait(library.Close());
        _platform.RunUntil(() => covers.Running == 0);
        Assert.Equal(PictureStatus.Loading, covers.Get(book, 10, 10).Status);
        _platform.RunPending();
        Assert.Equal(0, covers.Running);
        Assert.Equal(0, covers.Bytes);
    }

    public void Dispose()
    {
        _folder.Delete(recursive: true);
    }
}
