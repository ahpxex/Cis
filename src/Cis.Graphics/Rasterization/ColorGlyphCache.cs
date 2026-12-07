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
/// Not thread-safe: one per renderer. Steady drawing of cached glyphs allocates nothing.
/// </para>
/// </remarks>
public sealed class ColorGlyphCache
{
    /// <summary>The largest side of a region <see cref="RenderRegion"/> draws: a square of <see cref="ColorGlyphRasterizer.MaxPixels"/>.</summary>
    public const int TileSize = 1024;

    private readonly ColorGlyphRasterizer _rasterizer = new();
    private readonly Dictionary<Key, Entry> _glyphs = new();
    private byte[] _scratch = [];
    private int _generation;

    /// <param name="atlas">An atlas of 4 bytes per pixel.</param>
    public ColorGlyphCache(MaskAtlas atlas)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        if (atlas.BytesPerPixel != 4) throw new ArgumentException("Color glyphs need an atlas of 4 bytes per pixel.", nameof(atlas));
        Atlas = atlas;
        _generation = atlas.Generation;
    }

    public MaskAtlas Atlas { get; }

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
    /// <returns>False if the atlas is full: flush pending draws, reset the atlas and retry.</returns>
    public bool TryGetGlyph(IGlyphTypeface face, ushort glyphId, float pixelSize, Color foreground, out MaskEntry entry)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (Atlas.Generation != _generation)
        {
            _glyphs.Clear();
            _generation = Atlas.Generation;
        }
        var plain = new Key(face.CacheId, glyphId, pixelSize, default, false);
        var colored = plain with { Foreground = foreground, ByForeground = true };
        if (_glyphs.TryGetValue(plain, out var known))
        {
            if (!known.UsesForeground)
            {
                entry = known.Mask;
                return true;
            }
            if (_glyphs.TryGetValue(colored, out known))
            {
                entry = known.Mask;
                return true;
            }
        }

        var window = Window(face, glyphId, pixelSize);
        if (window.IsEmpty || !face.IsColorGlyph(glyphId))
        {
            entry = MaskEntry.Empty;
            _glyphs[plain] = new Entry(entry, false);
            return true;
        }
        if (!Atlas.TryAllocate(window.Width, window.Height, out var page, out var rect))
        {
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
        if (usesForeground)
        {
            _glyphs[plain] = new Entry(default, true);
            _glyphs[colored] = new Entry(entry, true);
        }
        else
        {
            _glyphs[plain] = new Entry(entry, false);
        }
        return true;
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

    /// <summary>A cached glyph; for one whose pixels depend on the foreground, the entry without a color only says so.</summary>
    private readonly record struct Entry(MaskEntry Mask, bool UsesForeground);
}
