using System.Numerics;
using Cis.Graphics;

namespace Cis.Testing;

/// <summary>Recording helpers and the content shared by the scenes that renderers are tested with.</summary>
public static class TestScenes
{
    public static readonly TestTypeface Face = new();

    public static Scene Record(Action<DrawingContext> draw, Color background)
    {
        ArgumentNullException.ThrowIfNull(draw);
        var ctx = new DrawingContext();
        draw(ctx);
        var scene = new Scene();
        ctx.FinishScene(scene, background);
        return scene;
    }

    public static DisplayList RecordList(Action<DrawingContext> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        var ctx = new DrawingContext();
        draw(ctx);
        return ctx.FinishDisplayList();
    }

    /// <summary>A 4x4 image with saturated corners and a translucent center, for sampling tests.</summary>
    public static readonly Bitmap Checker = Bitmap.FromStraightRgba(4, 4,
    [
        255, 0, 0, 255,     255, 255, 255, 255, 0, 0, 0, 255,       0, 255, 0, 255,
        255, 255, 255, 255, 0, 0, 255, 128,     255, 255, 0, 128,   0, 0, 0, 255,
        0, 0, 0, 255,       255, 0, 255, 128,   0, 255, 255, 128,   255, 255, 255, 255,
        0, 0, 255, 255,     0, 0, 0, 255,       255, 255, 255, 255, 255, 128, 0, 255,
    ]);

    /// <summary>
    /// <see cref="Checker"/>'s pixels as a picture of a <see cref="VideoSurface"/> (premultiplied BGRA), held for good:
    /// drawn where a scene draws the checker, it must look the same.
    /// </summary>
    public static readonly VideoFrame CheckerFrame = CreateCheckerFrame();

    private static VideoFrame CreateCheckerFrame()
    {
        var bgra = Checker.Pixels.ToArray();
        for (var i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
        var surface = new VideoSurface();
        surface.Write(Checker.Width, Checker.Height, bgra, Checker.Stride);
        return surface.Acquire()!;
    }

    public static readonly Path Star = new PathBuilder()
        .MoveTo(20, 1).LineTo(25, 38).LineTo(2, 14).LineTo(38, 14).LineTo(14, 38).Close().Build();

    public static readonly Path Wave = new PathBuilder()
        .MoveTo(2, 20).CubicTo(new(10, 0), new(20, 40), new(30, 20)).QuadTo(new(36, 10), new(42, 22)).Build();

    /// <summary>
    /// One of every kind of operation, including clips, layers and a nested list: the scene the damage, bounds and
    /// allocation tests run. It fits in 100 x 76 units.
    /// </summary>
    public static void Everything(DrawingContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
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
        // Color glyphs, one of them in the foreground color.
        ctx.DrawGlyphRun(Face.CreateRun(10, TestTypeface.Badge, TestTypeface.Picture, TestTypeface.Giant), new Point(40.4f, 73.8f), Colors.Indigo);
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
                // A color glyph, which the rotated copy draws at its exact transform.
                c.DrawGlyphRun(Face.CreateRun(6, TestTypeface.Picture), new Point(8.6f, 7.5f), Colors.Black);
            }
        });
        ctx.DrawDisplayList(badge, Matrix3x2.CreateTranslation(70, 4));
        ctx.DrawDisplayList(badge, Matrix3x2.CreateRotation(0.4f) * Matrix3x2.CreateTranslation(72, 18));
    }
}
