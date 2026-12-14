using System.Runtime.Versioning;
using Cis.Graphics;
using Cis.Testing;
using static Cis.Testing.TestScenes;

namespace Cis.Pdf.Tests;

/// <summary>
/// Images as their original pixels: drawn at their own size they come out as the CPU renderer draws them, translucent
/// pixels included, and a part of an image is that part.
/// </summary>
[SupportedOSPlatform("macos")]
public class ImageTests
{
    /// <summary>Pixels of every color and alpha, the same every run.</summary>
    private static readonly Bitmap s_noise = Noise(24, 16);

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void An_image_at_its_own_size_matches_pixel_for_pixel(float scale)
    {
        Pdfs.RequireQuartz();
        var size = new Size(80 / scale, 24 / scale);
        var draw = Draw(scale, flip: false);
        var expected = Pdfs.RenderCpu(Record(draw, Colors.White), size, scale);
        var actual = Pdfs.RenderQuartz(Pdfs.Write(Record(draw, Colors.White), size), size, scale);
        // Unpremultiplying for PDF and premultiplying again rounds translucent pixels by up to a level.
        var (flat, edge) = ImageComparison.Match(actual, expected, new SnapshotTolerance(1, 1), withinPixel: false, Pdfs.OutputDirectory(), $"image_{scale}x");
        TestContext.Current.SendDiagnosticMessage($"{scale}x: flat {flat}, edge {edge}");

        var flipped = Pdfs.RenderQuartz(Pdfs.Write(Record(Draw(scale, flip: true), Colors.White), size), size, scale);
        Assert.NotEqual(0, ImageComparison.Compare(flipped, expected, new SnapshotTolerance(1, 1), withinPixel: false).Mismatched);
    }

    /// <summary>The whole image, a part of it, and the image at half opacity, each a device pixel per pixel.</summary>
    private static Action<DrawingContext> Draw(float scale, bool flip) => ctx =>
    {
        var unit = 1 / scale;
        void Image(Rect destination, Rect source, float opacity)
        {
            var flipping = flip ? new System.Numerics.Matrix3x2(1, 0, 0, -1, 0, (2 * destination.Y) + destination.Height) : System.Numerics.Matrix3x2.Identity;
            using (ctx.PushTransform(flipping)) ctx.DrawBitmap(s_noise, destination, source, opacity);
        }
        Image(new Rect(4 * unit, 4 * unit, 24 * unit, 16 * unit), new Rect(0, 0, 24, 16), 1);
        Image(new Rect(32 * unit, 4 * unit, 10 * unit, 8 * unit), new Rect(5, 3, 10, 8), 1);
        Image(new Rect(48 * unit, 4 * unit, 24 * unit, 16 * unit), new Rect(0, 0, 24, 16), 0.5f);
    };

    private static Bitmap Noise(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        var state = 0x2545F491u;
        for (var i = 0; i < rgba.Length; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            rgba[i] = (byte)state;
        }
        // A row of opaque pixels and one of clear ones among the translucent.
        for (var x = 0; x < width; x++)
        {
            rgba[(x * 4) + 3] = 255;
            rgba[(((height - 1) * width) + x) * 4 + 3] = 0;
        }
        return Bitmap.FromStraightRgba(width, height, rgba);
    }
}
