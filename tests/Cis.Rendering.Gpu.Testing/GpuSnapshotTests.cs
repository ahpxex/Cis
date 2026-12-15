using System.Numerics;
using Cis.Graphics;
using Cis.Testing;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.Gpu.Testing;

/// <summary>
/// A backend's renderer against the CPU reference's baselines (<see cref="ReferenceScenes"/>), within tolerances the
/// backend measured per scene; and proof that those tolerances still catch the mistakes a GPU renderer is likely to
/// make.
/// </summary>
/// <remarks>
/// Where the baselines are flat or a gradient, a GPU renderer matches the reference within a level of rounding. Masks
/// (paths, glyphs) are the reference's own bytes, so those scenes match exactly. The remaining differences are
/// anti-aliasing along curves: the reference flattens curves to within 0.1 pixel, so its arcs lie slightly inside the
/// true ones the shader evaluates, and the coverage of edge pixels differs by up to about 25 levels. (Measured on
/// Metal: with the reference flattening to 0.01 pixel instead, the edges of these scenes agree within 10 levels.)
/// Each backend's tolerances are the largest differences measured on its devices plus a few levels of headroom;
/// <see cref="Every_scene_is_measured"/> tells them all in one run.
/// </remarks>
public abstract class GpuSnapshotTests : GpuRendererTests
{
    /// <summary>The largest difference allowed in flat regions, in levels of a channel.</summary>
    protected abstract int FlatTolerance { get; }

    /// <summary>The largest difference allowed at edges, per reference scene.</summary>
    protected abstract IReadOnlyDictionary<string, int> EdgeTolerances { get; }

    /// <summary>Where a failing scene's actual and difference images are written: beside the backend's test file.</summary>
    protected abstract string OutputDirectory { get; }

    public static TheoryData<string> Names => [.. ReferenceScenes.Names];

    [Theory]
    [MemberData(nameof(Names))]
    public void Reference_scene_matches_the_baseline_within_tolerance(string name)
    {
        var scene = ReferenceScenes.Get(name);
        Match(Render(scene), name, name, OutputDirectory);
    }

    [Fact]
    public void Every_reference_scene_has_a_tolerance() =>
        Assert.Equal(ReferenceScenes.Names.Order(), EdgeTolerances.Keys.Order());

    /// <summary>Deliberately wrong renderings of reference scenes, each of which the tolerance must reject.</summary>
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
        // Overlapping layer content blended directly instead of through a layer.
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
        // A glyph run one pixel off.
        ["glyphs_shifted"] = ("text", ctx =>
        {
            var run = Face.CreateRun(20, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot, TestTypeface.Ring);
            for (var i = 0; i < 4; i++) ctx.DrawGlyphRun(run, new Point(4 + (i * 0.25f), 20 + (i * 0.4f)), Colors.Black);
            ctx.DrawGlyphRun(Face.CreateRun(9, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot), new Point(67, 20), Colors.Blue);
            using (ctx.PushTransform(Matrix3x2.CreateRotation(-0.35f, new Vector2(10, 60))))
            {
                ctx.DrawGlyphRun(run, new Point(10, 64), Brush.LinearGradient(new(10, 0), new(70, 0), Colors.Red, Colors.Purple));
            }
            using (ctx.PushTransform(Matrix3x2.CreateScale(1.6f, 1) * Matrix3x2.CreateTranslation(60, 0)))
            {
                ctx.DrawGlyphRun(Face.CreateRun(16, TestTypeface.Wedge, TestTypeface.Ring), new Point(0, 64), Colors.Green);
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
    };

    [Theory]
    [MemberData(nameof(Mutations))]
    public void A_wrong_rendering_fails_the_tolerance(string mutation)
    {
        var (sceneName, draw) = s_mutations[mutation];
        var scene = ReferenceScenes.Get(sceneName) with { Draw = draw };
        var image = Render(scene);
        // The failure images of a deliberate mismatch are not worth keeping.
        var output = Directory.CreateTempSubdirectory("cis-mutation-").FullName;
        try
        {
            Assert.Throws<SnapshotMismatchException>(() => Match(image, sceneName, mutation, output));
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    /// <summary>
    /// Every scene against its baseline with no limit, telling the largest differences found in flat regions and at
    /// edges: what the tolerances are set from.
    /// </summary>
    [Fact]
    public void Every_scene_is_measured()
    {
        var output = Directory.CreateTempSubdirectory("cis-gpu-measure-").FullName;
        try
        {
            foreach (var name in ReferenceScenes.Names)
            {
                var image = Render(ReferenceScenes.Get(name));
                var (flat, edge) = Snapshot.MatchReference(image.Pixels, image.Width, image.Height, BaselinePath(name), output, name,
                    new SnapshotTolerance(255, 255));
                var over = flat > FlatTolerance || edge > EdgeTolerances[name];
                TestContext.Current.TestOutputHelper?.WriteLine(
                    $"{name}: flat {flat}, edge {edge} (tolerances {FlatTolerance}, {EdgeTolerances[name]}){(over ? "  OVER" : "")}");
            }
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    private void Match(RenderedImage image, string baseline, string name, string outputDirectory) =>
        Snapshot.MatchReference(image.Pixels, image.Width, image.Height, BaselinePath(baseline), outputDirectory, name,
            new SnapshotTolerance(FlatTolerance, EdgeTolerances[baseline]));

    private static string BaselinePath(string name) => System.IO.Path.Combine(ReferenceScenes.BaselineDirectory, name + ".png");
}
