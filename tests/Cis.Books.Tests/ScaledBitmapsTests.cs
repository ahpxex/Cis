using Cis.Books.Imaging;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;

namespace Cis.Books.Tests;

/// <summary>What the covers and the images in a book have in common: pictures at several sizes, stand-ins while one loads, and those that can't be shown.</summary>
public sealed class ScaledBitmapsTests
{
    private readonly HeadlessPlatform _platform = new();

    private static byte[] Solid(int width, int height, byte r, byte g, byte b)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (r, g, b, 255);
        return Png.Encode(width, height, rgba);
    }

    /// <summary>Pictures read from <paramref name="files"/> by name, counting each read.</summary>
    private ScaledBitmaps<string, string> Pictures(Dictionary<string, byte[]> files, List<string> reads, int maxWaiting = 48) =>
        new(name =>
        {
            reads.Add(name);
            return Task.Run(() => files.TryGetValue(name, out var data) ? data : null);
        }, _platform.Dispatcher, maxPixels: 1 << 20, concurrency: 1, maxWaiting: maxWaiting, budget: 1 << 20);

    private Picture Loaded(ScaledBitmaps<string, string> pictures, string name, int width, int height)
    {
        _platform.RunUntil(() => pictures.Get(name, name, width, height).Status != PictureStatus.Loading);
        return pictures.Get(name, name, width, height);
    }

    [Fact]
    public void While_one_size_loads_the_largest_kept_at_another_stands_in()
    {
        var reads = new List<string>();
        var pictures = Pictures(new() { ["a"] = Solid(200, 100, 9, 9, 9) }, reads);
        Assert.Null(pictures.Get("a", "a", 50, 50).Bitmap);
        Assert.Equal((50, 25), Size(Loaded(pictures, "a", 50, 50)));
        Assert.Equal((100, 50), Size(Loaded(pictures, "a", 100, 100)));

        // Larger again (a window made larger): the largest kept shows until it is read.
        var asked = pictures.Get("a", "a", 160, 160);
        Assert.Equal(PictureStatus.Loading, asked.Status);
        Assert.Equal((100, 50), Size(asked));
        Assert.Equal((160, 80), Size(Loaded(pictures, "a", 160, 160)));
        // Larger than the picture: kept at its own size.
        Assert.Equal((200, 100), Size(Loaded(pictures, "a", 400, 400)));
        Assert.Equal(4, reads.Count);

        static (int, int) Size(Picture picture) => (picture.Bitmap!.Width, picture.Bitmap.Height);
    }

    [Fact]
    public void An_svg_is_drawn_at_the_size_that_fits_larger_than_its_own_too()
    {
        var reads = new List<string>();
        var svg = "<svg xmlns='http://www.w3.org/2000/svg' width='20' height='10'><rect width='10' height='10' fill='red'/><rect x='10' width='10' height='10' fill='blue'/></svg>"u8.ToArray();
        var pictures = Pictures(new() { ["a"] = svg, ["b"] = "<svg"u8.ToArray() }, reads);
        var bitmap = Loaded(pictures, "a", 100, 100).Bitmap!;
        Assert.Equal((100, 50), (bitmap.Width, bitmap.Height));
        // Sharp at its middle, where a picture grown from 20 pixels would have a slope between the colors.
        Assert.Equal(Color.FromRgb(255, 0, 0), bitmap.GetPixel(49, 25));
        Assert.Equal(Color.FromRgb(0, 0, 255), bitmap.GetPixel(50, 25));
        Assert.Equal(PictureStatus.Missing, Loaded(pictures, "b", 100, 100).Status);
    }

    [Fact]
    public void A_picture_that_cant_be_shown_is_missing_at_every_size_and_not_read_again()
    {
        var reads = new List<string>();
        var pictures = Pictures(new() { ["broken"] = [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3], ["huge"] = Solid(2048, 1024, 1, 1, 1) }, reads);
        // Both sizes asked for before the first is known to be missing: both readers hear of it.
        var seen = new List<PictureStatus>();
        using var watch = new Effect(() => seen.Add(pictures.Get("broken", "broken", 20, 20).Status));
        Assert.Equal(Picture.Missing, Loaded(pictures, "broken", 10, 10));
        _platform.RunPending();
        Assert.Equal(PictureStatus.Missing, seen[^1]);
        Assert.Equal(Picture.Missing, pictures.Get("broken", "broken", 30, 30));
        // Read at most once for each size asked for while it was not yet known.
        Assert.InRange(reads.Count(r => r == "broken"), 1, 2);

        // Past the most pixels, and nothing at all, are missing too.
        Assert.Equal(Picture.Missing, Loaded(pictures, "huge", 10, 10));
        Assert.Equal(Picture.Missing, Loaded(pictures, "absent", 10, 10));

        // Forgotten, it is read again.
        pictures.Forget("broken");
        _ = pictures.Get("broken", "broken", 10, 10);
        _platform.RunUntil(() => pictures.Running == 0 && pictures.Waiting == 0);
        Assert.Equal(PictureStatus.Missing, pictures.Get("broken", "broken", 10, 10).Status);
    }

    [Fact]
    public void A_picture_whose_read_failed_is_missing_for_a_while_then_read_again()
    {
        var reads = 0;
        var fail = true;
        var data = Solid(40, 40, 3, 4, 5);
        var pictures = new ScaledBitmaps<string, string>(_ =>
        {
            reads++;
            return Task.Run<byte[]?>(() => fail ? throw new HttpRequestException("The connection was lost.") : data);
        }, _platform.Dispatcher, maxPixels: 1 << 20, concurrency: 1, maxWaiting: 8, budget: 1 << 20, retryAfter: TimeSpan.FromSeconds(30));
        var seen = new List<PictureStatus>();
        using var watch = new Effect(() => seen.Add(pictures.Get("cover", "cover", 20, 20).Status));
        _platform.RunUntil(() => seen[^1] != PictureStatus.Loading);
        _platform.RunPending();
        // Told it is missing, the reader asks again at once and isn't read again: no loop of reads.
        Assert.Equal(PictureStatus.Missing, seen[^1]);
        Assert.Equal(1, reads);
        Assert.Equal(PictureStatus.Missing, pictures.Get("cover", "cover", 30, 30).Status);
        Assert.Equal(1, reads);

        // A while later the connection is back: asked for again, it is read again.
        fail = false;
        _platform.AdvanceTime(TimeSpan.FromSeconds(31));
        Assert.Equal(PictureStatus.Ready, Loaded(pictures, "cover", 30, 30).Status);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void Sizes_asked_for_once_while_others_wait_are_dropped_and_forgotten()
    {
        var reads = new List<string>();
        var pictures = Pictures(new() { ["a"] = Solid(300, 300, 5, 5, 5) }, reads, maxWaiting: 2);
        // A live resize: a new size each frame, each asked for once.
        for (var size = 100; size < 140; size++) _ = pictures.Get("a", "a", size, size);
        _platform.RunUntil(() => pictures.Running == 0 && pictures.Waiting == 0);
        _platform.RunPending();
        // Only the last few were read; the rest were forgotten, not kept as entries that never load.
        Assert.InRange(reads.Count, 1, 4);
        Assert.InRange(pictures.Count, 1, 4);
        Assert.Equal(PictureStatus.Ready, pictures.Get("a", "a", 139, 139).Status);
    }
}
