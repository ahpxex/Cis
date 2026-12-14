using System.Net;
using Cis.Testing;

namespace Cis.Books.Tests.Online;

/// <summary>
/// Gutendex in memory, answering as its documentation describes: two pages of popular books (Emma and Moby Dick, then
/// Pride and Prejudice), a search for "persuasion" (Persuasion), covers for some, each book's EPUB. While
/// <see cref="Down"/>, nothing can be reached; with a <see cref="Gate"/>, an EPUB stops halfway until it is let through.
/// </summary>
internal sealed class Gutendex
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
}
