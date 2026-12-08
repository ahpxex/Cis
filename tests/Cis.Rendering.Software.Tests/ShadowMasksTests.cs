using System.Numerics;
using Cis.Graphics;
using Cis.Testing;

namespace Cis.Rendering.Software.Tests;

public class ShadowMasksTests
{
    private static ShadowMaskKey Key(int width) =>
        new(width, 40, Matrix3x2.CreateScale(2), new Rect(0, 0, 10, 10), new CornerRadius(4, 4, 4, 4), 3, 3);

    [Fact]
    public void A_mask_is_kept_the_second_time_its_key_is_offered()
    {
        var masks = new ShadowMasks();
        var mask = new byte[] { 1, 2, 3 };
        masks.Offer(Key(30), mask);
        Assert.False(masks.TryGet(Key(30), out _));
        masks.Offer(Key(30), mask);
        Assert.True(masks.TryGet(Key(30), out var kept));
        Assert.Equal(mask, kept);
        Assert.False(masks.TryGet(Key(31), out _));
    }

    [Fact]
    public void Keys_that_change_every_time_are_never_kept_and_allocate_nothing()
    {
        var masks = new ShadowMasks();
        var mask = new byte[64];
        var width = 1;
        var bytes = Allocations.Measure(() =>
        {
            for (var i = 0; i < 1000; i++) masks.Offer(Key(width++), mask);
        });
        Assert.Equal(0, bytes);
        for (var w = 1; w < width; w++) Assert.False(masks.TryGet(Key(w), out _));
    }

    [Fact]
    public void A_key_forgotten_among_newer_ones_starts_over()
    {
        var masks = new ShadowMasks();
        var mask = new byte[4];
        masks.Offer(Key(1), mask);
        for (var w = 2; w < 200; w++) masks.Offer(Key(w), mask);
        masks.Offer(Key(1), mask);
        Assert.False(masks.TryGet(Key(1), out _));
    }

    /// <summary>
    /// Frames that draw a large shadow from its kept mask, whole and through damage that cuts into it, match a renderer
    /// that blurs it afresh; and so does the shadow moved by a fraction of a pixel or given other corners, which covers
    /// a window of the same size but is another mask.
    /// </summary>
    [Fact]
    public void Shadows_drawn_from_kept_masks_match_shadows_blurred_afresh()
    {
        var size = new Size(160, 120);
        using var kept = new SoftwareRenderer();
        var first = true;
        foreach (var (x, shift, corner) in new[] { (30f, 0f, 10f), (30.25f, 0f, 10f), (30.1f, 0f, 10f), (30.1f, 0.1f, 10f), (30.25f, 0f, 6f) })
        {
            var scene = ShadowScene(x, shift, corner);
            for (var i = 0; i < 3; i++) kept.Render(scene, size, 2, first ? null : new Rect(0, 0, 160, 120));
            kept.Render(scene, size, 2, new Rect(100, 70, 30, 25));
            first = false;

            using var fresh = new SoftwareRenderer();
            fresh.Render(scene, size, 2, null);
            Assert.True(kept.Pixels.SequenceEqual(fresh.Pixels), $"Shadow at x {x}, moved {shift}, with corners {corner}");
        }
    }

    /// <summary>A kept mask serves the shadow moved by whole pixels (scrolled): drawing it there makes no new mask.</summary>
    [Fact]
    public void A_shadow_scrolled_by_whole_pixels_reuses_its_kept_mask()
    {
        var size = new Size(160, 120);
        var still = ShadowScene(30, 0, 10);
        var scrolled = ShadowScene(30, 7, 10);
        SoftwareRenderer? renderer = null;
        var bytes = Allocations.Measure(
            () =>
            {
                for (var i = 0; i < 3; i++) renderer!.Render(scrolled, size, 2, new Rect(0, 0, 160, 120));
            },
            setup: () =>
            {
                renderer?.Dispose();
                renderer = new SoftwareRenderer();
                for (var i = 0; i < 3; i++) renderer.Render(still, size, 2, null);
            });
        renderer!.Dispose();
        Assert.Equal(0, bytes);
    }

    private static Scene ShadowScene(float x, float shift, float corner) => TestScenes.Record(ctx =>
    {
        using (ctx.PushTranslate(shift, 0))
        {
            ctx.DrawBoxShadow(new Rect(x, 25, 90, 60), corner, new BoxShadow(Color.FromRgba(20, 30, 60, 140), 3, 6, 14, 2));
        }
        ctx.FillRectangle(new Rect(30, 25, 90, 60), Colors.White, 10);
    }, Colors.White);
}
