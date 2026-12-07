using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Testing;
using static Cis.Rendering.Software.Tests.Scenes;

namespace Cis.Rendering.Software.Tests;

/// <summary>
/// The guarantees that renderers and the layers above them build on: ink stays within recorded bounds, a partial
/// redraw equals a full one, and steady-state frames do not allocate.
/// </summary>
public class ContractTests
{
    public static TheoryData<string> Operations => [.. s_operations.Keys];

    private static readonly Dictionary<string, Action<DrawingContext>> s_operations = new()
    {
        ["fill_rect"] = c => c.FillRectangle(new Rect(0.3f, 0.6f, 20.2f, 10.7f), Colors.Black),
        ["rounded_rect"] = c => c.FillRectangle(new Rect(0, 0, 20, 12), Colors.Black, new CornerRadius(6, 0, 3, 9)),
        ["border"] = c => c.DrawBorder(new Rect(0.5f, 0.5f, 20, 12), 2.5f, Colors.Black, 4),
        ["line_butt"] = c => c.DrawLine(new Point(0, 0), new Point(20, 7), 3, Colors.Black),
        ["line_round"] = c => c.DrawLine(new Point(0, 0), new Point(20, 7), 3, Colors.Black, LineCap.Round),
        ["line_square"] = c => c.DrawLine(new Point(0, 0), new Point(20, 7), 3, Colors.Black, LineCap.Square),
        ["shadow"] = c => c.DrawBoxShadow(new Rect(0, 0, 20, 12), 4, new BoxShadow(Colors.Black, 3, -2, 7, 2)),
        ["shadow_inset_spread"] = c => c.DrawBoxShadow(new Rect(0, 0, 20, 12), 4, new BoxShadow(Colors.Black, 1, 1, 3, -2)),
        ["fill_path"] = c => c.FillPath(Wave, Colors.Black),
        ["stroke_path_miter"] = c => c.StrokePath(Star, new StrokeStyle(2), Colors.Black),
        ["stroke_path_round"] = c => c.StrokePath(Wave, new StrokeStyle(3, LineCap.Square, LineJoin.Round), Colors.Black),
        ["glyph_run"] = c => c.DrawGlyphRun(Face.CreateRun(17, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot), new Point(0.4f, 12.7f), Colors.Black),
        ["bitmap"] = c => c.DrawBitmap(Checker, new Rect(0.25f, 0.75f, 17, 9)),
        ["layer_group"] = c =>
        {
            using (c.PushOpacity(0.5f))
            {
                c.FillRectangle(new Rect(0, 0, 10, 10), Colors.Black, 3);
                c.FillCircle(new Point(12, 9), 6, Colors.Black);
            }
        },
        ["rounded_clip"] = c =>
        {
            using (c.PushClip(new Rect(2.5f, 1.5f, 15, 9), 4))
            {
                c.FillRectangle(new Rect(0, 0, 30, 30), Colors.Black);
            }
        },
        ["display_list"] = c => c.DrawDisplayList(RecordList(Everything), Matrix3x2.CreateScale(0.3f)),
    };

    [Theory]
    [MemberData(nameof(Operations))]
    public void Ink_stays_within_the_recorded_bounds(string operation)
    {
        var draw = s_operations[operation];
        (Matrix3x2 Transform, float Scale)[] cases =
        [
            (Matrix3x2.Identity, 1),
            (Matrix3x2.Identity, 1.5f),
            (Matrix3x2.CreateRotation(0.35f), 1),
            (Matrix3x2.CreateScale(1.3f, 0.8f), 2),
        ];
        foreach (var (transform, scale) in cases)
        {
            void Placed(DrawingContext ctx)
            {
                using (ctx.PushTransform(transform * Matrix3x2.CreateTranslation(30, 30)))
                {
                    draw(ctx);
                }
            }
            var bounds = RecordList(Placed).Bounds;
            var allowed = PixelRect.Enclosing(new Rect(bounds.X * scale, bounds.Y * scale, bounds.Width * scale, bounds.Height * scale)).Inflate(1);
            var r = Render(100, 100, Placed, scale, Colors.Transparent);
            var inked = 0;
            for (var y = 0; y < r.PixelHeight; y++)
            {
                for (var x = 0; x < r.PixelWidth; x++)
                {
                    if (PixelAt(r, x, y).A == 0) continue;
                    inked++;
                    Assert.True(allowed.Intersects(new PixelRect(x, y, 1, 1)), $"{operation} at scale {scale}: ink at ({x}, {y}) outside {allowed}.");
                }
            }
            Assert.True(inked > 0, $"{operation} drew nothing.");
        }
    }

    public static TheoryData<float, float, float, float, float> Damages => new()
    {
        { 10.3f, 7.7f, 30.2f, 20.9f, 1 },
        { 55.5f, 0.25f, 30, 30, 1 },
        { 0, 40, 100, 36, 1 },
        { 63.7f, 45.1f, 9.9f, 9.9f, 1 },
        { 1, 1, 1, 1, 1 },
        { 30.1f, 0, 0.5f, 76, 1 },
        { -20, -20, 200, 200, 1 },
        { 10.3f, 7.7f, 30.2f, 20.9f, 1.5f },
        { 63.7f, 45.1f, 9.9f, 9.9f, 1.5f },
        { 47.9f, 3.3f, 26.6f, 66.6f, 2 },
    };

    [Theory]
    [MemberData(nameof(Damages))]
    public void A_partial_redraw_equals_the_full_redraw_inside_the_damage_and_keeps_the_rest(float x, float y, float w, float h, float scale)
    {
        // The previous frame differs everywhere, so any pixel drawn outside the damage, or missed inside it, shows.
        static void Previous(DrawingContext ctx)
        {
            ctx.FillRectangle(new Rect(0, 0, 100, 76), Brush.LinearGradient(new(0, 0), new(100, 76), Colors.Green, Colors.Yellow));
            ctx.FillCircle(new Point(50, 38), 30, Colors.Indigo);
        }
        var damage = new Rect(x, y, w, h);
        var oldFrame = Render(100, 76, Previous, scale, Colors.Gray).Pixels.ToArray();
        var newFrame = Render(100, 76, Everything, scale).Pixels.ToArray();
        var partial = Render(100, 76, Previous, scale, Colors.Gray);
        Render(100, 76, Everything, scale, renderer: partial, damage: damage);

        var region = PixelRect.Enclosing(new Rect(x * scale, y * scale, w * scale, h * scale)).Inflate(1);
        var pixels = partial.Pixels;
        for (var py = 0; py < partial.PixelHeight; py++)
        {
            for (var px = 0; px < partial.PixelWidth; px++)
            {
                var i = ((py * partial.PixelWidth) + px) * 4;
                var expected = region.Intersects(new PixelRect(px, py, 1, 1)) ? newFrame : oldFrame;
                for (var c = 0; c < 4; c++)
                {
                    if (pixels[i + c] != expected[i + c])
                        Assert.Fail($"Pixel ({px}, {py}) channel {c}: {pixels[i + c]}, expected {expected[i + c]}.");
                }
            }
        }
    }

    [Fact]
    public void Steady_state_frames_do_not_allocate()
    {
        var renderer = new SoftwareRenderer();
        // Everything, plus a fill too large to cache, which is rasterized again on every draw.
        var huge = Path.Circle(new Point(50, 3040), 3000);
        var scene = Record(ctx =>
        {
            Everything(ctx);
            ctx.FillPath(huge, Color.FromRgba(0, 0, 255, 60));
        }, Colors.White);
        var size = new Size(100, 76);
        // The first frames fill the caches and grow the buffers.
        renderer.Render(scene, size, 1.5f, null);
        renderer.Render(scene, size, 1.5f, null);

        var before = GC.GetAllocatedBytesForCurrentThread();
        renderer.Render(scene, size, 1.5f, null);
        renderer.Render(scene, size, 1.5f, new Rect(20, 20, 40, 30));
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }
}
