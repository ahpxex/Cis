using System.Numerics;
using Cis.Graphics.Rasterization;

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
        Assert.True(cache.TryRasterizeLarge(key, out var first));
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
            Assert.True(cache.TryRasterizeLarge(key, out var image));
            return image.Pixels.Length;
        }
    }

    [Fact]
    public void Oversized_paths_are_rasterized_only_where_visible()
    {
        var cache = new MaskCache(new MaskAtlas(pageSize: 256));
        var path = Path.Rectangle(new Rect(0, 0, MaskCache.MaxLargeMaskSide + 100, 50));
        Assert.False(cache.TryRasterizeLarge(new PathMaskKey(path, Matrix3x2.Identity, null), out _));

        var image = cache.RasterizeClipped(path, Matrix3x2.CreateTranslation(-10, 0), null, new PixelRect(0, 0, 300, 200));
        Assert.Equal((300, 50, 0, 0), (image.Width, image.Height, image.OffsetX, image.OffsetY));
        Assert.Equal(255, image.Pixels[(25 * 300) + 150]);

        Assert.True(cache.RasterizeClipped(path, Matrix3x2.Identity, null, new PixelRect(0, 100, 300, 50)).IsEmpty);
    }
}
