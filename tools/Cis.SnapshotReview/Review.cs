using System.Diagnostics;
using System.Globalization;
using Cis.Graphics;

namespace Cis.SnapshotReview;

/// <summary>One snapshot to look at: what it was and what it is now (either missing when it is new or deleted).</summary>
/// <param name="Path">The file's path in the repository, with '/'.</param>
/// <param name="Before">The baseline before: the file at the revision compared against, or the baseline a mismatch was compared with.</param>
/// <param name="After">The baseline now, or the image a test drew that didn't match (name.actual.png).</param>
/// <param name="IsMismatch">Whether <paramref name="After"/> is a test's <c>.actual.png</c> rather than a changed baseline.</param>
internal sealed record ReviewItem(string Path, Bitmap? Before, Bitmap? After, bool IsMismatch)
{
    /// <summary>How the two differ, when both are there and the same size.</summary>
    public Difference? Difference { get; } = Before is { } b && After is { } a && b.Width == a.Width && b.Height == a.Height ? Difference.Of(b, a) : null;

    /// <summary>One line on what changed: sizes, how many pixels differ, by how much and where.</summary>
    public string Summary
    {
        get
        {
            var invariant = CultureInfo.InvariantCulture;
            if (Before is null && After is { } added) return string.Create(invariant, $"new, {added.Width}×{added.Height}");
            if (After is null && Before is { } removed) return string.Create(invariant, $"deleted, was {removed.Width}×{removed.Height}");
            if (Difference is not { } d)
                return string.Create(invariant, $"now {After!.Width}×{After.Height}, was {Before!.Width}×{Before.Height}");
            if (d.Pixels == 0) return string.Create(invariant, $"{After!.Width}×{After.Height}, no pixel differs by more than {Difference.Tolerance}");
            var share = 100.0 * d.Pixels / (After!.Width * After.Height);
            return string.Create(invariant,
                $"{After.Width}×{After.Height}, {d.Pixels:N0} pixel{(d.Pixels == 1 ? " differs" : "s differ")} ({share:0.##}%), by up to {d.Largest}, in ({d.Area.X}, {d.Area.Y}) {d.Area.Width}×{d.Area.Height}");
        }
    }
}

/// <summary>Where and how much two images of the same size differ, and an image of it.</summary>
/// <param name="Pixels">How many pixels differ in some channel by more than <see cref="Tolerance"/>.</param>
/// <param name="Largest">The largest difference in any channel.</param>
/// <param name="Area">The smallest rectangle holding every pixel that differs (empty when none does), in pixels.</param>
/// <param name="Image">The pixels that differ in red, over the new image faded to a quarter for orientation.</param>
internal sealed record Difference(int Pixels, int Largest, PixelRect Area, Bitmap Image)
{
    /// <summary>The difference a pixel may have and count as the same: what the snapshot tests allow by default.</summary>
    public const int Tolerance = 1;

    public static Difference Of(Bitmap before, Bitmap after)
    {
        var width = after.Width;
        var height = after.Height;
        var b = before.Pixels;
        var a = after.Pixels;
        var image = new byte[width * height * 4];
        int count = 0, largest = 0, left = width, top = height, right = -1, bottom = -1;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 4;
                var worst = 0;
                for (var c = 0; c < 4; c++) worst = Math.Max(worst, Math.Abs(a[i + c] - b[i + c]));
                largest = Math.Max(largest, worst);
                if (worst > Tolerance)
                {
                    count++;
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                    (image[i], image[i + 1], image[i + 2], image[i + 3]) = ((byte)255, (byte)0, (byte)0, (byte)255);
                    continue;
                }
                // The new image over white (it is premultiplied), faded three quarters of the way to white.
                for (var c = 0; c < 3; c++)
                {
                    var onWhite = a[i + c] + (255 - a[i + 3]);
                    image[i + c] = (byte)(255 - ((255 - onWhite) / 4));
                }
                image[i + 3] = 255;
            }
        }
        var area = right < 0 ? default : new PixelRect(left, top, right - left + 1, bottom - top + 1);
        return new Difference(count, largest, area, new Bitmap(width, height, image));
    }
}

/// <summary>A rectangle of whole pixels.</summary>
internal readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>Grown by <paramref name="margin"/> on each side, and cut to an image of <paramref name="width"/> by <paramref name="height"/>.</summary>
    public PixelRect Inflate(int margin, int width, int height)
    {
        var left = Math.Max(0, X - margin);
        var top = Math.Max(0, Y - margin);
        return new PixelRect(left, top, Math.Min(width, X + Width + margin) - left, Math.Min(height, Y + Height + margin) - top);
    }
}

/// <summary>Finds the snapshots to review in a repository: baselines changed against a revision, and mismatches tests left.</summary>
internal static class Snapshots
{
    /// <summary>
    /// The baselines (PNG files in a <c>Snapshots</c> folder) changed, added or deleted in the working tree against
    /// <paramref name="revision"/>, including new files git doesn't track yet; and every <c>name.actual.png</c> a failing
    /// test wrote under <c>tests/</c>, against the baseline it was compared with. Sorted by path; those whose path
    /// contains none of <paramref name="filters"/> (when any are given) left out.
    /// </summary>
    public static List<ReviewItem> Find(string repository, string revision, IReadOnlyList<string> filters)
    {
        var items = new List<ReviewItem>();
        var changed = Git(repository, "diff", "--name-status", "--no-renames", revision, "--", ":(glob)**/Snapshots/*.png");
        foreach (var line in changed.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var (status, path) = (line[0], line[(line.IndexOf('\t', StringComparison.Ordinal) + 1)..]);
            if (IsTestOutput(path) || !Wanted(path, filters)) continue;
            var before = status == 'A' ? null : Decode(GitBlob(repository, $"{revision}:{path}"));
            var after = status == 'D' ? null : Decode(File.ReadAllBytes(System.IO.Path.Combine(repository, path)));
            items.Add(new ReviewItem(path, before, after, IsMismatch: false));
        }
        var untracked = Git(repository, "ls-files", "--others", "--exclude-standard", "--", ":(glob)**/Snapshots/*.png");
        foreach (var path in untracked.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (IsTestOutput(path) || !Wanted(path, filters)) continue;
            items.Add(new ReviewItem(path, null, Decode(File.ReadAllBytes(System.IO.Path.Combine(repository, path))), IsMismatch: false));
        }
        var tests = System.IO.Path.Combine(repository, "tests");
        if (Directory.Exists(tests))
        {
            foreach (var actual in Directory.EnumerateFiles(tests, "*.actual.png", SearchOption.AllDirectories))
            {
                var path = System.IO.Path.GetRelativePath(repository, actual).Replace('\\', '/');
                if (!Wanted(path, filters)) continue;
                var baseline = BaselineOf(repository, actual);
                items.Add(new ReviewItem(path, baseline is null ? null : Decode(File.ReadAllBytes(baseline)), Decode(File.ReadAllBytes(actual)), IsMismatch: true));
            }
        }
        items.Sort((x, y) => string.CompareOrdinal(x.Path, y.Path));
        return items;
    }

    /// <summary>
    /// The baseline a mismatch was compared with: <c>name.png</c> beside it, else the shared reference baseline of that
    /// name (the Metal tests write their mismatches beside themselves but compare with the CPU renderer's baselines).
    /// </summary>
    private static string? BaselineOf(string repository, string actual)
    {
        var name = System.IO.Path.GetFileName(actual)[..^".actual.png".Length] + ".png";
        var beside = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(actual)!, name);
        if (File.Exists(beside)) return beside;
        var reference = System.IO.Path.Combine(repository, "tests", "Cis.Testing", "Snapshots", name);
        return File.Exists(reference) ? reference : null;
    }

    private static bool IsTestOutput(string path) =>
        path.EndsWith(".actual.png", StringComparison.Ordinal) || path.EndsWith(".diff.png", StringComparison.Ordinal);

    private static bool Wanted(string path, IReadOnlyList<string> filters) =>
        filters.Count == 0 || filters.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase));

    private static Bitmap Decode(byte[] png) => PngDecoder.Decode(png);

    /// <summary>The repository holding <paramref name="folder"/>.</summary>
    public static string RepositoryOf(string folder) => Git(folder, "rev-parse", "--show-toplevel").Trim();

    private static string Git(string repository, params string[] arguments)
    {
        using var git = Start(repository, arguments);
        var output = git.StandardOutput.ReadToEnd();
        var errors = git.StandardError.ReadToEnd();
        git.WaitForExit();
        if (git.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {errors.Trim()}");
        return output;
    }

    private static byte[] GitBlob(string repository, string blob)
    {
        using var git = Start(repository, "show", blob);
        using var bytes = new MemoryStream();
        git.StandardOutput.BaseStream.CopyTo(bytes);
        var errors = git.StandardError.ReadToEnd();
        git.WaitForExit();
        if (git.ExitCode != 0) throw new InvalidOperationException($"git show {blob}: {errors.Trim()}");
        return bytes.ToArray();
    }

    private static Process Start(string repository, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = repository,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new InvalidOperationException("git didn't start.");
    }
}
