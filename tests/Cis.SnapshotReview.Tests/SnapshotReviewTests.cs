using System.Diagnostics;
using Cis.Graphics;
using Path = System.IO.Path;

namespace Cis.SnapshotReview.Tests;

public sealed class SnapshotReviewTests : IDisposable
{
    private readonly string _repository = Directory.CreateTempSubdirectory("cis-snapshot-review-").FullName;

    public void Dispose()
    {
        // Git writes its objects read-only, which Windows won't delete until they are writable again.
        foreach (var file in Directory.EnumerateFiles(_repository, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
        Directory.Delete(_repository, recursive: true);
    }

    [Fact]
    public void A_difference_counts_the_pixels_beyond_the_tolerance_and_bounds_them()
    {
        var before = Solid(10, 8, 200);
        var after = Paint(before, (2, 3, 210), (5, 6, 90), (7, 1, 201));
        var difference = Difference.Of(before, after);
        Assert.Equal(2, difference.Pixels);
        Assert.Equal(110, difference.Largest);
        Assert.Equal(new PixelRect(2, 3, 4, 4), difference.Area);
        Assert.Equal((255, 0, 0, 255), Pixel(difference.Image, 5, 6));
        Assert.NotEqual((255, 0, 0, 255), Pixel(difference.Image, 7, 1));

        var none = Difference.Of(before, Solid(10, 8, 200));
        Assert.Equal(0, none.Pixels);
        Assert.True(none.Area.IsEmpty);
    }

    [Fact]
    public void Small_images_are_enlarged_pixel_for_pixel_and_large_ones_scaled_down_to_fit()
    {
        var icon = Paint(Solid(20, 10, 255), (0, 0, 0));
        var enlarged = Sheets.Fit(icon, 300, 300);
        Assert.Equal((80, 40), (enlarged.Width, enlarged.Height));
        Assert.Equal(Pixel(icon, 0, 0), Pixel(enlarged, 3, 3));
        Assert.Equal(Pixel(icon, 1, 0), Pixel(enlarged, 4, 0));

        Assert.Same(icon, Sheets.Fit(icon, 30, 30));
        var page = Sheets.Fit(Solid(1200, 900, 128), 600, 560);
        Assert.Equal((600, 450), (page.Width, page.Height));

        Assert.Equal(new PixelRect(0, 1, 7, 7), new PixelRect(2, 4, 3, 2).Inflate(3, 7, 8));
    }

    [Fact]
    public void Sheets_are_no_larger_than_an_image_reader_shows_whole()
    {
        var items = Enumerable.Range(0, 9)
            .Select(i => new ReviewItem($"tests/Snapshots/{i}.png", Solid(900, 700, 40), Paint(Solid(900, 700, 40), (450, 350, 255)), IsMismatch: false))
            .ToList();
        var sheets = Sheets.Lay(items);
        Assert.True(sheets.Count > 1);
        Assert.Equal(items.Count, sheets.Sum(s => s.Count));
        foreach (var sheet in sheets) Assert.True(32 + sheet.Sum(b => b.Height) + (28 * (sheet.Count - 1)) <= Sheets.MaxSide);

        // One pixel changed in a large image: the changed part enlarged under the row.
        Assert.Equal(2, sheets[0][0].Zoom.Count);
        Assert.Contains("16× larger", sheets[0][0].Zoom[0].Caption, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changed_added_deleted_and_mismatched_snapshots_are_found_and_drawn()
    {
        Git("init", "-q");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "user.name", "Test");
        Write("tests/A.Tests/Snapshots/changed.png", Solid(40, 30, 100));
        Write("tests/A.Tests/Snapshots/deleted.png", Solid(20, 20, 50));
        Write("tests/A.Tests/Snapshots/same.png", Solid(20, 20, 70));
        Write("tests/A.Tests/Snapshots/failing.png", Solid(30, 30, 10));
        Write("docs/picture.png", Solid(10, 10, 0));
        Git("add", "-A");
        Git("commit", "-q", "-m", "baselines");

        Write("tests/A.Tests/Snapshots/changed.png", Paint(Solid(40, 30, 100), (4, 5, 250)));
        File.Delete(Path.Combine(_repository, "tests/A.Tests/Snapshots/deleted.png"));
        Write("tests/A.Tests/Snapshots/added.png", Solid(12, 12, 30));
        Write("tests/A.Tests/Snapshots/failing.actual.png", Paint(Solid(30, 30, 10), (1, 1, 99)));
        Write("docs/picture.png", Solid(10, 10, 9));

        var items = Snapshots.Find(Snapshots.RepositoryOf(_repository), "HEAD", []);
        Assert.Equal(
            ["tests/A.Tests/Snapshots/added.png", "tests/A.Tests/Snapshots/changed.png", "tests/A.Tests/Snapshots/deleted.png", "tests/A.Tests/Snapshots/failing.actual.png"],
            items.Select(i => i.Path));
        Assert.Equal("new, 12×12", items[0].Summary);
        Assert.Equal("40×30, 1 pixel differs (0.08%), by up to 150, in (4, 5) 1×1", items[1].Summary);
        Assert.Equal("deleted, was 20×20", items[2].Summary);
        Assert.True(items[3].IsMismatch);
        Assert.Equal(1, items[3].Difference!.Pixels);

        Assert.Equal(["tests/A.Tests/Snapshots/changed.png"], Snapshots.Find(_repository, "HEAD", ["CHANGED"]).Select(i => i.Path));

        var sheets = Sheets.Lay(items);
        var png = await Sheets.DrawAsync(sheets.Single());
        var sheet = PngDecoder.Decode(png);
        Assert.InRange(sheet.Width, 640, Sheets.MaxSide);
        Assert.InRange(sheet.Height, 1, Sheets.MaxSide);
    }

    private static Bitmap Solid(int width, int height, byte gray) =>
        Bitmap.Create(width, height, gray, static (pixels, g) =>
        {
            for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (g, g, g, 255);
        });

    private static Bitmap Paint(Bitmap image, params (int X, int Y, byte Gray)[] points)
    {
        var pixels = image.Pixels.ToArray();
        foreach (var (x, y, gray) in points)
        {
            var i = ((y * image.Width) + x) * 4;
            (pixels[i], pixels[i + 1], pixels[i + 2]) = (gray, gray, gray);
        }
        return new Bitmap(image.Width, image.Height, pixels);
    }

    private static (int, int, int, int) Pixel(Bitmap image, int x, int y)
    {
        var i = ((y * image.Width) + x) * 4;
        var p = image.Pixels;
        return (p[i], p[i + 1], p[i + 2], p[i + 3]);
    }

    private void Write(string path, Bitmap image)
    {
        var full = Path.Combine(_repository, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, PngEncoder.Encode(image.Width, image.Height, image.Pixels));
    }

    private void Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _repository, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var git = Process.Start(start)!;
        git.StandardOutput.ReadToEnd();
        var errors = git.StandardError.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, $"git {string.Join(' ', arguments)}: {errors}");
    }
}
