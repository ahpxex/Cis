using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Testing;

namespace Cis.Rendering.Gpu.Testing;

/// <summary>
/// Path masks are kept from the second time they are drawn: drawn once (uploaded for that frame only), a mask has the
/// pixels it has when kept, and a path whose transform changes every frame keeps nothing and allocates no managed
/// memory once warm.
/// </summary>
public abstract class GpuPathMaskTests : GpuRendererTests
{
    private static readonly Size s_size = new(160, 160);

    private static Scene Star(float angle, float scale, bool stroke) => TestScenes.Record(ctx =>
    {
        var transform = Matrix3x2.CreateTranslation(-20, -20) * Matrix3x2.CreateRotation(angle) * Matrix3x2.CreateScale(scale) *
            Matrix3x2.CreateTranslation(80.3f, 79.6f);
        using (ctx.PushTransform(transform))
        {
            ctx.FillPath(TestScenes.Star, Color.FromRgba(30, 90, 200, 200));
            if (stroke) ctx.StrokePath(TestScenes.Star, new StrokeStyle(2.5f, LineCap.Round, LineJoin.Round), Colors.Black);
        }
    }, Colors.White);

    [Theory]
    [InlineData(1f, false)]
    [InlineData(1f, true)]
    [InlineData(3f, false)]
    [InlineData(3f, true)]
    public void A_path_drawn_once_has_the_pixels_it_has_once_kept(float scale, bool stroke)
    {
        var scene = Star(0.3f, scale, stroke);
        var atlas = new MaskAtlas(pageSize: 64, maxPages: 2);
        using var renderer = CreateRenderer(atlas);
        renderer.Render(scene, s_size, 1, null);
        var once = renderer.Read().Pixels;
        Assert.Equal(0, atlas.PageCount);
        renderer.Render(scene, s_size, 1, null);
        Assert.Equal(once, renderer.Read().Pixels);
        renderer.Render(scene, s_size, 1, null);
        Assert.Equal(once, renderer.Read().Pixels);
        // The small star's masks (fill, and stroke) are kept in the atlas from their second frame; the large star's as
        // textures of their own.
        if (scale == 1) Assert.InRange(atlas.PageCount, 1, 2);
        else Assert.Equal(0, atlas.PageCount);
    }

    [Fact]
    public void A_path_turning_every_frame_keeps_nothing_and_allocates_nothing()
    {
        // Angles none drew before, frame after frame.
        var scenes = Enumerable.Range(0, 1200).Select(i => Star(i * 0.0173f, 1.5f, stroke: true)).ToArray();
        var next = 0;
        var atlas = new MaskAtlas();
        using var renderer = CreateRenderer(atlas);
        void Frames(int count)
        {
            for (var i = 0; i < count; i++) renderer.Render(scenes[next++], s_size, 1, null);
        }
        // As the steady state test does: warm up until frames run allocation-free, which they never would if drawing
        // the turning star allocated.
        Frames(100);
        var settled = false;
        long managed = 0;
        for (var attempt = 0; attempt < 20 && !settled; attempt++)
        {
            var start = GC.GetAllocatedBytesForCurrentThread();
            Frames(25);
            managed = GC.GetAllocatedBytesForCurrentThread() - start;
            settled = managed == 0;
        }
        Assert.True(settled, $"Frames kept allocating: {managed} bytes in the last 25 frames.");
        Assert.Equal(0, Allocations.Measure(() => Frames(100)));
        Assert.Equal(0, atlas.PageCount);
    }
}
