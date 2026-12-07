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
        [CallerFilePath] string callerFile = "")
    {
        if (premultipliedBgra.Length != width * height * 4)
            throw new ArgumentException($"Expected {width}x{height} BGRA pixels.", nameof(premultipliedBgra));
        var directory = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(callerFile)!, "Snapshots");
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
            diff = new byte[width * height * 4];
            int mismatched = 0, worst = 0;
            for (var i = 0; i < width * height; i++)
            {
                var delta = 0;
                for (var c = 0; c < 4; c++) delta = Math.Max(delta, Math.Abs(premultipliedBgra[i * 4 + c] - expected[i * 4 + c]));
                worst = Math.Max(worst, delta);
                if (delta > tolerance)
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
            if (mismatched > 0)
                failure = $"Snapshot '{name}': {mismatched} pixels differ by more than {tolerance} (largest difference {worst}).";
        }

        if (failure is null)
        {
            File.Delete(actualPath);
            File.Delete(diffPath);
            return;
        }
        if (Updating)
        {
            File.WriteAllBytes(baselinePath, Png.Encode(width, height, actualRgba));
            File.Delete(actualPath);
            File.Delete(diffPath);
            return;
        }
        File.WriteAllBytes(actualPath, Png.Encode(width, height, actualRgba));
        if (diff is not null) File.WriteAllBytes(diffPath, Png.Encode(width, height, diff));
        throw new SnapshotMismatchException($"{failure} See {actualPath}.");
    }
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
