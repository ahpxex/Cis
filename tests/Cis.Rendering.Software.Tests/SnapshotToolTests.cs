using Cis.Testing;

namespace Cis.Rendering.Software.Tests;

/// <summary>
/// The snapshot comparison itself: if it could pass silently, every snapshot test would be vacuous. Each test works in
/// its own temporary directory, standing in for a test source file's directory.
/// </summary>
public sealed class SnapshotToolTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("cis-snapshot-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string CallerFile => System.IO.Path.Combine(_directory, "FakeTests.cs");

    private string SnapshotFile(string name) => System.IO.Path.Combine(_directory, "Snapshots", name);

    private static byte[] Image(int width, int height, byte value)
    {
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = bgra[i + 1] = bgra[i + 2] = value;
            bgra[i + 3] = 255;
        }
        return bgra;
    }

    private void WriteBaseline(string name, int width, int height, byte[] bgra)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(SnapshotFile(name))!);
        File.WriteAllBytes(SnapshotFile(name + ".png"), Png.Encode(width, height, PixelFormats.PremultipliedBgraToStraightRgba(bgra)));
    }

    private static void SkipWhenUpdating() =>
        Assert.SkipWhen(Environment.GetEnvironmentVariable(Snapshot.UpdateVariable) == "1", "Snapshots are being updated: mismatches are accepted.");

    [Fact]
    public void A_missing_baseline_fails_and_writes_the_rendered_image()
    {
        SkipWhenUpdating();
        var ex = Assert.Throws<SnapshotMismatchException>(() => Snapshot.Match(Image(3, 2, 10), 3, 2, "missing", callerFile: CallerFile));
        Assert.Contains("No baseline", ex.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(SnapshotFile("missing.actual.png")));
        Assert.False(File.Exists(SnapshotFile("missing.png")));
    }

    [Fact]
    public void Differences_within_the_tolerance_pass_and_clear_earlier_failure_images()
    {
        WriteBaseline("close", 3, 2, Image(3, 2, 100));
        File.WriteAllBytes(SnapshotFile("close.actual.png"), []);
        File.WriteAllBytes(SnapshotFile("close.diff.png"), []);
        Snapshot.Match(Image(3, 2, 101), 3, 2, "close", tolerance: 1, callerFile: CallerFile);
        Assert.False(File.Exists(SnapshotFile("close.actual.png")));
        Assert.False(File.Exists(SnapshotFile("close.diff.png")));
    }

    [Fact]
    public void Differences_beyond_the_tolerance_fail_and_write_the_rendered_image_and_a_diff()
    {
        SkipWhenUpdating();
        var baseline = Image(3, 2, 100);
        WriteBaseline("far", 3, 2, baseline);
        var actual = (byte[])baseline.Clone();
        actual[4] = 103; // one channel of one pixel
        var ex = Assert.Throws<SnapshotMismatchException>(() => Snapshot.Match(actual, 3, 2, "far", tolerance: 2, callerFile: CallerFile));
        Assert.Contains("1 pixels differ", ex.Message, StringComparison.Ordinal);
        var (_, _, diff) = Png.Decode(File.ReadAllBytes(SnapshotFile("far.diff.png")));
        Assert.Equal((255, 0, 0), (diff[4], diff[5], diff[6]));
        Assert.NotEqual((255, 0, 0), (diff[0], diff[1], diff[2]));
        var (_, _, written) = Png.Decode(File.ReadAllBytes(SnapshotFile("far.actual.png")));
        Assert.Equal(actual, PixelFormats.StraightRgbaToPremultipliedBgra(written));
    }

    [Fact]
    public void A_size_mismatch_fails()
    {
        SkipWhenUpdating();
        WriteBaseline("size", 3, 2, Image(3, 2, 100));
        var ex = Assert.Throws<SnapshotMismatchException>(() => Snapshot.Match(Image(2, 3, 100), 2, 3, "size", callerFile: CallerFile));
        Assert.Contains("baseline is 3x2", ex.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(SnapshotFile("size.actual.png")));
    }
}
