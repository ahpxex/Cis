using System.Numerics;
using Cis.Graphics;
using Cis.Rendering.Software;
using Cis.Testing;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.Metal.Tests;

/// <summary>
/// Scenes that take the routes the reference snapshots do not reach (large and oversized masks, nested anti-aliased
/// clips, nested layers, transformed shadows), drawn by Metal and by the CPU reference and compared with the same
/// flat/edge metric as the snapshots. Scenes made of masks are held to rounding; the others allow the measured
/// anti-aliasing differences along curves (see <see cref="SnapshotTests"/>) plus a few levels.
/// </summary>
public class RouteTests
{
    private const int Flat = 2;

    /// <summary>Name, logical size, scale, edge tolerance and content of each scene.</summary>
    private static readonly Dictionary<string, (Size Size, float Scale, int Edge, Action<DrawingContext> Draw)> s_scenes = new()
    {
        // Too large for an atlas page (1024 px) but small enough to cache as its own texture.
        ["large_mask"] = (new Size(240, 160), 1, 2, ctx =>
        {
            using (ctx.PushTransform(Matrix3x2.CreateScale(36) * Matrix3x2.CreateTranslation(-500, -300)))
            {
                ctx.FillPath(Star, Color.FromRgba(30, 90, 200, 220));
                ctx.StrokePath(Star, new StrokeStyle(0.2f, Join: LineJoin.Round), Colors.Black);
            }
        }
        ),
        // Too large to cache: rasterized within the clip on every draw, into a texture larger than a transient page.
        ["oversized_mask"] = (new Size(1100, 90), 1, 2, ctx =>
        {
            ctx.FillPath(Path.Circle(new Point(550, 3060), 3000), Color.FromRgba(200, 40, 40, 200));
            ctx.FillPath(Path.Circle(new Point(-2900, 45), 3000), Color.FromRgba(40, 160, 40, 160));
        }
        ),
        // Anti-aliased clips nested three deep: rounded, rotated, rounded again.
        ["nested_clips"] = (new Size(120, 100), 1.5f, 22, ctx =>
        {
            using (ctx.PushClip(new Rect(6.5f, 6.5f, 100, 84), 20))
            using (ctx.PushTransform(Matrix3x2.CreateRotation(0.3f, new Vector2(60, 50))))
            using (ctx.PushClip(new Rect(20.25f, 10.75f, 80, 70), 6))
            using (ctx.PushTransform(Matrix3x2.CreateRotation(-0.6f, new Vector2(60, 50))))
            using (ctx.PushClip(new Rect(30, 20, 60, 60), new CornerRadius(30, 0, 12, 4)))
            {
                ctx.FillRectangle(new Rect(0, 0, 120, 100), Brush.LinearGradient(new(0, 0), new(120, 100), Colors.Orange, Colors.Purple));
                ctx.DrawGlyphRun(Face.CreateRun(30, TestTypeface.Ring, TestTypeface.Wedge), new Point(30, 70), Colors.White);
            }
        }
        ),
        // Layers nested three deep inside clips, one of them rotated, with glyphs and paths inside.
        ["nested_layers"] = (new Size(140, 100), 2, 18, ctx =>
        {
            using (ctx.PushClip(new Rect(4.5f, 4.5f, 130, 90), 12))
            using (ctx.PushOpacity(0.8f))
            {
                ctx.FillRectangle(new Rect(0, 0, 140, 100), Colors.Teal);
                using (ctx.PushOpacity(0.6f))
                {
                    ctx.FillRectangle(new Rect(10, 10, 60, 50), Colors.Yellow, 8);
                    ctx.FillRectangle(new Rect(40, 30, 60, 50), Colors.Red, 8);
                    using (ctx.PushTransform(Matrix3x2.CreateRotation(0.5f, new Vector2(90, 60))))
                    using (ctx.PushOpacity(0.5f))
                    {
                        ctx.FillPath(Star, Colors.Blue);
                        ctx.DrawGlyphRun(Face.CreateRun(24, TestTypeface.Ring, TestTypeface.Dot), new Point(70, 80), Colors.Black);
                        ctx.FillCircle(new Point(100, 60), 15, Colors.White);
                    }
                }
            }
        }
        ),
        // Shadows under rotation with uniform scale and under axis-aligned non-uniform scale, where the blur is exact.
        ["transformed_shadows"] = (new Size(160, 100), 1, 6, ctx =>
        {
            using (ctx.PushTransform(Matrix3x2.CreateRotation(0.5f, new Vector2(40, 50))))
            {
                ctx.DrawBoxShadow(new Rect(20, 30, 40, 40), 8, new BoxShadow(Color.FromRgba(0, 0, 0, 180), 3, 4, 10, 2));
                ctx.DrawBoxShadow(new Rect(25, 35, 30, 30), default, new BoxShadow(Colors.Red, 0, 0, 4));
            }
            using (ctx.PushTransform(Matrix3x2.CreateScale(1.6f, 0.7f) * Matrix3x2.CreateTranslation(80, 20)))
            {
                ctx.DrawBoxShadow(new Rect(10, 20, 30, 50), 6, new BoxShadow(Colors.Blue, 2, 2, 8, -1));
            }
        }
        ),
        // Shadows left out inside their boxes: blurred and sharp, square and rounded, with negative spread, transformed.
        ["outside_shadows"] = (new Size(160, 100), 1, 18, ctx =>
        {
            ctx.DrawBoxShadow(new Rect(8, 8, 30, 24), 6, new BoxShadow(Color.FromRgba(0, 0, 0, 180), 2, 4, 10, 2), outsideOnly: true);
            ctx.DrawBoxShadow(new Rect(50, 10, 26, 20), default, new BoxShadow(Colors.Red, 3, 2, 5, -1), outsideOnly: true);
            ctx.DrawBoxShadow(new Rect(90.5f, 8.25f, 24, 22), default, new BoxShadow(Colors.Blue, 4, 3, 0, 1), outsideOnly: true);
            ctx.DrawBoxShadow(new Rect(126, 8, 26, 26), 9, new BoxShadow(Colors.Green, -3, 4, 0, -2), outsideOnly: true);
            using (ctx.PushTransform(Matrix3x2.CreateRotation(0.5f, new Vector2(40, 70))))
            {
                ctx.DrawBoxShadow(new Rect(20, 55, 40, 30), 8, new BoxShadow(Color.FromRgba(0, 0, 0, 180), 3, 4, 10, 2), outsideOnly: true);
            }
            using (ctx.PushTransform(Matrix3x2.CreateScale(1.6f, 0.7f) * Matrix3x2.CreateTranslation(80, 50)))
            {
                ctx.DrawBoxShadow(new Rect(10, 10, 30, 50), 6, new BoxShadow(Colors.Blue, 2, 2, 8, -1), outsideOnly: true);
            }
        }
        ),
    };

    /// <summary>
    /// Scenes held to more than <see cref="Flat"/> where the baseline is flat. Where a shadow left out inside its box
    /// has a sharp edge crossing the box's rounded corner, both coverages are partial: their product is faint, so the
    /// baseline is flat there, yet it carries the anti-aliasing difference along the corner's curve (measured: 3 levels).
    /// </summary>
    private static readonly Dictionary<string, int> s_flatTolerance = new()
    {
        ["outside_shadows"] = 4,
    };

    public static TheoryData<string> Scenes => [.. s_scenes.Keys];

    [Theory]
    [MemberData(nameof(Scenes))]
    public void Metal_matches_the_reference(string name)
    {
        var (size, scale, edge, draw) = s_scenes[name];
        var scene = Record(draw, Colors.White);
        using var cpu = new SoftwareRenderer();
        Assert.Equal(RenderResult.Presented, cpu.Render(scene, size, scale, null));
        using var gpu = Gpu.CreateRenderer();
        Assert.Equal(RenderResult.Presented, gpu.Render(scene, size, scale, null));
        var image = Gpu.Read(gpu);
        Assert.Equal((cpu.PixelWidth, cpu.PixelHeight), (image.Width, image.Height));
        var (flatDelta, edgeDelta) = Snapshot.MatchImage(image.Pixels, cpu.Pixels, image.Width, image.Height, OutputDirectory(), name, new SnapshotTolerance(s_flatTolerance.GetValueOrDefault(name, Flat), edge));
        TestContext.Current.TestOutputHelper?.WriteLine($"{name}: largest difference {flatDelta} in flat regions, {edgeDelta} at edges");
    }

    private static string OutputDirectory([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file)!, "Snapshots");
}
