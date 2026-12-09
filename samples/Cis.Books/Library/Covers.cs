using Cis.Graphics;
using Cis.Reactive;
using Cis.Threading;

namespace Cis.Books.Library;

/// <summary>What a book's cover is, as the shelf shows it.</summary>
public readonly record struct Cover(CoverStatus Status, Bitmap? Bitmap)
{
    public static Cover Loading => new(CoverStatus.Loading, null);

    public static Cover Missing => new(CoverStatus.Missing, null);
}

public enum CoverStatus
{
    /// <summary>Being read, or waiting its turn: the shelf shows a blank of the cover's size.</summary>
    Loading,

    /// <summary>The book has no cover the app can show (none, one too large, or in a format it doesn't read): the shelf makes one.</summary>
    Missing,

    /// <summary>Decoded and shrunk to the size asked for.</summary>
    Ready,
}

/// <summary>
/// The books' covers, decoded and shrunk to the pixels the shelf shows them at, kept for as long as there is room.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Get"/> is a reactive read, for the shelf's bindings: it gives the cover as it is and, if it isn't there
/// yet, asks for it; once it is ready (or known to be missing) what read it is updated. A cover is read from the
/// library's database, decoded and shrunk off the UI thread, a few at a time (each may be megabytes, and the database
/// also has the reader's place to save); the newest asked for go first, and only so many wait, so scrolling past a
/// long shelf reads what is in view, not everything it passed. Shrunk covers are kept up to a budget of bytes, the
/// ones seen longest ago let go first; one let go and asked for again is read again.
/// </para>
/// <para>
/// Covers are known by the book's file (its hash) and the size asked for, not by its row: a row's id can be given to
/// another book after the first is deleted. Call it on the UI thread.
/// </para>
/// </remarks>
public sealed class Covers
{
    /// <summary>The most pixels a cover may have; a larger one is missing (it would take too long and too much to decode).</summary>
    public const int MaxCoverPixels = 40_000_000;

    private readonly BookLibrary _library;
    private readonly Dispatcher _dispatcher;
    private readonly int _concurrency;
    private readonly int _maxWaiting;
    private readonly long _budget;
    private readonly Dictionary<Key, Entry> _entries = new();
    // Asked for and not yet started, the newest last (taken from the end).
    private readonly List<Entry> _waiting = new();
    private int _running;
    private long _bytes;
    private long _clock;
    private bool _closed;

    /// <param name="concurrency">How many covers are read and decoded at once.</param>
    /// <param name="maxWaiting">How many may wait their turn; past that, the ones asked for longest ago are dropped (and asked for again when seen).</param>
    /// <param name="budget">How many bytes of shrunk covers are kept.</param>
    public Covers(BookLibrary library, Dispatcher dispatcher, int concurrency = 2, int maxWaiting = 48, long budget = 64L << 20)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(concurrency);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxWaiting);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        _library = library;
        _dispatcher = dispatcher;
        _concurrency = concurrency;
        _maxWaiting = maxWaiting;
        _budget = budget;
    }

    /// <summary>How many covers are being read or decoded now.</summary>
    public int Running => _running;

    /// <summary>How many bytes the covers kept take.</summary>
    public long Bytes => _bytes;

    /// <summary>
    /// <paramref name="book"/>'s cover, shrunk to fit <paramref name="width"/> × <paramref name="height"/> pixels (keeping
    /// its proportions; a smaller one is kept at its size). Reactive: what reads it is updated when it is ready, and a
    /// cover not there yet is asked for.
    /// </summary>
    public Cover Get(Book book, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (!book.HasCover) return Cover.Missing;
        var key = new Key(book.FileHash, width, height);
        if (!_entries.TryGetValue(key, out var entry))
        {
            entry = new Entry(key, book);
            _entries.Add(key, entry);
        }
        entry.LastSeen = ++_clock;
        var cover = entry.State.Value;
        if (cover.Status == CoverStatus.Loading && !entry.Asked && !_closed) Ask(entry);
        return cover;
    }

    /// <summary>Lets go of <paramref name="book"/>'s covers (it was deleted): a read of one still under way is dropped.</summary>
    public void Forget(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        foreach (var entry in _entries.Values.Where(e => e.Key.FileHash == book.FileHash).ToList()) Remove(entry);
    }

    /// <summary>Stops reading covers: those under way finish, and are dropped. For when the library closes.</summary>
    public void Close()
    {
        _closed = true;
        _waiting.Clear();
    }

    private void Ask(Entry entry)
    {
        entry.Asked = true;
        _waiting.Add(entry);
        if (_waiting.Count > _maxWaiting)
        {
            // Dropped, not forgotten: its readers are told (after this read) so they ask again if still shown.
            var dropped = _waiting[0];
            _waiting.RemoveAt(0);
            _dispatcher.Post(() =>
            {
                if (!_entries.TryGetValue(dropped.Key, out var current) || current != dropped || _waiting.Contains(dropped)) return;
                dropped.Asked = false;
                dropped.State.Value = Cover.Loading;
            });
        }
        // Started after the read that asked, not inside it.
        _dispatcher.Post(Pump);
    }

    private void Pump()
    {
        while (!_closed && _running < _concurrency && _waiting.Count > 0)
        {
            var entry = _waiting[^1];
            _waiting.RemoveAt(_waiting.Count - 1);
            _running++;
            _ = OffThread.Observe(_dispatcher, Load(entry));
        }
    }

    private async Task Load(Entry entry)
    {
        try
        {
            byte[]? data;
            try
            {
                data = await _library.Cover(entry.Book);
            }
            catch (ObjectDisposedException)
            {
                // The library closed.
                return;
            }
            var (width, height) = (entry.Key.Width, entry.Key.Height);
            var bitmap = data is null ? null : await OffThread.Complete(_dispatcher, Task.Run(() => Decode(data, width, height)));
            if (_closed || !_entries.TryGetValue(entry.Key, out var current) || current != entry) return;
            if (bitmap is null)
            {
                entry.State.Value = Cover.Missing;
                return;
            }
            entry.State.Value = new Cover(CoverStatus.Ready, bitmap);
            entry.Bytes = (long)bitmap.Stride * bitmap.Height;
            _bytes += entry.Bytes;
            Trim(entry);
        }
        finally
        {
            _running--;
            Pump();
        }
    }

    /// <summary>The cover decoded and shrunk to fit; null if it can't be decoded.</summary>
    private static Bitmap? Decode(byte[] data, int width, int height)
    {
        if (!ImageDecoder.TryDecode(data, out var bitmap, MaxCoverPixels)) return null;
        var (w, h) = BitmapScaler.Fit(bitmap.Width, bitmap.Height, width, height);
        return w == bitmap.Width && h == bitmap.Height ? bitmap : BitmapScaler.Downscale(bitmap, w, h);
    }

    /// <summary>Lets go of the covers seen longest ago until those kept fit the budget (keeping <paramref name="keep"/>).</summary>
    private void Trim(Entry keep)
    {
        if (_bytes <= _budget) return;
        foreach (var entry in _entries.Values.Where(e => e.Bytes > 0 && e != keep).OrderBy(e => e.LastSeen).ToList())
        {
            if (_bytes <= _budget) break;
            Remove(entry);
        }
    }

    private void Remove(Entry entry)
    {
        _entries.Remove(entry.Key);
        _waiting.Remove(entry);
        _bytes -= entry.Bytes;
        entry.Bytes = 0;
        // Whatever still shows it reads again, and asks for it anew.
        entry.State.Value = Cover.Loading;
    }

    private readonly record struct Key(string FileHash, int Width, int Height);

    private sealed class Entry(Key key, Book book)
    {
        public Key Key { get; } = key;
        public Book Book { get; } = book;
        // Every change is told, Loading again included: it means "ask again".
        public Signal<Cover> State { get; } = new(Cover.Loading, EqualityComparer<Cover>.Create(static (_, _) => false, static c => c.GetHashCode()));
        public bool Asked { get; set; }
        public long LastSeen { get; set; }
        public long Bytes { get; set; }
    }
}
