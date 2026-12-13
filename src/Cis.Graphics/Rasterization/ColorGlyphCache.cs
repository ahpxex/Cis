using System.Numerics;

namespace Cis.Graphics.Rasterization;

/// <summary>
/// Renders color glyphs with <see cref="ColorGlyphRasterizer"/> into a premultiplied RGBA8 <see cref="MaskAtlas"/>
/// and remembers where each one went, so every renderer draws the same pixels for them.
/// </summary>
/// <remarks>
/// <para>
/// A cached glyph is rendered upright at one size with its origin on a whole pixel: color glyphs are images more than
/// letters, and at four bytes a pixel the atlas holds a quarter as many as a mask atlas, so they are not cached per
/// sub-pixel position as outlines are. Entries are keyed by face, glyph and size, and by the foreground color only for
/// glyphs whose pixels depend on it (which can differ by size: a bitmap glyph may fall back to its outline at one).
/// </para>
/// <para>
/// Entries live until their page is evicted: when the atlas is full, <see cref="MakeRoom"/> evicts the page used longest
/// ago (see <see cref="MaskAtlas"/>), and the glyphs on the other pages stay. A tiny glyph takes little room in it, and
/// one without a color form or ink none, so the cache also counts as full once it holds <see cref="MaxEntries"/>
/// entries: otherwise such glyphs at a size that changes every frame would add entries by the hundred thousand. Making
/// room then lets go of the glyphs without pixels and evicts pages until the cache is below its most.
/// </para>
/// <para>
/// Not thread-safe: one per renderer. Steady drawing of cached glyphs allocates nothing.
/// </para>
/// </remarks>
public sealed class ColorGlyphCache
{
    /// <summary>The largest side of a region <see cref="RenderRegion"/> draws: a square of <see cref="ColorGlyphRasterizer.MaxPixels"/>.</summary>
    public const int TileSize = 1024;

    /// <summary>Most entries remembered: far more than a full atlas of color glyphs holds.</summary>
    public const int MaxEntries = 1 << 14;

    private readonly ColorGlyphRasterizer _rasterizer = new();
    // A glyph whose pixels don't depend on the foreground is kept without a color; one whose pixels do, once for each.
    private readonly Dictionary<Key, MaskEntry> _glyphs = new();
    // How many glyphs with pixels each page holds.
    private readonly int[] _glyphsOn;
    private byte[] _scratch = [];
    // What the last call that returned false was short of.
    private Shortage _shortOf;

    /// <param name="atlas">An atlas of 4 bytes per pixel.</param>
    public ColorGlyphCache(MaskAtlas atlas)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        if (atlas.BytesPerPixel != 4) throw new ArgumentException("Color glyphs need an atlas of 4 bytes per pixel.", nameof(atlas));
        Atlas = atlas;
        _glyphsOn = new int[atlas.MaxPages];
    }

    public MaskAtlas Atlas { get; }

    /// <summary>Entries remembered (a glyph that uses the foreground takes one for each color).</summary>
    public int Count => _glyphs.Count;

    /// <summary>Whether the glyph at <paramref name="pixelSize"/> device pixels per em fits in an atlas page.</summary>
    public bool FitsInAtlas(IGlyphTypeface face, ushort glyphId, float pixelSize)
    {
        ArgumentNullException.ThrowIfNull(face);
        var window = Window(face, glyphId, pixelSize);
        // The atlas puts a pixel of padding on each side.
        return window.Width + 2 <= Atlas.PageSize && window.Height + 2 <= Atlas.PageSize;
    }

    /// <summary>Snaps a glyph's device-space origin to the whole pixel its cached image is drawn at, rounding halves up.</summary>
    public static void SnapGlyphOrigin(Point origin, out int x, out int y)
    {
        x = (int)MathF.Floor(origin.X + 0.5f);
        y = (int)MathF.Floor(origin.Y + 0.5f);
    }

    /// <summary>
    /// Gets (rendering if needed) the glyph at <paramref name="pixelSize"/> device pixels per em, upright, with its
    /// origin on a whole pixel: its top-left pixel goes at the origin plus (<see cref="MaskEntry.OffsetX"/>,
    /// <see cref="MaskEntry.OffsetY"/>). Call only for a glyph that <see cref="FitsInAtlas"/>.
    /// </summary>
    /// <param name="foreground">The color the glyph's foreground parts take, opaque: renderers apply the text's alpha when compositing.</param>
    /// <returns>
    /// False if the atlas is full, or the cache holds <see cref="MaxEntries"/> entries: finish drawing what uses the
    /// atlas, <see cref="MakeRoom"/> and try again, which then succeeds.
    /// </returns>
    public bool TryGetGlyph(IGlyphTypeface face, ushort glyphId, float pixelSize, Color foreground, out MaskEntry entry)
    {
        ArgumentNullException.ThrowIfNull(face);
        var plain = new Key(face.CacheId, glyphId, pixelSize, default, false);
        if (_glyphs.TryGetValue(plain, out entry) || _glyphs.TryGetValue(plain with { Foreground = foreground, ByForeground = true }, out entry))
        {
            if (!entry.IsEmpty) Atlas.Touch(entry.Page);
            return true;
        }
        if (_glyphs.Count >= MaxEntries)
        {
            _shortOf = Shortage.Entries;
            entry = default;
            return false;
        }
        var window = Window(face, glyphId, pixelSize);
        if (window.IsEmpty || !face.IsColorGlyph(glyphId))
        {
            entry = MaskEntry.Empty;
            _glyphs[plain] = entry;
            return true;
        }
        if (!Atlas.TryAllocate(window.Width, window.Height, out var page, out var rect))
        {
            _shortOf = Shortage.Room;
            entry = default;
            return false;
        }
        var stride = window.Width * 4;
        var size = stride * window.Height;
        if (_scratch.Length < size) _scratch = new byte[Math.Max(size, _scratch.Length * 2)];
        var s = pixelSize / face.UnitsPerEm;
        _rasterizer.Render(face, glyphId, new Matrix3x2(s, 0, 0, -s, -window.X, -window.Y), foreground, _scratch, window.Width, window.Height, stride, out var usesForeground);
        Atlas.Write(page, rect, _scratch, stride);
        entry = new MaskEntry(page, rect, window.X, window.Y);
        _glyphs[usesForeground ? plain with { Foreground = foreground, ByForeground = true } : plain] = entry;
        _glyphsOn[page]++;
        return true;
    }

    /// <summary>
    /// Makes room for what the last <see cref="TryGetGlyph"/> that returned false asked for, so asking again succeeds:
    /// evicts the page used longest ago when the atlas is full; when the cache holds the most entries, lets go of those
    /// without pixels and evicts the pages used longest ago until it holds fewer. A renderer that draws from the atlas
    /// later (a GPU's) first finishes what it recorded. Does nothing when nothing asked for room.
    /// </summary>
    public void MakeRoom()
    {
        switch (_shortOf)
        {
            case Shortage.Room:
                Evict(Atlas.LeastRecentlyUsedPage());
                break;
            case Shortage.Entries:
                Forget(page: -1);
                while (_glyphs.Count >= MaxEntries) Evict(LeastRecentlyUsedHolding());
                break;
            case Shortage.None:
            default:
                break;
        }
        _shortOf = Shortage.None;
    }

    /// <summary>Evicts <paramref name="page"/> of the atlas and forgets the glyphs that were on it.</summary>
    internal void Evict(int page)
    {
        Atlas.Evict(page);
        Forget(page);
        _glyphsOn[page] = 0;
    }

    private int LeastRecentlyUsedHolding()
    {
        var least = -1;
        for (var i = 0; i < Atlas.PageCount; i++)
        {
            if (_glyphsOn[i] > 0 && (least < 0 || Atlas.LastUse(i) < Atlas.LastUse(least))) least = i;
        }
        // Only glyphs with pixels are left, and each is on a page.
        return least >= 0 ? least : throw new InvalidOperationException("The cache is full, yet no page holds its glyphs.");
    }

    /// <summary>Removes the entries on <paramref name="page"/>, or, for -1, those without pixels.</summary>
    private void Forget(int page)
    {
        // Removing while enumerating is allowed, and allocates nothing.
        foreach (var (key, entry) in _glyphs)
        {
            if (page < 0 ? entry.IsEmpty : !entry.IsEmpty && entry.Page == page) _glyphs.Remove(key);
        }
    }

    /// <summary>
    /// Renders the part of a glyph inside <paramref name="region"/> (at most <see cref="TileSize"/> square) at any
    /// transform, for glyphs that cannot be cached (rotated, skewed or larger than a page): premultiplied RGBA8 into
    /// <paramref name="pixels"/>, <c>region.Width * 4</c> bytes per row. Draws nothing for a glyph without a color form.
    /// </summary>
    /// <param name="fontToDevice">Maps the glyph's font units (y up) to device pixels.</param>
    public void RenderRegion(IGlyphTypeface face, ushort glyphId, Matrix3x2 fontToDevice, Color foreground, PixelRect region, Span<byte> pixels)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (region.Width > TileSize || region.Height > TileSize) throw new ArgumentOutOfRangeException(nameof(region), "A region is at most one tile.");
        var stride = region.Width * 4;
        pixels[..(stride * region.Height)].Clear();
        _rasterizer.Render(face, glyphId, fontToDevice * Matrix3x2.CreateTranslation(-region.X, -region.Y), foreground, pixels, region.Width, region.Height, stride, out _);
    }

    /// <summary>The pixels the glyph covers at <paramref name="pixelSize"/>, upright with its origin at (0, 0).</summary>
    private static PixelRect Window(IGlyphTypeface face, ushort glyphId, float pixelSize)
    {
        var bounds = face.GetGlyphBounds(glyphId);
        if (bounds.IsEmpty || !(pixelSize > 0) || !float.IsFinite(pixelSize)) return default;
        var s = pixelSize / face.UnitsPerEm;
        return PixelRect.Enclosing(bounds.TransformBounds(new Matrix3x2(s, 0, 0, -s, 0, 0)));
    }

    private readonly record struct Key(int CacheId, ushort Glyph, float PixelSize, Color Foreground, bool ByForeground);

    private enum Shortage
    {
        None,
        Room,
        Entries,
    }
}
