using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Testing;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.Software.Tests;

/// <summary>What the CPU renderer reports its caches hold (<see cref="SoftwareRenderer.Caches"/>): all of it managed.</summary>
public class CachesTests
{
    private static readonly RendererCaches s_nothing = new(
        Masks: new CacheMemory(0, 2 * 256 * 256, 0, 0),
        ColorGlyphs: new CacheMemory(0, 2 * 128 * 128 * 4, 0, 0),
        LargeMasks: new CacheMemory(0, 64L << 20, 0, 0),
        Shadows: new CacheMemory(0, ShadowMasks.Budget, 0, 0),
        Bitmaps: default,
        Video: default);

    [Fact]
    public void Each_cache_reports_what_it_keeps_in_the_managed_heap_within_its_limits()
    {
        var atlas = new MaskAtlas(pageSize: 256, maxPages: 2);
        var colorAtlas = new MaskAtlas(pageSize: 128, maxPages: 2, bytesPerPixel: 4);
        using var renderer = new SoftwareRenderer(atlas, colorAtlas);
        Assert.Equal(s_nothing, renderer.Caches);

        // A small path and a color glyph in the atlases, a path too large for an atlas page and a blurred shadow, each
        // kept from its second frame but the glyph, kept from its first; a bitmap, read where it is.
        var star = Path.Parse("M40 10 L48 34 L72 34 L52 48 L60 72 L40 58 L20 72 L28 48 L8 34 L32 34 Z");
        var large = Path.Circle(new Point(300, 200), 180);
        var bitmap = Bitmap.Create(64, 48, (byte)90, static (pixels, gray) => pixels.Fill(gray));
        var scene = Record(ctx =>
        {
            ctx.DrawBoxShadow(new Rect(420, 260, 120, 80), 12, new BoxShadow(Color.FromRgba(0, 0, 0, 90), 0, 8, 18));
            ctx.FillPath(star, Colors.Teal);
            ctx.FillPath(large, Color.FromRgba(0, 0, 255, 40));
            ctx.DrawGlyphRun(Face.CreateRun(24, TestTypeface.Badge), new Point(100, 40), Colors.Black);
            ctx.DrawBitmap(bitmap, new Rect(400, 20, 64, 48));
        }, Colors.White);
        var size = new Size(600, 400);
        renderer.Render(scene, size, 1, null);
        Assert.Equal(s_nothing with { ColorGlyphs = s_nothing.ColorGlyphs with { Managed = 128 * 128 * 4 } }, renderer.Caches);
        renderer.Render(scene, size, 1, null);

        var kept = renderer.Caches;
        Assert.Equal(s_nothing with
        {
            Masks = s_nothing.Masks with { Managed = 256 * 256 },
            ColorGlyphs = s_nothing.ColorGlyphs with { Managed = 128 * 128 * 4 },
            LargeMasks = s_nothing.LargeMasks with { Managed = kept.LargeMasks.Managed },
            Shadows = s_nothing.Shadows with { Managed = renderer.ShadowMasks.Bytes },
        }, kept);
        // The circle's mask, give or take its anti-aliased edge and the pixel its position falls in, and the shadow's.
        Assert.InRange(kept.LargeMasks.Managed, 360 * 360, 364 * 364);
        Assert.InRange(kept.Shadows.Managed, 120 * 80, 400 * 400);
        Assert.Equal(0, kept.Gpu);
        Assert.True(kept.IsWithinLimits);

        // Many paths, each kept, overflow the mask atlas again and again: it holds its two pages, and no more.
        var many = Record(ctx =>
        {
            for (var i = 0; i < 60; i++) ctx.FillPath(Path.Circle(new Point(40 + ((i % 10) * 50), 40 + ((i / 10) * 50)), 20 + (i % 7)), Colors.Black);
        }, Colors.White);
        for (var i = 0; i < 3; i++) renderer.Render(many, size, 1, null);
        Assert.True(atlas.Evictions > 0, "The atlas should have overflowed.");
        Assert.Equal(s_nothing.Masks with { Managed = 2 * 256 * 256 }, renderer.Caches.Masks);
        Assert.True(renderer.Caches.IsWithinLimits);

        // Reading them allocates nothing.
        Assert.Equal(0, Allocations.Measure(() => _ = renderer.Caches));
    }

    [Fact]
    public void Two_renderers_caches_add_up_kind_by_kind()
    {
        using var first = new SoftwareRenderer(new MaskAtlas(pageSize: 256, maxPages: 2), new MaskAtlas(pageSize: 128, maxPages: 2, bytesPerPixel: 4));
        using var second = new SoftwareRenderer(new MaskAtlas(pageSize: 256, maxPages: 2), new MaskAtlas(pageSize: 128, maxPages: 2, bytesPerPixel: 4));
        var scene = Record(ctx => ctx.DrawGlyphRun(Face.CreateRun(24, TestTypeface.Badge), new Point(10, 40), Colors.Black), Colors.White);
        first.Render(scene, new Size(100, 60), 1, null);

        var both = first.Caches + second.Caches;
        Assert.Equal(new CacheMemory(128 * 128 * 4, 4 * 128 * 128 * 4, 0, 0), both.ColorGlyphs);
        Assert.Equal(new CacheMemory(0, 4 * 256 * 256, 0, 0), both.Masks);
        Assert.Equal(128 * 128 * 4, both.Managed);
        Assert.Equal(both, RendererCaches.Add(first.Caches, second.Caches));
    }
}
