using System.Net;
using Cis.Books.Library;
using Cis.Books.Online;
using Cis.Platform.Headless;

namespace Cis.Books.Tests.Online;

/// <summary>
/// A download from a real server, if CIS_BOOKS_LIVE_EPUB gives an EPUB's address (one a person could download, as from
/// a Project Gutenberg mirror: https://gutenberg.pglaf.org/cache/epub/1952/pg1952-images-3.epub). The connection is
/// cut a third of the way, as a network drops, and the download carried on: the server must take the range and the
/// validator the app remembered. Two requests, as the app would make; nothing runs unless the address is given.
/// </summary>
public sealed class LiveDownloadTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-live-");
    private readonly HeadlessPlatform _platform = new(new HeadlessOptions());
    private BookLibrary? _library;

    [Fact]
    public void A_real_servers_book_comes_in_after_the_connection_is_cut_partway_and_the_download_carried_on()
    {
        var address = Environment.GetEnvironmentVariable("CIS_BOOKS_LIVE_EPUB");
        Assert.SkipWhen(string.IsNullOrEmpty(address), "CIS_BOOKS_LIVE_EPUB gives no book's address.");
        using var network = new Cutting(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All });
        using var http = new HttpClient(network) { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(AppState.UserAgent);
        _library = Wait(BookLibrary.Open(Path.Combine(_folder.FullName, "Library"), _platform.Dispatcher));
        var downloads = new Downloads(http, _library, _platform.Dispatcher, Path.Combine(_folder.FullName, "Downloads"));
        var book = new CatalogBook("live", address!, "A book", [], null, null, new Uri(address!), null);

        Download? download = null;
        _platform.Dispatcher.Post(() => download = downloads.Get(book));
        _platform.RunUntil(() => download is { Active: false });
        Assert.Equal(DownloadStatus.Failed, download!.Status.Peek());
        Assert.Equal("The connection was lost. Try again to carry on.", download.Problem.Peek());

        _platform.Dispatcher.Post(() => downloads.Get(book));
        _platform.RunUntil(() => download.Status.Peek() is DownloadStatus.Done or DownloadStatus.Failed);
        Assert.True(download.Status.Peek() == DownloadStatus.Done, download.Problem.Peek());
        Assert.NotEqual("A book", download.Added.Peek()!.Title);

        Assert.Equal(2, network.Exchanges.Count);
        var (first, firstStatus, cut) = network.Exchanges[0];
        var (second, secondStatus, _) = network.Exchanges[1];
        Assert.Equal(HttpStatusCode.OK, firstStatus);
        Assert.Null(first.Headers.Range);
        // Carried on from where the cut left it, with the validator the first answer gave: the rest only.
        Assert.Equal(HttpStatusCode.PartialContent, secondStatus);
        Assert.Equal(cut, second.Headers.Range!.Ranges.Single().From);
        Assert.NotNull(second.Headers.IfRange);
        Wait(downloads.Close());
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

    public void Dispose()
    {
        if (_library is { } library) Wait(library.Close());
        _folder.Delete(recursive: true);
    }

    /// <summary>The network, cutting the first answer's body a third of the way through; keeps each request, its status and where its body was cut.</summary>
    private sealed class Cutting(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public List<(HttpRequestMessage Request, HttpStatusCode Status, long Cut)> Exchanges { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            lock (Exchanges)
            {
                var first = Exchanges.Count == 0;
                var cut = first && response.Content.Headers.ContentLength is { } length ? length / 3 : -1;
                Exchanges.Add((request, response.StatusCode, cut));
                if (cut > 0)
                {
                    var content = new StreamContent(new CutStream(response.Content.ReadAsStream(cancellationToken), cut));
                    foreach (var header in response.Content.Headers) content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    response.Content = content;
                }
            }
            return response;
        }
    }

    /// <summary>A body that ends in a reset connection after <paramref name="cut"/> bytes.</summary>
    private sealed class CutStream(Stream inner, long cut) : Stream
    {
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= cut) throw new IOException("The connection was reset.");
            var read = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, cut - _position)], cancellationToken);
            _position += read;
            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
