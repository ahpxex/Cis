using System.Numerics;
using Cis.Graphics;
using Cis.Testing;

namespace Cis.Rendering.Software.Tests;

public class ShadowMasksTests
{
    private static ShadowMaskKey Key(int width) =>
        new(width, 40, Matrix3x2.CreateScale(2), new Rect(0, 0, 10, 10), new CornerRadius(4, 4, 4, 4), 3, 3, default, default);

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

    /// <summary>
    /// A shadow animating through a cycle of masks that together exceed the budget: each comes back while still recent,
    /// so is kept, and pushes out one needed soon. Masks overwrite others' buffers rather than taking new ones.
    /// </summary>
    [Fact]
    public void A_cycle_of_masks_larger_than_the_budget_settles_into_allocating_nothing()
    {
        var masks = new ShadowMasks();
        var mask = new byte[1200 * 1000];
        void Cycle()
        {
            for (var i = 0; i < 40; i++)
            {
                if (!masks.TryGet(Key(1000 + i), out _)) masks.Offer(Key(1000 + i), mask);
            }
        }
        for (var i = 0; i < 4; i++) Cycle();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 3; i++) Cycle();
        }));
    }

    /// <summary>Masks that together fit the budget are all kept, whatever their order and sizes.</summary>
    [Fact]
    public void Masks_within_the_budget_are_all_kept()
    {
        var masks = new ShadowMasks();
        var offered = Offer(masks, [3_000_000, 700_000, 5_000_000, 1_200_000, 300_000, 9_000_000, 64, 2_500_000]);
        foreach (var (width, mask) in offered)
        {
            Assert.True(masks.TryGet(Key(width), out var buffer), $"Mask {width}");
            Assert.True(buffer.AsSpan(0, mask.Length).SequenceEqual(mask), $"Mask {width}");
        }
    }

    /// <summary>
    /// Masks of mixed sizes kept far past the budget: the buffers held stay within it, the mask kept last is kept, and
    /// every mask still kept reads back as it was offered, at the start of a buffer that may be longer.
    /// </summary>
    [Fact]
    public void Masks_kept_past_the_budget_stay_within_it_and_read_back_as_offered()
    {
        var masks = new ShadowMasks();
        int[] sizes = [3_000_000, 700_000, 5_000_000, 1_200_000, 300_000, 9_000_000, 64];
        var offered = new List<(int Width, byte[] Mask)>();
        for (var i = 0; i < 70; i++)
        {
            offered.AddRange(Offer(masks, [sizes[(i * 3) % sizes.Length]], first: i));
            Assert.InRange(masks.Bytes, 0, ShadowMasks.Budget);
            Assert.True(masks.TryGet(Key(i), out _), $"Mask {i}, just kept");
        }
        var kept = 0;
        foreach (var (width, mask) in offered)
        {
            if (!masks.TryGet(Key(width), out var buffer)) continue;
            kept++;
            Assert.True(buffer.AsSpan(0, mask.Length).SequenceEqual(mask), $"Mask {width}");
        }
        Assert.InRange(kept, 4, ShadowMasks.MaxSlots);
    }

    /// <summary>
    /// With the budget spent, a mask takes the place of the least recently used one whose buffer fits it, and a longer
    /// mask than any held gives up the least recently used ones: using a mask (drawing it) keeps it.
    /// </summary>
    [Fact]
    public void The_least_recently_used_masks_give_way()
    {
        var masks = new ShadowMasks();
        var fit = (int)(ShadowMasks.Budget / 1_200_000);
        Offer(masks, [.. Enumerable.Repeat(1_200_000, fit)]);
        Assert.True(masks.TryGet(Key(0), out _));

        Offer(masks, [1_200_000], first: 100);
        Assert.True(masks.TryGet(Key(0), out _));
        Assert.False(masks.TryGet(Key(1), out _));

        Offer(masks, [2_500_000], first: 101);
        Assert.True(masks.TryGet(Key(0), out _));
        for (var i = 2; i < fit; i++) Assert.Equal(i >= 4, masks.TryGet(Key(i), out _));
        Assert.True(masks.TryGet(Key(100), out _));
        Assert.True(masks.TryGet(Key(101), out _));

        // A mask given up starts over: kept the second time it is offered again.
        var mask = new byte[1_200_000];
        masks.Offer(Key(1), mask);
        Assert.False(masks.TryGet(Key(1), out _));
        masks.Offer(Key(1), mask);
        Assert.True(masks.TryGet(Key(1), out _));
    }

    /// <summary>
    /// Many small masks: no more than the most slots are held, and the most recent masks are those kept. Once they are
    /// all taken, a new mask reuses the least recently used one's buffer; a longer one than any held replaces it.
    /// </summary>
    [Fact]
    public void No_more_than_the_most_slots_are_kept()
    {
        var masks = new ShadowMasks();
        var count = ShadowMasks.MaxSlots * 3;
        for (var i = 0; i < count; i++) Offer(masks, [16], first: i);
        for (var i = 0; i < count; i++) Assert.Equal(i >= count - ShadowMasks.MaxSlots, masks.TryGet(Key(i), out _));

        var mask = new byte[16];
        var width = 1000;
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 10; i++, width++)
            {
                masks.Offer(Key(width), mask);
                masks.Offer(Key(width), mask);
            }
        }));
        Assert.True(masks.TryGet(Key(width - 1), out _));

        // Every slot holds a mask from the loop above or before it; use the oldest, then keep a longer mask.
        var oldest = count - ShadowMasks.MaxSlots;
        while (!masks.TryGet(Key(oldest), out _)) oldest++;
        Offer(masks, [32], first: 5000);
        Assert.True(masks.TryGet(Key(oldest), out _));
        Assert.False(masks.TryGet(Key(oldest + 1), out _));
        Assert.True(masks.TryGet(Key(5000), out _));
    }

    /// <summary>
    /// A repeating sequence of masks of many sizes that together exceed the budget: after the first few rounds, its
    /// masks only ever reuse buffers.
    /// </summary>
    [Fact]
    public void A_repeating_sequence_of_mixed_masks_past_the_budget_settles_into_allocating_nothing()
    {
        var masks = new ShadowMasks();
        var buffers = Enumerable.Range(0, 30).Select(i => new byte[400_000 + (((i * 7) % 30) * 90_000)]).ToArray();
        void Round()
        {
            for (var i = 0; i < buffers.Length; i++)
            {
                if (!masks.TryGet(Key(2000 + i), out _)) masks.Offer(Key(2000 + i), buffers[i]);
            }
        }
        for (var i = 0; i < 6; i++) Round();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 3; i++) Round();
        }));
    }

    /// <summary>Offers each mask twice, so it is kept, under keys from <paramref name="first"/> on.</summary>
    private static List<(int Width, byte[] Mask)> Offer(ShadowMasks masks, int[] sizes, int first = 0)
    {
        var offered = new List<(int, byte[])>();
        for (var i = 0; i < sizes.Length; i++)
        {
            var mask = new byte[sizes[i]];
            Array.Fill(mask, (byte)(first + i + 1));
            masks.Offer(Key(first + i), mask);
            masks.Offer(Key(first + i), mask);
            offered.Add((first + i, mask));
        }
        return offered;
    }

    [Fact]
    public void A_mask_larger_than_the_budget_is_never_kept()
    {
        var masks = new ShadowMasks();
        var mask = new byte[(32 << 20) + 1];
        masks.Offer(Key(5), mask);
        masks.Offer(Key(5), mask);
        Assert.False(masks.TryGet(Key(5), out _));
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
        // The last three cast the same shape as the first: left out inside the box, then inside a box moved against
        // the offset, then (back to the first) not left out.
        var cases = new[]
        {
            (30f, 0f, 10f, false, 0f), (30.25f, 0f, 10f, false, 0f), (30.1f, 0f, 10f, false, 0f), (30.1f, 0.1f, 10f, false, 0f),
            (30.25f, 0f, 6f, false, 0f), (30f, 0f, 10f, true, 0f), (30f, 0f, 10f, true, 8f), (30f, 0f, 10f, false, 0f),
        };
        foreach (var (x, shift, corner, outsideOnly, boxShift) in cases)
        {
            var scene = ShadowScene(x, shift, corner, outsideOnly, boxShift);
            for (var i = 0; i < 3; i++) kept.Render(scene, size, 2, first ? null : new Rect(0, 0, 160, 120));
            kept.Render(scene, size, 2, new Rect(100, 70, 30, 25));
            first = false;

            using var fresh = new SoftwareRenderer();
            fresh.Render(scene, size, 2, null);
            Assert.True(
                kept.Pixels.SequenceEqual(fresh.Pixels),
                $"Shadow at x {x}, moved {shift}, with corners {corner}, outside only {outsideOnly}, box moved {boxShift}");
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

    /// <summary>
    /// A shadow left out inside its box, moved a little every frame so that its key never comes back soon enough to be
    /// kept, is rasterized, blurred and cut out afresh each time, into buffers that have stopped growing.
    /// </summary>
    [Fact]
    public void A_shadow_left_out_inside_its_box_drawn_afresh_every_frame_allocates_nothing()
    {
        var size = new Size(160, 120);
        var scenes = Enumerable.Range(0, 200).Select(i => ShadowScene(30 + (i * 0.01f), 0, 10, outsideOnly: true)).ToArray();
        var next = 0;
        using var renderer = new SoftwareRenderer();
        for (var i = 0; i < 10; i++) renderer.Render(scenes[next++ % scenes.Length], size, 2, null);
        var bytes = Allocations.Measure(() =>
        {
            for (var i = 0; i < 5; i++) renderer.Render(scenes[next++ % scenes.Length], size, 2, null);
        });
        Assert.Equal(0, bytes);
    }

    /// <param name="boxShift">How far the box is moved right and its shadow's offset left: the shadow keeps its shape.</param>
    private static Scene ShadowScene(float x, float shift, float corner, bool outsideOnly = false, float boxShift = 0) => TestScenes.Record(ctx =>
    {
        using (ctx.PushTranslate(shift, 0))
        {
            var shadow = new BoxShadow(Color.FromRgba(20, 30, 60, 140), 3 - boxShift, 6, 14, 2);
            ctx.DrawBoxShadow(new Rect(x + boxShift, 25, 90, 60), corner, shadow, outsideOnly);
        }
        ctx.FillRectangle(new Rect(30, 25, 90, 60), Colors.White, 10);
    }, Colors.White);
}
