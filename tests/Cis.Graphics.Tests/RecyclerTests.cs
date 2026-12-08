using Cis.Testing;

namespace Cis.Graphics.Tests;

/// <summary>How a recycler reuses display lists and glyph runs, only from the frame after they were released.</summary>
public class RecyclerTests
{
    private static readonly ResourceTests.BoxTypeface s_face = new();

    private static DisplayList Record(DrawingContext context, Color color, int rectangles = 1)
    {
        for (var i = 0; i < rectangles; i++) context.FillRectangle(new Rect(i, 0, 10, 10), color);
        return context.FinishDisplayList();
    }

    [Fact]
    public void Without_a_recycler_every_list_and_run_is_new_and_releasing_does_nothing()
    {
        var context = new DrawingContext();
        var list = Record(context, Colors.Red);
        context.Release(list);
        Assert.NotSame(list, Record(context, Colors.Blue));
        Assert.Equal(Colors.Red, list.Ops[0].Brush.Color0);
        var run = context.CreateGlyphRun(s_face, 20, [new GlyphPlacement(1, 0, 0)]);
        context.Release(run);
        Assert.NotSame(run, context.CreateGlyphRun(s_face, 20, [new GlyphPlacement(1, 0, 0)]));
        Assert.Equal(1, run.Glyphs.Length);
    }

    [Fact]
    public void A_released_list_is_reused_only_from_the_next_frame_and_emptied_when_it_is_free()
    {
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        recycler.NextFrame();
        var first = Record(context, Colors.Red);

        recycler.NextFrame();
        context.Release(first);
        // In the frame it was released in, the scene before may still be drawing it: untouched, and not reused.
        var second = Record(context, Colors.Blue);
        Assert.NotSame(first, second);
        Assert.Equal(Colors.Red, first.Ops[0].Brush.Color0);
        Assert.Equal(0, recycler.FreeDisplayLists);

        recycler.NextFrame();
        Assert.Equal(1, recycler.FreeDisplayLists);
        Assert.Equal(0, first.Count);
        Assert.True(first.Bounds.IsEmpty);
        var third = Record(context, Colors.Green, rectangles: 3);
        Assert.Same(first, third);
        Assert.Equal(3, third.Count);
        Assert.Equal(3, third.PrimitiveCount);
        Assert.Equal(new Rect(0, 0, 12, 10), third.Bounds);
        Assert.Equal(Colors.Green, third.Ops[2].Brush.Color0);
    }

    [Fact]
    public void A_released_glyph_run_is_reused_from_the_next_frame_with_the_new_glyphs_and_bounds()
    {
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        var run = context.CreateGlyphRun(s_face, 20, [new GlyphPlacement(1, 0, 0), new GlyphPlacement(1, 5, 0)]);
        Assert.True(run.HasOverlappingGlyphs);

        recycler.NextFrame();
        context.Release(run);
        Assert.NotSame(run, context.CreateGlyphRun(s_face, 20, [new GlyphPlacement(1, 0, 0)]));
        Assert.Equal(2, run.Glyphs.Length);

        recycler.NextFrame();
        Assert.Equal(0, run.Glyphs.Length);
        Assert.True(run.Bounds.IsEmpty);
        var glyphs = Enumerable.Range(0, 40).Select(i => new GlyphPlacement(1, i * 10, 0)).ToArray();
        var reused = context.CreateGlyphRun(s_face, 10, glyphs);
        Assert.Same(run, reused);
        Assert.Equal(glyphs, reused.Glyphs.ToArray());
        Assert.Equal(10, reused.FontSize);
        Assert.False(reused.HasOverlappingGlyphs);
        Assert.Equal(new GlyphRun(s_face, 10, glyphs).Bounds, reused.Bounds);
    }

    [Fact]
    public void Releasing_twice_throws_and_the_empty_list_is_never_kept()
    {
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        var list = Record(context, Colors.Red);
        context.Release(list);
        Assert.Throws<InvalidOperationException>(() => context.Release(list));
        var run = context.CreateGlyphRun(s_face, 20, [new GlyphPlacement(1, 0, 0)]);
        context.Release(run);
        Assert.Throws<InvalidOperationException>(() => context.Release(run));

        var empty = context.FinishDisplayList();
        Assert.Same(DisplayList.Empty, empty);
        context.Release(empty);
        recycler.NextFrame();
        Assert.Equal(1, recycler.FreeDisplayLists);
        // Taken again, it may be released again.
        var reused = Record(context, Colors.Blue);
        Assert.Same(list, reused);
        context.Release(reused);
    }

    [Fact]
    public void It_keeps_at_most_its_capacity_and_no_big_objects()
    {
        var recycler = new Recycler(capacity: 2);
        var context = new DrawingContext(recycler);
        for (var i = 0; i < 4; i++) context.Release(Record(context, Colors.Red));
        context.Release(Record(context, Colors.Red, rectangles: 5000));
        recycler.NextFrame();
        Assert.Equal(2, recycler.FreeDisplayLists);
        context.Release(Record(context, Colors.Red));
        recycler.NextFrame();
        Assert.Equal(2, recycler.FreeDisplayLists);

        var big = new Recycler();
        var bigContext = new DrawingContext(big);
        bigContext.Release(Record(bigContext, Colors.Red, rectangles: 5000));
        bigContext.Release(bigContext.CreateGlyphRun(s_face, 20, new GlyphPlacement[5000]));
        big.NextFrame();
        Assert.Equal(0, big.FreeDisplayLists);
        Assert.Equal(0, big.FreeGlyphRuns);
    }

    [Fact]
    public void Recording_and_making_runs_from_free_ones_allocates_nothing()
    {
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        GlyphPlacement[] glyphs = [new(1, 0, 0), new(1, 10, 0)];
        var list = Record(context, Colors.Red);
        var run = context.CreateGlyphRun(s_face, 20, glyphs);
        void Frame()
        {
            recycler.NextFrame();
            context.Release(list);
            context.Release(run);
            context.FillRectangle(new Rect(0, 0, 10, 10), Colors.Blue);
            list = context.FinishDisplayList();
            run = context.CreateGlyphRun(s_face, 20, glyphs);
        }
        for (var i = 0; i < 4; i++) Frame();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 10; i++) Frame();
        }));
    }
}
