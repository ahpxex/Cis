using System.Runtime.CompilerServices;

namespace Cis.Testing;

/// <summary>Thrown when rendered pixels do not match their baseline image.</summary>
public sealed class SnapshotMismatchException : Exception
{
    public SnapshotMismatchException() { }
    public SnapshotMismatchException(string message) : base(message) { }
    public SnapshotMismatchException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Compares rendered images with baseline PNGs kept in a <c>Snapshots</c> directory next to the test's source file.
/// </summary>
/// <remarks>
/// <para>
/// Baselines store straight-alpha RGBA, so they open in any image viewer. Comparison happens in premultiplied BGRA, the
/// renderers' own format, into which baselines convert back losslessly.
/// </para>
/// <para>
/// A missing or different baseline fails the test and writes <c>name.actual.png</c> (what was rendered) and, when a
/// baseline exists, <c>name.diff.png</c> (differing pixels in red). Set the environment variable
/// <see cref="UpdateVariable"/> to <c>1</c> to write the rendered images as the new baselines instead; inspect them
/// before committing.
/// </para>
/// </remarks>
public static class Snapshot
{
    public const string UpdateVariable = "CIS_UPDATE_SNAPSHOTS";

    private static bool Updating => Environment.GetEnvironmentVariable(UpdateVariable) == "1";

    /// <summary>Matches premultiplied BGRA8 pixels (rows of <paramref name="width"/> * 4 bytes) against a baseline.</summary>
    /// <param name="tolerance">The largest difference allowed in any channel of any pixel.</param>
    public static void Match(
        ReadOnlySpan<byte> premultipliedBgra,
        int width,
        int height,
        string name,
        int tolerance = 1,
        [CallerFilePath] string callerFile = "") =>
        MatchIn(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(callerFile)!, "Snapshots"), premultipliedBgra, width, height, name, tolerance);

    /// <summary>Matches against the baseline <c>name.png</c> in <paramref name="directory"/>.</summary>
    /// <param name="tolerance">The largest difference allowed in any channel of any pixel.</param>
    public static void MatchIn(string directory, ReadOnlySpan<byte> premultipliedBgra, int width, int height, string name, int tolerance = 1)
    {
        if (premultipliedBgra.Length != width * height * 4)
            throw new ArgumentException($"Expected {width}x{height} BGRA pixels.", nameof(premultipliedBgra));
        var baselinePath = System.IO.Path.Combine(directory, name + ".png");
        var actualPath = System.IO.Path.Combine(directory, name + ".actual.png");
        var diffPath = System.IO.Path.Combine(directory, name + ".diff.png");
        Directory.CreateDirectory(directory);

        var actualRgba = PixelFormats.PremultipliedBgraToStraightRgba(premultipliedBgra);
        if (!File.Exists(baselinePath))
        {
            if (Updating)
            {
                File.WriteAllBytes(baselinePath, Png.Encode(width, height, actualRgba));
                return;
            }
            File.WriteAllBytes(actualPath, Png.Encode(width, height, actualRgba));
            throw new SnapshotMismatchException(
                $"No baseline for snapshot '{name}'. Rendered image written to {actualPath}; set {UpdateVariable}=1 to accept it.");
        }

        var (baseWidth, baseHeight, baseRgba) = Png.Decode(File.ReadAllBytes(baselinePath));
        string? failure = null;
        byte[]? diff = null;
        if (baseWidth != width || baseHeight != height)
        {
            failure = $"Snapshot '{name}' is {width}x{height} but its baseline is {baseWidth}x{baseHeight}.";
        }
        else
        {
            var expected = PixelFormats.StraightRgbaToPremultipliedBgra(baseRgba);
            var result = Compare(premultipliedBgra, expected, baseRgba, width, height, new SnapshotTolerance(tolerance, tolerance), classify: false);
            diff = result.Diff;
            if (result.Mismatched > 0)
                failure = $"Snapshot '{name}': {result.Mismatched} pixels differ by more than {tolerance} (largest difference {result.Worst}).";
        }

        if (failure is null)
        {
            DeleteOutputs(actualPath, diffPath);
            return;
        }
        if (Updating)
        {
            File.WriteAllBytes(baselinePath, Png.Encode(width, height, actualRgba));
            DeleteOutputs(actualPath, diffPath);
            return;
        }
        File.WriteAllBytes(actualPath, Png.Encode(width, height, actualRgba));
        if (diff is not null) File.WriteAllBytes(diffPath, Png.Encode(width, height, diff));
        throw new SnapshotMismatchException($"{failure} See {actualPath}.");
    }
    /// <summary>
    /// Compares an image from a renderer other than the reference with the reference's baseline at
    /// <paramref name="baselinePath"/>, within <paramref name="tolerance"/>. Never writes baselines: on failure it
    /// writes <c>name.actual.png</c> and <c>name.diff.png</c> into <paramref name="outputDirectory"/>, and when it
    /// passes it deletes them.
    /// </summary>
    /// <returns>The largest differences found in flat regions and at edges, for calibrating tolerances.</returns>
    public static (int Flat, int Edge) MatchReference(
        ReadOnlySpan<byte> premultipliedBgra,
        int width,
        int height,
        string baselinePath,
        string outputDirectory,
        string name,
        SnapshotTolerance tolerance)
    {
        if (!File.Exists(baselinePath)) throw new SnapshotMismatchException($"No baseline at {baselinePath}.");
        var (baseWidth, baseHeight, baseRgba) = Png.Decode(File.ReadAllBytes(baselinePath));
        Directory.CreateDirectory(outputDirectory);
        if (baseWidth != width || baseHeight != height)
        {
            var actualPath = System.IO.Path.Combine(outputDirectory, name + ".actual.png");
            File.WriteAllBytes(actualPath, Png.Encode(width, height, PixelFormats.PremultipliedBgraToStraightRgba(premultipliedBgra)));
            throw new SnapshotMismatchException($"'{name}' is {width}x{height} but its baseline is {baseWidth}x{baseHeight}. See {actualPath}.");
        }
        return MatchImage(premultipliedBgra, PixelFormats.StraightRgbaToPremultipliedBgra(baseRgba), width, height, outputDirectory, name, tolerance);
    }

    /// <summary>
    /// Compares two premultiplied BGRA images of the same size, <paramref name="expected"/> playing the baseline's
    /// part, within <paramref name="tolerance"/>. On failure it writes <c>name.actual.png</c>,
    /// <c>name.expected.png</c> and <c>name.diff.png</c> into <paramref name="outputDirectory"/>.
    /// </summary>
    /// <returns>The largest differences found in flat regions and at edges.</returns>
    public static (int Flat, int Edge) MatchImage(
        ReadOnlySpan<byte> actual,
        ReadOnlySpan<byte> expected,
        int width,
        int height,
        string outputDirectory,
        string name,
        SnapshotTolerance tolerance)
    {
        if (actual.Length != width * height * 4 || expected.Length != width * height * 4)
            throw new ArgumentException($"Expected two {width}x{height} BGRA images.", nameof(actual));
        var actualPath = System.IO.Path.Combine(outputDirectory, name + ".actual.png");
        var expectedPath = System.IO.Path.Combine(outputDirectory, name + ".expected.png");
        var diffPath = System.IO.Path.Combine(outputDirectory, name + ".diff.png");
        var expectedBgra = expected.ToArray();
        var baseRgba = PixelFormats.PremultipliedBgraToStraightRgba(expected);
        var result = Compare(actual, expectedBgra, baseRgba, width, height, tolerance, classify: true);
        if (result.Mismatched == 0)
        {
            DeleteOutputs(actualPath, expectedPath, diffPath);
            return (result.WorstFlat, result.WorstEdge);
        }
        Directory.CreateDirectory(outputDirectory);
        File.WriteAllBytes(actualPath, Png.Encode(width, height, PixelFormats.PremultipliedBgraToStraightRgba(actual)));
        File.WriteAllBytes(expectedPath, Png.Encode(width, height, baseRgba));
        File.WriteAllBytes(diffPath, Png.Encode(width, height, result.Diff));
        throw new SnapshotMismatchException(
            $"'{name}': {result.Mismatched} pixels beyond tolerance (largest difference {result.WorstFlat} in flat regions, " +
            $"allowed {tolerance.Flat}; {result.WorstEdge} at edges, allowed {tolerance.Edge}). See {actualPath}.");
    }

    private readonly record struct Comparison(int Mismatched, int Worst, int WorstFlat, int WorstEdge, byte[] Diff);

    private static Comparison Compare(
        ReadOnlySpan<byte> actual, byte[] expected, byte[] baseRgba, int width, int height, SnapshotTolerance tolerance, bool classify)
    {
        var diff = new byte[width * height * 4];
        int mismatched = 0, worstFlat = 0, worstEdge = 0;
        for (var i = 0; i < width * height; i++)
        {
            var delta = 0;
            for (var c = 0; c < 4; c++) delta = Math.Max(delta, Math.Abs(actual[i * 4 + c] - expected[i * 4 + c]));
            var edge = classify && IsEdge(expected, width, height, i % width, i / width);
            if (edge) worstEdge = Math.Max(worstEdge, delta);
            else worstFlat = Math.Max(worstFlat, delta);
            if (delta > (edge ? tolerance.Edge : tolerance.Flat))
            {
                mismatched++;
                diff[i * 4] = 255;
                diff[i * 4 + 3] = 255;
            }
            else
            {
                // Matching pixels: the baseline over white, faded to a quarter, for orientation.
                for (var c = 0; c < 3; c++)
                {
                    var onWhite = 255 - (baseRgba[i * 4 + 3] * (255 - baseRgba[i * 4 + c]) / 255);
                    diff[i * 4 + c] = (byte)(255 - ((255 - onWhite) / 4));
                }
                diff[i * 4 + 3] = 255;
            }
        }
        return new Comparison(mismatched, Math.Max(worstFlat, worstEdge), worstFlat, worstEdge, diff);
    }

    /// <summary>
    /// Whether a baseline pixel lies at an edge: some pixel of its 3x3 neighborhood differs from it by more than
    /// <see cref="SnapshotTolerance.EdgeContrast"/> in a channel. Gradients change more slowly and stay flat.
    /// </summary>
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

    /// <summary>Removes outputs a previous failing run left behind; the directory may not exist yet (a fresh checkout).</summary>
    private static void DeleteOutputs(params ReadOnlySpan<string> paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}

/// <summary>
/// How far an image may differ from a baseline, per channel: <see cref="Flat"/> where the baseline is locally flat or
/// a gradient, <see cref="Edge"/> where it has an edge (see <see cref="EdgeContrast"/>). Renderers that anti-alias
/// with a different method than the reference agree in flat regions and differ only along edges.
/// </summary>
public readonly record struct SnapshotTolerance(int Flat, int Edge)
{
    /// <summary>The smallest difference between neighboring baseline pixels that counts as an edge.</summary>
    public const int EdgeContrast = 8;
}

/// <summary>Conversions between the renderers' pixel format and the snapshot files' format.</summary>
public static class PixelFormats
{
    public static byte[] PremultipliedBgraToStraightRgba(ReadOnlySpan<byte> bgra)
    {
        var rgba = new byte[bgra.Length];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            int a = bgra[i + 3];
            if (a == 0) continue;
            rgba[i] = Unpremultiply(bgra[i + 2], a);
            rgba[i + 1] = Unpremultiply(bgra[i + 1], a);
            rgba[i + 2] = Unpremultiply(bgra[i], a);
            rgba[i + 3] = (byte)a;
        }
        return rgba;
    }

    public static byte[] StraightRgbaToPremultipliedBgra(ReadOnlySpan<byte> rgba)
    {
        var bgra = new byte[rgba.Length];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            int a = rgba[i + 3];
            bgra[i] = Premultiply(rgba[i + 2], a);
            bgra[i + 1] = Premultiply(rgba[i + 1], a);
            bgra[i + 2] = Premultiply(rgba[i], a);
            bgra[i + 3] = (byte)a;
        }
        return bgra;
    }

    // Round to nearest both ways, so premultiplied -> straight -> premultiplied reproduces every channel exactly.
    private static byte Unpremultiply(int c, int a) => (byte)Math.Min(255, ((c * 255) + (a / 2)) / a);

    private static byte Premultiply(int c, int a) => (byte)(((c * a) + 127) / 255);
}
