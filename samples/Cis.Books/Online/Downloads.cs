using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Cis.Books.Epub;
using Cis.Books.Library;
using Cis.Reactive;
using Cis.Threading;

namespace Cis.Books.Online;

public enum DownloadStatus
{
    /// <summary>Waiting for others to finish first.</summary>
    Waiting,

    /// <summary>Its file is coming.</summary>
    Downloading,

    /// <summary>Its file is here, and is being checked and added to the library.</summary>
    Adding,

    /// <summary>In the library (<see cref="Download.Added"/>).</summary>
    Done,

    /// <summary>It stopped, for the reason in <see cref="Download.Problem"/>; trying again carries on from where it got to, if the server can.</summary>
    Failed,

    /// <summary>The user stopped it; what had come was thrown away.</summary>
    Canceled,
}

/// <summary>A book coming from a catalog into the library. Its signals change on the UI thread.</summary>
public sealed class Download
{
    internal Download(CatalogBook book) => Book = book;

    public CatalogBook Book { get; }

    public Signal<DownloadStatus> Status { get; } = new(DownloadStatus.Waiting);

    /// <summary>How many bytes of the file have come.</summary>
    public Signal<long> Received { get; } = new(0);

    /// <summary>How large the file is, once the server says.</summary>
    public Signal<long?> Total { get; } = new(null);

    /// <summary>Why it failed, in words for the user.</summary>
    public Signal<string?> Problem { get; } = new(null);

    /// <summary>The book in the library, once it is there.</summary>
    public Signal<Book?> Added { get; } = new(null);

    /// <summary>How much of it has come, from 0 to 1; 0 while the size isn't known.</summary>
    public double Fraction => Total.Value is > 0 and var total ? Math.Clamp((double)Received.Value / total, 0, 1) : 0;

    /// <summary>Whether it is waiting, coming or being added.</summary>
    public bool Active => Status.Value is DownloadStatus.Waiting or DownloadStatus.Downloading or DownloadStatus.Adding;

    internal CancellationTokenSource? Cancellation { get; set; }

    internal bool CanceledByUser { get; set; }

    internal bool Stalled { get; set; }

    // Bumped by the download's thread whenever anything arrives; the UI thread's watchdog compares it.
    internal long Progress;

    // The latest progress from the download's thread, and whether an update of the signals waits on the UI thread.
    internal long LatestReceived;
    internal long LatestTotal = -1;
    internal int ReportPending;
}

/// <summary>
/// Books downloaded from the catalogs into the library: a few at a time, with their progress, and stopped by the user
/// or by a server that stops sending.
/// </summary>
/// <remarks>
/// <para>
/// A file comes into a part file beside the library (on its disk, so it is moved, not copied, if it can be) named for
/// the book. If the download fails partway the part is kept with the server's validator (its ETag, or the time it was
/// last modified), and trying again asks for the rest of it if the file hasn't changed since (an HTTP range request
/// with <c>If-Range</c>); a server that sends the whole file instead, or says the range is wrong, has it start again.
/// Part files left from a run that ended are deleted after a week.
/// </para>
/// <para>
/// What comes is trusted no more than a book picked from the disk: it is at most so large, must be all the
/// server said it would be, must be a ZIP archive, and is added through <see cref="BookLibrary.Import"/>, which opens it
/// as an EPUB and copies it in whole or not at all. A web page sent instead (HTML or XHTML) fails, unless it is a
/// download page that starts the download as a browser shows it, by a refresh to the file on the same host: that is
/// followed once (<see cref="WebPages"/>). A server that sends
/// nothing for a while (<see cref="DefaultStallTimeout"/>) is given up on; the time is the dispatcher's.
/// </para>
/// </remarks>
public sealed class Downloads
{
    /// <summary>The largest file downloaded, unless told otherwise.</summary>
    public const long DefaultMaxBytes = 256L << 20;

    /// <summary>How long a server may send nothing before the download is given up on, unless told otherwise.</summary>
    public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long a part file left from an earlier run is kept.</summary>
    public static readonly TimeSpan PartLifetime = TimeSpan.FromDays(7);

    private const string PartExtension = ".epub.part";
    private const string ValidatorExtension = ".epub.part.validator";

    private readonly HttpClient _http;
    private readonly BookLibrary _library;
    private readonly Dispatcher _dispatcher;
    private readonly string _folder;
    private readonly int _concurrency;
    private readonly long _maxBytes;
    private readonly TimeSpan _stallTimeout;
    private readonly Dictionary<(string Source, string Id), Download> _downloads = new();
    private readonly List<Download> _waiting = new();
    // The downloads asked for since none was under way, which the progress counts together.
    private readonly ReactiveList<Download> _together = new();
    private readonly HashSet<Task> _running = new();
    private bool _closed;

    /// <param name="folder">Where part files are kept: a folder of their own, on the library's disk.</param>
    /// <param name="maxBytes">The largest file downloaded (<see cref="DefaultMaxBytes"/>).</param>
    /// <param name="stallTimeout">How long a server may send nothing (<see cref="DefaultStallTimeout"/>).</param>
    public Downloads(HttpClient http, BookLibrary library, Dispatcher dispatcher, string folder, int concurrency = 2, long maxBytes = DefaultMaxBytes,
        TimeSpan? stallTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(concurrency);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        _maxBytes = maxBytes;
        _stallTimeout = stallTimeout ?? DefaultStallTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_stallTimeout, TimeSpan.Zero, nameof(stallTimeout));
        _http = http;
        _library = library;
        _dispatcher = dispatcher;
        _folder = folder;
        _concurrency = concurrency;
        Directory.CreateDirectory(folder);
        Sweep();
    }

    /// <summary>Every download asked for since the library opened, the latest last. Reactive.</summary>
    public ReactiveList<Download> All { get; } = new();

    /// <summary>
    /// How far the downloads asked for together are, from 0 to 1, while any of them is under way; null while none is.
    /// Those asked for together are the ones asked for since none was under way: each counts the same (sizes come only
    /// as each starts), one done counts as whole, and one that failed or was stopped no longer counts, so the progress
    /// doesn't go back as one ends. Reactive.
    /// </summary>
    public double? Progress
    {
        get
        {
            var counted = 0;
            var sum = 0.0;
            var underWay = false;
            foreach (var download in _together)
            {
                switch (download.Status.Value)
                {
                    case DownloadStatus.Done:
                        sum += 1;
                        counted++;
                        break;
                    case DownloadStatus.Adding:
                        sum += 1;
                        counted++;
                        underWay = true;
                        break;
                    case DownloadStatus.Waiting or DownloadStatus.Downloading:
                        sum += download.Fraction;
                        counted++;
                        underWay = true;
                        break;
                }
            }
            return underWay ? sum / counted : null;
        }
    }

    /// <summary>The download of <paramref name="book"/>, if one was asked for.</summary>
    public Download? Find(CatalogBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        return _downloads.GetValueOrDefault((book.Source, book.SourceId));
    }

    /// <summary>
    /// Downloads <paramref name="book"/> into the library: starts it, or if it was asked for before, gives that download
    /// (starting it again if it failed or was stopped).
    /// </summary>
    public Download Get(CatalogBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_downloads.TryGetValue((book.Source, book.SourceId), out var download))
        {
            if (download.Status.Peek() is DownloadStatus.Failed or DownloadStatus.Canceled) Queue(download);
            return download;
        }
        download = new Download(book);
        _downloads.Add((book.Source, book.SourceId), download);
        All.Add(download);
        Queue(download);
        return download;
    }

    /// <summary>Stops <paramref name="download"/> and throws away what came; nothing happens once it is being added.</summary>
    public void Cancel(Download download)
    {
        ArgumentNullException.ThrowIfNull(download);
        switch (download.Status.Peek())
        {
            case DownloadStatus.Waiting:
                _waiting.Remove(download);
                Discard(download.Book);
                download.Status.Value = DownloadStatus.Canceled;
                break;
            case DownloadStatus.Downloading:
                download.CanceledByUser = true;
                download.Cancellation?.Cancel();
                break;
        }
    }

    /// <summary>Stops every download (what came so far is kept to carry on from), and completes once they have stopped.</summary>
    public Task Close()
    {
        _closed = true;
        foreach (var download in _waiting) download.Status.Value = DownloadStatus.Failed;
        _waiting.Clear();
        foreach (var download in _downloads.Values) download.Cancellation?.Cancel();
        return Task.WhenAll(_running);
    }

    private void Queue(Download download)
    {
        var together = _together.Peek();
        if (!together.Any(d => d.Status.Peek() is DownloadStatus.Waiting or DownloadStatus.Downloading or DownloadStatus.Adding)) _together.Clear();
        if (!together.Contains(download)) _together.Add(download);
        download.Problem.Value = null;
        download.Status.Value = DownloadStatus.Waiting;
        _waiting.Add(download);
        Pump();
    }

    private void Pump()
    {
        while (!_closed && _running.Count < _concurrency && _waiting.Count > 0)
        {
            var download = _waiting[0];
            _waiting.RemoveAt(0);
            var task = Run(download);
            _running.Add(task);
            _ = task.ContinueWith(done => _dispatcher.Post(() =>
            {
                _running.Remove(done);
                Pump();
            }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            _ = _dispatcher.Observe(task);
        }
    }

    private async Task Run(Download download)
    {
        using var cancellation = new CancellationTokenSource();
        download.Cancellation = cancellation;
        download.CanceledByUser = false;
        download.Stalled = false;
        download.Received.Value = 0;
        download.Total.Value = null;
        download.Status.Value = DownloadStatus.Downloading;
        var watchdog = Watch(download, cancellation);
        string? problem;
        try
        {
            problem = await _dispatcher.Complete(Task.Run(() => Fetch(download, cancellation.Token)));
        }
        finally
        {
            watchdog.Dispose();
            download.Cancellation = null;
        }
        if (download.CanceledByUser)
        {
            Discard(download.Book);
            download.Status.Value = DownloadStatus.Canceled;
            return;
        }
        if (problem is not null || _closed)
        {
            download.Problem.Value = problem ?? "The download stopped when the library closed.";
            download.Status.Value = DownloadStatus.Failed;
            return;
        }
        download.Status.Value = DownloadStatus.Adding;
        try
        {
            var book = await _library.Import(PartPath(download.Book), new BookOrigin(download.Book.Source, download.Book.SourceId));
            Discard(download.Book);
            download.Added.Value = book;
            download.Status.Value = DownloadStatus.Done;
        }
        catch (InvalidBookException ex)
        {
            Discard(download.Book);
            download.Problem.Value = $"The book that came can't be read: {ex.Message}";
            download.Status.Value = DownloadStatus.Failed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            download.Problem.Value = $"The book couldn't be added to the library: {ex.Message}";
            download.Status.Value = DownloadStatus.Failed;
        }
    }

    /// <summary>
    /// On the UI thread, every stall timeout: if nothing came since the last look, stops the download.
    /// Disposing it stops watching.
    /// </summary>
    private Watchdog Watch(Download download, CancellationTokenSource cancellation)
    {
        var watch = new Watchdog();
        var seen = Interlocked.Read(ref download.Progress);
        void Look()
        {
            if (watch.Stopped) return;
            var now = Interlocked.Read(ref download.Progress);
            if (now == seen)
            {
                download.Stalled = true;
                cancellation.Cancel();
                return;
            }
            seen = now;
            watch.Timer = _dispatcher.PostDelayed(_stallTimeout, Look);
        }
        watch.Timer = _dispatcher.PostDelayed(_stallTimeout, Look);
        return watch;
    }

    /// <summary>Brings the book's file into its part file, off the UI thread; null when it is all there, or why it isn't.</summary>
    private async Task<string?> Fetch(Download download, CancellationToken cancellation)
    {
        var book = download.Book;
        var part = PartPath(book);
        var validatorPath = ValidatorPath(book);
        try
        {
            // At most three times: once more from the start if the server refuses the range asked for, and once on from a
            // download page.
            var address = book.Epub;
            var followed = false;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var have = File.Exists(part) ? new FileInfo(part).Length : 0;
                var validator = have > 0 ? ReadValidator(validatorPath, book.Epub) : null;
                if (validator is null) have = 0;
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                if (have > 0)
                {
                    request.Headers.Range = new RangeHeaderValue(have, null);
                    request.Headers.IfRange = validator;
                }
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
                Interlocked.Increment(ref download.Progress);
                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    Discard(book);
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    return response.StatusCode switch
                    {
                        HttpStatusCode.NotFound or HttpStatusCode.Gone => "The book is no longer where the catalog says.",
                        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The server asks for an account to download the book.",
                        HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable => "The server is busy. Try again in a while.",
                        _ => $"The server answered with an error ({(int)response.StatusCode}).",
                    };
                }
                if (WebPages.IsPage(response.Content.Headers.ContentType))
                {
                    // A download page goes on to the file as a browser would, once; any other page is a refusal.
                    if (!followed && await Page(response, cancellation).ConfigureAwait(false) is { } page
                        && WebPages.Continuation(page, response.RequestMessage?.RequestUri ?? address, book.Epub) is { } next)
                    {
                        followed = true;
                        address = next;
                        continue;
                    }
                    Discard(book);
                    return "The server sent a web page instead of the book.";
                }
                long start;
                long? total;
                if (response.StatusCode == HttpStatusCode.PartialContent)
                {
                    // The rest of the file, from where the part ends; anything else isn't the rest of it.
                    var range = response.Content.Headers.ContentRange;
                    if (have == 0 || range?.From != have)
                    {
                        Discard(book);
                        continue;
                    }
                    start = have;
                    total = range.Length;
                }
                else
                {
                    // The whole file: the server ignored the range, or the file changed since.
                    start = 0;
                    total = response.Content.Headers.ContentLength;
                }
                if (total > _maxBytes) return TooLarge();
                // Remembered first, so a download that fails partway can carry on.
                WriteValidator(validatorPath, book.Epub, response);
                Report(download, start, total);
                await Copy(download, response.Content, part, start, total, cancellation).ConfigureAwait(false);
                var length = new FileInfo(part).Length;
                if (total is { } expected && length != expected) return "The download ended before the whole book came. Try again to carry on.";
                if (length == 0) return "The server sent nothing.";
                // An EPUB is a ZIP archive; what isn't one is said for what it looks like.
                var head = Start(part);
                if (head.AsSpan().StartsWith("PK\u0003\u0004"u8)) return null;
                Discard(book);
                return WebPages.LooksLikeMarkup(head)
                    ? "The server sent a web page instead of the book."
                    : "The server sent something that isn't an EPUB book (it isn't a ZIP archive).";
            }
            return "The server wouldn't send the book.";
        }
        catch (OperationCanceledException) when (download.Stalled)
        {
            return "The server stopped sending the book. Try again to carry on.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Stopped by the user or by closing: what to do is decided on the UI thread.
            return null;
        }
        catch (OperationCanceledException)
        {
            // The client's own time limit, for an answer that never came.
            return "The server took too long to answer. Try again in a while.";
        }
        catch (TooLargeException)
        {
            Discard(book);
            return TooLarge();
        }
        catch (HttpRequestException)
        {
            return "The server couldn't be reached. Check the connection, then try again.";
        }
        catch (ConnectionLostException)
        {
            return "The connection was lost. Try again to carry on.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"The book couldn't be saved: {ex.Message}";
        }
    }

    /// <summary>The first bytes of the file at <paramref name="path"/>, as many as there are of 64.</summary>
    private static byte[] Start(string path)
    {
        using var file = File.OpenRead(path);
        var buffer = new byte[64];
        var read = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return buffer[..read];
    }

    /// <summary>A web page's text, as much of it as <see cref="WebPages.MaxPageBytes"/>, read as UTF-8; null if it is longer.</summary>
    private static async Task<string?> Page(HttpResponseMessage response, CancellationToken cancellation)
    {
        if (response.Content.Headers.ContentLength > WebPages.MaxPageBytes) return null;
        using var body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        var buffer = new byte[WebPages.MaxPageBytes + 1];
        var read = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellation).ConfigureAwait(false);
        return read > WebPages.MaxPageBytes ? null : Encoding.UTF8.GetString(buffer, 0, read);
    }

    private async Task Copy(Download download, HttpContent content, string part, long start, long? total, CancellationToken cancellation)
    {
        using var body = await content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using var file = new FileStream(part, start == 0 ? FileMode.Create : FileMode.Open, FileAccess.Write, FileShare.None, 1, useAsync: true);
        file.Position = start;
        file.SetLength(start);
        var buffer = new byte[64 * 1024];
        var received = start;
        while (true)
        {
            int read;
            try
            {
                read = await body.ReadAsync(buffer, cancellation).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                // Failing to read the body is the network's doing; failing to write the part, the disk's.
                throw new ConnectionLostException(ex);
            }
            if (read == 0) break;
            // A server may send more than it said, or say nothing: the cap holds either way.
            if (received + read > _maxBytes || (total is { } expected && received + read > expected)) throw new TooLargeException();
            await file.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
            received += read;
            Interlocked.Increment(ref download.Progress);
            Report(download, received, total);
        }
    }

    private string TooLarge() =>
        string.Create(CultureInfo.InvariantCulture, $"The book is larger than {(_maxBytes >= 1 << 20 ? $"{_maxBytes >> 20} MB" : $"{_maxBytes} bytes")}.");

    /// <summary>Tells the UI thread how far the download got: at most one update waits there at a time.</summary>
    /// <remarks>
    /// The update clears the flag before it reads how far the download got, and both sides use full fences: a plain
    /// (release) write of the flag could be seen after the read, so a report made between them would see the flag still
    /// set, post nothing, and leave its progress unshown (a download held at half showed 49%, or never showed 50%).
    /// </remarks>
    private void Report(Download download, long received, long? total)
    {
        Interlocked.Exchange(ref download.LatestReceived, received);
        Interlocked.Exchange(ref download.LatestTotal, total ?? -1);
        if (Interlocked.Exchange(ref download.ReportPending, 1) == 1) return;
        _dispatcher.Post(() =>
        {
            Interlocked.Exchange(ref download.ReportPending, 0);
            if (download.Status.Peek() != DownloadStatus.Downloading) return;
            download.Total.Value = Interlocked.Read(ref download.LatestTotal) is >= 0 and var known ? known : null;
            download.Received.Value = Interlocked.Read(ref download.LatestReceived);
        });
    }

    /// <summary>
    /// The server's validator remembered for <paramref name="uri"/>'s part file, as the condition of a range request;
    /// null if there is none, it was for another address, or the file isn't one this wrote.
    /// </summary>
    private static RangeConditionHeaderValue? ReadValidator(string path, Uri uri)
    {
        try
        {
            var lines = File.ReadAllLines(path);
            if (lines.Length != 2 || lines[0] != uri.AbsoluteUri) return null;
            var validator = lines[1];
            if (validator.StartsWith('"'))
                return EntityTagHeaderValue.TryParse(validator, out var tag) && !tag.IsWeak ? new RangeConditionHeaderValue(tag) : null;
            return DateTimeOffset.TryParseExact(validator, "R", CultureInfo.InvariantCulture, DateTimeStyles.None, out var modified)
                ? new RangeConditionHeaderValue(modified)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteValidator(string path, Uri uri, HttpResponseMessage response)
    {
        var validator = response.Headers.ETag is { IsWeak: false } tag ? tag.ToString()
            : response.Content.Headers.LastModified is { } modified ? modified.ToString("R", CultureInfo.InvariantCulture)
            : null;
        if (validator is null) File.Delete(path);
        else File.WriteAllText(path, $"{uri.AbsoluteUri}\n{validator}", Encoding.UTF8);
    }

    private string PartPath(CatalogBook book) => Path.Combine(_folder, Name(book) + PartExtension);

    private string ValidatorPath(CatalogBook book) => Path.Combine(_folder, Name(book) + ValidatorExtension);

    /// <summary>A file name for the book: its catalog's name and id, hashed (an id may be a URL).</summary>
    private static string Name(CatalogBook book) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{book.Source}\n{book.SourceId}")))[..32];

    private void Discard(CatalogBook book)
    {
        try
        {
            File.Delete(PartPath(book));
            File.Delete(ValidatorPath(book));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Swept later.
        }
    }

    /// <summary>Deletes part files left longer than <see cref="PartLifetime"/>.</summary>
    private void Sweep()
    {
        var now = _dispatcher.Time.GetUtcNow();
        foreach (var file in Directory.EnumerateFiles(_folder))
        {
            try
            {
                if (now - File.GetLastWriteTimeUtc(file) > PartLifetime) File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class Watchdog : IDisposable
    {
        public IDisposable? Timer { get; set; }

        public bool Stopped { get; private set; }

        public void Dispose()
        {
            Stopped = true;
            Timer?.Dispose();
        }
    }

    private sealed class TooLargeException : Exception
    {
    }

    private sealed class ConnectionLostException(Exception inner) : Exception(inner.Message, inner)
    {
    }
}
