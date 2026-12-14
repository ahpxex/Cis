using Cis.Testing;

namespace Cis.Pdf.Tests;

/// <summary>
/// How far a PDF reader's image of a page is from the CPU renderer's image of the same scene: pixel by pixel, or (where
/// the renderer snaps what it draws to the pixel grid) with edges compared to within a device pixel.
/// </summary>
/// <remarks>
/// <para>
/// A pixel where either image has an edge (see <see cref="SnapshotTolerance.EdgeContrast"/>, over its 3x3
/// neighborhood) is held to the edge tolerance, every other pixel (in a flat region or a gradient in both) to the flat
/// one, as in <see cref="Snapshot"/>. A PDF places glyphs exactly where the CPU renderer snaps them (to a quarter
/// pixel across and a whole pixel down, color glyphs to whole pixels), which moves their edges by up to half a pixel:
/// a hard edge half a pixel off differs by half its contrast, as much as a missing edge pixel. For scenes of text,
/// <c>withinPixel</c> compares each edge pixel with the closest of the other image's pixels within one pixel instead,
/// both ways round (so ink missing from either image still shows).
/// </para>
/// <para>
/// The differences are the largest per channel of premultiplied BGRA, in levels of 255.
/// </para>
/// </remarks>
internal static class ImageComparison
{
    private static readonly string[] s_outputs = ["actual", "expected", "diff"];

    public readonly record struct Result(int Flat, int Edge, int Mismatched, byte[] Diff);

    public static Result Compare(RenderedImage actual, RenderedImage expected, SnapshotTolerance tolerance, bool withinPixel)
    {
        if (actual.Width != expected.Width || actual.Height != expected.Height)
            throw new ArgumentException($"The images are {actual.Width}x{actual.Height} and {expected.Width}x{expected.Height}.", nameof(actual));
        int width = actual.Width, height = actual.Height;
        byte[] a = actual.Pixels, e = expected.Pixels;
        var diff = new byte[width * height * 4];
        int worstFlat = 0, worstEdge = 0, mismatched = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width) + x;
                var edge = IsEdge(e, width, height, x, y) || IsEdge(a, width, height, x, y);
                var delta = edge && withinPixel
                    ? Math.Max(Closest(a, i, e, width, height, x, y), Closest(e, i, a, width, height, x, y))
                    : Difference(a, i, e, i);
                if (edge) worstEdge = Math.Max(worstEdge, delta);
                else worstFlat = Math.Max(worstFlat, delta);
                if (delta > (edge ? tolerance.Edge : tolerance.Flat))
                {
                    mismatched++;
                    diff[(i * 4) + 0] = 255;
                    diff[(i * 4) + 3] = 255;
                }
                else
                {
                    // The expected image, faded, for orientation.
                    for (var c = 0; c < 3; c++) diff[(i * 4) + c] = (byte)(255 - ((255 - (e[(i * 4) + 2 - c] + 255 - e[(i * 4) + 3])) / 4));
                    diff[(i * 4) + 3] = 255;
                }
            }
        }
        return new Result(worstFlat, worstEdge, mismatched, diff);
    }

    /// <summary>
    /// Compares the images within <paramref name="tolerance"/>; on failure writes <c>name.actual.png</c>,
    /// <c>name.expected.png</c> and <c>name.diff.png</c> (mismatches in red) into <paramref name="outputDirectory"/>.
    /// </summary>
    /// <returns>The largest differences, flat and at edges.</returns>
    public static (int Flat, int Edge) Match(RenderedImage actual, RenderedImage expected, SnapshotTolerance tolerance, bool withinPixel, string outputDirectory, string name)
    {
        var result = Compare(actual, expected, tolerance, withinPixel);
        var paths = s_outputs.Select(k => System.IO.Path.Combine(outputDirectory, $"{name}.{k}.png")).ToArray();
        if (result.Mismatched == 0)
        {
            foreach (var path in paths)
            {
                if (File.Exists(path)) File.Delete(path);
            }
            return (result.Flat, result.Edge);
        }
        Directory.CreateDirectory(outputDirectory);
        File.WriteAllBytes(paths[0], Png.Encode(actual.Width, actual.Height, PixelFormats.PremultipliedBgraToStraightRgba(actual.Pixels)));
        File.WriteAllBytes(paths[1], Png.Encode(expected.Width, expected.Height, PixelFormats.PremultipliedBgraToStraightRgba(expected.Pixels)));
        File.WriteAllBytes(paths[2], Png.Encode(actual.Width, actual.Height, result.Diff));
        throw new SnapshotMismatchException(
            $"'{name}': {result.Mismatched} pixels beyond tolerance (largest difference {result.Flat} in flat regions, allowed " +
            $"{tolerance.Flat}; {result.Edge} at edges{(withinPixel ? " within a pixel" : "")}, allowed {tolerance.Edge}). See {paths[0]}.");
    }

    /// <summary>The smallest difference between pixel <paramref name="i"/> of <paramref name="a"/> and the pixels of <paramref name="b"/> around it.</summary>
    private static int Closest(byte[] a, int i, byte[] b, int width, int height, int x, int y)
    {
        var best = int.MaxValue;
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                best = Math.Min(best, Difference(a, i, b, (ny * width) + nx));
            }
        }
        return best;
    }

    private static int Difference(byte[] a, int i, byte[] b, int j)
    {
        var d = 0;
        for (var c = 0; c < 4; c++) d = Math.Max(d, Math.Abs(a[(i * 4) + c] - b[(j * 4) + c]));
        return d;
    }

    private static bool IsEdge(byte[] bgra, int width, int height, int x, int y)
    {
        var center = ((y * width) + x) * 4;
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                var n = ((ny * width) + nx) * 4;
                for (var c = 0; c < 4; c++)
                {
                    if (Math.Abs(bgra[n + c] - bgra[center + c]) > SnapshotTolerance.EdgeContrast) return true;
                }
            }
        }
        return false;
    }
}
