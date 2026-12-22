namespace Cis.Graphics.Rasterization;

/// <summary>An integer pixel rectangle.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>The smallest pixel rectangle containing <paramref name="r"/> (in device pixels).</summary>
    public static PixelRect Enclosing(Rect r)
    {
        // Clamp so absurd coordinates (an infinite clip under a large scale) overflow neither the edges nor the size.
        const float Limit = 1 << 29;
        int x0 = (int)Math.Clamp(MathF.Floor(r.Left), -Limit, Limit), y0 = (int)Math.Clamp(MathF.Floor(r.Top), -Limit, Limit);
        int x1 = (int)Math.Clamp(MathF.Ceiling(r.Right), -Limit, Limit), y1 = (int)Math.Clamp(MathF.Ceiling(r.Bottom), -Limit, Limit);
        return new PixelRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    public PixelRect Intersect(PixelRect o)
    {
        int x0 = Math.Max(X, o.X), y0 = Math.Max(Y, o.Y);
        int x1 = Math.Min(Right, o.Right), y1 = Math.Min(Bottom, o.Bottom);
        return x1 <= x0 || y1 <= y0 ? default : new PixelRect(x0, y0, x1 - x0, y1 - y0);
    }

    public bool Intersects(PixelRect o) => !Intersect(o).IsEmpty;

    /// <summary>Grows every side by <paramref name="d"/> pixels; an empty rectangle stays empty.</summary>
    public PixelRect Inflate(int d) => IsEmpty ? this : new PixelRect(X - d, Y - d, Width + 2 * d, Height + 2 * d);

    public PixelRect Union(PixelRect o)
    {
        if (IsEmpty) return o;
        if (o.IsEmpty) return this;
        int x = Math.Min(X, o.X), y = Math.Min(Y, o.Y);
        return new PixelRect(x, y, Math.Max(Right, o.Right) - x, Math.Max(Bottom, o.Bottom) - y);
    }
}

/// <summary>
/// CPU-side storage for images packed into square pages with a shelf allocator: 8-bit coverage masks (glyphs, path
/// fills), or premultiplied RGBA8 color glyphs. Renderers mirror each page in a GPU texture and upload the dirty
/// regions it reports.
/// </summary>
/// <remarks>
/// When every page is full, the cache that owns the atlas evicts one page, the least recently used, and forgets what it
/// had there; the other pages keep their masks. A page is used when the cache finds a mask on it (<see cref="Touch"/>),
/// and when it starts filling; putting more masks in it is no use of it, so a page of masks drawn once and never again
/// goes before a page of masks drawn every frame, however recently the first was filled.
/// </remarks>
public sealed class MaskAtlas
{
    private const int Padding = 1;
    private readonly List<Page> _pages = [];
    // Counts uses: a page's last use is the count when it was last used.
    private long _uses;

    /// <param name="bytesPerPixel">1 for coverage masks, 4 for RGBA.</param>
    public MaskAtlas(int pageSize = 1024, int maxPages = 4, int bytesPerPixel = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bytesPerPixel, 1);
        PageSize = pageSize;
        MaxPages = maxPages;
        BytesPerPixel = bytesPerPixel;
    }

    public int PageSize { get; }

    public int BytesPerPixel { get; }
    public int MaxPages { get; }
    public int PageCount => _pages.Count;

    /// <summary>Bytes of pixel storage the pages hold: a page's is made when the pages before it are full, and kept.</summary>
    public long Bytes => (long)_pages.Count * PageBytes;

    /// <summary>The most bytes of pixel storage the pages hold: <see cref="MaxPages"/> pages.</summary>
    public long MaxBytes => (long)MaxPages * PageBytes;

    /// <summary>Bytes of pixel storage of one page: <see cref="PageSize"/> rows of <see cref="Stride"/> bytes.</summary>
    public long PageBytes => (long)PageSize * Stride;

    /// <summary>How many times a page has been evicted.</summary>
    public int Evictions { get; private set; }

    /// <summary>Reserves a <paramref name="width"/> x <paramref name="height"/> region (plus a transparent gutter).</summary>
    /// <returns>
    /// False when every page is full: the owner finishes drawing from the page it is about to clear, evicts it
    /// (<see cref="Evict"/>, <see cref="LeastRecentlyUsedPage"/>) and forgets what it had there.
    /// </returns>
    public bool TryAllocate(int width, int height, out int page, out PixelRect rect)
    {
        int w = width + Padding * 2, h = height + Padding * 2;
        if (w > PageSize || h > PageSize)
            throw new ArgumentException($"A {width}x{height} mask does not fit in a {PageSize}px atlas page.");
        for (var i = 0; i < _pages.Count; i++)
        {
            if (_pages[i].TryAllocate(w, h, out var r))
            {
                page = i;
                rect = new PixelRect(r.X + Padding, r.Y + Padding, width, height);
                return true;
            }
        }
        if (_pages.Count < MaxPages)
        {
            var p = new Page(PageSize, BytesPerPixel) { LastUse = ++_uses };
            _pages.Add(p);
            if (p.TryAllocate(w, h, out var r))
            {
                page = _pages.Count - 1;
                rect = new PixelRect(r.X + Padding, r.Y + Padding, width, height);
                return true;
            }
        }
        page = -1;
        rect = default;
        return false;
    }

    /// <summary>Bytes per row of a page: <see cref="PageSize"/> pixels of <see cref="BytesPerPixel"/> bytes.</summary>
    public int Stride => PageSize * BytesPerPixel;

    /// <summary>Pixel storage of a page (row-major, <see cref="Stride"/> bytes per row).</summary>
    public Span<byte> GetPagePixels(int page) => _pages[page].Pixels;

    /// <summary>
    /// Copies <paramref name="mask"/> (<paramref name="maskStride"/> bytes per row) into <paramref name="rect"/> of
    /// <paramref name="page"/> and marks it dirty.
    /// </summary>
    public void Write(int page, PixelRect rect, ReadOnlySpan<byte> mask, int maskStride)
    {
        var p = _pages[page];
        var row = rect.Width * BytesPerPixel;
        for (var y = 0; y < rect.Height; y++)
        {
            mask.Slice(y * maskStride, row).CopyTo(p.Pixels.AsSpan(((rect.Y + y) * Stride) + (rect.X * BytesPerPixel), row));
        }
        p.Dirty = p.Dirty.Union(new PixelRect(rect.X - Padding, rect.Y - Padding, rect.Width + Padding * 2, rect.Height + Padding * 2));
    }

    /// <summary>
    /// Replaces the contents of <paramref name="regions"/> with the region of each page changed since the last call,
    /// and clears them. Renderers pass the same list every frame, so collecting them allocates nothing.
    /// </summary>
    public void TakeDirtyRegions(List<(int Page, PixelRect Region)> regions)
    {
        ArgumentNullException.ThrowIfNull(regions);
        regions.Clear();
        for (var i = 0; i < _pages.Count; i++)
        {
            var d = _pages[i].Dirty;
            if (d.IsEmpty) continue;
            int x = Math.Max(0, d.X), y = Math.Max(0, d.Y);
            regions.Add((i, new PixelRect(x, y, Math.Min(PageSize, d.Right) - x, Math.Min(PageSize, d.Bottom) - y)));
            _pages[i].Dirty = default;
        }
    }

    /// <summary>Records that a mask on <paramref name="page"/> was used: the page goes after those used longer ago.</summary>
    public void Touch(int page) => _pages[page].LastUse = ++_uses;

    /// <summary>The page whose last use is longest ago, or -1 when there is no page.</summary>
    public int LeastRecentlyUsedPage()
    {
        var least = -1;
        for (var i = 0; i < _pages.Count; i++)
        {
            if (least < 0 || _pages[i].LastUse < _pages[least].LastUse) least = i;
        }
        return least;
    }

    /// <summary>When <paramref name="page"/> was last used, as a count that only grows: earlier uses have smaller ones.</summary>
    public long LastUse(int page) => _pages[page].LastUse;

    /// <summary>
    /// Forgets every allocation on <paramref name="page"/> and clears it (marking all of it dirty); it starts filling
    /// again, which counts as a use. The page keeps its index, so textures mirroring it stay where they are.
    /// </summary>
    public void Evict(int page)
    {
        var p = _pages[page];
        p.Clear();
        p.LastUse = ++_uses;
        Evictions++;
    }

    private sealed class Page(int size, int bytesPerPixel)
    {
        private readonly List<Shelf> _shelves = [];
        private int _nextY;

        public byte[] Pixels { get; } = new byte[size * size * bytesPerPixel];
        public PixelRect Dirty { get; set; }
        public long LastUse { get; set; }

        public bool TryAllocate(int w, int h, out PixelRect rect)
        {
            // Best fit: the shortest shelf that is tall enough and not wastefully taller.
            Shelf? best = null;
            foreach (var s in _shelves)
            {
                if (s.Height >= h && s.Height <= h * 3 / 2 + 2 && size - s.X >= w && (best is null || s.Height < best.Height))
                    best = s;
            }
            if (best is null)
            {
                if (_nextY + h > size)
                {
                    rect = default;
                    return false;
                }
                best = new Shelf { Y = _nextY, Height = h };
                _shelves.Add(best);
                _nextY += h;
            }
            rect = new PixelRect(best.X, best.Y, w, h);
            best.X += w;
            return true;
        }

        public void Clear()
        {
            _shelves.Clear();
            _nextY = 0;
            Array.Clear(Pixels);
            Dirty = new PixelRect(0, 0, size, size);
        }

        private sealed class Shelf
        {
            public int Y;
            public int X;
            public int Height;
        }
    }
}
