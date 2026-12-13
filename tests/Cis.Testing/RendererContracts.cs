using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using static Cis.Testing.TestScenes;

namespace Cis.Testing;

/// <summary>An image read back from a renderer: premultiplied BGRA8, rows of <see cref="Width"/> * 4 bytes.</summary>
public sealed record RenderedImage(byte[] Pixels, int Width, int Height)
{
    /// <summary>The premultiplied B, G, R, A bytes of one pixel.</summary>
    public (byte B, byte G, byte R, byte A) PixelAt(int x, int y)
    {
        var i = ((y * Width) + x) * 4;
        return (Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]);
    }
}

/// <summary>A renderer under test, with a way to read back what it drew.</summary>
public interface IRenderHarness : IDisposable
{
    RenderResult Render(Scene scene, Size size, float scale, Rect? damage);

    /// <summary>The image of the last presented frame.</summary>
    RenderedImage Read();
}

/// <summary>Thrown when a renderer breaks the scene contract.</summary>
public sealed class ContractViolationException : Exception
{
    public ContractViolationException() { }
    public ContractViolationException(string message) : base(message) { }
    public ContractViolationException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Checks of the guarantees every renderer gives, run against each renderer: ink stays within recorded bounds, and a
/// partial redraw equals a full one.
/// </summary>
public static class RendererContracts
{
    private static readonly Dictionary<string, Action<DrawingContext>> s_operations = new()
    {
        ["fill_rect"] = c => c.FillRectangle(new Rect(0.3f, 0.6f, 20.2f, 10.7f), Colors.Black),
        ["rounded_rect"] = c => c.FillRectangle(new Rect(0, 0, 20, 12), Colors.Black, new CornerRadius(6, 0, 3, 9)),
        ["border"] = c => c.DrawBorder(new Rect(0.5f, 0.5f, 20, 12), 2.5f, Colors.Black, 4),
        ["line_butt"] = c => c.DrawLine(new Point(0, 0), new Point(20, 7), 3, Colors.Black),
        ["line_round"] = c => c.DrawLine(new Point(0, 0), new Point(20, 7), 3, Colors.Black, LineCap.Round),
        ["line_square"] = c => c.DrawLine(new Point(0, 0), new Point(20, 7), 3, Colors.Black, LineCap.Square),
        ["arc_butt"] = c => c.DrawArc(new Point(10, 8), 7, 0.3f, 2.4f, 3, Colors.Black),
        ["arc_round"] = c => c.DrawArc(new Point(10, 8), 7, -2, -4.5f, 3, Colors.Black, LineCap.Round),
        ["arc_square"] = c => c.DrawArc(new Point(10, 8), 2, 1, 1.2f, 4, Colors.Black, LineCap.Square),
        ["arc_ring"] = c => c.DrawArc(new Point(10, 8), 7.5f, 0, MathF.Tau, 2.5f, Colors.Black),
        ["shadow"] = c => c.DrawBoxShadow(new Rect(0, 0, 20, 12), 4, new BoxShadow(Colors.Black, 3, -2, 7, 2)),
        ["shadow_inset_spread"] = c => c.DrawBoxShadow(new Rect(0, 0, 20, 12), 4, new BoxShadow(Colors.Black, 1, 1, 3, -2)),
        ["shadow_outside"] = c => c.DrawBoxShadow(new Rect(0, 0, 20, 12), 4, new BoxShadow(Colors.Black, 3, -2, 7, 2), outsideOnly: true),
        ["shadow_outside_sharp"] = c => c.DrawBoxShadow(new Rect(0.5f, 0.25f, 20, 12), default, new BoxShadow(Colors.Black, 2, 3, 0, -1), outsideOnly: true),
        ["fill_path"] = c => c.FillPath(Wave, Colors.Black),
        ["stroke_path_miter"] = c => c.StrokePath(Star, new StrokeStyle(2), Colors.Black),
        ["stroke_path_round"] = c => c.StrokePath(Wave, new StrokeStyle(3, LineCap.Square, LineJoin.Round), Colors.Black),
        ["glyph_run"] = c => c.DrawGlyphRun(Face.CreateRun(17, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot), new Point(0.4f, 12.7f), Colors.Black),
        // The giant's plain outline reaches far past its color form: drawing it would ink the whole canvas.
        ["color_glyph_run"] = c => c.DrawGlyphRun(Face.CreateRun(17, TestTypeface.Badge, TestTypeface.Picture, TestTypeface.Giant), new Point(0.4f, 12.7f), Colors.Black),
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

    /// <summary>The names of the single operations that <see cref="InkStaysWithinBounds"/> checks.</summary>
    public static IEnumerable<string> Operations => s_operations.Keys;

    /// <summary>Damage rectangles (logical units over a 100 x 76 scene) and scales for <see cref="PartialRedrawEqualsFullRedraw"/>.</summary>
    public static IReadOnlyList<(Rect Damage, float Scale)> Damages { get; } =
    [
        (new Rect(10.3f, 7.7f, 30.2f, 20.9f), 1),
        (new Rect(55.5f, 0.25f, 30, 30), 1),
        (new Rect(0, 40, 100, 36), 1),
        (new Rect(63.7f, 45.1f, 9.9f, 9.9f), 1),
        (new Rect(1, 1, 1, 1), 1),
        (new Rect(30.1f, 0, 0.5f, 76), 1),
        (new Rect(-20, -20, 200, 200), 1),
        (new Rect(10.3f, 7.7f, 30.2f, 20.9f), 1.5f),
        (new Rect(63.7f, 45.1f, 9.9f, 9.9f), 1.5f),
        (new Rect(47.9f, 3.3f, 26.6f, 66.6f), 2),
    ];

    /// <summary>
    /// Draws one operation under several transforms and scales and checks that no pixel is inked outside the
    /// recorded bounds, snapped outward and padded by a pixel (the contract of <see cref="IRenderer"/>).
    /// </summary>
    public static void InkStaysWithinBounds(Func<IRenderHarness> create, string operation)
    {
        ArgumentNullException.ThrowIfNull(create);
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
            using var harness = create();
            Present(harness, Record(Placed, Colors.Transparent), new Size(100, 100), scale, null);
            var image = harness.Read();
            var inked = 0;
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    if (image.PixelAt(x, y).A == 0) continue;
                    inked++;
                    if (!allowed.Intersects(new PixelRect(x, y, 1, 1)))
                        throw new ContractViolationException($"{operation} at scale {scale}: ink at ({x}, {y}) outside {allowed}.");
                }
            }
            if (inked == 0) throw new ContractViolationException($"{operation} at scale {scale} drew nothing.");
        }
    }

    /// <summary>
    /// Renders a frame, then <see cref="TestScenes.Everything"/> with <paramref name="damage"/>, and checks that the
    /// pixels inside the damage (snapped outward and padded by a pixel) equal a full redraw exactly while every other
    /// pixel keeps the previous frame.
    /// </summary>
    public static void PartialRedrawEqualsFullRedraw(Func<IRenderHarness> create, Rect damage, float scale)
    {
        ArgumentNullException.ThrowIfNull(create);
        // The previous frame differs everywhere, so any pixel drawn outside the damage, or missed inside it, shows.
        static void Previous(DrawingContext ctx)
        {
            ctx.FillRectangle(new Rect(0, 0, 100, 76), Brush.LinearGradient(new(0, 0), new(100, 76), Colors.Green, Colors.Yellow));
            ctx.FillCircle(new Point(50, 38), 30, Colors.Indigo);
        }
        var size = new Size(100, 76);
        var previous = Record(Previous, Colors.Gray);
        var next = Record(Everything, Colors.White);
        RenderedImage oldFrame, newFrame, partial;
        using (var h = create())
        {
            Present(h, previous, size, scale, null);
            oldFrame = h.Read();
        }
        using (var h = create())
        {
            Present(h, next, size, scale, null);
            newFrame = h.Read();
        }
        using (var h = create())
        {
            Present(h, previous, size, scale, null);
            Present(h, next, size, scale, damage);
            partial = h.Read();
        }

        var region = PixelRect.Enclosing(new Rect(damage.X * scale, damage.Y * scale, damage.Width * scale, damage.Height * scale)).Inflate(1);
        for (var y = 0; y < partial.Height; y++)
        {
            for (var x = 0; x < partial.Width; x++)
            {
                var expected = region.Intersects(new PixelRect(x, y, 1, 1)) ? newFrame : oldFrame;
                if (partial.PixelAt(x, y) != expected.PixelAt(x, y))
                    throw new ContractViolationException($"Pixel ({x}, {y}): {partial.PixelAt(x, y)}, expected {expected.PixelAt(x, y)}.");
            }
        }
    }

    private static void Present(IRenderHarness harness, Scene scene, Size size, float scale, Rect? damage)
    {
        var result = harness.Render(scene, size, scale, damage);
        if (result != RenderResult.Presented) throw new ContractViolationException($"Render returned {result}.");
    }
}
