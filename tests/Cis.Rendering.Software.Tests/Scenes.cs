using System.Numerics;
using Cis.Graphics;
using Cis.Testing;

namespace Cis.Rendering.Software.Tests;

/// <summary>Scene-building helpers and the content shared by several tests.</summary>
internal static class Scenes
{
    public static readonly TestTypeface Face = new();

    /// <summary>Records <paramref name="draw"/> and renders it, by default into a new renderer with a full redraw.</summary>
    public static SoftwareRenderer Render(
        float width,
        float height,
        Action<DrawingContext> draw,
        float scale = 1,
        Color? background = null,
        SoftwareRenderer? renderer = null,
        Rect? damage = null)
    {
        renderer ??= new SoftwareRenderer();
        var scene = Record(draw, background ?? Colors.White);
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(width, height), scale, damage));
        return renderer;
    }

    public static Scene Record(Action<DrawingContext> draw, Color background)
    {
        var ctx = new DrawingContext();
        draw(ctx);
        var scene = new Scene();
        ctx.FinishScene(scene, background);
        return scene;
    }

    public static DisplayList RecordList(Action<DrawingContext> draw)
    {
        var ctx = new DrawingContext();
        draw(ctx);
        return ctx.FinishDisplayList();
    }

    public static void Match(SoftwareRenderer renderer, string name, [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "") =>
        Snapshot.Match(renderer.Pixels, renderer.PixelWidth, renderer.PixelHeight, name, callerFile: callerFile);

    /// <summary>The premultiplied B, G, R, A bytes of one pixel.</summary>
    public static (byte B, byte G, byte R, byte A) PixelAt(SoftwareRenderer renderer, int x, int y)
    {
        var i = ((y * renderer.PixelWidth) + x) * 4;
        var p = renderer.Pixels;
        return (p[i], p[i + 1], p[i + 2], p[i + 3]);
    }

    /// <summary>A 4x4 image with saturated corners and a translucent center, for sampling tests.</summary>
    public static readonly Bitmap Checker = Bitmap.FromStraightRgba(4, 4,
    [
        255, 0, 0, 255,     255, 255, 255, 255, 0, 0, 0, 255,       0, 255, 0, 255,
        255, 255, 255, 255, 0, 0, 255, 128,     255, 255, 0, 128,   0, 0, 0, 255,
        0, 0, 0, 255,       255, 0, 255, 128,   0, 255, 255, 128,   255, 255, 255, 255,
        0, 0, 255, 255,     0, 0, 0, 255,       255, 255, 255, 255, 255, 128, 0, 255,
    ]);

    public static readonly Path Star = new PathBuilder()
        .MoveTo(20, 1).LineTo(25, 38).LineTo(2, 14).LineTo(38, 14).LineTo(14, 38).Close().Build();

    public static readonly Path Wave = new PathBuilder()
        .MoveTo(2, 20).CubicTo(new(10, 0), new(20, 40), new(30, 20)).QuadTo(new(36, 10), new(42, 22)).Build();

    /// <summary>
    /// One of every kind of operation, including clips, layers and a nested list: the scene the damage, bounds and
    /// allocation tests run.
    /// </summary>
    public static void Everything(DrawingContext ctx)
    {
        ctx.DrawBoxShadow(new Rect(8, 8, 40, 24), 6, new BoxShadow(Color.FromRgba(0, 0, 0, 120), 2, 3, 6, 1));
        ctx.FillRectangle(new Rect(8, 8, 40, 24), Brush.LinearGradient(new(8, 8), new(48, 32), Colors.White, Color.Parse("#4a90d9")), 6);
        ctx.DrawBorder(new Rect(8.5f, 8.5f, 39, 23), 1.5f, Color.Parse("#2c3e50"), 5.5f);
        ctx.FillPath(Star, Color.FromRgba(230, 80, 40, 200));
        using (ctx.PushTranslate(52, 4))
        {
            ctx.StrokePath(Wave, new StrokeStyle(3, LineCap.Round, LineJoin.Round), Brush.RadialGradient(new(20, 20), 24, Colors.Purple, Colors.Orange));
        }
        ctx.DrawLine(new Point(4, 44), new Point(90, 52.5f), 2.5f, Colors.Teal, LineCap.Square);
        ctx.DrawGlyphRun(Face.CreateRun(14, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot), new Point(10.3f, 66.6f), Colors.Black);
        using (ctx.PushClip(new Rect(60.5f, 40.25f, 34, 30), 8))
        using (ctx.PushOpacity(0.6f))
        {
            ctx.DrawBitmap(Checker, new Rect(58, 38, 24, 24));
            ctx.FillCircle(new Point(80, 60), 10, Colors.Pink);
        }
        // A list holding a layer, drawn upright and rotated: group bounds are in the list's own coordinates.
        var badge = RecordList(c =>
        {
            using (c.PushOpacity(0.8f))
            {
                c.FillRectangle(new Rect(0, 0, 14, 8), Colors.Yellow, 3);
                c.DrawGlyphRun(Face.CreateRun(6, TestTypeface.Dot, TestTypeface.Dot), new Point(2, 7), Colors.Black);
            }
        });
        ctx.DrawDisplayList(badge, Matrix3x2.CreateTranslation(70, 4));
        ctx.DrawDisplayList(badge, Matrix3x2.CreateRotation(0.4f) * Matrix3x2.CreateTranslation(72, 18));
    }
}
