using Cis.Graphics.Rasterization;

namespace Cis.Graphics.Tests;

public sealed class ColorGlyphCacheTests
{
    [Fact]
    public void A_glyph_that_uses_the_foreground_is_cached_per_foreground()
    {
        var cache = new ColorGlyphCache(new MaskAtlas(64, 1, 4));
        var face = new SizedTypeface();
        Assert.True(cache.TryGetGlyph(face, SizedTypeface.Square, 10, Color.FromRgb(255, 0, 0), out var red));
        Assert.True(cache.TryGetGlyph(face, SizedTypeface.Square, 10, Color.FromRgb(0, 0, 255), out var blue));
        Assert.NotEqual(red.Rect, blue.Rect);
        Assert.Equal((255, 0, 0, 255), Pixel(cache, red, 5, 5));
        Assert.Equal((0, 0, 255, 255), Pixel(cache, blue, 5, 5));
        // Asking again finds them: nothing more is rendered.
        Assert.True(cache.TryGetGlyph(face, SizedTypeface.Square, 10, Color.FromRgb(255, 0, 0), out var again));
        Assert.Equal(red, again);
    }

    [Fact]
    public void A_glyph_that_does_not_use_the_foreground_is_cached_once()
    {
        var cache = new ColorGlyphCache(new MaskAtlas(64, 1, 4));
        var face = new SizedTypeface();
        // At 40 pixels per em the square is a palette color.
        Assert.True(cache.TryGetGlyph(face, SizedTypeface.Square, 40, Colors.Red, out var first));
        Assert.True(cache.TryGetGlyph(face, SizedTypeface.Square, 40, Colors.Blue, out var second));
        Assert.Equal(first, second);
        Assert.Equal((0, 128, 0, 255), Pixel(cache, first, 20, 20));
    }

    [Fact]
    public void Entries_on_an_evicted_page_are_forgotten()
    {
        var atlas = new MaskAtlas(64, 1, 4);
        var cache = new ColorGlyphCache(atlas);
        var face = new SizedTypeface();
        Assert.True(cache.TryGetGlyph(face, SizedTypeface.Square, 40, Colors.Red, out var before));
        cache.Evict(before.Page);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, atlas.GetPagePixels(before.Page)[(before.Rect.Y * atlas.Stride) + (before.Rect.X * 4) + 3]);
        Assert.True(cache.TryGetGlyph(face, SizedTypeface.Square, 40, Colors.Red, out var after));
        Assert.Equal((0, 128, 0, 255), Pixel(cache, after, 20, 20));
    }

    [Fact]
    public void A_full_atlas_asks_for_room()
    {
        var cache = new ColorGlyphCache(new MaskAtlas(64, 1, 4));
        var face = new SizedTypeface();
        // 40-pixel squares: one fits a 64-pixel page, a second of another size does not.
        Assert.True(cache.TryGetGlyph(face, SizedTypeface.Square, 40, Colors.Red, out _));
        Assert.False(cache.TryGetGlyph(face, SizedTypeface.Square, 41, Colors.Red, out _));
        Assert.True(cache.FitsInAtlas(face, SizedTypeface.Square, 62));
        Assert.False(cache.FitsInAtlas(face, SizedTypeface.Square, 63));
    }

    [Fact]
    public void Glyphs_without_a_color_form_or_ink_are_empty()
    {
        var cache = new ColorGlyphCache(new MaskAtlas(64, 1, 4));
        var face = new SizedTypeface();
        Assert.True(cache.TryGetGlyph(face, 0, 40, Colors.Red, out var entry));
        Assert.True(entry.IsEmpty);
        var pixels = Enumerable.Repeat((byte)7, 16 * 16 * 4).ToArray();
        cache.RenderRegion(face, 0, System.Numerics.Matrix3x2.Identity, Colors.Red, new PixelRect(0, 0, 16, 16), pixels);
        Assert.All(pixels, p => Assert.Equal(0, p));
        Assert.Throws<ArgumentOutOfRangeException>(() => cache.RenderRegion(face, 0, default, Colors.Red, new PixelRect(0, 0, 1025, 1), new byte[1025 * 4]));
        Assert.Throws<ArgumentException>(() => new ColorGlyphCache(new MaskAtlas(64, 1)));
    }

    /// <summary>
    /// Blank glyphs take no room in the atlas, so a size changing every frame would add entries forever: past the most
    /// entries the cache asks for room as when the atlas is full, and making it lets go of them.
    /// </summary>
    [Fact]
    public void Blank_glyphs_at_ever_new_sizes_fill_the_cache_until_it_asks_for_room()
    {
        var atlas = new MaskAtlas(64, 1, 4);
        var cache = new ColorGlyphCache(atlas);
        var face = new SizedTypeface();
        var size = 10f;
        for (var i = 0; i < ColorGlyphCache.MaxEntries; i++, size += 0.01f) Assert.True(cache.TryGetGlyph(face, 0, size, Colors.Red, out _));
        Assert.Equal(ColorGlyphCache.MaxEntries, cache.Count);
        Assert.True(cache.TryGetGlyph(face, 0, 10, Colors.Red, out var known));
        Assert.True(known.IsEmpty);
        Assert.False(cache.TryGetGlyph(face, 0, size, Colors.Red, out _));
        cache.MakeRoom();
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, atlas.Evictions);
        Assert.True(cache.TryGetGlyph(face, 0, size, Colors.Red, out _));
        Assert.Equal(1, cache.Count);
    }

    private static (int R, int G, int B, int A) Pixel(ColorGlyphCache cache, MaskEntry entry, int x, int y)
    {
        var i = ((entry.Rect.Y + y) * cache.Atlas.Stride) + ((entry.Rect.X + x) * 4);
        var p = cache.Atlas.GetPagePixels(entry.Page);
        return (p[i], p[i + 1], p[i + 2], p[i + 3]);
    }

    /// <summary>
    /// A square filling the em that is drawn in the foreground color below 20 pixels per em and in green at larger
    /// sizes, as a bitmap glyph that falls back to its outline at small sizes would.
    /// </summary>
    private sealed class SizedTypeface : IGlyphTypeface
    {
        public const ushort Square = 1;

        public int CacheId => 77;

        public float UnitsPerEm => 1000;

        public bool TryGetGlyphOutline(ushort glyphId, IPathSink sink) => false;

        public bool IsColorGlyph(ushort glyphId) => glyphId == Square;

        public bool TryGetColorGlyph(ushort glyphId, float pixelsPerEm, IColorGlyphSink sink)
        {
            if (glyphId != Square) return false;
            sink.PushClipRect(Rect.FromLTRB(0, 0, 1000, 1000));
            sink.FillSolid(pixelsPerEm < 20 ? GlyphColor.Foreground(1) : GlyphColor.Palette(Color.FromRgb(0, 128, 0)));
            sink.PopClip();
            return true;
        }

        public Rect GetGlyphBounds(ushort glyphId) => glyphId == Square ? Rect.FromLTRB(0, 0, 1000, 1000) : Rect.Empty;
    }
}
