using System.Runtime.CompilerServices;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Testing;

namespace Cis.Rendering.Software.Tests;

/// <summary>
/// Workloads that drive each structure the renderer keeps between frames past its bound, frame after frame: what it
/// keeps stays within the bound, frames keep matching a renderer that starts afresh, and where the design promises it,
/// the steady state allocates nothing.
/// </summary>
public class WorkloadTests
{
    private static readonly Size s_window = new(900, 620);

    /// <summary>
    /// Forty large panel shadows drawn in turn, over and over, their masks (about 1.4 million pixels each) together far
    /// past the shadow budget: each comes back while still recent, so is kept, and pushes out one needed soon. Frames
    /// redraw damage that cuts into the shadow, which makes or reuses the whole mask but composites little of it.
    /// </summary>
    [Fact]
    public void A_cycle_of_large_shadows_past_the_budget_stays_within_it_and_settles_into_allocating_nothing()
    {
        var scenes = Enumerable.Range(0, 40)
            .Select(i => TestScenes.Record(ctx => ctx.DrawBoxShadow(new Rect(150, 110, 600 + (i * 2), 400), 12, new BoxShadow(Color.FromRgba(0, 0, 0, 90), 0, 8, 18)), Colors.White))
            .ToArray();
        using var renderer = new SoftwareRenderer();
        renderer.Render(scenes[0], s_window, 2, null);
        var damage = new Rect(140, 500, 40, 40);
        long most = 0;
        void Round()
        {
            foreach (var scene in scenes)
            {
                renderer.Render(scene, s_window, 2, damage);
                most = Math.Max(most, renderer.ShadowMasks.Bytes);
            }
        }
        for (var i = 0; i < 4; i++) Round();
        // The kept masks fill most of the budget: the cycle really is past it.
        Assert.InRange(renderer.ShadowMasks.Bytes, ShadowMasks.Budget * 3 / 4, ShadowMasks.Budget);
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 2; i++) Round();
        }));
        Assert.InRange(most, 0, ShadowMasks.Budget);

        renderer.Render(scenes[^1], s_window, 2, new Rect(Point.Zero, s_window));
        using var fresh = new SoftwareRenderer();
        fresh.Render(scenes[^1], s_window, 2, null);
        Assert.True(renderer.Pixels.SequenceEqual(fresh.Pixels));
    }

    /// <summary>
    /// Tiny text (a few pixels a glyph) at a size that changes every frame, beside text of a steady size: a full atlas
    /// holds hundreds of thousands of such masks, yet the glyphs kept stay within the cache's bound, and the steady text
    /// still draws right.
    /// </summary>
    [Fact]
    public void Tiny_text_at_a_size_changing_every_frame_keeps_the_mask_cache_within_its_bound()
    {
        using var renderer = new SoftwareRenderer();
        var size = new Size(160, 60);
        var most = 0;
        // Sixty-four runs a frame, each at its own size: past the most glyphs within a couple of hundred frames.
        var frames = (MaskCache.MaxGlyphs / 64 / 3) + 100;
        Scene? last = null;
        for (var frame = 0; frame < frames; frame++)
        {
            last = TinyText(frame);
            renderer.Render(last, size, 1, null);
            most = Math.Max(most, renderer.Masks.Count);
        }
        Assert.InRange(most, 0, MaskCache.MaxGlyphs + MaskCache.MaxPaths);
        Assert.True(renderer.Masks.Atlas.Generation >= 1, "The cache never asked to be reset: the workload does not reach its bound");

        using var fresh = new SoftwareRenderer();
        fresh.Render(last!, size, 1, null);
        Assert.True(renderer.Pixels.SequenceEqual(fresh.Pixels));

        static Scene TinyText(int frame) => TestScenes.Record(ctx =>
        {
            for (var i = 0; i < 64; i++)
            {
                var fontSize = 2 + ((((frame * 64) + i) % 20000) * 0.0001f);
                ctx.DrawGlyphRun(TestScenes.Face.CreateRun(fontSize, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot), new Point(4 + (i % 8 * 18), 4 + (i / 8 * 4)), Colors.Black);
            }
            ctx.DrawGlyphRun(TestScenes.Face.CreateRun(16, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot), new Point(10, 54), Colors.Black);
        }, Colors.White);
    }

    /// <summary>
    /// New tiny paths every frame (as code that builds its paths while drawing makes): a full atlas holds hundreds of
    /// thousands of their masks, yet the paths kept stay within the cache's bound, so those of earlier frames are not
    /// kept alive by it.
    /// </summary>
    [Fact]
    public void A_new_path_every_frame_is_not_kept_alive_by_the_mask_cache()
    {
        using var renderer = new SoftwareRenderer();
        var first = DrawNewPath(renderer, 0);
        var most = 0;
        for (var frame = 1; frame < (MaskCache.MaxPaths / 16) + 100; frame++)
        {
            _ = DrawNewPath(renderer, frame);
            most = Math.Max(most, renderer.Masks.Count);
        }
        Assert.InRange(most, 0, MaskCache.MaxGlyphs + MaskCache.MaxPaths);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(first.TryGetTarget(out _), "The first frame's path is still alive");
    }

    /// <summary>
    /// Draws sixteen dots made for <paramref name="frame"/>; returns a weak reference to the first, and keeps nothing
    /// else.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Path> DrawNewPath(SoftwareRenderer renderer, int frame)
    {
        var paths = Enumerable.Range(0, 16).Select(i => new PathBuilder().AddEllipse(new Rect(4 + (i * 6), 4 + (frame % 13), 2, 2)).Build()).ToArray();
        renderer.Render(TestScenes.Record(ctx =>
        {
            foreach (var path in paths) ctx.FillPath(path, Colors.Black);
        }, Colors.White), new Size(120, 40), 1, null);
        return new WeakReference<Path>(paths[0]);
    }

    /// <summary>
    /// Color glyphs at a size that changes every frame: their atlas fills and starts over, the entries kept stay within
    /// the cache's bound, and the glyphs still draw right.
    /// </summary>
    [Fact]
    public void Color_glyphs_at_a_size_changing_every_frame_keep_the_color_cache_within_its_bound()
    {
        var atlas = new MaskAtlas(256, 1, 4);
        using var renderer = new SoftwareRenderer(new MaskAtlas(), atlas);
        var size = new Size(200, 80);
        var most = 0;
        Scene? last = null;
        for (var frame = 0; frame < 400; frame++)
        {
            var fontSize = 20 + (frame * 0.05f);
            last = TestScenes.Record(ctx => ctx.DrawGlyphRun(TestScenes.Face.CreateRun(fontSize, TestTypeface.Badge, TestTypeface.Picture), new Point(10, 60), Colors.Black), Colors.White);
            renderer.Render(last, size, 1, null);
            most = Math.Max(most, renderer.ColorGlyphs.Count);
        }
        Assert.InRange(most, 0, ColorGlyphCache.MaxEntries + 1);
        Assert.True(atlas.Generation > 0, "The color atlas never filled: the workload does not reach its bound");

        using var fresh = new SoftwareRenderer(new MaskAtlas(), new MaskAtlas(256, 1, 4));
        fresh.Render(last!, size, 1, null);
        Assert.True(renderer.Pixels.SequenceEqual(fresh.Pixels));
    }
}
