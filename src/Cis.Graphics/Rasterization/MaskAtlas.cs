namespace Cis.Graphics.Rasterization;

/// <summary>An integer pixel rectangle.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public PixelRect Union(PixelRect o)
    {
        if (IsEmpty) return o;
        if (o.IsEmpty) return this;
        int x = Math.Min(X, o.X), y = Math.Min(Y, o.Y);
        return new PixelRect(x, y, Math.Max(Right, o.Right) - x, Math.Max(Bottom, o.Bottom) - y);
    }
}

/// <summary>
/// CPU-side storage for 8-bit coverage masks (glyphs, path fills), packed into square pages with a shelf
/// allocator. Renderers mirror each page in a GPU texture and upload the dirty regions it reports.
/// </summary>
public sealed class MaskAtlas
{
    private const int Padding = 1;
    private readonly List<Page> _pages = [];

    public MaskAtlas(int pageSize = 1024, int maxPages = 4)
    {
        PageSize = pageSize;
        MaxPages = maxPages;
    }

    public int PageSize { get; }
    public int MaxPages { get; }
    public int PageCount => _pages.Count;

    /// <summary>Incremented on every <see cref="Reset"/>; entries from older generations are invalid.</summary>
    public int Generation { get; private set; }

    /// <summary>Reserves a <paramref name="width"/> x <paramref name="height"/> region (plus a transparent gutter).</summary>
    /// <returns>False when every page is full; the caller should flush its work and <see cref="Reset"/>.</returns>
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
            var p = new Page(PageSize);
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

    /// <summary>Pixel storage of a page (row-major, <see cref="PageSize"/> bytes per row).</summary>
    public Span<byte> GetPagePixels(int page) => _pages[page].Pixels;

    /// <summary>Copies <paramref name="mask"/> into <paramref name="rect"/> of <paramref name="page"/> and marks it dirty.</summary>
    public void Write(int page, PixelRect rect, ReadOnlySpan<byte> mask, int maskStride)
    {
        var p = _pages[page];
        for (var y = 0; y < rect.Height; y++)
        {
            mask.Slice(y * maskStride, rect.Width).CopyTo(p.Pixels.AsSpan((rect.Y + y) * PageSize + rect.X, rect.Width));
        }
        p.Dirty = p.Dirty.Union(new PixelRect(rect.X - Padding, rect.Y - Padding, rect.Width + Padding * 2, rect.Height + Padding * 2));
    }

    /// <summary>Returns and clears the region of each page changed since the last call.</summary>
    public List<(int Page, PixelRect Region)> TakeDirtyRegions()
    {
        var list = new List<(int, PixelRect)>();
        for (var i = 0; i < _pages.Count; i++)
        {
            var d = _pages[i].Dirty;
            if (d.IsEmpty) continue;
            int x = Math.Max(0, d.X), y = Math.Max(0, d.Y);
            list.Add((i, new PixelRect(x, y, Math.Min(PageSize, d.Right) - x, Math.Min(PageSize, d.Bottom) - y)));
            _pages[i].Dirty = default;
        }
        return list;
    }

    /// <summary>Forgets every allocation and clears all pages (marking them fully dirty).</summary>
    public void Reset()
    {
        foreach (var p in _pages) p.Clear();
        Generation++;
    }

    private sealed class Page(int size)
    {
        private readonly List<Shelf> _shelves = [];
        private int _nextY;

        public byte[] Pixels { get; } = new byte[size * size];
        public PixelRect Dirty { get; set; }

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
