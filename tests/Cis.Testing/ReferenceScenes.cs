using System.Numerics;
using System.Runtime.CompilerServices;
using Cis.Graphics;
using static Cis.Testing.TestScenes;

namespace Cis.Testing;

/// <summary>A scene with a baseline image, rendered by every renderer: the reference renderer must reproduce the
/// baseline (it writes it), others must come within their tolerance of it.</summary>
/// <param name="Background">What the scene is drawn on: white, unless given (transparent for a see-through window's).</param>
public sealed record ReferenceScene(string Name, float Width, float Height, float Scale, Action<DrawingContext> Draw, Color? Background = null)
{
    public Size Size => new(Width, Height);

    /// <summary>Records the scene on its background.</summary>
    public Scene Record() => TestScenes.Record(Draw, Background ?? Colors.White);

    public override string ToString() => Name;
}

/// <summary>
/// The snapshot catalog: one scene per family of scene operations, plus everything together at several scales.
/// Baselines live in <see cref="BaselineDirectory"/> and are written by the CPU reference renderer's tests.
/// </summary>
public static class ReferenceScenes
{
    /// <summary>The directory of the baseline PNGs (<c>tests/Cis.Testing/Snapshots</c>).</summary>
    public static string BaselineDirectory { get; } = System.IO.Path.Combine(SourceDirectory(), "Snapshots");

    public static IReadOnlyList<ReferenceScene> All { get; } =
    [
        new("rectangles", 96, 48, 1, ctx =>
        {
            ctx.FillRectangle(new Rect(4.25f, 4.5f, 20, 12.75f), Colors.Red);
            ctx.FillRectangle(new Rect(30, 4, 26, 18), Colors.Blue, 6);
            ctx.FillRectangle(new Rect(62, 4, 30, 18), Colors.Green, new CornerRadius(0, 9, 2, 14));
            ctx.FillCircle(new Point(14, 34), 10.5f, Colors.Purple);
            ctx.FillRectangle(new Rect(30, 26, 26, 18), Color.FromRgba(0, 0, 0, 100), 4);
            ctx.FillRectangle(new Rect(44, 30, 26, 14), Color.FromRgba(255, 149, 0, 160), 7);
        }),
        new("gradients", 96, 48, 1, ctx =>
        {
            ctx.FillRectangle(new Rect(4, 4, 40, 18), Brush.LinearGradient(new(4, 0), new(44, 0), Colors.Red, Colors.Blue));
            ctx.FillRectangle(new Rect(50, 4, 42, 40), Brush.LinearGradient(new(50, 4), new(92, 44), Colors.Yellow, Color.FromRgba(0, 122, 255, 0)), 10);
            ctx.FillCircle(new Point(24, 34), 12, Brush.RadialGradient(new(20, 30), 14, Colors.White, Colors.Indigo));
        }),
        new("borders", 96, 48, 1, ctx =>
        {
            ctx.DrawBorder(new Rect(4, 4, 24, 18), 2, Colors.Black);
            ctx.DrawBorder(new Rect(34.5f, 4.5f, 26, 18), 3, Colors.Blue, 7);
            ctx.DrawCircleOutline(new Point(78, 14), 10, 1.5f, Colors.Red);
            ctx.DrawBorder(new Rect(4, 28, 24, 16), 10, Colors.Green, 4);
            ctx.DrawBorder(new Rect(34, 28, 40, 16), 4, Brush.LinearGradient(new(34, 0), new(74, 0), Colors.Pink, Colors.Teal), new CornerRadius(8, 0, 8, 0));
        }),
        new("lines", 96, 48, 1, ctx =>
        {
            ctx.DrawLine(new Point(6, 6), new Point(40, 6), 4, Colors.Black, LineCap.Butt);
            ctx.DrawLine(new Point(6, 16), new Point(40, 16), 4, Colors.Black, LineCap.Round);
            ctx.DrawLine(new Point(6, 26), new Point(40, 26), 4, Colors.Black, LineCap.Square);
            ctx.DrawLine(new Point(50, 4), new Point(90, 44), 1, Colors.Red);
            ctx.DrawLine(new Point(50, 44), new Point(90, 10), 3, Colors.Blue, LineCap.Round);
            ctx.DrawLine(new Point(20, 40), new Point(20, 40), 6, Colors.Green, LineCap.Round);
        }),
        new("arcs", 160, 64, 1, ctx =>
        {
            const float Quarter = MathF.PI / 2;
            ctx.DrawArc(new Point(16, 16), 10, -Quarter, Quarter, 4, Colors.Black);
            ctx.DrawArc(new Point(44, 16), 10, Quarter / 2, 3 * Quarter, 3, Colors.Blue, LineCap.Round);
            ctx.DrawArc(new Point(72, 16), 10.5f, 0, MathF.Tau, 2, Colors.Red);
            ctx.DrawArc(new Point(100, 16), 9, Quarter, -1.25f * Quarter, 4, Colors.Green, LineCap.Square);
            ctx.DrawArc(new Point(124, 16), 6, 1, 0, 6, Colors.Purple, LineCap.Round);
            // Wider than the circle: narrowed to its diameter, a sector.
            ctx.DrawArc(new Point(144, 16), 7, -Quarter, 2.2f * Quarter, 30, Colors.Orange);
            // Caps that meet across a small gap, translucent: their overlap is covered once.
            ctx.DrawArc(new Point(16, 46), 11, 0, MathF.Tau - 0.3f, 6, Color.FromRgba(0, 0, 255, 128), LineCap.Round);
            ctx.DrawArc(new Point(46, 46), 10, -Quarter, 0.04f, 3, Colors.Black, LineCap.Round);
            ctx.DrawArc(new Point(74, 46), 12, 2.5f, 2.5f, 2.5f, Brush.LinearGradient(new(62, 34), new(86, 58), Colors.Pink, Colors.Teal), LineCap.Round);
            using (ctx.PushTransform(Matrix3x2.CreateRotation(0.4f) * Matrix3x2.CreateScale(1.6f, 0.9f) * Matrix3x2.CreateTranslation(124, 46)))
            {
                ctx.DrawArc(default, 9, 0, 4, 3, Colors.Indigo, LineCap.Square);
            }
        }),
        new("box_shadows", 120, 64, 1, ctx =>
        {
            ctx.DrawBoxShadow(new Rect(10, 10, 30, 30), 6, new BoxShadow(Color.FromRgba(0, 0, 0, 160), 0, 4, 8));
            ctx.FillRectangle(new Rect(10, 10, 30, 30), Colors.White, 6);
            ctx.DrawBoxShadow(new Rect(50, 14, 22, 22), default, new BoxShadow(Colors.Blue, 0, 0, 4, 4));
            ctx.DrawBoxShadow(new Rect(84, 10, 28, 28), 4, new BoxShadow(Colors.Red, 3, 3, 0, -2));
            ctx.FillRectangle(new Rect(84, 10, 28, 28), Color.FromRgba(255, 255, 255, 128), 4);
        }),
        // Shadows left out inside their boxes (as CSS draws an outer shadow): with nothing over them, under a
        // translucent fill, square and sharp, offset past a negative spread, rotated, and at a fractional position.
        new("box_shadows_outside", 164, 100, 1, ctx =>
        {
            var gray = Color.FromRgba(0, 0, 0, 160);
            ctx.DrawBoxShadow(new Rect(10, 10, 30, 30), 6, new BoxShadow(gray, 0, 4, 8), outsideOnly: true);
            ctx.DrawBoxShadow(new Rect(52, 10, 30, 30), 6, new BoxShadow(gray, 0, 4, 8), outsideOnly: true);
            ctx.FillRectangle(new Rect(52, 10, 30, 30), Color.FromRgba(255, 0, 0, 96), 6);
            ctx.DrawBoxShadow(new Rect(96, 14, 22, 22), default, new BoxShadow(Colors.Blue, 0, 0, 4, 4), outsideOnly: true);
            ctx.DrawBoxShadow(new Rect(128, 10, 28, 28), 4, new BoxShadow(Colors.Red, 6, 6, 0, -2), outsideOnly: true);
            using (ctx.PushTransform(Matrix3x2.CreateRotation(0.4f, new Vector2(30, 72))))
            {
                ctx.DrawBoxShadow(new Rect(14, 60, 32, 24), new CornerRadius(10, 2, 8, 0), new BoxShadow(gray, 3, 3, 6, 1), outsideOnly: true);
            }
            ctx.DrawBoxShadow(new Rect(70.3f, 58.6f, 40.5f, 24.25f), 5, new BoxShadow(Colors.Green, -2, 1.5f, 5, -1), outsideOnly: true);
            ctx.DrawBoxShadow(new Rect(126, 60, 28, 26), 13, new BoxShadow(gray, 0, 0, 1), outsideOnly: true);
        }),
        new("paths", 150, 48, 1, ctx =>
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
        }),
        new("text", 120, 72, 1, ctx =>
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
        }),
        new("latin_text", 260, 100, 1, ctx =>
        {
            // TrueType outlines at three instances of a variable font, then CFF outlines; small sizes, as UI text is.
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoSans, 13, "Sphinx of black quartz, judge my vow."), new Point(4, 17), Colors.Black);
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoSansBlack, 16, "Black 900 Åçé — “fi” 0123"), new Point(4, 40), Colors.Blue);
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoSansLightCondensed, 18, "Light condensed ¿¡ÆØ€£ 456789"), new Point(4, 64), Color.FromRgba(30, 30, 30, 255));
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.SourceSans, 15, "Source Sans (CFF) gjpqy & @#%"), new Point(4, 90), Colors.Purple);
        }),
        new("cjk_text", 240, 92, 1.5f, ctx =>
        {
            // CID-keyed CFF, then CFF2 at both ends of its weight axis.
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoSansCjk, 16, "汉字排版测试中文日本語한국어"), new Point(4, 22), Colors.Black);
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoSansCjkThin, 18, "永国体「中文」，。、"), new Point(4, 52), Colors.Black);
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoSansCjkBlack, 18, "永国体「中文」，。、"), new Point(4, 82), Colors.Red);
        }),
        new("color_text", 160, 64, 1.5f, ctx =>
        {
            // COLR version 1 glyphs (gradients, clips, composites) upright, from the color glyph cache.
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoColorEmoji, 16, "😀❤🎉🌈🔥✨"), new Point(4, 19), Colors.Black);
            // Color glyphs take the brush's color at their origin (here along a gradient) for their foreground parts,
            // and its alpha for all of them; outline glyphs between them are filled with the brush as usual.
            ctx.DrawGlyphRun(Face.CreateRun(14, TestTypeface.Badge, TestTypeface.Ring, TestTypeface.Badge, TestTypeface.Picture),
                new Point(4, 40), Brush.LinearGradient(new(4, 0), new(44, 0), Colors.Blue, Colors.Red));
            ctx.DrawGlyphRun(Face.CreateRun(14, TestTypeface.Badge, TestTypeface.Picture, TestTypeface.Giant), new Point(4, 59), Color.FromRgba(0, 128, 0, 128));
            // Faded by a group, and rotated (drawn at the exact transform rather than from the cache).
            using (ctx.PushOpacity(0.6f))
            {
                ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoColorEmoji, 14, "👍✨"), new Point(58, 44), Colors.Black);
            }
            using (ctx.PushTransform(Matrix3x2.CreateRotation(-0.3f, new Vector2(122, 46))))
            {
                ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoColorEmoji, 18, "🌈😀"), new Point(100, 54), Colors.Black);
            }
        }),
        new("bitmaps", 120, 48, 1, ctx =>
        {
            ctx.DrawBitmap(Checker, new Rect(4, 4, 4, 4));
            ctx.DrawBitmap(Checker, new Rect(12, 4, 32, 32));
            ctx.DrawBitmap(Checker, new Rect(48, 4, 24, 24), new Rect(1, 1, 2, 2), 0.7f);
            using (ctx.PushTransform(Matrix3x2.CreateRotation(0.6f, new Vector2(96, 24))))
            {
                ctx.DrawBitmap(Checker, new Rect(84, 12, 24, 24));
            }
        }),
        // The bitmaps scene again with a video frame of the same pixels: the same baseline image.
        new("video_frames", 120, 48, 1, ctx =>
        {
            ctx.DrawVideoFrame(CheckerFrame, new Rect(4, 4, 4, 4));
            ctx.DrawVideoFrame(CheckerFrame, new Rect(12, 4, 32, 32));
            ctx.DrawVideoFrame(CheckerFrame, new Rect(48, 4, 24, 24), new Rect(1, 1, 2, 2), 0.7f);
            using (ctx.PushTransform(Matrix3x2.CreateRotation(0.6f, new Vector2(96, 24))))
            {
                ctx.DrawVideoFrame(CheckerFrame, new Rect(84, 12, 24, 24));
            }
        }),
        new("clips", 120, 48, 1, ctx =>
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
        }),
        new("opacity_groups", 120, 48, 1, ctx =>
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
        }),
        // A see-through window's: drawn on nothing, every pixel's alpha is what the content leaves there (translucent
        // fills, a shadow fading out, a group's opacity, antialiased edges), as the window server composites it.
        new("transparent", 120, 48, 1, ctx =>
        {
            ctx.DrawBoxShadow(new Rect(8, 8, 32, 30), 8, new BoxShadow(Color.FromRgba(0, 0, 0, 120), 0, 3, 6));
            ctx.FillRectangle(new Rect(8, 8, 32, 30), Color.FromRgba(255, 255, 255, 210), 8);
            ctx.FillCircle(new Point(24, 23), 8.5f, Colors.Blue);
            ctx.FillRectangle(new Rect(48, 6, 30, 36), Brush.LinearGradient(new(48, 0), new(78, 0), Color.FromRgba(255, 0, 0, 255), Color.FromRgba(255, 0, 0, 0)), 6);
            using (ctx.PushOpacity(0.5f))
            {
                ctx.FillRectangle(new Rect(86, 6, 22, 22), Colors.Green);
                ctx.FillRectangle(new Rect(94, 16, 22, 26), Colors.Purple, 4);
            }
        }, Background: Colors.Transparent),
        new("everything_1x", 100, 76, 1, Everything),
        new("everything_2x", 100, 76, 2, Everything),
        new("everything_1_5x", 100, 76, 1.5f, Everything),
    ];

    public static ReferenceScene Get(string name) =>
        All.FirstOrDefault(s => s.Name == name) ?? throw new ArgumentException($"No reference scene '{name}'.", nameof(name));

    /// <summary>The names of <see cref="All"/>, for theory data.</summary>
    public static IEnumerable<string> Names => All.Select(s => s.Name);

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
