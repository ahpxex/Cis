using System.Numerics;
using Cis.Graphics.Rasterization;
using Cis.Testing;

namespace Cis.Graphics.Tests;

public class CacheTests
{
    [Fact]
    public void Lru_evicts_least_recently_used_entries_to_fit_the_budget()
    {
        var evicted = new List<string>();
        var cache = new LruCache<string, int>(10, (key, _) => evicted.Add(key));
        cache.Add("a", 1, 4);
        cache.Add("b", 2, 4);
        Assert.True(cache.TryGet("a", out _));

        cache.Add("c", 3, 4);

        Assert.Equal(["b"], evicted);
        Assert.Equal(8, cache.TotalCost);
        Assert.True(cache.TryGet("a", out var a));
        Assert.Equal(1, a);
        Assert.False(cache.TryGet("b", out _));
    }

    [Fact]
    public void Lru_peeks_at_the_least_recently_used_entry_without_using_it()
    {
        var cache = new LruCache<string, int>(10);
        Assert.False(cache.TryPeekLeastRecent(out _, out _));
        cache.Add("a", 1, 2);
        cache.Add("b", 2, 2);
        Assert.True(cache.TryPeekLeastRecent(out var key, out var value));
        Assert.Equal(("a", 1), (key, value));
        // Peeking didn't use it: still the least recent.
        Assert.True(cache.TryPeekLeastRecent(out key, out _));
        Assert.Equal("a", key);
        Assert.True(cache.TryGet("a", out _));
        Assert.True(cache.TryPeekLeastRecent(out key, out _));
        Assert.Equal("b", key);
    }

    [Fact]
    public void Lru_rejects_entries_larger_than_the_budget()
    {
        var cache = new LruCache<string, int>(10);
        cache.Add("a", 1, 4);
        Assert.False(cache.Add("huge", 2, 11));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Lru_replacing_and_clearing_release_every_entry()
    {
        var evicted = new List<int>();
        var cache = new LruCache<string, int>(10, (_, value) => evicted.Add(value));
        cache.Add("a", 1, 2);
        cache.Add("a", 2, 3);
        cache.Add("b", 3, 3);
        cache.Clear();

        Assert.Equal([1, 2, 3], evicted.Order());
        Assert.Equal(0, cache.TotalCost);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Split_translation_keeps_the_fraction_in_zero_to_one()
    {
        var m = MaskCache.SplitTranslation(Matrix3x2.CreateTranslation(10.25f, -3.75f), out var dx, out var dy);
        Assert.Equal((10, -4), (dx, dy));
        Assert.Equal(0.25f, m.M31);
        Assert.Equal(0.25f, m.M32);
    }

    [Theory]
    [InlineData(3.5f, 7f, 103.5f, -20f)]
    [InlineData(10.3f, 0.7f, 110.3f, 1000.7f)]
    [InlineData(-0.1f, 2.2f, 4999.9f, -797.8f)]
    public void Whole_pixel_moves_produce_the_same_mask_key(float x1, float y1, float x2, float y2)
    {
        var path = Path.Circle(new Point(0, 0), 10);
        var a = MaskCache.SplitTranslation(Matrix3x2.CreateTranslation(x1, y1), out _, out _);
        var b = MaskCache.SplitTranslation(Matrix3x2.CreateTranslation(x2, y2), out _, out _);
        Assert.Equal(new PathMaskKey(path, a, null), new PathMaskKey(path, b, null));
    }

    [Theory]
    [InlineData(10.3f, 10, 0.25f)]
    [InlineData(10.9f, 11, 0f)]
    [InlineData(-0.1f, 0, 0f)]
    [InlineData(-0.2f, -1, 0.75f)]
    public void Split_translation_rounds_to_a_quarter_pixel(float translation, int whole, float fraction)
    {
        var m = MaskCache.SplitTranslation(Matrix3x2.CreateTranslation(translation, 0), out var dx, out _);
        Assert.Equal(whole, dx);
        Assert.Equal(fraction, m.M31);
    }

    [Fact]
    public void Large_paths_rasterize_whole_into_a_reused_buffer()
    {
        var cache = new MaskCache(new MaskAtlas(pageSize: 256));
        var key = new PathMaskKey(Path.Rectangle(new Rect(0, 0, 1000, 600)), Matrix3x2.Identity, null);
        Assert.True(cache.TryRasterizeWhole(key, out var first));
        Assert.Equal((1000, 600, 0, 0), (first.Width, first.Height, first.OffsetX, first.OffsetY));
        Assert.Equal(255, first.Pixels[(300 * 1000) + 500]);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var second = Rasterize(cache, key);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(1000 * 600, second);
        // Flattening allocates a few small lists; the 600 KB mask buffer is reused.
        Assert.True(allocated < 64 * 1024, $"allocated {allocated} bytes");

        static int Rasterize(MaskCache cache, PathMaskKey key)
        {
            Assert.True(cache.TryRasterizeWhole(key, out var image));
            return image.Pixels.Length;
        }
    }

    [Fact]
    public void Oversized_paths_are_rasterized_only_where_visible()
    {
        var cache = new MaskCache(new MaskAtlas(pageSize: 256));
        var path = Path.Rectangle(new Rect(0, 0, MaskCache.MaxLargeMaskSide + 100, 50));
        Assert.False(cache.TryRasterizeWhole(new PathMaskKey(path, Matrix3x2.Identity, null), out _));

        var image = cache.RasterizeClipped(path, Matrix3x2.CreateTranslation(-10, 0), null, new PixelRect(0, 0, 300, 200));
        Assert.Equal((300, 50, 0, 0), (image.Width, image.Height, image.OffsetX, image.OffsetY));
        Assert.Equal(255, image.Pixels[(25 * 300) + 150]);

        Assert.True(cache.RasterizeClipped(path, Matrix3x2.Identity, null, new PixelRect(0, 100, 300, 50)).IsEmpty);

        // Strokes take the outline route: a 2-unit stroke along the top edge covers rows -1 and 0.
        var stroke = cache.RasterizeClipped(path, Matrix3x2.Identity, new StrokeStyle(2), new PixelRect(0, -5, 300, 10));
        Assert.Equal(-1, stroke.OffsetY);
        Assert.Equal(255, stroke.Pixels[150]);
        Assert.Equal(255, stroke.Pixels[stroke.Width + 150]);
        Assert.Equal(0, stroke.Pixels[(2 * stroke.Width) + 150]);
    }

    [Fact]
    public void Filling_an_oversized_path_again_allocates_nothing()
    {
        var cache = new MaskCache(new MaskAtlas(pageSize: 256));
        var circle = Path.Circle(new Point(3000, 3000), 3000);
        var clip = new PixelRect(0, 2900, 400, 200);
        _ = cache.RasterizeClipped(circle, Matrix3x2.Identity, null, clip);

        Assert.Equal(0, Allocations.Measure(() => _ = cache.RasterizeClipped(circle, Matrix3x2.Identity, null, clip)));
        var image = cache.RasterizeClipped(circle, Matrix3x2.Identity, null, clip);
        Assert.Equal((400, 200), (image.Width, image.Height));
        Assert.Equal(255, image.Pixels[(100 * 400) + 399]);
    }

    [Theory]
    [InlineData(10.3f, 5.6f, 10, 6, 1)]
    [InlineData(10.9f, 5.4f, 11, 5, 0)]
    [InlineData(-0.1f, -0.4f, 0, 0, 0)]
    [InlineData(-0.3f, 0f, -1, 0, 3)]
    // Ties round up, never to even: evenly spaced positions must snap evenly.
    [InlineData(0.125f, 16.5f, 0, 17, 1)]
    [InlineData(0.375f, 17.5f, 0, 18, 2)]
    [InlineData(-0.125f, -0.5f, 0, 0, 0)]
    public void Glyph_origins_snap_to_quarter_pixels_horizontally_and_whole_pixels_vertically(float x, float y, int px, int py, int bin)
    {
        Assert.Equal(bin, MaskCache.SnapGlyphOrigin(new Point(x, y), out var sx, out var sy));
        Assert.Equal((px, py), (sx, sy));
    }

    /// <summary>
    /// Blank glyphs and empty paths take no room in the atlas, so a size changing every frame, or an empty path made
    /// anew every frame, would add entries forever: past the most of each the cache asks for room as when the atlas is
    /// full, and making it lets go of them.
    /// </summary>
    [Fact]
    public void Blank_masks_fill_the_cache_until_it_asks_for_room()
    {
        var atlas = new MaskAtlas(pageSize: 256);
        var cache = new MaskCache(atlas);
        var face = new TestTypeface();
        var size = 10f;
        for (var i = 0; i < MaskCache.MaxGlyphs; i++, size += 0.01f) Assert.True(cache.TryGetGlyph(face, TestTypeface.Picture, size, 0, out _));
        Assert.True(cache.TryGetGlyph(face, TestTypeface.Picture, 10, 0, out var known));
        Assert.True(known.IsEmpty);
        Assert.False(cache.TryGetGlyph(face, TestTypeface.Picture, size, 0, out _));

        // Paths count apart from glyphs.
        var empty = new List<Path>();
        for (var i = 0; i < MaskCache.MaxPaths; i++)
        {
            empty.Add(new PathBuilder().Build());
            Assert.True(cache.TryGetPath(new PathMaskKey(empty[^1], Matrix3x2.Identity, null), out _));
        }
        Assert.Equal(MaskCache.MaxGlyphs + MaskCache.MaxPaths, cache.Count);
        Assert.False(cache.TryGetPath(new PathMaskKey(new PathBuilder().Build(), Matrix3x2.Identity, null), out _));

        cache.MakeRoom();
        Assert.Equal(MaskCache.MaxGlyphs, cache.Count);
        Assert.True(cache.TryGetPath(new PathMaskKey(new PathBuilder().Build(), Matrix3x2.Identity, null), out _));
        Assert.False(cache.TryGetGlyph(face, TestTypeface.Picture, size, 0, out _));
        cache.MakeRoom();
        Assert.True(cache.TryGetGlyph(face, TestTypeface.Picture, size, 0, out _));
        Assert.Equal(2, cache.Count);
        Assert.Equal(0, atlas.Evictions);
    }

    [Fact]
    public void Glyphs_larger_than_a_page_do_not_fit_in_the_atlas()
    {
        var cache = new MaskCache(new MaskAtlas(1024));
        var face = new ResourceTests.BoxTypeface(); // 1000 units tall at 1000 units per em
        Assert.True(cache.FitsInAtlas(face, 1, 1000));
        Assert.False(cache.FitsInAtlas(face, 1, 1100));
    }

    [Fact]
    public void Pixel_rects_enclose_intersect_and_inflate()
    {
        Assert.Equal(new PixelRect(-1, 2, 4, 2), PixelRect.Enclosing(Rect.FromLTRB(-0.5f, 2, 2.1f, 3.9f)));
        Assert.Equal(new PixelRect(2, 2, 3, 1), new PixelRect(0, 0, 5, 3).Intersect(new PixelRect(2, 2, 9, 9)));
        Assert.True(new PixelRect(0, 0, 5, 3).Intersect(new PixelRect(5, 0, 2, 2)).IsEmpty);
        Assert.Equal(new PixelRect(-1, -1, 4, 4), new PixelRect(0, 0, 2, 2).Inflate(1));
        Assert.True(default(PixelRect).Inflate(3).IsEmpty);
        // Huge coordinates clamp instead of overflowing.
        Assert.False(PixelRect.Enclosing(Rect.Infinite.TransformBounds(Matrix3x2.CreateScale(8))).IsEmpty);
    }
}
