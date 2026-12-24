using Cis.Graphics;
using Cis.Reactive;
using Cis.Threading;

namespace Cis.Books.Imaging;

/// <summary>A picture as the cache has it: its state, and the bitmap to show (while loading, one made for another size, if any).</summary>
public readonly record struct Picture(PictureStatus Status, Bitmap? Bitmap)
{
    public static Picture Loading => new(PictureStatus.Loading, null);

    public static Picture Missing => new(PictureStatus.Missing, null);
}

public enum PictureStatus
{
    /// <summary>Being read, or waiting its turn. <see cref="Picture.Bitmap"/> is the picture at another size if one is kept, or null.</summary>
    Loading,

    /// <summary>
    /// There is no picture the app can show: none, one too large, or one in a format it doesn't read; or it couldn't be
    /// read just now (see <see cref="ScaledBitmaps{TKey, TSource}"/>).
    /// </summary>
    Missing,

    /// <summary>Decoded and shrunk to the size asked for.</summary>
    Ready,
}

/// <summary>
/// Pictures read from somewhere slow, decoded and shrunk to the pixels they are shown at, kept for as long as there is
/// room: the books' covers, and the images in what is being read.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Get"/> is a reactive read, for bindings and drawing: it gives the picture as it is and, if it isn't there
/// yet, asks for it; once it is ready (or known to be missing) what read it is updated. Pictures are read, decoded and
/// shrunk off the UI thread, a few at a time; the newest asked for go first, and only so many wait, so scrolling past
/// many reads what is in view, not everything it passed. One dropped from the wait is forgotten, and its readers told:
/// those still showing it ask again. Shrunk pictures are kept up to a budget of bytes, the ones seen longest ago let go
/// first.
/// </para>
/// <para>
/// A picture is kept for each size asked for (a cover shows at several); while one size is read, another kept stands
/// in for it, so a picture shown larger after a resize is never blank in between. A picture there is none of, or that
/// can't be decoded, is missing at every size, and isn't read again. One whose read failed (a lost connection, a file
/// that couldn't be opened) is missing too, at every size, but only for a while (<c>retryAfter</c>): asked for after
/// that, it is read again. Call it on the UI thread.
/// </para>
/// </remarks>
/// <typeparam name="TKey">What a picture is known by.</typeparam>
/// <typeparam name="TSource">What it is read from, given with the key when first asked for.</typeparam>
public sealed class ScaledBitmaps<TKey, TSource> where TKey : notnull
{
    private readonly Func<TSource, Task<byte[]?>> _read;
    private readonly Dispatcher _dispatcher;
    private readonly int _maxPixels;
    private readonly int _concurrency;
    private readonly int _maxWaiting;
    private readonly long _budget;
    private readonly Dictionary<(TKey Key, int Width, int Height), Entry> _entries = new();
    // Each key's entries, for stand-ins and forgetting.
    private readonly Dictionary<TKey, List<Entry>> _sizes = new();
    private readonly HashSet<TKey> _missing = new();
    // Those whose read failed, and when: missing until the retry time has passed.
    private readonly Dictionary<TKey, DateTimeOffset> _failed = new();
    private readonly TimeSpan _retryAfter;
    // Asked for and not yet started, the newest last (taken from the end).
    private readonly List<Entry> _waiting = new();
    private int _running;
    private long _bytes;
    private long _clock;
    private bool _closed;

    /// <param name="read">
    /// Reads a picture's file, off the UI thread or completing later; null for none. An <see cref="ObjectDisposedException"/>
    /// means what it read from has closed (the picture is dropped, not missing); any other failure means it couldn't be
    /// read now, and is missing until <paramref name="retryAfter"/> has passed.
    /// </param>
    /// <param name="maxPixels">The most pixels a picture may have; a larger one is missing (it would take too long and too much to decode).</param>
    /// <param name="concurrency">How many pictures are read and decoded at once.</param>
    /// <param name="maxWaiting">How many may wait their turn; past that, the ones asked for longest ago are dropped.</param>
    /// <param name="budget">How many bytes of shrunk pictures are kept.</param>
    /// <param name="retryAfter">How long a picture whose read failed is missing before it is read again (by the dispatcher's clock): <see cref="DefaultRetryAfter"/> unless given.</param>
    public ScaledBitmaps(Func<TSource, Task<byte[]?>> read, Dispatcher dispatcher, int maxPixels, int concurrency, int maxWaiting, long budget,
        TimeSpan? retryAfter = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPixels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(concurrency);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxWaiting);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        _read = read;
        _dispatcher = dispatcher;
        _maxPixels = maxPixels;
        _concurrency = concurrency;
        _maxWaiting = maxWaiting;
        _budget = budget;
        _retryAfter = retryAfter ?? DefaultRetryAfter;
        ArgumentOutOfRangeException.ThrowIfLessThan(_retryAfter, TimeSpan.Zero, nameof(retryAfter));
    }

    /// <summary>How long a picture whose read failed is missing before it is read again, unless told otherwise.</summary>
    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(30);

    /// <summary>How many pictures are being read or decoded now.</summary>
    public int Running => _running;

    /// <summary>How many are waiting their turn.</summary>
    public int Waiting => _waiting.Count;

    /// <summary>How many bytes the pictures kept take.</summary>
    public long Bytes => _bytes;

    /// <summary>How many pictures at a size are known (kept, missing, waiting or being read).</summary>
    internal int Count => _entries.Count;

    /// <summary>
    /// The picture known by <paramref name="key"/>, shrunk to fit <paramref name="width"/> × <paramref name="height"/>
    /// pixels (keeping its proportions; a smaller one is kept at its size, an SVG drawn as large as fits), read from <paramref name="source"/> if it
    /// isn't kept. Reactive: what reads it is updated when it is ready, and a picture not there yet is asked for.
    /// </summary>
    public Picture Get(TKey key, TSource source, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (_missing.Contains(key)) return Picture.Missing;
        if (!_entries.TryGetValue((key, width, height), out var entry))
        {
            // Not read again until a while after a read of it failed.
            if (_failed.TryGetValue(key, out var failed))
            {
                if (_dispatcher.Time.GetUtcNow() - failed < _retryAfter) return Picture.Missing;
                _failed.Remove(key);
            }
            entry = new Entry(key, width, height, source);
            _entries.Add((key, width, height), entry);
            if (!_sizes.TryGetValue(key, out var sizes)) _sizes.Add(key, sizes = new List<Entry>(1));
            sizes.Add(entry);
        }
        entry.LastSeen = ++_clock;
        var picture = entry.State.Value;
        if (picture.Status != PictureStatus.Loading) return picture;
        if (!entry.Asked && !_closed) Ask(entry);
        return StandIn(entry) is { } standIn ? picture with { Bitmap = standIn } : picture;
    }

    /// <summary>Lets go of the picture known by <paramref name="key"/> at every size (it was deleted): a read of it under way is dropped.</summary>
    public void Forget(TKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        _missing.Remove(key);
        _failed.Remove(key);
        if (!_sizes.TryGetValue(key, out var sizes)) return;
        foreach (var entry in sizes.ToArray()) Remove(entry);
    }

    /// <summary>Stops reading pictures: those under way finish, and are dropped. For when what they are read from closes.</summary>
    public void Close()
    {
        _closed = true;
        _waiting.Clear();
    }

    /// <summary>The largest bitmap kept of the same picture at another size, to show while <paramref name="entry"/> loads.</summary>
    private Bitmap? StandIn(Entry entry)
    {
        Bitmap? best = null;
        foreach (var other in _sizes[entry.Key])
        {
            if (other.State.Peek().Bitmap is { } bitmap && (best is null || (long)bitmap.Width * bitmap.Height > (long)best.Width * best.Height))
                best = bitmap;
        }
        return best;
    }

    private void Ask(Entry entry)
    {
        entry.Asked = true;
        _waiting.Add(entry);
        if (_waiting.Count > _maxWaiting)
        {
            // Dropped and forgotten, after the read that asked: what still shows it asks again.
            var dropped = _waiting[0];
            _waiting.RemoveAt(0);
            _dispatcher.Post(() =>
            {
                if (_entries.TryGetValue((dropped.Key, dropped.Width, dropped.Height), out var current) && current == dropped && !_waiting.Contains(dropped))
                    Remove(dropped);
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
            _ = _dispatcher.Observe(Load(entry));
        }
    }

    private async Task Load(Entry entry)
    {
        try
        {
            byte[]? data;
            try
            {
                data = await _dispatcher.Complete(_read(entry.Source));
            }
            catch (ObjectDisposedException)
            {
                // What it is read from closed.
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Missing for now at the sizes not yet read; asked for again later, it is read again.
                if (_closed || !_entries.TryGetValue((entry.Key, entry.Width, entry.Height), out var asked) || asked != entry) return;
                _failed[entry.Key] = _dispatcher.Time.GetUtcNow();
                foreach (var size in _sizes[entry.Key].ToArray())
                {
                    if (size.State.Peek().Status == PictureStatus.Loading) Remove(size, Picture.Missing);
                }
                return;
            }
            var (width, height, maxPixels) = (entry.Width, entry.Height, _maxPixels);
            var bitmap = data is null ? null : await _dispatcher.Complete(Task.Run(() => Decode(data, width, height, maxPixels)));
            if (_closed || !_entries.TryGetValue((entry.Key, entry.Width, entry.Height), out var current) || current != entry) return;
            if (bitmap is null)
            {
                // Missing at every size: none of them is read again.
                _missing.Add(entry.Key);
                foreach (var size in _sizes[entry.Key].ToArray()) Remove(size, Picture.Missing);
                return;
            }
            entry.State.Value = new Picture(PictureStatus.Ready, bitmap);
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

    /// <summary>The picture decoded and shrunk to fit; null if it can't be decoded. An SVG is drawn at the size that fits, sharp when that is larger than its own too.</summary>
    private static Bitmap? Decode(byte[] data, int width, int height, int maxPixels)
    {
        if (ImageDecoder.Detect(data) == ImageFormat.Svg)
        {
            if (!SvgImage.TryDecode(data, out var svg)) return null;
            var size = svg.NaturalSize;
            var scale = Math.Min(width / size.Width, height / size.Height);
            return svg.Rasterize(Math.Clamp((int)MathF.Round(size.Width * scale), 1, width), Math.Clamp((int)MathF.Round(size.Height * scale), 1, height));
        }
        if (!ImageDecoder.TryDecode(data, out var bitmap, maxPixels)) return null;
        var (w, h) = BitmapScaler.Fit(bitmap.Width, bitmap.Height, width, height);
        return w == bitmap.Width && h == bitmap.Height ? bitmap : BitmapScaler.Downscale(bitmap, w, h);
    }

    /// <summary>Lets go of the pictures seen longest ago until those kept fit the budget (keeping <paramref name="keep"/>).</summary>
    private void Trim(Entry keep)
    {
        if (_bytes <= _budget) return;
        foreach (var entry in _entries.Values.Where(e => e.Bytes > 0 && e != keep).OrderBy(e => e.LastSeen).ToList())
        {
            if (_bytes <= _budget) break;
            Remove(entry);
        }
    }

    /// <summary>Forgets <paramref name="entry"/>, telling what read it <paramref name="now"/> (by default: loading, so it asks again).</summary>
    private void Remove(Entry entry, Picture? now = null)
    {
        _entries.Remove((entry.Key, entry.Width, entry.Height));
        var sizes = _sizes[entry.Key];
        sizes.Remove(entry);
        if (sizes.Count == 0) _sizes.Remove(entry.Key);
        _waiting.Remove(entry);
        _bytes -= entry.Bytes;
        entry.Bytes = 0;
        entry.State.Value = now ?? Picture.Loading;
    }

    private sealed class Entry(TKey key, int width, int height, TSource source)
    {
        public TKey Key { get; } = key;
        public int Width { get; } = width;
        public int Height { get; } = height;
        public TSource Source { get; } = source;
        // Every change is told, Loading again included: it means "ask again".
        public Signal<Picture> State { get; } = new(Picture.Loading, EqualityComparer<Picture>.Create(static (_, _) => false, static p => p.GetHashCode()));
        public bool Asked { get; set; }
        public long LastSeen { get; set; }
        public long Bytes { get; set; }
    }
}
