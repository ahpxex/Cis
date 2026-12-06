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
        var scene = ctx.Finish(Colors.White);
        Assert.Equal([SceneOpKind.PushTransform, SceneOpKind.FillRect, SceneOpKind.PopTransform], scene.Ops.ToArray().Select(o => o.Kind));
    }

    [Fact]
    public void Unbalanced_state_is_rejected()
    {
        var ctx = new DrawingContext();
        ctx.PushClip(new Rect(0, 0, 1, 1));
        Assert.Throws<InvalidOperationException>(() => ctx.Finish(Colors.White));
        Assert.Throws<InvalidOperationException>(() => new DrawingContext().PopOpacity());
    }

    [Fact]
    public void Transparent_and_empty_primitives_are_skipped()
    {
        var ctx = new DrawingContext();
        ctx.FillRectangle(new Rect(0, 0, 0, 10), Colors.Red);
        ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Transparent);
        Assert.Equal(0, ctx.Finish(Colors.White).Count);
    }
}
