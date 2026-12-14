using System.Net;
using Cis.Platform;
using Cis.Testing;

namespace Cis.Books.Tests.Online;

/// <summary>
/// Finding books in a catalog and getting them, as the user does: browsing what it features page after page,
/// searching, getting a book into the library and reading it, stopping a download, and a catalog that can't be
/// reached. The catalog is a server in memory that answers as Gutendex's documentation describes.
/// </summary>
public sealed class DiscoverTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-discover-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    private static byte[] Solid(int width, int height, byte r, byte g, byte b)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (r, g, b, 255);
        return Png.Encode(width, height, rgba);
    }

    private static byte[] Epub(string title, string author)
    {
        var builder = new EpubBuilder { Title = title, Identifier = $"urn:test:{title}" };
        builder.Authors.Clear();
        builder.Authors.Add(author);
        for (var i = 0; i < 6; i++) builder.Chapter($"Chapter {i + 1}", string.Concat(Enumerable.Repeat($"<p>{title} goes on, part {i}.</p>", 40)));
        var data = builder.Build();
        if (data.Length % 2 == 0) return data;
        // An even length, so a download held at half (the catalog's gate) is exactly half, 50%, with its ring drawn the
        // same: the compressed size varies with the runtime's zlib, and a byte of comment evens it out.
        builder.Comment = " ";
        data = builder.Build();
        return data.Length % 2 == 0 ? data : throw new InvalidOperationException($"A byte of comment left the book {data.Length} bytes long.");
    }

    /// <summary>A book in Gutendex's JSON: its EPUB, and a cover if it has one.</summary>
    private static string Book(int id, string title, string author, bool cover) => $$"""
        {
          "id": {{id}}, "title": "{{title}}", "authors": [{ "name": "{{author}}" }], "languages": ["en"],
          "summaries": ["A novel about {{title}}."],
          "formats": {
            "application/epub+zip": "https://www.gutenberg.example/ebooks/{{id}}.epub3.images"
            {{(cover ? $", \"image/jpeg\": \"https://www.gutenberg.example/cache/epub/{id}/cover.png\"" : "")}}
          }
        }
        """;

    private static string Page(int count, string? next, params string[] books) =>
        $$"""{ "count": {{count}}, "next": {{(next is null ? "null" : $"\"{next}\"")}}, "previous": null, "results": [{{string.Join(",", books)}}] }""";

    /// <summary>
    /// Gutendex in memory: two pages of popular books, a search for "persuasion", covers for some, each book's EPUB.
    /// While <see cref="Down"/>, nothing can be reached; with a <see cref="Gate"/>, an EPUB stops halfway until it is let through.
    /// </summary>
    private sealed class Catalog
    {
        public bool Down { get; set; }

        // A third book on the first page, with a long title, whose download is a web page (a refusal).
        public bool Refusing { get; set; }
        public SemaphoreSlim? Gate { get; set; }
        public List<string> Asked { get; } = [];

        public FakeHttp Http() => new(async (request, cancellation) =>
        {
            var uri = request.RequestUri!;
            lock (Asked) Asked.Add(uri.PathAndQuery);
            if (Down) throw new HttpRequestException("No route to host.");
            if (uri.AbsolutePath.EndsWith("/books", StringComparison.Ordinal))
            {
                var body = uri.Query.Contains("search=persuasion", StringComparison.Ordinal)
                    ? Page(1, null, Book(105, "Persuasion", "Austen, Jane", cover: false))
                    : uri.Query.Contains("page=2", StringComparison.Ordinal)
                        ? Page(3, null, Book(1342, "Pride and Prejudice", "Austen, Jane", cover: false))
                        : Refusing
                            ? Page(4, "https://gutendex.com/books?mime_type=application%2Fepub&page=2",
                                Book(158, "Emma", "Austen, Jane", cover: true), Book(2701, "Moby Dick", "Melville, Herman", cover: false),
                                Book(84, "Frankenstein; Or, The Modern Prometheus", "Shelley, Mary Wollstonecraft", cover: true))
                            : Page(3, "https://gutendex.com/books?mime_type=application%2Fepub&page=2",
                                Book(158, "Emma", "Austen, Jane", cover: true), Book(2701, "Moby Dick", "Melville, Herman", cover: false));
                return FakeHttp.Ok(body);
            }
            if (uri.AbsolutePath.EndsWith("/cover.png", StringComparison.Ordinal)) return FakeHttp.Ok(Solid(120, 180, 52, 92, 150), "image/png");
            if (uri.AbsolutePath.EndsWith("/84.epub3.images", StringComparison.Ordinal))
            {
                var page = new StringContent("<?xml version=\"1.0\"?><html xmlns=\"http://www.w3.org/1999/xhtml\"><body>Sign in</body></html>");
                page.Headers.ContentType = new("application/xhtml+xml");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = page };
            }
            if (uri.AbsolutePath.EndsWith(".epub3.images", StringComparison.Ordinal))
            {
                var title = uri.AbsolutePath.Contains("/158.", StringComparison.Ordinal) ? "Emma" : "Persuasion";
                var data = Epub(title, "Jane Austen");
                if (Gate is { } gate)
                {
                    // Half now (the book's length is even, see Epub), the rest once let through.
                    var content = new StreamContent(new GatedStream(data, data.Length / 2, gate, cancellation));
                    content.Headers.ContentType = new("application/epub+zip");
                    content.Headers.ContentLength = data.Length;
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
                }
                return FakeHttp.Ok(data, "application/epub+zip");
            }
            await Task.Yield();
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
    }

    private sealed class GatedStream(byte[] data, int gateAt, SemaphoreSlim gate, CancellationToken cancellation) : Stream
    {
        private int _position;
        private bool _passed;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (_position >= gateAt && !_passed)
            {
                using var both = CancellationTokenSource.CreateLinkedTokenSource(token, cancellation);
                await gate.WaitAsync(both.Token);
                _passed = true;
            }
            var end = _passed ? data.Length : gateAt;
            var count = Math.Min(Math.Min(buffer.Length, 4096), end - _position);
            if (count <= 0) return 0;
            data.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static BooksHarness Open(string library, Catalog catalog, ColorScheme scheme = ColorScheme.Light)
    {
        var ui = new BooksHarness(library, size: new Size(820, 560), colorScheme: scheme, http: catalog.Http());
        ui.WaitFor(ui.State.Opening);
        return ui;
    }

    [Fact]
    public void A_catalog_shows_what_it_features_page_after_page_and_finds_what_is_searched_for()
    {
        var catalog = new Catalog();
        using var ui = Open(Library, catalog);
        // Nothing is asked of a catalog until it is shown.
        Assert.Empty(catalog.Asked);

        ui.Show("Project Gutenberg");
        ui.WaitUntil(() => ui.State.Catalogs[0].Books.Peek().Count == 3 && !ui.State.Catalogs[0].Loading.Peek());
        // The first page, then the next once its end came into view.
        Assert.Equal(["Emma", "Moby Dick", "Pride and Prejudice"], ui.Books());
        Assert.Equal(2, catalog.Asked.Count(a => a.StartsWith("/books", StringComparison.Ordinal)));
        Assert.True(ui.Has("Popular free books"));
        // Authors read as their names read.
        Assert.Equal("Jane Austen", ui.State.Catalogs[0].Books.Peek()[0].Byline);

        ui.Click("Search Project Gutenberg");
        ui.View.SendText("persuasion");
        ui.Press(Key.Enter);
        ui.WaitUntil(() => !ui.State.Catalogs[0].Loading.Peek());
        Assert.Equal(["Persuasion"], ui.Books());
        Assert.True(ui.Has("1 book for “persuasion”"));

        // The library's shelves are a click away, and the catalog keeps its place.
        ui.Show("All Books");
        Assert.True(ui.Has("No Books Yet") && ui.Has("Add EPUB books or a folder of them, or open one with Books."));
        ui.Show("Project Gutenberg");
        Assert.Equal(["Persuasion"], ui.Books());
    }

    [Fact]
    public void What_the_library_doesnt_have_is_looked_for_in_a_catalog_with_the_same_words()
    {
        var catalog = new Catalog();
        using var ui = Open(Library, catalog);
        ui.Click("Search Library");
        ui.View.SendText("persuasion ");
        ui.Frames();
        Assert.True(ui.Has("No books in your library"));
        // Nothing is asked of a catalog while only the library is searched.
        Assert.Empty(catalog.Asked);

        ui.Click("Search Project Gutenberg for “persuasion”");
        ui.WaitUntil(() => !ui.State.Catalogs[0].Loading.Peek());
        Assert.Equal(["Persuasion"], ui.Books());
        Assert.True(ui.Has("1 book for “persuasion”"));
        // Searched for at once, not after what the catalog features; the words move to the catalog's own box.
        Assert.Single(catalog.Asked);
        Assert.Equal("persuasion", ui.State.Catalogs[0].Query.Peek());
        Assert.Equal("", ui.State.Search.Peek());
    }

    [Fact]
    public void The_dock_icon_shows_how_far_the_books_coming_are_the_computer_stays_awake_and_it_bounces_once_they_have_come()
    {
        var catalog = new Catalog { Gate = new SemaphoreSlim(0) };
        using var ui = Open(Library, catalog);
        var tile = ui.Platform.AppTile!;
        Assert.Null(tile.Progress);
        Assert.Empty(ui.Platform.SleepPreventions);
        ui.Show("Project Gutenberg");
        ui.WaitUntil(() => ui.Has("Get Emma"));
        ui.Click("Get Emma");
        ui.WaitUntil(() => tile.Progress == 0.5);
        Assert.Empty(tile.AttentionRequests);
        // The computer stays awake while the book comes (the screens may sleep).
        var awake = Assert.Single(ui.Platform.SleepPreventions);
        Assert.Equal(SleepPrevention.System, awake.What);
        Assert.False(awake.IsReleased);

        catalog.Gate.Release();
        ui.WaitUntil(() => ui.Has("Read Emma"));
        Assert.Null(tile.Progress);
        Assert.True(awake.IsReleased);
        // The Dock asks for the user once (the system bounces only while the app is behind another).
        Assert.Equal([AttentionRequest.Informational], tile.AttentionRequests);
    }

    [Fact]
    public void A_book_got_from_a_catalog_comes_into_the_library_and_reads()
    {
        var catalog = new Catalog();
        using var ui = Open(Library, catalog);
        ui.Show("Project Gutenberg");
        ui.WaitUntil(() => ui.Has("Get Emma"));

        ui.Click("Get Emma");
        ui.WaitUntil(() => ui.Has("Read Emma"));
        var book = Assert.Single(ui.State.Library.Peek()!.Books.Peek());
        Assert.Equal("Emma", book.Title);
        Assert.Equal(new Library.BookOrigin("gutenberg", "158"), book.Origin);
        // Nothing of the download is left beside the library.
        Assert.Empty(Directory.GetFiles(Path.Combine(Library, "Downloads")));

        ui.Click("Read Emma");
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        Assert.Equal("Emma", ui.State.Reading.Peek()!.Book.Title);
    }

    [Fact]
    public void A_download_shows_its_progress_and_a_click_stops_it()
    {
        var catalog = new Catalog { Gate = new SemaphoreSlim(0) };
        using var ui = Open(Library, catalog);
        ui.Show("Project Gutenberg");
        ui.WaitUntil(() => ui.Has("Get Emma"));
        ui.Click("Get Emma");
        // The catalog holds the download at half: the progress climbs to it as the bytes come, whatever it showed on the way.
        ui.WaitUntil(() => ui.Has("Stop getting Emma, 50% downloaded"));
        var stop = Assert.Single(ui.Nodes(), n => n.Label?.StartsWith("Stop getting Emma", StringComparison.Ordinal) == true);
        // The sidebar says a book is coming from the catalog.
        Assert.True(ui.Has("Project Gutenberg, 1 book coming"));
        // The ring half full round the square that stops it, and the count beside the catalog.
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "discover-coming-light");

        ui.Click(stop.Bounds.Center);
        ui.WaitUntil(() => ui.Has("Get Emma"));
        Assert.Empty(ui.State.Library.Peek()!.Books.Peek());
        Assert.True(ui.Has("Project Gutenberg"));
    }

    [Fact]
    public void A_catalog_that_cant_be_reached_says_so_and_is_tried_again()
    {
        var catalog = new Catalog { Down = true };
        using var ui = Open(Library, catalog);
        ui.Show("Project Gutenberg");
        ui.WaitUntil(() => !ui.State.Catalogs[0].Loading.Peek());
        Assert.True(ui.Has("Project Gutenberg couldn't be reached. Check the connection."));
        Assert.Empty(ui.Books());

        catalog.Down = false;
        ui.Click("Try Again");
        ui.WaitUntil(() => ui.State.Catalogs[0].Books.Peek().Count == 3 && !ui.State.Catalogs[0].Loading.Peek());
        Assert.False(ui.Has("Project Gutenberg couldn't be reached. Check the connection."));
        Assert.Equal(["Emma", "Moby Dick", "Pride and Prejudice"], ui.Books());
    }

    [Fact]
    public void A_catalogs_book_has_its_details_and_can_be_got_from_them()
    {
        var catalog = new Catalog();
        using var ui = Open(Library, catalog);
        ui.Show("Project Gutenberg");
        ui.WaitUntil(() => ui.Has("About Emma"));
        ui.Click("About Emma");
        _ = ui.Find("About Emma", AccessibilityRole.Dialog);
        Assert.True(ui.Has("A novel about Emma."));
        Assert.True(ui.Has("English"));
        ui.Click("Get Emma");
        ui.WaitUntil(() => ui.Has("Read Emma"));
        ui.Press(Key.Escape);
        Assert.DoesNotContain(ui.Nodes(), n => n.Role == AccessibilityRole.Dialog);
    }

    [Fact]
    public void The_buttons_on_a_row_of_a_catalog_are_level_and_a_failed_download_stays_in_its_cell_and_says_why_in_its_details()
    {
        const string Frankenstein = "Frankenstein; Or, The Modern Prometheus";
        var catalog = new Catalog { Refusing = true };
        using var ui = Open(Library, catalog);
        ui.Show("Project Gutenberg");
        ui.WaitUntil(() => ui.Has($"Get {Frankenstein}") && ui.Has("Get Emma"));
        ui.Click($"Get {Frankenstein}");
        ui.WaitUntil(() => ui.Has($"Try again to get {Frankenstein}"));

        // Level, though one title takes two lines and another one, and the refusal under one of them.
        var buttons = new[] { "Get Emma", "Get Moby Dick", $"Try again to get {Frankenstein}" }.Select(name => ui.Find(name).Bounds).ToArray();
        Assert.All(buttons, b => Assert.Equal(buttons[0].Y, b.Y));
        var said = Assert.Single(ui.Nodes(), n => n.Label?.StartsWith("Failed: ", StringComparison.Ordinal) == true);
        Assert.Equal("Failed: The server sent a web page instead of the book.", said.Label);
        Assert.InRange(said.Bounds.Y, buttons[2].Y, buttons[2].Bottom);
        Assert.True(said.Bounds.Right <= ui.Find($"About {Frankenstein}").Bounds.Right + 0.5f, $"{said.Bounds} runs out of its cell.");
        // The row below starts under the buttons, with room between.
        ui.WaitUntil(() => ui.Has("About Pride and Prejudice"));
        var below = ui.Find("About Pride and Prejudice").Bounds;
        var button = ui.Find("Get Emma").Bounds;
        Assert.True(below.Y >= button.Bottom + 16, $"The next row at {below.Y} is close under the buttons ending at {button.Bottom}.");
        ui.WaitUntil(() => ui.State.RemoteCovers.Running == 0 && ui.State.RemoteCovers.Waiting == 0 && !ui.State.Catalogs[0].Loading.Peek());
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "discover-refused-light");

        // The details say why, beside Try Again.
        ui.Click($"About {Frankenstein}");
        _ = ui.Find($"About {Frankenstein}", AccessibilityRole.Dialog);
        Assert.True(ui.Has("The server sent a web page instead of the book."));
        Assert.True(ui.Has($"Try again to get {Frankenstein}"));
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void A_catalog_looks_right_in_either_appearance(ColorScheme scheme)
    {
        var catalog = new Catalog();
        using var ui = Open(Library, catalog, scheme);
        ui.Show("Project Gutenberg");
        ui.WaitUntil(() => ui.State.Catalogs[0].Books.Peek().Count == 3 && !ui.State.Catalogs[0].Loading.Peek()
            && ui.State.RemoteCovers.Running == 0 && ui.State.RemoteCovers.Waiting == 0);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"discover-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
