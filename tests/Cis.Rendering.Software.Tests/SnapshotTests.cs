using System.Numerics;
using Cis.Graphics;
using Cis.Testing;
using static Cis.Rendering.Software.Tests.Scenes;

namespace Cis.Rendering.Software.Tests;

/// <summary>
/// One snapshot per family of scene operations. Baselines live in <c>Snapshots/</c>; see <see cref="Snapshot"/> for
/// how to update them.
/// </summary>
public class SnapshotTests
{
    [Fact]
    public void Rectangles()
    {
        Match(Render(96, 48, ctx =>
        {
            ctx.FillRectangle(new Rect(4.25f, 4.5f, 20, 12.75f), Colors.Red);
            ctx.FillRectangle(new Rect(30, 4, 26, 18), Colors.Blue, 6);
            ctx.FillRectangle(new Rect(62, 4, 30, 18), Colors.Green, new CornerRadius(0, 9, 2, 14));
            ctx.FillCircle(new Point(14, 34), 10.5f, Colors.Purple);
            ctx.FillRectangle(new Rect(30, 26, 26, 18), Color.FromRgba(0, 0, 0, 100), 4);
            ctx.FillRectangle(new Rect(44, 30, 26, 14), Color.FromRgba(255, 149, 0, 160), 7);
        }), "rectangles");
    }

    [Fact]
    public void Gradients()
    {
        Match(Render(96, 48, ctx =>
        {
            ctx.FillRectangle(new Rect(4, 4, 40, 18), Brush.LinearGradient(new(4, 0), new(44, 0), Colors.Red, Colors.Blue));
            ctx.FillRectangle(new Rect(50, 4, 42, 40), Brush.LinearGradient(new(50, 4), new(92, 44), Colors.Yellow, Color.FromRgba(0, 122, 255, 0)), 10);
            ctx.FillCircle(new Point(24, 34), 12, Brush.RadialGradient(new(20, 30), 14, Colors.White, Colors.Indigo));
        }), "gradients");
    }

    [Fact]
    public void Borders()
    {
        Match(Render(96, 48, ctx =>
        {
            ctx.DrawBorder(new Rect(4, 4, 24, 18), 2, Colors.Black);
            ctx.DrawBorder(new Rect(34.5f, 4.5f, 26, 18), 3, Colors.Blue, 7);
            ctx.DrawCircleOutline(new Point(78, 14), 10, 1.5f, Colors.Red);
            ctx.DrawBorder(new Rect(4, 28, 24, 16), 10, Colors.Green, 4);
            ctx.DrawBorder(new Rect(34, 28, 40, 16), 4, Brush.LinearGradient(new(34, 0), new(74, 0), Colors.Pink, Colors.Teal), new CornerRadius(8, 0, 8, 0));
        }), "borders");
    }

    [Fact]
    public void Lines()
    {
        Match(Render(96, 48, ctx =>
        {
            ctx.DrawLine(new Point(6, 6), new Point(40, 6), 4, Colors.Black, LineCap.Butt);
            ctx.DrawLine(new Point(6, 16), new Point(40, 16), 4, Colors.Black, LineCap.Round);
            ctx.DrawLine(new Point(6, 26), new Point(40, 26), 4, Colors.Black, LineCap.Square);
            ctx.DrawLine(new Point(50, 4), new Point(90, 44), 1, Colors.Red);
            ctx.DrawLine(new Point(50, 44), new Point(90, 10), 3, Colors.Blue, LineCap.Round);
            ctx.DrawLine(new Point(20, 40), new Point(20, 40), 6, Colors.Green, LineCap.Round);
        }), "lines");
    }

    [Fact]
    public void Box_shadows()
    {
        Match(Render(120, 64, ctx =>
        {
            ctx.DrawBoxShadow(new Rect(10, 10, 30, 30), 6, new BoxShadow(Color.FromRgba(0, 0, 0, 160), 0, 4, 8));
            ctx.FillRectangle(new Rect(10, 10, 30, 30), Colors.White, 6);
            ctx.DrawBoxShadow(new Rect(50, 14, 22, 22), default, new BoxShadow(Colors.Blue, 0, 0, 4, 4));
            ctx.DrawBoxShadow(new Rect(84, 10, 28, 28), 4, new BoxShadow(Colors.Red, 3, 3, 0, -2));
            ctx.FillRectangle(new Rect(84, 10, 28, 28), Color.FromRgba(255, 255, 255, 128), 4);
        }), "box_shadows");
    }

    [Fact]
    public void Paths()
    {
        Match(Render(150, 48, ctx =>
        {
            ctx.FillPath(Star, Colors.Blue);
            using (ctx.PushTranslate(42, 0))
            {
                ctx.FillPath(new PathBuilder().SetFillRule(FillRule.EvenOdd).AddPath(Star).Build(), Colors.Red);
            }
            using (ctx.PushTranslate(84, 2))
            {
                ctx.StrokePath(Wave, new StrokeStyle(4, LineCap.Butt, LineJoin.Miter), Colors.Black);
                ctx.StrokePath(Wave, new StrokeStyle(1), Colors.Yellow);
            }
            using (ctx.PushTransform(Matrix3x2.CreateRotation(0.5f, new Vector2(130, 24))))
            {
                ctx.StrokePath(Path.Rectangle(new Rect(120, 14, 20, 20)), new StrokeStyle(3, Join: LineJoin.Bevel), Colors.Green);
            }
        }), "paths");
    }

    [Fact]
    public void Text()
    {
        Match(Render(120, 72, ctx =>
        {
            var run = Face.CreateRun(20, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot, TestTypeface.Ring);
            // Quarter-pixel phases: the same run at four horizontal offsets.
            for (var i = 0; i < 4; i++) ctx.DrawGlyphRun(run, new Point(4 + (i * 0.25f), 20 + (i * 0.4f)), Colors.Black);
            ctx.DrawGlyphRun(Face.CreateRun(9, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot), new Point(66, 20), Colors.Blue);
            using (ctx.PushTransform(Matrix3x2.CreateRotation(-0.35f, new Vector2(10, 60))))
            {
                ctx.DrawGlyphRun(run, new Point(10, 64), Brush.LinearGradient(new(10, 0), new(70, 0), Colors.Red, Colors.Purple));
            }
            using (ctx.PushTransform(Matrix3x2.CreateScale(1.6f, 1) * Matrix3x2.CreateTranslation(60, 0)))
            {
                ctx.DrawGlyphRun(Face.CreateRun(16, TestTypeface.Wedge, TestTypeface.Ring), new Point(0, 64), Colors.Green);
            }
        }), "text");
    }

    [Fact]
    public void Bitmaps()
    {
        Match(Render(120, 48, ctx =>
        {
            ctx.DrawBitmap(Checker, new Rect(4, 4, 4, 4));
            ctx.DrawBitmap(Checker, new Rect(12, 4, 32, 32));
            ctx.DrawBitmap(Checker, new Rect(48, 4, 24, 24), new Rect(1, 1, 2, 2), 0.7f);
            using (ctx.PushTransform(Matrix3x2.CreateRotation(0.6f, new Vector2(96, 24))))
            {
                ctx.DrawBitmap(Checker, new Rect(84, 12, 24, 24));
            }
        }), "bitmaps");
    }

    [Fact]
    public void Clips()
    {
        Match(Render(120, 48, ctx =>
        {
            using (ctx.PushClip(new Rect(4.5f, 4.5f, 30, 30), 10))
            {
                ctx.FillRectangle(new Rect(0, 0, 40, 40), Brush.LinearGradient(new(0, 0), new(40, 40), Colors.Yellow, Colors.Red));
            }
            using (ctx.PushTransform(Matrix3x2.CreateRotation(0.4f, new Vector2(60, 22))))
            using (ctx.PushClip(new Rect(48, 10, 24, 24)))
            {
                ctx.FillRectangle(new Rect(40, 0, 40, 48), Colors.Blue);
                ctx.FillCircle(new Point(60, 22), 9, Colors.White);
            }
            using (ctx.PushClip(new Rect(84, 4, 30, 40)))
            using (ctx.PushClip(new Rect(76, 10, 40, 30), 15))
            {
                ctx.FillRectangle(new Rect(80, 0, 40, 48), Colors.Green);
            }
        }), "clips");
    }

    [Fact]
    public void Opacity_groups()
    {
        Match(Render(120, 48, ctx =>
        {
            // Overlapping content: composited through a layer, the overlap does not show.
            using (ctx.PushOpacity(0.5f))
            {
                ctx.FillRectangle(new Rect(4, 4, 24, 24), Colors.Red);
                ctx.FillRectangle(new Rect(14, 14, 24, 24), Colors.Blue);
            }
            // A single primitive: faded directly.
            using (ctx.PushOpacity(0.5f))
            {
                ctx.FillCircle(new Point(56, 24), 14, Colors.Green);
            }
            // Nested groups inside a rounded clip: the clip's edge is applied once, when the layer is composited.
            using (ctx.PushClip(new Rect(76, 4, 40, 40), 14))
            using (ctx.PushOpacity(0.7f))
            {
                ctx.FillRectangle(new Rect(70, 0, 50, 48), Colors.Purple);
                using (ctx.PushOpacity(0.5f))
                {
                    ctx.FillRectangle(new Rect(80, 10, 20, 20), Colors.Yellow);
                    ctx.FillRectangle(new Rect(90, 20, 20, 20), Colors.Yellow);
                }
            }
        }), "opacity_groups");
    }

    [Fact]
    public void Everything_at_scale_1()
    {
        Match(Render(100, 76, Everything), "everything_1x");
    }

    [Fact]
    public void Everything_at_scale_2()
    {
        Match(Render(100, 76, Everything, scale: 2), "everything_2x");
    }

    [Fact]
    public void Everything_at_scale_1_5()
    {
        Match(Render(100, 76, Everything, scale: 1.5f), "everything_1_5x");
    }
}
