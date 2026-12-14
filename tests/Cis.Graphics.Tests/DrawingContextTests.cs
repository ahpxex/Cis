using System.Numerics;
using Cis.Testing;

namespace Cis.Graphics.Tests;

public class DrawingContextTests
{
    [Fact]
    public void Records_ops_in_order_and_tracks_transform()
    {
        var ctx = new DrawingContext();
        using (ctx.PushTranslate(10, 20))
        {
            Assert.Equal(10, ctx.CurrentTransform.M31);
            ctx.FillRectangle(new Rect(0, 0, 5, 5), Colors.Red);
        }
        var scene = new Scene();
        ctx.FinishScene(scene, Colors.White);
        Assert.Equal([SceneOpKind.PushTransform, SceneOpKind.FillRect, SceneOpKind.PopTransform], scene.Ops.ToArray().Select(o => o.Kind));
        Assert.Equal(Colors.White, scene.Background);
    }

    [Fact]
    public void Unbalanced_state_is_rejected_and_reset_recovers()
    {
        var ctx = new DrawingContext();
        ctx.PushClip(new Rect(0, 0, 1, 1));
        Assert.Throws<InvalidOperationException>(() => ctx.FinishDisplayList());
        Assert.Throws<InvalidOperationException>(() => new DrawingContext().PopOpacity());
        Assert.Throws<InvalidOperationException>(() => new DrawingContext().PopTransform());
        Assert.Throws<InvalidOperationException>(() => new DrawingContext().PopClip());

        ctx.Reset();
        ctx.FillRectangle(new Rect(0, 0, 1, 1), Colors.Red);
        Assert.Equal(1, ctx.FinishDisplayList().Count);
    }

    [Fact]
    public void Pops_must_match_the_innermost_push()
    {
        var ctx = new DrawingContext();
        ctx.PushClip(new Rect(0, 0, 10, 10));
        ctx.PushOpacity(0.5f);
        // Ending the clip inside the group it encloses would tangle the state tree.
        Assert.Throws<InvalidOperationException>(ctx.PopClip);
        ctx.PopOpacity();
        Assert.Throws<InvalidOperationException>(ctx.PopTransform);
        ctx.PopClip();
        Assert.Same(DisplayList.Empty, ctx.FinishDisplayList());
    }

    [Fact]
    public void Transparent_and_empty_primitives_are_skipped()
    {
        var ctx = new DrawingContext();
        ctx.FillRectangle(new Rect(0, 0, 0, 10), Colors.Red);
        ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Transparent);
        Assert.Same(DisplayList.Empty, ctx.FinishDisplayList());
    }

    [Fact]
    public void Bounds_follow_transforms_and_clips()
    {
        var ctx = new DrawingContext();
        using (ctx.PushTranslate(100, 0))
        {
            ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Red);
        }
        using (ctx.PushClip(new Rect(0, 0, 5, 5)))
        {
            ctx.FillRectangle(new Rect(0, 0, 50, 50), Colors.Red);
        }
        var list = ctx.FinishDisplayList();
        Assert.Equal(Rect.FromLTRB(0, 0, 110, 10), list.Bounds);
        Assert.Equal(2, list.PrimitiveCount);
    }

    [Fact]
    public void Stroke_and_shadow_bounds_cover_their_reach()
    {
        var ctx = new DrawingContext();
        ctx.DrawBoxShadow(new Rect(0, 0, 10, 10), default, new BoxShadow(Colors.Black, 5, 0, Blur: 2, Spread: 1));
        Assert.Equal(Rect.FromLTRB(1, -4, 19, 14), ctx.FinishDisplayList().Bounds);

        ctx.StrokePath(Path.Rectangle(new Rect(0, 0, 10, 10)), new StrokeStyle(2, MiterLimit: 3), Colors.Black);
        Assert.Equal(Rect.FromLTRB(-3, -3, 13, 13), ctx.FinishDisplayList().Bounds);
    }

    [Fact]
    public void A_shadow_records_whether_it_is_left_out_inside_its_box_and_reaches_its_extent_either_way()
    {
        var ctx = new DrawingContext();
        var box = new Rect(4, 6, 20, 10);
        var shadow = new BoxShadow(Colors.Black, -3, 2, Blur: 6, Spread: -1);
        ctx.DrawBoxShadow(box, 4, shadow);
        ctx.DrawBoxShadow(box, 4, shadow, outsideOnly: true);
        var list = ctx.FinishDisplayList();
        Assert.False(list.Ops[0].OutsideOnly);
        Assert.True(list.Ops[1].OutsideOnly);
        Assert.Equal(box, list.Ops[1].Rect);
        Assert.Equal(new CornerRadius(4), list.Ops[1].Radius);
        // A negative spread is not counted: the shadow may still reach as far as the blur takes the box.
        Assert.Equal(Rect.FromLTRB(-8, -1, 30, 27), shadow.Extent(box));
        Assert.Equal(shadow.Extent(box), list.Bounds);
    }

    [Fact]
    public void An_arc_records_its_circle_angles_and_cap_and_is_narrowed_to_its_diameter()
    {
        var ctx = new DrawingContext();
        ctx.DrawArc(new Point(20, 30), 10, 0.5f, -2, 4, Colors.Black, LineCap.Round);
        ctx.DrawArc(new Point(20, 30), 3, 0, 1, 50, Colors.Black);
        // Nothing to draw: no sweep with butt caps, no width, a transparent brush, an angle that isn't a number.
        ctx.DrawArc(new Point(20, 30), 10, 0.5f, 0, 4, Colors.Black);
        ctx.DrawArc(new Point(20, 30), 10, 0.5f, 1, 0, Colors.Black);
        ctx.DrawArc(new Point(20, 30), 10, 0.5f, 1, 4, Colors.Transparent);
        ctx.DrawArc(new Point(20, 30), 10, float.NaN, 1, 4, Colors.Black);
        var list = ctx.FinishDisplayList();
        Assert.Equal(2, list.Ops.Length);
        var arc = list.Ops[0];
        Assert.Equal(SceneOpKind.Arc, arc.Kind);
        Assert.Equal(new Rect(10, 20, 20, 20), arc.Rect);
        Assert.Equal((0.5f, -2f), (arc.ArcStart, arc.ArcSweep));
        Assert.Equal(4, arc.Value);
        Assert.Equal(LineCap.Round, arc.Stroke.Cap);
        Assert.Equal(6, list.Ops[1].Value);
    }

    [Fact]
    public void Single_primitive_opacity_group_needs_no_layer()
    {
        var ctx = new DrawingContext();
        using (ctx.PushOpacity(0.5f))
        {
            ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Red);
        }
        var push = ctx.FinishDisplayList().Ops[0];
        Assert.Equal(SceneOpKind.PushOpacity, push.Kind);
        Assert.False(push.RequiresLayer);
        Assert.Equal(new Rect(0, 0, 10, 10), push.Rect);
    }

    [Fact]
    public void Overlapping_opacity_group_needs_a_layer_with_its_bounds()
    {
        var ctx = new DrawingContext();
        using (ctx.PushOpacity(0.5f))
        {
            ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Red);
            using (ctx.PushTranslate(5, 5))
            {
                ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Blue);
            }
        }
        var push = ctx.FinishDisplayList().Ops[0];
        Assert.True(push.RequiresLayer);
        Assert.Equal(Rect.FromLTRB(0, 0, 15, 15), push.Rect);
    }

    [Fact]
    public void Opaque_groups_and_nested_groups_propagate_correctly()
    {
        var ctx = new DrawingContext();
        ctx.PushOpacity(0.5f);
        ctx.PushOpacity(1f);
        ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Red);
        ctx.FillRectangle(new Rect(20, 0, 10, 10), Colors.Red);
        // Popping says whether the group needs a layer, as the push it completes records.
        Assert.False(ctx.PopOpacity());
        Assert.True(ctx.PopOpacity());
        var ops = ctx.FinishDisplayList().Ops;
        Assert.True(ops[0].RequiresLayer);
        Assert.Equal(Rect.FromLTRB(0, 0, 30, 10), ops[0].Rect);
        Assert.False(ops[1].RequiresLayer);
    }

    [Fact]
    public void Fading_text_needs_a_layer_only_when_glyphs_overlap()
    {
        var face = new ResourceTests.BoxTypeface();
        Assert.False(FadeNeedsLayer(new GlyphRun(face, 20, [new(1, 0, 0), new(1, 10, 0)])));
        Assert.True(FadeNeedsLayer(new GlyphRun(face, 20, [new(1, 0, 0), new(1, 5, 0)])));

        static bool FadeNeedsLayer(GlyphRun run)
        {
            var ctx = new DrawingContext();
            using (ctx.PushOpacity(0.5f))
            {
                ctx.DrawGlyphRun(run, new Point(0, 20), Colors.Black);
            }
            return ctx.FinishDisplayList().Ops[0].RequiresLayer;
        }
    }

    [Fact]
    public void A_glyph_run_that_draws_nothing_stays_only_to_say_its_text()
    {
        var face = new ResourceTests.BoxTypeface();
        var ctx = new DrawingContext();
        using (ctx.PushOpacity(0.5f))
        {
            ctx.DrawGlyphRun(new GlyphRun(face, 20, [new(1, 0, 0)], "a", [0]), new Point(0, 20), Colors.Black);
            ctx.DrawGlyphRun(new GlyphRun(face, 20, [new(0, 0, 0)], " ", [0]), new Point(10, 20), Colors.Black);
            ctx.DrawGlyphRun(new GlyphRun(face, 20, [new(0, 0, 0)]), new Point(20, 20), Colors.Black);
        }
        var ops = ctx.FinishDisplayList().Ops.ToArray();
        // The space stays, as it says its text; the run that says none goes.
        Assert.Equal([SceneOpKind.PushOpacity, SceneOpKind.GlyphRun, SceneOpKind.GlyphRun, SceneOpKind.PopOpacity], ops.Select(o => o.Kind));
        Assert.Equal(" ", ((GlyphRun)ops[2].Payload!).Text.ToString());
        // It covers nothing and is no primitive: the group is the letter's bounds, and one letter fades without a layer.
        Assert.Equal(Rect.FromLTRB(0, 4, 10, 24), ops[0].Rect);
        Assert.False(ops[0].RequiresLayer);
    }

    [Fact]
    public void Fading_a_nested_list_needs_a_layer_when_its_content_overlaps()
    {
        var ctx = new DrawingContext();
        ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Red);
        ctx.FillRectangle(new Rect(5, 5, 10, 10), Colors.Blue);
        var twoRects = ctx.FinishDisplayList();
        ctx.DrawGlyphRun(new GlyphRun(new ResourceTests.BoxTypeface(), 20, [new(1, 0, 0), new(1, 5, 0)]), default, Colors.Black);
        var overlappingText = ctx.FinishDisplayList();
        ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Red);
        var oneRect = ctx.FinishDisplayList();

        Assert.True(FadeNeedsLayer(ctx, twoRects));
        Assert.True(FadeNeedsLayer(ctx, overlappingText));
        Assert.False(FadeNeedsLayer(ctx, oneRect));

        static bool FadeNeedsLayer(DrawingContext ctx, DisplayList list)
        {
            using (ctx.PushOpacity(0.5f))
            {
                ctx.DrawDisplayList(list);
            }
            return ctx.FinishDisplayList().Ops[0].RequiresLayer;
        }
    }

    [Fact]
    public void Nested_list_contributes_transformed_bounds_and_primitives()
    {
        var ctx = new DrawingContext();
        ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Red);
        ctx.FillRectangle(new Rect(0, 0, 4, 4), Colors.Blue);
        var child = ctx.FinishDisplayList();

        using (ctx.PushTranslate(0, 100))
        {
            ctx.DrawDisplayList(child, Matrix3x2.CreateScale(2));
        }
        var parent = ctx.FinishDisplayList();
        Assert.Equal(new Rect(0, 100, 20, 20), parent.Bounds);
        Assert.Equal(2, parent.PrimitiveCount);
        Assert.Same(child, parent.Ops[1].Payload);
    }

    [Fact]
    public void Re_recording_a_child_leaves_its_parent_list_untouched()
    {
        var ctx = new DrawingContext();
        var parentContent = Record(ctx, Colors.White);
        var childContent = Record(ctx, Colors.Red);
        var scene = new Scene();

        Compose(ctx, scene, parentContent, childContent);
        var firstChild = scene.Ops[1].Payload;

        // Only the child changes: it records a new list, the parent's list is reused as is.
        childContent = Record(ctx, Colors.Blue);
        Compose(ctx, scene, parentContent, childContent);

        Assert.Same(parentContent, scene.Ops[0].Payload);
        Assert.Same(childContent, scene.Ops[1].Payload);
        Assert.NotSame(firstChild, childContent);

        static DisplayList Record(DrawingContext ctx, Color color)
        {
            ctx.FillRectangle(new Rect(0, 0, 10, 10), color);
            return ctx.FinishDisplayList();
        }

        static void Compose(DrawingContext ctx, Scene scene, DisplayList parent, DisplayList child)
        {
            ctx.DrawDisplayList(parent);
            ctx.DrawDisplayList(child, Matrix3x2.CreateTranslation(5, 5));
            ctx.FinishScene(scene, Colors.White);
        }
    }

    [Fact]
    public void Steady_state_frames_do_not_allocate()
    {
        var ctx = new DrawingContext();
        ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Red);
        var list = ctx.FinishDisplayList();
        var scene = new Scene();
        RecordFrame(ctx, scene, list);

        Assert.Equal(0, Allocations.Measure(() => RecordFrame(ctx, scene, list)));
        Assert.Equal(200 * 5 + 2, scene.Count);

        static void RecordFrame(DrawingContext ctx, Scene scene, DisplayList list)
        {
            for (var i = 0; i < 200; i++)
            {
                using (ctx.PushTranslate(i, 0))
                using (ctx.PushClip(new Rect(0, 0, 100, 100)))
                {
                    ctx.DrawDisplayList(list);
                }
            }
            using (ctx.PushOpacity(0.5f))
            {
            }
            ctx.FinishScene(scene, Colors.White);
        }
    }
}
