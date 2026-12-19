using System.Numerics;
using System.Runtime.Versioning;
using Cis.Graphics;
using Cis.Testing;
using static Cis.Testing.TestScenes;

namespace Cis.Pdf.Tests;

/// <summary>
/// Every reference scene written as PDF and drawn by the system's own reader (CoreGraphics on macOS,
/// Windows.Data.Pdf on Windows), against the CPU renderer's image of it, within tolerances measured per scene and
/// reader; and proof that those tolerances still catch the mistakes a PDF writer is likely to make.
/// </summary>
/// <remarks>
/// <para>
/// Colors match exactly where the images are flat: opaque colors to the level (the page is sRGB, read into an sRGB
/// bitmap), translucent ones and gradients within a few levels of rounding (alpha and gradient stops are written to
/// five decimals; CoreGraphics interpolates shadings in its own steps).
/// </para>
/// <para>
/// Edges differ by how each anti-aliases. CoreGraphics approximates coverage where the CPU renderer computes it
/// exactly; and the CPU renderer flattens curves to within a tenth of a pixel (so its curves lie slightly inside the
/// true ones the PDF carries, as the Metal renderer's tolerances note). Filling the CPU stroker's outline of the
/// <c>paths</c> scene's wave, flattened finely, in the CPU renderer differs from its own stroke by 54 levels at 1x and
/// 93 at 4x; CoreGraphics' fill of that outline and its own stroke of the curve agree with each other, so the 117 of
/// <c>paths</c> is the CPU renderer's flattening at a tight curve and the tips of the stars.
/// </para>
/// <para>
/// Images are the original pixels, which a reader magnifies and minifies with its own filter: the CPU renderer
/// magnifies bilinearly, CoreGraphics with a sharper transition between pixels, so the 8x-magnified checker of
/// <c>bitmaps</c> differs by up to 75 levels (an image drawn at its own size matches; see <see cref="ImageTests"/>).
/// </para>
/// <para>
/// Text: the CPU renderer snaps glyphs to a quarter pixel across and a whole pixel down, and color glyphs (drawn
/// from its cache) to whole pixels, where the PDF places them exactly, so its scenes are compared with edges to within
/// a pixel (<see cref="ImageComparison"/>). What remains there is anti-aliasing, as above, and color glyphs drawn as
/// images (at 600 dots per inch, which CoreGraphics minifies to the page; the CPU renderer draws them at the device's
/// size): a tiny checkered picture glyph and the thin features of emoji differ most. Glyph placement itself is held
/// to the pixel by <see cref="Text_on_whole_pixels_matches_exactly"/>, where snapping changes nothing.
/// </para>
/// <para>
/// Tolerances are the largest difference measured on Apple silicon (macOS 26) plus a few levels of headroom.
/// </para>
/// <para>
/// Windows.Data.Pdf, drawing with Direct3D's software rasterizer (the same on every machine), is measured on Windows 11
/// 24H2 the same way. Its edges differ more: most where a shape's edge falls mid-pixel (129 levels in
/// <c>rectangles</c>), and in text, which it draws about a third of a pixel bolder
/// (<see cref="Text_on_whole_pixels_matches_exactly"/>). It magnifies images to the nearest pixel, the PDF's
/// <c>/Interpolate</c> notwithstanding, where the CPU renderer is bilinear: 42 levels in the flat parts of
/// <c>bitmaps</c>' 8x checker, 187 at its edges. Every wrong PDF and blank page still fails with these.
/// </para>
/// </remarks>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("windows")]
public class ReferenceSceneTests
{
    private static readonly Dictionary<string, (SnapshotTolerance Tolerance, bool WithinPixel)> s_tolerance = new()
    {
        ["rectangles"] = (new(2, 22), false),
        ["gradients"] = (new(6, 24), false),
        ["borders"] = (new(6, 22), false),
        ["lines"] = (new(2, 12), false),
        ["arcs"] = (new(2, 26), false),
        ["box_shadows"] = (new(6, 24), false),
        ["box_shadows_outside"] = (new(9, 24), false),
        ["paths"] = (new(2, 125), false),
        ["bitmaps"] = (new(22, 82), false),
        // The bitmaps scene drawn from a video frame of the same pixels.
        ["video_frames"] = (new(22, 82), false),
        ["clips"] = (new(4, 24), false),
        ["opacity_groups"] = (new(3, 14), false),
        ["text"] = (new(2, 60), true),
        ["latin_text"] = (new(2, 64), true),
        ["cjk_text"] = (new(2, 62), true),
        ["color_text"] = (new(8, 120), true),
        ["transparent"] = (new(4, 16), false),
        ["everything_1x"] = (new(5, 134), true),
        ["everything_2x"] = (new(12, 212), true),
        ["everything_1_5x"] = (new(5, 130), true),
    };

    /// <summary>Windows.Data.Pdf's renderer on WARP: measured on Windows 11 24H2, plus a few levels (see the remarks).</summary>
    private static readonly Dictionary<string, (SnapshotTolerance Tolerance, bool WithinPixel)> s_windowsTolerance = new()
    {
        ["rectangles"] = (new(2, 133), false),
        ["gradients"] = (new(4, 36), false),
        ["borders"] = (new(4, 32), false),
        ["lines"] = (new(2, 30), false),
        ["arcs"] = (new(2, 39), false),
        ["box_shadows"] = (new(4, 18), false),
        ["box_shadows_outside"] = (new(4, 24), false),
        ["paths"] = (new(2, 96), false),
        ["bitmaps"] = (new(44, 191), false),
        ["video_frames"] = (new(44, 191), false),
        ["clips"] = (new(3, 45), false),
        ["opacity_groups"] = (new(3, 43), false),
        ["text"] = (new(2, 94), true),
        ["latin_text"] = (new(2, 126), true),
        ["cjk_text"] = (new(2, 115), true),
        ["color_text"] = (new(9, 105), true),
        ["transparent"] = (new(3, 43), false),
        ["everything_1x"] = (new(4, 102), true),
        ["everything_2x"] = (new(32, 101), true),
        ["everything_1_5x"] = (new(9, 108), true),
    };

    /// <summary>The tolerances for the system's reader.</summary>
    private static Dictionary<string, (SnapshotTolerance Tolerance, bool WithinPixel)> Tolerances =>
        OperatingSystem.IsWindows() ? s_windowsTolerance : s_tolerance;

    public static TheoryData<string> Names => [.. ReferenceScenes.Names];

    [Theory]
    [MemberData(nameof(Names))]
    public void Reference_scene_matches_the_CPU_renderer_within_tolerance(string name)
    {
        Pdfs.RequireReader();
        var scene = ReferenceScenes.Get(name);
        var (flat, edge) = Match(scene, name, Pdfs.Write(scene));
        TestContext.Current.SendDiagnosticMessage($"{name}: flat {flat}, edge {edge}");
    }

    [Fact]
    public void Every_reference_scene_has_a_tolerance()
    {
        Assert.Equal(ReferenceScenes.Names.Order(), s_tolerance.Keys.Order());
        Assert.Equal(ReferenceScenes.Names.Order(), s_windowsTolerance.Keys.Order());
    }

    /// <summary>
    /// Text set on whole pixels (a synthetic face whose advance at 20 points is 14), where the CPU renderer's snapping
    /// moves nothing: the PDF's glyphs must land exactly there, so half a pixel off fails. With CoreGraphics the images
    /// are compared pixel by pixel, what remains at edges being anti-aliasing (its coverage of curves).
    /// </summary>
    /// <remarks>
    /// Windows.Data.Pdf draws text differently enough that half a pixel off hides in it: its glyphs come out about a
    /// third of a pixel bolder, to the right, than the same outlines filled as paths (or the CPU renderer's), so edges
    /// differ by up to 122 levels where they land the same. There the reference is its own drawing of the glyphs'
    /// outlines written as paths, and each line's ink is weighed, where it lands not depending on how its edges are
    /// shaded: the text's sits 0.15 of a pixel right of the outlines' (measured on Windows 11 24H2, the boldening),
    /// within a quarter of a pixel; half a pixel off is beyond that either way, and moves the ink by half a pixel.
    /// </remarks>
    [Fact]
    public void Text_on_whole_pixels_matches_exactly()
    {
        Pdfs.RequireReader();
        var size = new Size(120, 48);
        var expected = Pdfs.RenderCpu(Record(PixelText(0, 0), Colors.White), size, 1);
        RenderedImage Pdf(float x, float y) => Pdfs.RenderReader(Pdfs.Write(Record(PixelText(x, y), Colors.White), size), size, 1);

        if (OperatingSystem.IsWindows())
        {
            var outlines = Pdfs.RenderReader(Pdfs.Write(Record(PixelOutlines, Colors.White), size), size, 1);
            var (black, blue) = (Ink(outlines, 0, 24), Ink(outlines, 24, 48));
            var text = Pdf(0, 0);
            var (offBlack, offBlue) = (Ink(text, 0, 24) - black, Ink(text, 24, 48) - blue);
            TestContext.Current.SendDiagnosticMessage($"text on whole pixels: off the outlines by {offBlack} and {offBlue}");
            Assert.True(Within(offBlack, 0.25f) && Within(offBlue, 0.25f), $"the lines land where the reader draws their outlines: off by {offBlack} and {offBlue}");
            foreach (var shift in new[] { 0.5f, -0.5f })
            {
                var image = Pdf(shift, shift);
                var (movedBlack, movedBlue) = (Ink(image, 0, 24) - black, Ink(image, 24, 48) - blue);
                Assert.False(Within(movedBlack, 0.25f) || Within(movedBlue, 0.25f), $"half a pixel off is off the outlines: {movedBlack}, {movedBlue}");
                Assert.True(Math.Abs(movedBlack.X - offBlack.X - shift) < 0.1f && Math.Abs(movedBlue.Y - offBlue.Y - shift) < 0.1f, $"and moves the lines by that: {movedBlack}, {movedBlue}");
            }
            return;
        }
        var tolerance = new SnapshotTolerance(0, 24);
        var exact = ImageComparison.Compare(Pdf(0, 0), expected, tolerance, withinPixel: false);
        TestContext.Current.SendDiagnosticMessage($"text on whole pixels: flat {exact.Flat}, edge {exact.Edge}");
        Assert.Equal(0, exact.Mismatched);
        Assert.NotEqual(0, ImageComparison.Compare(Pdf(0.5f, 0.5f), expected, tolerance, withinPixel: false).Mismatched);
        Assert.NotEqual(0, ImageComparison.Compare(Pdf(-0.5f, -0.5f), expected, tolerance, withinPixel: false).Mismatched);

        // The black line moved across, the blue one down.
        static Action<DrawingContext> PixelText(float x, float y) => ctx =>
        {
            ctx.DrawGlyphRun(Face.CreateRun(20, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot, TestTypeface.Ring), new Point(4 + x, 20), Colors.Black);
            ctx.DrawGlyphRun(Face.CreateRun(20, TestTypeface.Wedge, TestTypeface.Ring, TestTypeface.Wedge), new Point(60, 42 + y), Colors.Blue);
        };

        // The same glyphs' outlines, filled as paths where the text puts them.
        static void PixelOutlines(DrawingContext ctx)
        {
            Outlines(ctx, Face.CreateRun(20, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot, TestTypeface.Ring), new Point(4, 20), Colors.Black);
            Outlines(ctx, Face.CreateRun(20, TestTypeface.Wedge, TestTypeface.Ring, TestTypeface.Wedge), new Point(60, 42), Colors.Blue);
        }

        static void Outlines(DrawingContext ctx, GlyphRun run, Point origin, Color color)
        {
            var scale = run.FontSize / Face.UnitsPerEm;
            foreach (var glyph in run.Glyphs)
            {
                var outline = new PathBuilder();
                if (!Face.TryGetGlyphOutline(glyph.GlyphId, outline)) continue;
                using (ctx.PushTransform(new Matrix3x2(scale, 0, 0, -scale, origin.X + glyph.X, origin.Y))) ctx.FillPath(outline.Build(), color);
            }
        }

        static bool Within(Vector2 offset, float distance) => Math.Abs(offset.X) < distance && Math.Abs(offset.Y) < distance;
    }

    /// <summary>
    /// Where the ink of rows <paramref name="top"/> to <paramref name="bottom"/> of <paramref name="image"/> (on white) is
    /// centered: each pixel weighed by how far it is from white.
    /// </summary>
    private static Vector2 Ink(RenderedImage image, int top, int bottom)
    {
        double weight = 0, x = 0, y = 0;
        for (var row = top; row < bottom; row++)
        {
            for (var column = 0; column < image.Width; column++)
            {
                var (b, g, r, a) = image.PixelAt(column, row);
                // Premultiplied over white: what shows is the color plus white where it is clear.
                double ink = (3 * 255) - (b + g + r + (3 * (255 - a)));
                weight += ink;
                x += ink * (column + 0.5);
                y += ink * (row + 0.5);
            }
        }
        return new Vector2((float)(x / weight), (float)(y / weight));
    }

    /// <summary>Deliberately wrong PDFs of reference scenes, each of which the scene's tolerance must reject.</summary>
    public static TheoryData<string> Mutations => [.. s_mutations.Keys];

    private static readonly Dictionary<string, (string Scene, Action<DrawingContext> Draw)> s_mutations = new()
    {
        // Gradient stops swapped.
        ["swapped_gradient_stops"] = ("gradients", ctx =>
        {
            ctx.FillRectangle(new Rect(4, 4, 40, 18), Brush.LinearGradient(new(4, 0), new(44, 0), Colors.Blue, Colors.Red));
            ctx.FillRectangle(new Rect(50, 4, 42, 40), Brush.LinearGradient(new(50, 4), new(92, 44), Colors.Yellow, Color.FromRgba(0, 122, 255, 0)), 10);
            ctx.FillCircle(new Point(24, 34), 12, Brush.RadialGradient(new(20, 30), 14, Colors.White, Colors.Indigo));
        }
        ),
        // The rounded clip dropped, leaving only its rectangular window.
        ["clip_without_rounding"] = ("clips", ctx =>
        {
            using (ctx.PushClip(new Rect(4.5f, 4.5f, 30, 30)))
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
        }
        ),
        // Group opacity ignored for the nested group.
        ["group_opacity_ignored"] = ("opacity_groups", ctx =>
        {
            using (ctx.PushOpacity(0.5f))
            {
                ctx.FillRectangle(new Rect(4, 4, 24, 24), Colors.Red);
                ctx.FillRectangle(new Rect(14, 14, 24, 24), Colors.Blue);
            }
            using (ctx.PushOpacity(0.5f))
            {
                ctx.FillCircle(new Point(56, 24), 14, Colors.Green);
            }
            using (ctx.PushClip(new Rect(76, 4, 40, 40), 14))
            using (ctx.PushOpacity(0.7f))
            {
                ctx.FillRectangle(new Rect(70, 0, 50, 48), Colors.Purple);
                ctx.FillRectangle(new Rect(80, 10, 20, 20), Colors.Yellow);
                ctx.FillRectangle(new Rect(90, 20, 20, 20), Colors.Yellow);
            }
        }
        ),
        // Overlapping content faded piece by piece instead of through a transparency group.
        ["layer_flattened"] = ("opacity_groups", ctx =>
        {
            ctx.FillRectangle(new Rect(4, 4, 24, 24), Color.FromRgba(255, 0, 0, 128));
            ctx.FillRectangle(new Rect(14, 14, 24, 24), Color.FromRgba(0, 0, 255, 128));
            using (ctx.PushOpacity(0.5f))
            {
                ctx.FillCircle(new Point(56, 24), 14, Colors.Green);
            }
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
        }
        ),
        // Text two pixels off: more than the within-a-pixel comparison forgives.
        ["glyphs_shifted"] = ("text", ctx =>
        {
            var run = Face.CreateRun(20, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot, TestTypeface.Ring);
            for (var i = 0; i < 4; i++) ctx.DrawGlyphRun(run, new Point(6 + (i * 0.25f), 20 + (i * 0.4f)), Colors.Black);
            ctx.DrawGlyphRun(Face.CreateRun(9, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot), new Point(68, 20), Colors.Blue);
            using (ctx.PushTransform(Matrix3x2.CreateRotation(-0.35f, new Vector2(10, 60))))
            {
                ctx.DrawGlyphRun(run, new Point(12, 64), Brush.LinearGradient(new(10, 0), new(70, 0), Colors.Red, Colors.Purple));
            }
            using (ctx.PushTransform(Matrix3x2.CreateScale(1.6f, 1) * Matrix3x2.CreateTranslation(60, 0)))
            {
                ctx.DrawGlyphRun(Face.CreateRun(16, TestTypeface.Wedge, TestTypeface.Ring), new Point(2, 64), Colors.Green);
            }
        }
        ),
        // One line of text in another font (the regular instance for the black one).
        ["wrong_instance"] = ("latin_text", ctx =>
        {
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoSans, 13, "Sphinx of black quartz, judge my vow."), new Point(4, 17), Colors.Black);
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoSans, 16, "Black 900 Åçé — “fi” 0123"), new Point(4, 40), Colors.Blue);
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoSansLightCondensed, 18, "Light condensed ¿¡ÆØ€£ 456789"), new Point(4, 64), Color.FromRgba(30, 30, 30, 255));
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.SourceSans, 15, "Source Sans (CFF) gjpqy & @#%"), new Point(4, 90), Colors.Purple);
        }
        ),
        // Overlapping contours filled even-odd (as CoreGraphics fills a CFF font's), with holes where they cross.
        ["overlaps_with_holes"] = ("cjk_text", ctx =>
        {
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoSansCjk, 16, "汉字排版测试中文日本語한국어"), new Point(4, 22), Colors.Black);
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoSansCjkThin, 18, "永国体「中文」，。、"), new Point(4, 52), Colors.Black);
            var run = TextSamples.Run(TextSamples.NotoSansCjkBlack, 18, "永国体「中文」，。、");
            var scale = 18f / TextSamples.NotoSansCjkBlack.UnitsPerEm;
            foreach (var glyph in run.Glyphs)
            {
                var outline = new PathBuilder().SetFillRule(FillRule.EvenOdd);
                TextSamples.NotoSansCjkBlack.TryGetGlyphOutline(glyph.GlyphId, outline);
                using (ctx.PushTransform(new Matrix3x2(scale, 0, 0, -scale, 4 + glyph.X, 82))) ctx.FillPath(outline.Build(), Colors.Red);
            }
        }
        ),
        // Color glyphs drawn opaque under a translucent brush.
        ["color_glyphs_ignore_brush_alpha"] = ("color_text", ctx =>
        {
            ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoColorEmoji, 16, "😀❤🎉🌈🔥✨"), new Point(4, 19), Colors.Black);
            ctx.DrawGlyphRun(Face.CreateRun(14, TestTypeface.Badge, TestTypeface.Ring, TestTypeface.Badge, TestTypeface.Picture),
                new Point(4, 40), Brush.LinearGradient(new(4, 0), new(44, 0), Colors.Blue, Colors.Red));
            ctx.DrawGlyphRun(Face.CreateRun(14, TestTypeface.Badge, TestTypeface.Picture, TestTypeface.Giant), new Point(4, 59), Color.FromRgba(0, 128, 0, 255));
            using (ctx.PushOpacity(0.6f))
            {
                ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoColorEmoji, 14, "👍✨"), new Point(58, 44), Colors.Black);
            }
            using (ctx.PushTransform(Matrix3x2.CreateRotation(-0.3f, new Vector2(122, 46))))
            {
                ctx.DrawGlyphRun(TextSamples.Run(TextSamples.NotoColorEmoji, 18, "🌈😀"), new Point(100, 54), Colors.Black);
            }
        }
        ),
        // A shadow with half the blur.
        ["shadow_blur_halved"] = ("box_shadows", ctx =>
        {
            ctx.DrawBoxShadow(new Rect(10, 10, 30, 30), 6, new BoxShadow(Color.FromRgba(0, 0, 0, 160), 0, 4, 4));
            ctx.FillRectangle(new Rect(10, 10, 30, 30), Colors.White, 6);
            ctx.DrawBoxShadow(new Rect(50, 14, 22, 22), default, new BoxShadow(Colors.Blue, 0, 0, 4, 4));
            ctx.DrawBoxShadow(new Rect(84, 10, 28, 28), 4, new BoxShadow(Colors.Red, 3, 3, 0, -2));
            ctx.FillRectangle(new Rect(84, 10, 28, 28), Color.FromRgba(255, 255, 255, 128), 4);
        }
        ),
        // A rectangle half a pixel off.
        ["rectangle_shifted_half_pixel"] = ("rectangles", ctx =>
        {
            ctx.FillRectangle(new Rect(4.75f, 4.5f, 20, 12.75f), Colors.Red);
            ctx.FillRectangle(new Rect(30, 4, 26, 18), Colors.Blue, 6);
            ctx.FillRectangle(new Rect(62, 4, 30, 18), Colors.Green, new CornerRadius(0, 9, 2, 14));
            ctx.FillCircle(new Point(14, 34), 10.5f, Colors.Purple);
            ctx.FillRectangle(new Rect(30, 26, 26, 18), Color.FromRgba(0, 0, 0, 100), 4);
            ctx.FillRectangle(new Rect(44, 30, 26, 14), Color.FromRgba(255, 149, 0, 160), 7);
        }
        ),
        // Images upside down (a writer's commonest slip with PDF's upward y).
        ["bitmaps_flipped"] = ("bitmaps", ctx =>
        {
            void Flipped(Rect destination, Rect? source = null, float opacity = 1)
            {
                using (ctx.PushTransform(new Matrix3x2(1, 0, 0, -1, 0, (2 * destination.Y) + destination.Height)))
                {
                    if (source is { } s) ctx.DrawBitmap(Checker, destination, s, opacity);
                    else ctx.DrawBitmap(Checker, destination);
                }
            }
            Flipped(new Rect(4, 4, 4, 4));
            Flipped(new Rect(12, 4, 32, 32));
            Flipped(new Rect(48, 4, 24, 24), new Rect(1, 1, 2, 2), 0.7f);
            using (ctx.PushTransform(Matrix3x2.CreateRotation(0.6f, new Vector2(96, 24))))
            {
                Flipped(new Rect(84, 12, 24, 24));
            }
        }
        ),
    };

    [Theory]
    [MemberData(nameof(Mutations))]
    public void A_wrong_PDF_fails_the_tolerance(string mutation)
    {
        Pdfs.RequireReader();
        var (sceneName, draw) = s_mutations[mutation];
        var scene = ReferenceScenes.Get(sceneName);
        var wrong = Pdfs.Write(Record(draw, Colors.White), scene.Size);
        AssertFails(scene, sceneName, wrong, mutation);
    }

    /// <summary>A blank page fails every scene's tolerance: none is so loose that a PDF showing nothing passes.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    public void A_blank_page_fails_the_tolerance(string name)
    {
        Pdfs.RequireReader();
        var scene = ReferenceScenes.Get(name);
        AssertFails(scene, name, Pdfs.Write(Record(_ => { }, Colors.White), scene.Size), name + "_blank");
    }

    private static void AssertFails(ReferenceScene scene, string sceneName, byte[] pdf, string name)
    {
        // The failure images of a deliberate mismatch are not worth keeping.
        var output = Directory.CreateTempSubdirectory("cis-pdf-mutation-").FullName;
        try
        {
            Assert.Throws<SnapshotMismatchException>(() => Match(scene, sceneName, pdf, output, name));
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    private static (int Flat, int Edge) Match(ReferenceScene scene, string name, byte[] pdf, string? outputDirectory = null, string? outputName = null)
    {
        var (tolerance, withinPixel) = Tolerances[name];
        var expected = Pdfs.RenderCpu(scene.Record(), scene.Size, scene.Scale);
        var actual = Pdfs.RenderReader(pdf, scene.Size, scene.Scale);
        try
        {
            return ImageComparison.Match(actual, expected, tolerance, withinPixel, outputDirectory ?? Pdfs.OutputDirectory(), outputName ?? name);
        }
        catch (SnapshotMismatchException) when (outputDirectory is null)
        {
            Pdfs.Keep(pdf, name);
            throw;
        }
    }
}
