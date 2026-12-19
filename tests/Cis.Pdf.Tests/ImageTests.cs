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
[SupportedOSPlatform("windows")]
public class ImageTests
{
    /// <summary>Pixels of every color and alpha, the same every run.</summary>
    private static readonly Bitmap s_noise = Noise(24, 16);

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void An_image_at_its_own_size_matches_pixel_for_pixel(float scale)
    {
        Pdfs.RequireReader();
        // Windows.Data.Pdf smooths an image drawn at a device pixel per pixel at two pixels a point (by up to 177 levels,
        // measured on Windows 11 24H2), at one it draws the pixels: the PDF's pixels are the image's, as CoreGraphics
        // shows at both scales.
        if (OperatingSystem.IsWindows() && scale != 1) Assert.Skip("Windows.Data.Pdf resamples images drawn at more than a pixel a point.");
        var size = new Size(80 / scale, 24 / scale);
        var draw = Draw(scale, flip: false);
        var expected = Pdfs.RenderCpu(Record(draw, Colors.White), size, scale);
        var actual = Pdfs.RenderReader(Pdfs.Write(Record(draw, Colors.White), size), size, scale);
        // Unpremultiplying for PDF and premultiplying again rounds translucent pixels by up to a level; Windows.Data.Pdf
        // rounds the half-transparent image's by up to two.
        var tolerance = OperatingSystem.IsWindows() ? new SnapshotTolerance(1, 2) : new SnapshotTolerance(1, 1);
        var (flat, edge) = ImageComparison.Match(actual, expected, tolerance, withinPixel: false, Pdfs.OutputDirectory(), $"image_{scale}x");
        TestContext.Current.SendDiagnosticMessage($"{scale}x: flat {flat}, edge {edge}");

        var flipped = Pdfs.RenderReader(Pdfs.Write(Record(Draw(scale, flip: true), Colors.White), size), size, scale);
        Assert.NotEqual(0, ImageComparison.Compare(flipped, expected, tolerance, withinPixel: false).Mismatched);
    }

    [Fact]
    public void A_video_frame_comes_out_as_the_bitmap_of_its_pixels_written_once_a_picture()
    {
        Pdfs.RequireReader();
        // The noise as a surface holds it: premultiplied B, G, R, A.
        var bgra = s_noise.Pixels.ToArray();
        for (var i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
        var surface = new VideoSurface();
        surface.Write(s_noise.Width, s_noise.Height, bgra, s_noise.Stride);
        var first = surface.Acquire();
        Assert.NotNull(first);

        var size = new Size(80, 24);
        var bitmap = Pdfs.RenderReader(Pdfs.Write(Record(Draw(1, flip: false), Colors.White), size), size, 1);
        var video = Pdfs.RenderReader(Pdfs.Write(Record(ctx =>
        {
            ctx.DrawVideoFrame(first, new Rect(4, 4, 24, 16), new Rect(0, 0, 24, 16), 1);
            ctx.DrawVideoFrame(first, new Rect(32, 4, 10, 8), new Rect(5, 3, 10, 8), 1);
            ctx.DrawVideoFrame(first, new Rect(48, 4, 24, 16), new Rect(0, 0, 24, 16), 0.5f);
        }, Colors.White), size), size, 1);
        Assert.Equal(0, ImageComparison.Compare(video, bitmap, new SnapshotTolerance(0, 0), withinPixel: false).Mismatched);

        // One picture drawn twice is one image; a later picture of the surface is another.
        static int Images(byte[] pdf) => PdfStructure.Read(pdf).With("/Subtype /Image").Count();
        var once = Images(Pdfs.Write(Record(ctx => ctx.DrawVideoFrame(first, new Rect(0, 0, 24, 16)), Colors.White), size));
        Assert.Equal(once, Images(Pdfs.Write(Record(ctx =>
        {
            ctx.DrawVideoFrame(first, new Rect(0, 0, 24, 16));
            ctx.DrawVideoFrame(first, new Rect(30, 0, 24, 16));
        }, Colors.White), size)));
        surface.Write(s_noise.Width, s_noise.Height, bgra, s_noise.Stride);
        var second = surface.Acquire();
        Assert.NotNull(second);
        Assert.Equal(2 * once, Images(Pdfs.Write(Record(ctx =>
        {
            ctx.DrawVideoFrame(first, new Rect(0, 0, 24, 16));
            ctx.DrawVideoFrame(second, new Rect(30, 0, 24, 16));
        }, Colors.White), size)));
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
