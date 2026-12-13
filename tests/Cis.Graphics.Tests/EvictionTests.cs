using System.Numerics;
using System.Runtime.CompilerServices;
using Cis.Graphics.Rasterization;
using Cis.Testing;

namespace Cis.Graphics.Tests;

/// <summary>
/// A full atlas evicts one page at a time, the one least recently used: masks drawn every frame stay while masks made
/// once and not drawn again give way, and the caches forget exactly what was on the page.
/// </summary>
public class EvictionTests
{
    /// <summary>A typeface whose every glyph but 0 is a box half an em wide and an em tall; counts the outlines asked for.</summary>
    private sealed class CountingBoxTypeface : IGlyphTypeface
    {
        public Dictionary<ushort, int> Outlines { get; } = [];
        public int CacheId => 77;
        public float UnitsPerEm => 1000;

        public bool TryGetGlyphOutline(ushort glyphId, IPathSink sink)
        {
            Outlines[glyphId] = Outlines.GetValueOrDefault(glyphId) + 1;
            if (glyphId == 0) return false;
            sink.MoveTo(new Point(0, 0));
            sink.LineTo(new Point(500, 0));
            sink.LineTo(new Point(500, 1000));
            sink.LineTo(new Point(0, 1000));
            sink.Close();
            return true;
        }

        public bool IsColorGlyph(ushort glyphId) => false;
        public bool TryGetColorGlyph(ushort glyphId, float pixelsPerEm, IColorGlyphSink sink) => false;
        public Rect GetGlyphBounds(ushort glyphId) => glyphId == 0 ? Rect.Empty : new Rect(0, 0, 500, 1000);
    }

    /// <summary>Gets a glyph as a renderer does: when the cache has no room, it makes room and the second try succeeds.</summary>
    private static MaskEntry Glyph(MaskCache cache, IGlyphTypeface face, ushort glyph, float size)
    {
        if (cache.TryGetGlyph(face, glyph, size, 0, out var entry)) return entry;
        cache.MakeRoom();
        Assert.True(cache.TryGetGlyph(face, glyph, size, 0, out entry), "Making room did not make room.");
        return entry;
    }

    private static MaskEntry PathMask(MaskCache cache, Path path)
    {
        var key = new PathMaskKey(path, Matrix3x2.Identity, null);
        if (cache.TryGetPath(key, out var entry)) return entry;
        cache.MakeRoom();
        Assert.True(cache.TryGetPath(key, out entry), "Making room did not make room.");
        return entry;
    }

    [Fact]
    public void Evicting_a_page_clears_only_it_and_reports_it_dirty()
    {
        var atlas = new MaskAtlas(64, 2);
        Assert.True(atlas.TryAllocate(60, 60, out var first, out var a));
        Assert.True(atlas.TryAllocate(60, 60, out var second, out var b));
        Assert.NotEqual(first, second);
        atlas.Write(first, a, Enumerable.Repeat((byte)7, 3600).ToArray(), 60);
        atlas.Write(second, b, Enumerable.Repeat((byte)9, 3600).ToArray(), 60);
        var dirty = new List<(int Page, PixelRect Region)>();
        atlas.TakeDirtyRegions(dirty);

        atlas.Evict(first);
        Assert.Equal(1, atlas.Evictions);
        Assert.All(atlas.GetPagePixels(first).ToArray(), p => Assert.Equal(0, p));
        Assert.Equal(9, atlas.GetPagePixels(second)[(b.Y * atlas.Stride) + b.X]);
        atlas.TakeDirtyRegions(dirty);
        Assert.Equal((first, new PixelRect(0, 0, 64, 64)), Assert.Single(dirty));
        // The page takes allocations again; the other is still full.
        Assert.True(atlas.TryAllocate(60, 60, out var again, out _));
        Assert.Equal(first, again);
    }

    [Fact]
    public void The_page_used_longest_ago_is_the_one_to_go_and_filling_a_page_is_no_use_of_it()
    {
        var atlas = new MaskAtlas(64, 2);
        Assert.True(atlas.TryAllocate(30, 30, out var first, out _));
        Assert.True(atlas.TryAllocate(60, 60, out var second, out _));
        // Started after the first, the second page has been used more recently.
        Assert.Equal(first, atlas.LeastRecentlyUsedPage());
        atlas.Touch(first);
        Assert.Equal(second, atlas.LeastRecentlyUsedPage());
        // More masks put in the second page don't make it used.
        Assert.True(atlas.TryAllocate(30, 30, out var filled, out _));
        Assert.Equal(first, filled);
        Assert.True(atlas.TryAllocate(30, 30, out filled, out _));
        Assert.Equal(first, filled);
        Assert.Equal(second, atlas.LeastRecentlyUsedPage());
        // A page that starts over is as recent as its start.
        atlas.Evict(second);
        Assert.Equal(first, atlas.LeastRecentlyUsedPage());
    }

    /// <summary>
    /// Text drawn every frame beside masks made anew every frame (text whose size animates): the atlas fills again and
    /// again, and each time gives up a page of the masks drawn once, never the page of the text drawn every frame.
    /// </summary>
    [Fact]
    public void A_glyph_drawn_every_frame_stays_while_masks_drawn_once_take_turns_with_each_other()
    {
        var atlas = new MaskAtlas(64, 2);
        var cache = new MaskCache(atlas);
        var face = new CountingBoxTypeface();
        var size = 20f;
        for (var frame = 0; frame < 200; frame++)
        {
            var steady = Glyph(cache, face, 1, 20);
            Assert.Equal(255, atlas.GetPagePixels(steady.Page)[((steady.Rect.Y + 10) * atlas.Stride) + steady.Rect.X + 5]);
            for (var i = 0; i < 3; i++) _ = Glyph(cache, face, 2, size += 0.01f);
        }
        Assert.True(atlas.Evictions > 20, $"{atlas.Evictions} evictions: the workload does not fill the atlas.");
        // Once, and perhaps once more if the atlas filled in the frame its second page started.
        Assert.InRange(face.Outlines[1], 1, 2);
        Assert.InRange(cache.Count, 1, 40);
    }

    /// <summary>A path on an evicted page is forgotten and can be collected; the cache keeps those on other pages.</summary>
    [Fact]
    public void A_path_on_an_evicted_page_is_let_go_while_a_path_drawn_every_frame_stays()
    {
        var atlas = new MaskAtlas(64, 2);
        var cache = new MaskCache(atlas);
        var kept = Path.Rectangle(new Rect(0, 0, 50, 50));
        var keptEntry = PathMask(cache, kept);
        var dropped = AddDroppedPath(cache);
        for (var frame = 0; frame < 20; frame++)
        {
            Assert.Equal(keptEntry, PathMask(cache, kept));
            _ = PathMask(cache, Path.Rectangle(new Rect(0, 0, 40 + (frame % 5), 40)));
        }
        Assert.True(atlas.Evictions >= 2, $"{atlas.Evictions} evictions");
        Assert.Equal(255, atlas.GetPagePixels(keptEntry.Page)[((keptEntry.Rect.Y + 25) * atlas.Stride) + keptEntry.Rect.X + 25]);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(dropped.TryGetTarget(out _), "The path of an evicted page is still alive.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Path> AddDroppedPath(MaskCache cache)
    {
        var path = Path.Rectangle(new Rect(0, 0, 50, 50.5f));
        _ = PathMask(cache, path);
        return new WeakReference<Path>(path);
    }

    /// <summary>
    /// Blank glyphs take no room in the atlas but count toward the most glyphs the cache keeps: with the cache full of
    /// them, making room lets go of them, and the next glyph is drawn.
    /// </summary>
    [Fact]
    public void A_cache_full_of_blank_glyphs_makes_room_for_the_next_glyph()
    {
        var atlas = new MaskAtlas(64, 2);
        var cache = new MaskCache(atlas);
        var face = new CountingBoxTypeface();
        var size = 10f;
        for (var i = 0; i < MaskCache.MaxGlyphs; i++, size += 0.01f) Assert.True(cache.TryGetGlyph(face, 0, size, 0, out _));
        Assert.False(cache.TryGetGlyph(face, 1, 20, 0, out _));
        var entry = Glyph(cache, face, 1, 20);
        Assert.False(entry.IsEmpty);
        Assert.Equal(1, cache.Count);
        Assert.Equal(0, atlas.Evictions);
    }

    /// <summary>With the cache full of glyphs that take room, making room evicts the pages they are on, used longest ago first.</summary>
    [Fact]
    public void A_cache_full_of_tiny_glyphs_makes_room_by_evicting_pages()
    {
        var atlas = new MaskAtlas(1024, 2);
        var cache = new MaskCache(atlas);
        var face = new CountingBoxTypeface();
        var size = 2f;
        for (var i = 0; i < MaskCache.MaxGlyphs; i++, size += 0.0001f) Assert.True(cache.TryGetGlyph(face, 1, size, 0, out _));
        Assert.Equal(MaskCache.MaxGlyphs, cache.Count);
        _ = Glyph(cache, face, 1, 30);
        Assert.True(atlas.Evictions >= 1);
        Assert.InRange(cache.Count, 1, MaskCache.MaxGlyphs - 1);
    }

    [Fact]
    public void Making_room_when_nothing_asked_for_it_changes_nothing()
    {
        var atlas = new MaskAtlas(64, 2);
        var cache = new MaskCache(atlas);
        var face = new CountingBoxTypeface();
        _ = Glyph(cache, face, 1, 20);
        cache.MakeRoom();
        Assert.Equal(0, atlas.Evictions);
        Assert.Equal(1, cache.Count);
    }

    /// <summary>
    /// Color glyphs whose pixels depend on the foreground are kept for each color, and evicting the page of one color
    /// forgets only it.
    /// </summary>
    [Fact]
    public void Color_glyphs_of_an_evicted_page_are_forgotten_and_others_kept()
    {
        var atlas = new MaskAtlas(64, 2, 4);
        var cache = new ColorGlyphCache(atlas);
        var face = new TestTypeface();
        Assert.True(cache.FitsInAtlas(face, TestTypeface.Badge, 70));
        // The badge's foreground part takes the color: one entry for each.
        Assert.True(cache.TryGetGlyph(face, TestTypeface.Badge, 70, Colors.Red, out var red));
        Assert.True(cache.TryGetGlyph(face, TestTypeface.Badge, 70, Colors.Blue, out var blue));
        Assert.NotEqual(red, blue);
        Assert.Equal(2, cache.Count);
        Assert.True(cache.TryGetGlyph(face, TestTypeface.Badge, 70, Colors.Red, out var again));
        Assert.Equal(red, again);
        // Each takes most of a 64-pixel page.
        Assert.NotEqual(red.Page, blue.Page);
        cache.Evict(red.Page);
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGetGlyph(face, TestTypeface.Badge, 70, Colors.Blue, out again));
        Assert.Equal(blue, again);
        Assert.True(cache.TryGetGlyph(face, TestTypeface.Badge, 70, Colors.Red, out again));
        Assert.Equal(red.Page, again.Page);
    }

    /// <summary>A color cache full of color glyphs at ever new sizes makes room page by page, and the next glyph is drawn.</summary>
    [Fact]
    public void A_full_color_atlas_makes_room_for_the_next_glyph()
    {
        var atlas = new MaskAtlas(64, 2, 4);
        var cache = new ColorGlyphCache(atlas);
        var face = new TestTypeface();
        for (var size = 20f; size < 40; size += 0.5f)
        {
            if (cache.TryGetGlyph(face, TestTypeface.Picture, size, Colors.Black, out _)) continue;
            cache.MakeRoom();
            Assert.True(cache.TryGetGlyph(face, TestTypeface.Picture, size, Colors.Black, out var entry), "Making room did not make room.");
            Assert.False(entry.IsEmpty);
        }
        Assert.True(atlas.Evictions > 2, $"{atlas.Evictions} evictions");
    }
}
