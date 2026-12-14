using System.Globalization;
using System.IO.Compression;
using Cis.Graphics;
using Path = System.IO.Path;

namespace Cis.UI.Testing;

/// <summary>
/// Compares what a window drew with a baseline PNG kept beside the test (in a <c>Snapshots</c> folder next to its
/// source file). A missing or different baseline fails, writing <c>name.actual.png</c> (what was drawn) and, when the
/// sizes agree, <c>name.diff.png</c> (differing pixels in red over a faded baseline) next to it. With
/// <see cref="UpdateVariable"/> set to <c>1</c>, what was drawn becomes the baseline instead: look at each before
/// committing it, since a baseline only guards against change, it doesn't prove the picture right.
/// </summary>
/// <remarks>
/// Baselines are straight-alpha RGBA, so any image viewer opens them; pixels are compared premultiplied, the renderers'
/// own form, where a baseline's round trip through straight alpha moves a channel by at most one (the default tolerance).
/// </remarks>
public static class Screenshots
{
    /// <summary>The environment variable that, set to <c>1</c>, accepts what was drawn as the new baselines.</summary>
    public const string UpdateVariable = "CIS_UPDATE_SNAPSHOTS";

    private static bool Updating => Environment.GetEnvironmentVariable(UpdateVariable) == "1";

    /// <summary>
    /// Matches premultiplied BGRA pixels (rows of <paramref name="width"/> × 4 bytes) against <c>name.png</c> in
    /// <paramref name="folder"/>, no channel of any pixel differing by more than <paramref name="tolerance"/>.
    /// </summary>
    /// <exception cref="ExpectationException">There is no baseline, or the pixels differ from it.</exception>
    public static void Match(string folder, string name, ReadOnlySpan<byte> premultipliedBgra, int width, int height, int tolerance = 1) =>
        Match(folder, name, premultipliedBgra, width, height, tolerance, Updating);

    /// <summary>As the public one, <paramref name="update"/> saying whether what was drawn is accepted as the new baseline.</summary>
    internal static void Match(string folder, string name, ReadOnlySpan<byte> premultipliedBgra, int width, int height, int tolerance, bool update)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(name);
        if (width <= 0 || height <= 0 || premultipliedBgra.Length != width * height * 4)
            throw new ArgumentException($"Expected {width}×{height} BGRA pixels.", nameof(premultipliedBgra));
        var baselinePath = Path.Combine(folder, name + ".png");
        var actualPath = Path.Combine(folder, name + ".actual.png");
        var diffPath = Path.Combine(folder, name + ".diff.png");
        Directory.CreateDirectory(folder);
        if (!File.Exists(baselinePath))
        {
            if (update)
            {
                File.WriteAllBytes(baselinePath, Encode(premultipliedBgra, width, height));
                return;
            }
            File.WriteAllBytes(actualPath, Encode(premultipliedBgra, width, height));
            throw new ExpectationException($"There is no baseline for the screenshot \"{name}\". What was drawn is in {actualPath}; set {UpdateVariable}=1 to accept it.");
        }
        var baseline = PngDecoder.Decode(File.ReadAllBytes(baselinePath));
        string? failure = null;
        byte[]? diff = null;
        if (baseline.Width != width || baseline.Height != height)
        {
            failure = string.Create(CultureInfo.InvariantCulture,
                $"The screenshot \"{name}\" is {width}×{height} pixels, its baseline {baseline.Width}×{baseline.Height}.");
        }
        else
        {
            var (differing, worst, picture) = Compare(premultipliedBgra, baseline.Pixels, width, height, tolerance);
            diff = picture;
            if (differing > 0)
            {
                failure = string.Create(CultureInfo.InvariantCulture,
                    $"The screenshot \"{name}\" differs from its baseline: {differing} pixels by more than {tolerance} (at most {worst}).");
            }
        }
        if (failure is null)
        {
            Delete(actualPath);
            Delete(diffPath);
            return;
        }
        if (update)
        {
            File.WriteAllBytes(baselinePath, Encode(premultipliedBgra, width, height));
            Delete(actualPath);
            Delete(diffPath);
            return;
        }
        File.WriteAllBytes(actualPath, Encode(premultipliedBgra, width, height));
        if (diff is not null) File.WriteAllBytes(diffPath, PngEncoder.Encode(width, height, diff, CompressionLevel.Fastest));
        else Delete(diffPath);
        throw new ExpectationException($"{failure} What was drawn is in {actualPath}{(diff is null ? "" : $", the differences in {diffPath}")}; set {UpdateVariable}=1 to accept it.");
    }

    /// <summary>The pixels of <paramref name="bgra"/> inside <paramref name="area"/> (device pixels, clamped to the image).</summary>
    internal static (byte[] Pixels, int Width, int Height) Crop(ReadOnlySpan<byte> bgra, int width, int height, PixelRect area)
    {
        var left = Math.Clamp(area.X, 0, width);
        var top = Math.Clamp(area.Y, 0, height);
        var right = Math.Clamp(area.X + area.Width, left, width);
        var bottom = Math.Clamp(area.Y + area.Height, top, height);
        int w = right - left, h = bottom - top;
        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++) bgra.Slice((((top + y) * width) + left) * 4, w * 4).CopyTo(pixels.AsSpan(y * w * 4, w * 4));
        return (pixels, w, h);
    }

    private static byte[] Encode(ReadOnlySpan<byte> bgra, int width, int height) => PngEncoder.EncodePremultipliedBgra(width, height, bgra, CompressionLevel.SmallestSize);

    /// <summary>
    /// Compares premultiplied BGRA with premultiplied RGBA; returns how many pixels differ by more than the tolerance in
    /// some channel, the largest difference, and the picture of it: those pixels red, the rest the baseline faded.
    /// </summary>
    private static (int Differing, int Worst, byte[] Diff) Compare(ReadOnlySpan<byte> bgra, ReadOnlySpan<byte> rgba, int width, int height, int tolerance)
    {
        var diff = new byte[width * height * 4];
        int differing = 0, worst = 0;
        for (var i = 0; i < width * height * 4; i += 4)
        {
            var delta = Math.Max(Math.Max(Math.Abs(bgra[i + 2] - rgba[i]), Math.Abs(bgra[i + 1] - rgba[i + 1])),
                Math.Max(Math.Abs(bgra[i] - rgba[i + 2]), Math.Abs(bgra[i + 3] - rgba[i + 3])));
            worst = Math.Max(worst, delta);
            if (delta > tolerance)
            {
                differing++;
                diff[i] = 255;
                diff[i + 3] = 255;
                continue;
            }
            // Matching pixels: the baseline over white, faded to a quarter, for orientation.
            for (var c = 0; c < 3; c++) diff[i + c] = (byte)(255 - ((rgba[i + 3] - rgba[i + c]) / 4));
            diff[i + 3] = 255;
        }
        return (differing, worst, diff);
    }

    private static void Delete(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }
}

/// <summary>An area of an image, in whole device pixels.</summary>
internal readonly record struct PixelRect(int X, int Y, int Width, int Height);
