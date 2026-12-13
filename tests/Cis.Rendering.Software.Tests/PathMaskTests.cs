using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Testing;

namespace Cis.Rendering.Software.Tests;

/// <summary>
/// Path masks are kept from the second time they are drawn: drawn once, a mask has the pixels it has when kept, and a
/// path whose transform changes every frame keeps nothing and, once warm, allocates nothing.
/// </summary>
public class PathMaskTests
{
    private static readonly Size s_size = new(160, 160);

    private static Scene Star(float angle, float scale, bool stroke) => TestScenes.Record(ctx =>
    {
        var transform = Matrix3x2.CreateTranslation(-20, -20) * Matrix3x2.CreateRotation(angle) * Matrix3x2.CreateScale(scale) *
            Matrix3x2.CreateTranslation(80.3f, 79.6f);
        using (ctx.PushTransform(transform))
        {
            if (stroke) ctx.StrokePath(TestScenes.Star, new StrokeStyle(2.5f, LineCap.Round, LineJoin.Round), Colors.Black);
            else ctx.FillPath(TestScenes.Star, Color.FromRgba(30, 90, 200, 200));
        }
    }, Colors.White);

    /// <summary>
    /// Drawn the first time without being kept, the second time kept and the third from what was kept, in the atlas (a
    /// small star) or the large masks (one too large for a 64-pixel page): the same pixels each time.
    /// </summary>
    [Theory]
    [InlineData(1f, false)]
    [InlineData(1f, true)]
    [InlineData(3f, false)]
    [InlineData(3f, true)]
    public void A_path_drawn_once_has_the_pixels_it_has_once_kept(float scale, bool stroke)
    {
        var scene = Star(0.3f, scale, stroke);
        using var renderer = new SoftwareRenderer(new MaskAtlas(pageSize: 64, maxPages: 2));
        renderer.Render(scene, s_size, 1, null);
        var once = renderer.Pixels.ToArray();
        Assert.Equal(0, renderer.Masks.Count);
        renderer.Render(scene, s_size, 1, null);
        Assert.Equal(once, renderer.Pixels.ToArray());
        renderer.Render(scene, s_size, 1, null);
        Assert.Equal(once, renderer.Pixels.ToArray());
        // The small star is kept in the atlas from its second frame; the large one in the large masks.
        Assert.Equal(scale == 1 ? 1 : 0, renderer.Masks.Count);
    }

    /// <summary>
    /// A star turning every frame, filled and stroked: no frame's mask is kept (the atlas never takes a page), and once
    /// warm, frames at angles never drawn before allocate nothing.
    /// </summary>
    [Fact]
    public void A_path_turning_every_frame_keeps_nothing_and_allocates_nothing()
    {
        Scene Frame(int i) => TestScenes.Record(ctx =>
        {
            var transform = Matrix3x2.CreateTranslation(-20, -20) * Matrix3x2.CreateRotation(i * 0.0173f) * Matrix3x2.CreateScale(1.5f) *
                Matrix3x2.CreateTranslation(80, 80);
            using (ctx.PushTransform(transform))
            {
                ctx.FillPath(TestScenes.Star, Color.FromRgba(30, 90, 200, 200));
                ctx.StrokePath(TestScenes.Star, new StrokeStyle(2, LineCap.Round, LineJoin.Round), Colors.Black);
            }
        }, Colors.White);
        var warm = Enumerable.Range(0, 100).Select(Frame).ToArray();
        // Each attempt at measuring draws angles none drew before.
        var measured = Enumerable.Range(100, 400).Select(Frame).ToArray();
        var next = 0;
        using var renderer = new SoftwareRenderer();
        foreach (var scene in warm) renderer.Render(scene, s_size, 1, null);
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 100; i++) renderer.Render(measured[next++], s_size, 1, null);
        }));
        Assert.Equal(0, renderer.Masks.Count);
        Assert.Equal(0, renderer.Masks.Atlas.PageCount);

        // And each frame is what a renderer starting afresh draws.
        using var fresh = new SoftwareRenderer();
        fresh.Render(measured[next - 1], s_size, 1, null);
        Assert.True(renderer.Pixels.SequenceEqual(fresh.Pixels));
    }
}
