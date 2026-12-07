using Cis.Graphics.Rasterization;

namespace Cis.Graphics.Tests;

public class AtlasTests
{
    [Fact]
    public void Allocations_do_not_overlap()
    {
        var atlas = new MaskAtlas(128, 1);
        var rects = new List<PixelRect>();
        var rng = new Random(42);
        while (atlas.TryAllocate(rng.Next(3, 20), rng.Next(3, 20), out _, out var r)) rects.Add(r);
        Assert.True(rects.Count > 20);
        for (var i = 0; i < rects.Count; i++)
        {
            for (var j = i + 1; j < rects.Count; j++)
            {
                var a = rects[i];
                var b = rects[j];
                var overlap = a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;
                Assert.False(overlap, $"{a} overlaps {b}");
            }
        }
    }

    [Fact]
    public void Reset_bumps_generation_and_frees_space()
    {
        var atlas = new MaskAtlas(64, 1);
        while (atlas.TryAllocate(30, 30, out _, out _)) { }
        var gen = atlas.Generation;
        atlas.Reset();
        Assert.Equal(gen + 1, atlas.Generation);
        Assert.True(atlas.TryAllocate(30, 30, out _, out _));
    }

    [Fact]
    public void Writes_report_dirty_regions_once()
    {
        var atlas = new MaskAtlas(64, 1);
        Assert.True(atlas.TryAllocate(4, 4, out var page, out var rect));
        atlas.Write(page, rect, new byte[16], 4);
        var dirty = new List<(int Page, PixelRect Region)> { (7, default) };
        atlas.TakeDirtyRegions(dirty);
        Assert.Equal((page, new PixelRect(rect.X - 1, rect.Y - 1, 6, 6)), Assert.Single(dirty));
        atlas.TakeDirtyRegions(dirty);
        Assert.Empty(dirty);
    }

    [Fact]
    public void An_RGBA_atlas_stores_four_bytes_per_pixel()
    {
        var atlas = new MaskAtlas(16, 1, 4);
        Assert.Equal(64, atlas.Stride);
        Assert.True(atlas.TryAllocate(2, 2, out var page, out var rect));
        byte[] image = [1, 2, 3, 4, 5, 6, 7, 8, 0, 0, 0, 0, 9, 10, 11, 12, 13, 14, 15, 16, 0, 0, 0, 0];
        atlas.Write(page, rect, image, 12);
        var pixels = atlas.GetPagePixels(page);
        var at = (rect.Y * 64) + (rect.X * 4);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], pixels.Slice(at, 8).ToArray());
        Assert.Equal([9, 10, 11, 12, 13, 14, 15, 16], pixels.Slice(at + 64, 8).ToArray());
    }
}
