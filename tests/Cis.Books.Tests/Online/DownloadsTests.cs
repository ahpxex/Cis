using System.Net;
using System.Net.Http.Headers;
using Cis.Books.Library;
using Cis.Books.Online;
using Cis.Platform.Headless;

namespace Cis.Books.Tests.Online;

/// <summary>Downloading books from a catalog: progress, stopping, carrying on, and what a server can get wrong.</summary>
public sealed class DownloadsTests : IDisposable
{
    private static readonly Uri s_url = new("https://books.example/emma.epub");

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-downloads-");
    private readonly HeadlessPlatform _platform = new(new HeadlessOptions { StartTime = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero) });
    private readonly List<BookLibrary> _libraries = [];

    private string Parts => Path.Combine(_folder.FullName, "Downloads");

    private static readonly CatalogBook s_emma = new("ebooks", "emma", "Emma", ["Jane Austen"], "en", null, s_url, null);

    private static byte[] Epub(string title = "Emma")
    {
        var builder = new EpubBuilder { Title = title, Identifier = title };
        // Long enough to come in several pieces.
        for (var i = 0; i < 12; i++) builder.Chapter($"Chapter {i + 1}", string.Concat(Enumerable.Repeat($"<p>{Guid.NewGuid()} {i}</p>", 200)));
        return builder.Build();
    }

    private T Wait<T>(Task<T> task)
    {
        _platform.RunUntil(() => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    private (BookLibrary Library, Downloads Downloads) Open(HttpMessageHandler server, int concurrency = 2, long maxBytes = Downloads.DefaultMaxBytes,
        TimeSpan? timeout = null)
    {
        var library = Wait(BookLibrary.Open(Path.Combine(_folder.FullName, "Library"), _platform.Dispatcher));
        _libraries.Add(library);
        var http = new HttpClient(server, disposeHandler: false);
        if (timeout is { } limit) http.Timeout = limit;
        return (library, new Downloads(http, library, _platform.Dispatcher, Parts, concurrency, maxBytes, TimeSpan.FromSeconds(30)));
    }

    /// <summary>
    /// Calls the downloads as the app does: on the UI thread with the dispatcher as its synchronization context (posted
    /// work), so what they do after an <c>await</c> carries on there too.
    /// </summary>
    private T App<T>(Func<T> call)
    {
        var result = default(T)!;
        _platform.Dispatcher.Post(() => result = call());
        _platform.RunPending();
        return result;
    }

    private void App(Action call) => App(() =>
    {
        call();
        return true;
    });

    private void WaitFor(Download download, params DownloadStatus[] statuses) => _platform.RunUntil(() => statuses.Contains(download.Status.Peek()));

    [Fact]
    public void A_book_comes_into_the_library_from_its_catalog_with_its_progress_told_on_the_way()
    {
        var data = Epub();
        using var server = new FileServer(data);
        var (library, downloads) = Open(server);
        server.PauseAt = data.Length / 2;
        var download = App(() => downloads.Get(s_emma));
        var seen = new List<long>();
        bool Look(params DownloadStatus[] statuses)
        {
            if (seen.Count == 0 || seen[^1] != download.Received.Peek()) seen.Add(download.Received.Peek());
            return statuses.Contains(download.Status.Peek());
        }
        // Halfway, what came and how much is coming are told.
        _platform.RunUntil(() => Look() || download.Received.Peek() == data.Length / 2);
        Assert.Equal(DownloadStatus.Downloading, download.Status.Peek());
        Assert.Equal(data.Length, download.Total.Peek());
        Assert.Equal(0.5, download.Fraction, 2);
        server.Resume.Release();
        _platform.RunUntil(() => Look(DownloadStatus.Done, DownloadStatus.Failed));
        Assert.Equal(DownloadStatus.Done, download.Status.Peek());
        Assert.Null(download.Problem.Peek());
        Assert.Equal(data.Length, download.Total.Peek());
        Assert.Contains(data.Length / 2L, seen);
        Assert.Equal(data.Length, seen[^1]);
        Assert.Equal(seen.Order(), seen);

        var book = download.Added.Peek()!;
        Assert.Equal("Emma", book.Title);
        Assert.Equal(new BookOrigin("ebooks", "emma"), book.Origin);
        Assert.Contains(book, library.Books.Peek());
        // Nothing is left beside the library.
        Assert.Empty(Directory.GetFiles(Parts));
        // Asked for again, it is the same download.
        Assert.Same(download, App(() => downloads.Get(s_emma)));
        Assert.Same(download, downloads.Find(s_emma));
        Assert.Equal([download], downloads.All.Peek());
    }

    [Fact]
    public void Stopped_by_the_user_what_came_is_thrown_away_and_asking_again_starts_over()
    {
        var data = Epub();
        using var server = new FileServer(data) { Stall = true, CutAt = data.Length / 2 };
        var (_, downloads) = Open(server);
        var download = App(() => downloads.Get(s_emma));
        _platform.RunUntil(() => download.Received.Peek() >= data.Length / 2);
        App(() => downloads.Cancel(download));
        WaitFor(download, DownloadStatus.Canceled);
        Assert.Empty(Directory.GetFiles(Parts));

        server.Stall = false;
        server.CutAt = null;
        Assert.Same(download, App(() => downloads.Get(s_emma)));
        WaitFor(download, DownloadStatus.Done, DownloadStatus.Failed);
        Assert.Equal(DownloadStatus.Done, download.Status.Peek());
        // From the start: no range asked for.
        Assert.Null(server.Requests[^1].Range);
    }

    [Fact]
    public void A_connection_lost_partway_is_carried_on_from_where_it_got_to_if_the_file_is_the_same()
    {
        var data = Epub();
        using var server = new FileServer(data) { CutAt = data.Length / 3 };
        var (_, downloads) = Open(server);
        var download = App(() => downloads.Get(s_emma));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.Equal(DownloadStatus.Failed, download.Status.Peek());
        Assert.Equal("The connection was lost. Try again to carry on.", download.Problem.Peek());

        server.CutAt = null;
        App(() => downloads.Get(s_emma));
        WaitFor(download, DownloadStatus.Done, DownloadStatus.Failed);
        Assert.Equal(DownloadStatus.Done, download.Status.Peek());
        var resumed = server.Requests[^1];
        Assert.Equal(data.Length / 3, resumed.Range!.Ranges.Single().From);
        Assert.Equal(server.ETag, resumed.IfRange!.EntityTag!.ToString());
        // Only the rest was sent the second time.
        Assert.Equal(data.Length - (data.Length / 3), server.SentLast);
        Assert.Equal("Emma", download.Added.Peek()!.Title);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void A_server_that_ignores_the_range_or_whose_file_changed_sends_it_whole_and_it_starts_over(bool honorsRange, bool changes)
    {
        var data = Epub();
        using var server = new FileServer(data) { CutAt = data.Length / 2, HonorsRange = honorsRange };
        var (_, downloads) = Open(server);
        var download = App(() => downloads.Get(s_emma));
        WaitFor(download, DownloadStatus.Failed);

        server.CutAt = null;
        if (changes) server.Replace(Epub("Emma, revised"), "\"v2\"");
        App(() => downloads.Get(s_emma));
        WaitFor(download, DownloadStatus.Done, DownloadStatus.Failed);
        Assert.Equal(DownloadStatus.Done, download.Status.Peek());
        Assert.Equal(server.Data.Length, server.SentLast);
        Assert.Equal(changes ? "Emma, revised" : "Emma", download.Added.Peek()!.Title);
    }

    [Fact]
    public void A_range_the_server_refuses_starts_the_download_over()
    {
        var data = Epub();
        using var server = new FileServer(data) { CutAt = data.Length / 2 };
        var (_, downloads) = Open(server);
        var download = App(() => downloads.Get(s_emma));
        WaitFor(download, DownloadStatus.Failed);
        server.CutAt = null;
        server.RefuseRanges = true;
        App(() => downloads.Get(s_emma));
        WaitFor(download, DownloadStatus.Done, DownloadStatus.Failed);
        Assert.Equal(DownloadStatus.Done, download.Status.Peek());
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, server.Answers[^2]);
        Assert.Null(server.Requests[^1].Range);
    }

    [Fact]
    public void A_part_whose_remembered_validator_is_damaged_starts_over()
    {
        var data = Epub();
        using var server = new FileServer(data) { CutAt = data.Length / 2 };
        var (_, downloads) = Open(server);
        var download = App(() => downloads.Get(s_emma));
        WaitFor(download, DownloadStatus.Failed);
        var validator = Directory.GetFiles(Parts, "*.validator").Single();
        File.WriteAllText(validator, $"{s_url.AbsoluteUri}\nnot a date");
        server.CutAt = null;
        App(() => downloads.Get(s_emma));
        WaitFor(download, DownloadStatus.Done, DownloadStatus.Failed);
        Assert.Equal(DownloadStatus.Done, download.Status.Peek());
        Assert.Null(server.Requests[^1].Range);
    }

    [Fact]
    public void A_server_that_never_answers_fails_once_the_client_gives_up()
    {
        using var server = new FileServer(Epub()) { Hang = true };
        var (_, downloads) = Open(server, timeout: TimeSpan.FromMilliseconds(50));
        var download = App(() => downloads.Get(s_emma));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.Equal("The server took too long to answer. Try again in a while.", download.Problem.Peek());
    }

    [Fact]
    public void What_isnt_the_whole_book_or_isnt_a_book_fails_with_why()
    {
        var data = Epub();
        // Shorter than it said.
        using var shortServer = new FileServer(data) { Truncate = 1000 };
        var (_, downloads) = Open(shortServer);
        var download = App(() => downloads.Get(s_emma));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.Equal("The download ended before the whole book came. Try again to carry on.", download.Problem.Peek());

        // A web page instead of the book.
        using var page = new FileServer("<html>Please sign in</html>"u8.ToArray()) { Type = "text/html" };
        (_, downloads) = Open(page);
        download = App(() => downloads.Get(s_emma with { SourceId = "page" }));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.Equal("The server sent a web page instead of the book.", download.Problem.Peek());

        // An XHTML page, as Standard Ebooks serves its pages, that goes nowhere.
        using var xhtml = new FileServer("<?xml version=\"1.0\"?><html xmlns=\"http://www.w3.org/1999/xhtml\"><p>Hello</p></html>"u8.ToArray())
        {
            Type = "application/xhtml+xml",
        };
        (_, downloads) = Open(xhtml);
        download = App(() => downloads.Get(s_emma with { SourceId = "xhtml" }));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.Equal("The server sent a web page instead of the book.", download.Problem.Peek());

        // Something that says it is an EPUB, and isn't: a page by its looks, or anything else.
        using var markup = new FileServer("\n  <!DOCTYPE html><html></html>"u8.ToArray());
        (_, downloads) = Open(markup);
        download = App(() => downloads.Get(s_emma with { SourceId = "markup" }));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.Equal("The server sent a web page instead of the book.", download.Problem.Peek());
        using var junk = new FileServer(new byte[5000]);
        (_, downloads) = Open(junk);
        download = App(() => downloads.Get(s_emma with { SourceId = "junk" }));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.Equal("The server sent something that isn't an EPUB book (it isn't a ZIP archive).", download.Problem.Peek());

        // A ZIP archive that isn't an EPUB: why it can't be read.
        using var zip = new FileServer(Zip());
        (_, downloads) = Open(zip);
        download = App(() => downloads.Get(s_emma with { SourceId = "zip" }));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.StartsWith("The book that came can't be read: ", download.Problem.Peek());
        Assert.Contains("container.xml", download.Problem.Peek(), StringComparison.Ordinal);

        // Gone from where the catalog says.
        using var gone = new FileServer(data) { Status = HttpStatusCode.NotFound };
        (_, downloads) = Open(gone);
        download = App(() => downloads.Get(s_emma with { SourceId = "gone" }));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.Equal("The book is no longer where the catalog says.", download.Problem.Peek());
    }

    /// <summary>A ZIP archive with one text file in it.</summary>
    private static byte[] Zip()
    {
        using var stream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(archive.CreateEntry("readme.txt").Open());
            writer.Write("Not a book.");
        }
        return stream.ToArray();
    }

    [Fact]
    public void A_download_page_that_starts_the_download_is_followed_once_to_the_file_on_the_same_host()
    {
        // As Standard Ebooks thanks those not signed in: an XHTML page refreshing to the file with a token.
        var data = Epub();
        using var server = new DownloadPageServer(data, "/emma.epub?download-token=1765400000.abc&amp;x=1");
        var (library, downloads) = Open(server.Files);
        var download = App(() => downloads.Get(s_emma with { Epub = new Uri("https://books.example/emma.epub?source=feed") }));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.Null(download.Problem.Peek());
        Assert.Equal(DownloadStatus.Done, download.Status.Peek());
        Assert.Equal("Emma", download.Added.Peek()!.Title);
        Assert.Single(library.Books.Peek());
        Assert.Equal(["https://books.example/emma.epub?source=feed", "https://books.example/emma.epub?download-token=1765400000.abc&x=1"], server.Asked);

        // Not to another host, nor from one page to another.
        using var elsewhere = new DownloadPageServer(data, "https://elsewhere.example/emma.epub?download-token=1");
        (_, downloads) = Open(elsewhere.Files);
        download = App(() => downloads.Get(s_emma with { SourceId = "elsewhere" }));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.Equal("The server sent a web page instead of the book.", download.Problem.Peek());
        Assert.Single(elsewhere.Asked);
        using var pages = new DownloadPageServer(data, "/emma.epub?again=1", pageAlways: true);
        (_, downloads) = Open(pages.Files);
        download = App(() => downloads.Get(s_emma with { SourceId = "pages" }));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.Equal("The server sent a web page instead of the book.", download.Problem.Peek());
        Assert.Equal(2, pages.Asked.Count);
    }

    [Fact]
    public void A_book_larger_than_allowed_is_refused_whether_the_server_says_its_size_or_not()
    {
        var data = Epub();
        using var told = new FileServer(data);
        var (_, downloads) = Open(told, maxBytes: data.Length - 1);
        var download = App(() => downloads.Get(s_emma));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.StartsWith("The book is larger than ", download.Problem.Peek(), StringComparison.Ordinal);

        using var untold = new FileServer(data) { SendLength = false };
        (_, downloads) = Open(untold, maxBytes: data.Length - 1);
        download = App(() => downloads.Get(s_emma with { SourceId = "untold" }));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.StartsWith("The book is larger than ", download.Problem.Peek(), StringComparison.Ordinal);
        // What came of it is thrown away.
        Assert.Empty(Directory.GetFiles(Parts));
    }

    [Fact]
    public void A_server_that_stops_sending_is_given_up_on_and_the_download_can_carry_on_later()
    {
        var data = Epub();
        using var server = new FileServer(data) { CutAt = data.Length / 2, Stall = true };
        var (_, downloads) = Open(server);
        var download = App(() => downloads.Get(s_emma));
        _platform.RunUntil(() => download.Received.Peek() >= data.Length / 2);
        // Still waiting: the clock hasn't moved.
        Assert.Equal(DownloadStatus.Downloading, download.Status.Peek());
        _platform.AdvanceTime(TimeSpan.FromSeconds(61));
        WaitFor(download, DownloadStatus.Failed, DownloadStatus.Done);
        Assert.Equal("The server stopped sending the book. Try again to carry on.", download.Problem.Peek());

        server.Stall = false;
        server.CutAt = null;
        App(() => downloads.Get(s_emma));
        WaitFor(download, DownloadStatus.Done, DownloadStatus.Failed);
        Assert.Equal(DownloadStatus.Done, download.Status.Peek());
        Assert.Equal(data.Length / 2, server.Requests[^1].Range!.Ranges.Single().From);
    }

    [Fact]
    public void Only_so_many_come_at_once_and_the_rest_wait_their_turn()
    {
        var data = Epub();
        using var server = new FileServer(data) { CutAt = data.Length / 2, Stall = true };
        var (_, downloads) = Open(server, concurrency: 1);
        var first = App(() => downloads.Get(s_emma));
        var second = App(() => downloads.Get(s_emma with { SourceId = "second" }));
        _platform.RunUntil(() => first.Received.Peek() > 0);
        Assert.Equal(DownloadStatus.Waiting, second.Status.Peek());
        // Stopping one that waits never starts it.
        App(() => downloads.Cancel(second));
        Assert.Equal(DownloadStatus.Canceled, second.Status.Peek());
        App(() => downloads.Cancel(first));
        WaitFor(first, DownloadStatus.Canceled);
        Assert.Single(server.Requests);
    }

    [Fact]
    public void Downloads_asked_for_together_go_forward_together_and_one_done_counts_whole_until_all_are()
    {
        var data = Epub();
        using var server = new FileServer(data) { PauseAt = data.Length / 2 };
        var (_, downloads) = Open(server, concurrency: 1);
        Assert.Null(App(() => downloads.Progress));
        var first = App(() => downloads.Get(s_emma));
        var second = App(() => downloads.Get(s_emma with { SourceId = "second" }));
        _platform.RunUntil(() => first.Received.Peek() == data.Length / 2);
        // Half of one, none of the other (waiting).
        Assert.Equal(0.25, App(() => downloads.Progress)!.Value, 3);

        server.Resume.Release();
        WaitFor(first, DownloadStatus.Done);
        _platform.RunUntil(() => second.Received.Peek() == data.Length / 2);
        // The first, done, still counts whole: the progress doesn't go back as it ends.
        Assert.Equal(0.75, App(() => downloads.Progress)!.Value, 3);
        server.Resume.Release();
        WaitFor(second, DownloadStatus.Done);
        Assert.Null(App(() => downloads.Progress));

        // Asked for once none is under way, a download is counted on its own.
        var third = App(() => downloads.Get(s_emma with { SourceId = "third" }));
        _platform.RunUntil(() => third.Received.Peek() == data.Length / 2);
        Assert.Equal(0.5, App(() => downloads.Progress)!.Value, 3);
        // One stopped no longer counts.
        var fourth = App(() => downloads.Get(s_emma with { SourceId = "fourth" }));
        Assert.Equal(0.25, App(() => downloads.Progress)!.Value, 3);
        App(() => downloads.Cancel(fourth));
        Assert.Equal(0.5, App(() => downloads.Progress)!.Value, 3);
        server.Resume.Release();
        WaitFor(third, DownloadStatus.Done);
        Assert.Null(App(() => downloads.Progress));
    }

    [Fact]
    public void Part_files_left_longer_than_a_week_are_deleted_when_downloads_start()
    {
        Directory.CreateDirectory(Parts);
        var old = Path.Combine(Parts, "old.epub.part");
        var recent = Path.Combine(Parts, "recent.epub.part");
        File.WriteAllBytes(old, [1, 2, 3]);
        File.WriteAllBytes(recent, [1, 2, 3]);
        var now = _platform.Dispatcher.Time.GetUtcNow().UtcDateTime;
        File.SetLastWriteTimeUtc(old, now - TimeSpan.FromDays(8));
        File.SetLastWriteTimeUtc(recent, now - TimeSpan.FromDays(1));
        using var server = new FileServer(Epub());
        _ = Open(server);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
    }

    public void Dispose()
    {
        foreach (var library in _libraries)
        {
            var closing = library.Close();
            _platform.RunUntil(() => closing.IsCompleted);
        }
        _folder.Delete(recursive: true);
    }

    /// <summary>
    /// A server with one file: it answers ranges with <c>If-Range</c> as HTTP says (or not), and can be told to drop
    /// the connection, stall, send less than it said, or send a web page.
    /// </summary>
    private sealed class FileServer(byte[] data) : HttpMessageHandler
    {
        public byte[] Data { get; private set; } = data;
        public string ETag { get; private set; } = "\"v1\"";
        public bool HonorsRange { get; set; } = true;
        public bool RefuseRanges { get; set; }
        public bool SendLength { get; set; } = true;
        public string Type { get; set; } = "application/epub+zip";
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        // The body stops there: the connection drops, or (with Stall) waits until the request is canceled.
        public int? CutAt { get; set; }
        public bool Stall { get; set; }
        // The body waits there until Resume is released.
        public int? PauseAt { get; set; }
        public SemaphoreSlim Resume { get; } = new(0);
        // The body ends there, though the length said more.
        public int? Truncate { get; set; }
        public List<HttpRequestHeaders> Requests { get; } = [];
        public List<HttpStatusCode> Answers { get; } = [];
        public long SentLast { get; private set; }

        // Never answers, until the request is canceled.
        public bool Hang { get; set; }

        public void Replace(byte[] data, string etag) => (Data, ETag) = (data, etag);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add(request.Headers);
            if (Hang) await Task.Delay(Timeout.Infinite, cancellationToken);
            var response = Answer(request);
            Answers.Add(response.StatusCode);
            return response;
        }

        private HttpResponseMessage Answer(HttpRequestMessage request)
        {
            if (Status != HttpStatusCode.OK) return new HttpResponseMessage(Status);
            var start = 0L;
            var partial = false;
            if (request.Headers.Range?.Ranges.SingleOrDefault()?.From is { } from && HonorsRange)
            {
                if (RefuseRanges)
                {
                    RefuseRanges = false;
                    return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
                }
                var condition = request.Headers.IfRange?.EntityTag?.ToString();
                if (condition is null || condition == ETag)
                {
                    start = from;
                    partial = true;
                }
            }
            var length = Data.Length - start;
            SentLast = Math.Min(length, Truncate ?? long.MaxValue);
            var body = new ScriptedStream(Data, (int)start, CutAt, Stall, Truncate, PauseAt, Resume);
            var content = new StreamContent(body);
            content.Headers.ContentType = new MediaTypeHeaderValue(Type);
            if (SendLength) content.Headers.ContentLength = length;
            if (partial) content.Headers.ContentRange = new ContentRangeHeaderValue(start, Data.Length - 1, Data.Length);
            var response = new HttpResponseMessage(partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = content };
            response.Headers.ETag = EntityTagHeaderValue.Parse(ETag);
            return response;
        }
    }

    /// <summary>
    /// A server that answers a request without a token (or every request, with <c>pageAlways</c>) with a download page
    /// refreshing to <c>refresh</c>, and one with a token with the file.
    /// </summary>
    private sealed class DownloadPageServer(byte[] data, string refresh, bool pageAlways = false) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        public HttpMessageHandler Files => this;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            lock (Asked) Asked.Add(uri.ToString());
            if (pageAlways || !uri.Query.Contains("download-token", StringComparison.Ordinal))
            {
                var page = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!DOCTYPE html>\n<html xmlns=\"http://www.w3.org/1999/xhtml\"><head>"
                    + $"<meta charset=\"utf-8\"/><title>Your Download Has Started!</title><meta http-equiv=\"refresh\" content=\"0; url={refresh}\" />"
                    + "</head><body><h1>Your Download Has Started!</h1></body></html>";
                var content = new StringContent(page);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/xhtml+xml") { CharSet = "utf-8" };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content, RequestMessage = request });
            }
            var file = new ByteArrayContent(data);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/epub+zip");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = file, RequestMessage = request });
        }
    }

    /// <summary>A body sent a few kilobytes at a time from <c>start</c>, that may drop, stall, pause or end early.</summary>
    private sealed class ScriptedStream(byte[] data, int start, int? cutAt, bool stall, int? truncate, int? pauseAt, SemaphoreSlim resume) : Stream
    {
        private bool _paused;
        private readonly int _end = truncate is { } t ? Math.Min(data.Length, start + t) : data.Length;
        private int _position = start;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            var end = _end;
            if (cutAt is { } cut && _position >= cut)
            {
                if (stall) await Task.Delay(Timeout.Infinite, cancellationToken);
                throw new IOException("The connection was reset.");
            }
            if (pauseAt is { } pause && !_paused)
            {
                if (_position >= pause)
                {
                    _paused = true;
                    await resume.WaitAsync(cancellationToken);
                }
                else
                {
                    end = Math.Min(end, pause);
                }
            }
            if (cutAt is { } c) end = Math.Min(end, c);
            var count = Math.Min(Math.Min(buffer.Length, 4096), end - _position);
            if (count <= 0) return cutAt is not null && _position < data.Length ? await ReadAsync(buffer, cancellationToken) : 0;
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
