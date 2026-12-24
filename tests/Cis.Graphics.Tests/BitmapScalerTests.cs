using System.IO.Compression;
using System.Runtime.CompilerServices;
using Cis.Testing;

namespace Cis.Graphics.Tests;

public sealed class BitmapScalerTests
{
    [Fact]
    public void Growing_interpolates_with_the_cubic_Pillow_has()
    {
        using var file = new GZipStream(File.OpenRead(System.IO.Path.Combine(SourceDirectory(), "ImageSuite", "resized", "23x17-to-61x58.gz")), CompressionMode.Decompress);
        var source = new byte[23 * 17 * 4];
        var expected = new byte[61 * 58 * 4];
        file.ReadExactly(source);
        file.ReadExactly(expected);
        var actual = BitmapScaler.Resize(new Bitmap(23, 17, source), 61, 58).Pixels;
        for (var i = 0; i < expected.Length; i++)
        {
            // Pillow rounds after each direction, and doesn't keep colors within alpha.
            var most = i % 4 == 3 ? 255 : actual[i | 3];
            Assert.True(Math.Abs(actual[i] - Math.Min(expected[i], most)) <= 1, $"Channel {i % 4} of pixel {i / 4 % 61}, {i / 4 / 61} is {actual[i]}, expected {expected[i]}.");
        }
    }

    [Fact]
    public void Resizing_grows_one_side_while_it_shrinks_the_other_and_keeps_flat_colors()
    {
        var random = new Random(11);
        for (var trial = 0; trial < 60; trial++)
        {
            int w = 1 + random.Next(20), h = 1 + random.Next(20), width = 1 + random.Next(50), height = 1 + random.Next(50);
            var flat = new byte[w * h * 4];
            for (var i = 0; i < flat.Length; i += 4) (flat[i], flat[i + 1], flat[i + 2], flat[i + 3]) = (40, 90, 160, 200);
            var resized = BitmapScaler.Resize(new Bitmap(w, h, flat), width, height);
            Assert.Equal((width, height), (resized.Width, resized.Height));
            for (var i = 0; i < resized.Pixels.Length; i += 4) Assert.Equal([40, 90, 160, 200], resized.Pixels.Slice(i, 4).ToArray());
        }
        var source = RandomPremultiplied(random, 9, 12);
        Assert.True(BitmapScaler.Resize(source, 5, 12).Pixels.SequenceEqual(BitmapScaler.Downscale(source, 5, 12).Pixels));
        Assert.Same(source, BitmapScaler.Resize(source, 9, 12));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitmapScaler.Resize(source, 0, 12));
    }

    [Fact]
    public void A_crop_is_the_pixels_of_its_part()
    {
        var source = RandomPremultiplied(new Random(5), 9, 7);
        var part = source.Crop(2, 3, 5, 4);
        Assert.Equal((5, 4), (part.Width, part.Height));
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 5; x++) Assert.Equal(source.GetPixel(2 + x, 3 + y), part.GetPixel(x, y));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Crop(5, 0, 5, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Crop(-1, 0, 5, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Crop(0, 6, 1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Crop(0, 0, 0, 1));
    }

    [Fact]
    public void Halving_takes_the_mean_of_each_two_by_two_square_rounded_to_the_nearest_byte()
    {
        // Premultiplied pixels: each channel no more than its alpha.
        byte[] pixels =
        [
            10, 20, 30, 255, 11, 20, 30, 255, 0, 0, 0, 0, 0, 0, 0, 0,
            10, 21, 30, 255, 10, 20, 31, 255, 200, 100, 0, 200, 0, 0, 0, 0,
        ];
        var half = BitmapScaler.Downscale(new Bitmap(4, 2, pixels), 2, 1);
        // (10 + 11 + 10 + 10) / 4 = 10.25, (20 + 20 + 21 + 20) / 4 = 20.25, (30 + 30 + 30 + 31) / 4 = 30.25;
        // the other square: 200 / 4 = 50, 100 / 4 = 25, 200 / 4 = 50.
        Assert.Equal([10, 20, 30, 255, 50, 25, 0, 50], half.Pixels.ToArray());

        // A mean ending in a half rounds up.
        var two = BitmapScaler.Downscale(new Bitmap(2, 1, [1, 2, 3, 4, 2, 3, 4, 5]), 1, 1);
        Assert.Equal([2, 3, 4, 5], two.Pixels.ToArray());
    }

    [Fact]
    public void Any_shrink_gives_the_mean_of_the_area_each_pixel_covers()
    {
        var random = new Random(7);
        for (var trial = 0; trial < 300; trial++)
        {
            var sourceWidth = 1 + random.Next(40);
            var sourceHeight = 1 + random.Next(40);
            var width = 1 + random.Next(sourceWidth);
            var height = 1 + random.Next(sourceHeight);
            var source = RandomPremultiplied(random, sourceWidth, sourceHeight);
            var actual = BitmapScaler.Downscale(source, width, height);
            Assert.Equal((width, height), (actual.Width, actual.Height));
            var expected = AreaMeans(source, width, height);
            Assert.True(expected.AsSpan().SequenceEqual(actual.Pixels), $"{sourceWidth} × {sourceHeight} to {width} × {height}");
        }
    }

    [Fact]
    public void A_flat_color_stays_that_color_and_a_transparent_neighbor_dims_nothing_but_alpha()
    {
        var random = new Random(3);
        for (var trial = 0; trial < 50; trial++)
        {
            var (w, h) = (1 + random.Next(50), 1 + random.Next(50));
            var flat = new byte[w * h * 4];
            for (var i = 0; i < flat.Length; i += 4) (flat[i], flat[i + 1], flat[i + 2], flat[i + 3]) = (40, 90, 160, 200);
            var shrunk = BitmapScaler.Downscale(new Bitmap(w, h, flat), 1 + random.Next(w), 1 + random.Next(h));
            for (var i = 0; i < shrunk.Pixels.Length; i += 4)
                Assert.Equal([40, 90, 160, 200], shrunk.Pixels.Slice(i, 4).ToArray());
        }

        // Opaque red beside transparent: half-transparent red, not a darker red.
        var mixed = BitmapScaler.Downscale(new Bitmap(2, 1, [255, 0, 0, 255, 0, 0, 0, 0]), 1, 1);
        Assert.Equal([128, 0, 0, 128], mixed.Pixels.ToArray());
    }

    [Fact]
    public void The_same_size_is_a_copy_and_a_larger_or_empty_one_is_refused()
    {
        var source = RandomPremultiplied(new Random(1), 9, 5);
        var copy = BitmapScaler.Downscale(source, 9, 5);
        Assert.NotSame(source, copy);
        Assert.True(source.Pixels.SequenceEqual(copy.Pixels));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitmapScaler.Downscale(source, 10, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitmapScaler.Downscale(source, 9, 6));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitmapScaler.Downscale(source, 0, 5));
    }

    [Fact]
    public void Pixels_in_rows_of_any_stride_shrink_as_a_bitmap_does_into_rows_of_any_stride_and_leave_the_rest()
    {
        var random = new Random(11);
        for (var trial = 0; trial < 100; trial++)
        {
            var sourceWidth = 1 + random.Next(40);
            var sourceHeight = 1 + random.Next(40);
            var width = 1 + random.Next(sourceWidth);
            var height = 1 + random.Next(sourceHeight);
            var bitmap = RandomPremultiplied(random, sourceWidth, sourceHeight);
            var expected = BitmapScaler.Downscale(bitmap, width, height);

            // A texture's rows, padded past their pixels, with no padding after the last one.
            var sourceStride = (sourceWidth * 4) + random.Next(17);
            var source = new byte[((sourceHeight - 1) * sourceStride) + (sourceWidth * 4)];
            for (var y = 0; y < sourceHeight; y++) bitmap.Pixels.Slice(y * sourceWidth * 4, sourceWidth * 4).CopyTo(source.AsSpan(y * sourceStride));
            // Into part of a larger image: what lies between its rows stays as it was.
            var outputStride = (width * 4) + random.Next(17);
            var output = new byte[((height - 1) * outputStride) + (width * 4)];
            output.AsSpan().Fill(0xA5);
            BitmapScaler.Downscale(source, sourceWidth, sourceHeight, sourceStride, output, width, height, outputStride);
            for (var y = 0; y < height; y++)
            {
                Assert.True(expected.Pixels.Slice(y * width * 4, width * 4).SequenceEqual(output.AsSpan(y * outputStride, width * 4)), $"{sourceWidth} × {sourceHeight} to {width} × {height}, row {y}");
                if (y < height - 1) Assert.All(output.AsSpan((y * outputStride) + (width * 4), outputStride - (width * 4)).ToArray(), each => Assert.Equal(0xA5, each));
            }
        }
    }

    [Fact]
    public void Shrinking_pixels_again_and_again_allocates_nothing()
    {
        var source = new byte[(300 * 1300) + (320 * 4)];
        var output = new byte[(77 * 500) + (100 * 4)];
        void Shrink() => BitmapScaler.Downscale(source, 320, 301, 1300, output, 100, 78, 500);
        Shrink();
        Assert.Equal(0, Allocations.Measure(Shrink));
    }

    [Fact]
    public void Pixels_too_few_for_their_rows_or_a_larger_size_are_refused()
    {
        var source = new byte[(3 * 40) + 32];
        var output = new byte[(1 * 20) + 16];
        Assert.Throws<ArgumentOutOfRangeException>(() => BitmapScaler.Downscale(source, 8, 4, 40, output, 9, 2, 40));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitmapScaler.Downscale(source, 8, 4, 31, output, 4, 2, 20));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitmapScaler.Downscale(source, 8, 4, 40, output, 4, 2, 15));
        Assert.Throws<ArgumentException>(() => BitmapScaler.Downscale(source.AsSpan(1), 8, 4, 40, output, 4, 2, 20));
        Assert.Throws<ArgumentException>(() => BitmapScaler.Downscale(source, 8, 4, 40, output.AsSpan(1), 4, 2, 20));
        BitmapScaler.Downscale(source, 8, 4, 40, output, 4, 2, 20);
    }

    [Fact]
    public void Fitting_keeps_the_proportions_to_a_pixel_and_never_enlarges()
    {
        Assert.Equal((100, 150), BitmapScaler.Fit(1000, 1500, 100, 200));
        Assert.Equal((133, 200), BitmapScaler.Fit(1000, 1500, 300, 200));
        Assert.Equal((300, 200), BitmapScaler.Fit(300, 200, 1000, 1000));
        Assert.Equal((100, 1), BitmapScaler.Fit(10000, 3, 100, 100));
        Assert.Equal((1, 100), BitmapScaler.Fit(1, 10000, 100, 100));
        var random = new Random(5);
        for (var trial = 0; trial < 1000; trial++)
        {
            var (w, h, mw, mh) = (1 + random.Next(5000), 1 + random.Next(5000), 1 + random.Next(800), 1 + random.Next(800));
            var (fw, fh) = BitmapScaler.Fit(w, h, mw, mh);
            Assert.InRange(fw, 1, Math.Min(w, mw));
            Assert.InRange(fh, 1, Math.Min(h, mh));
            Assert.True(fw == Math.Min(w, mw) || fh == Math.Min(h, mh), $"{w} × {h} in {mw} × {mh} gave {fw} × {fh}, touching neither side");
            // Each side is within half a pixel of the exact proportion (or clamped to one).
            var scale = Math.Min(1, Math.Min((double)mw / w, (double)mh / h));
            Assert.True(Math.Abs(fw - Math.Max(1, w * scale)) <= 0.5 + 1e-9 && Math.Abs(fh - Math.Max(1, h * scale)) <= 0.5 + 1e-9,
                $"{w} × {h} in {mw} × {mh} gave {fw} × {fh}");
        }
    }

    private static Bitmap RandomPremultiplied(Random random, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var alpha = random.Next(4) == 0 ? 0 : random.Next(2) == 0 ? 255 : random.Next(256);
            pixels[i] = (byte)random.Next(alpha + 1);
            pixels[i + 1] = (byte)random.Next(alpha + 1);
            pixels[i + 2] = (byte)random.Next(alpha + 1);
            pixels[i + 3] = (byte)alpha;
        }
        return new Bitmap(width, height, pixels);
    }

    /// <summary>The reference: each result pixel's area in the source, in exact fractions, its overlap with every source pixel as the weight.</summary>
    private static byte[] AreaMeans(Bitmap source, int width, int height)
    {
        var result = new byte[width * height * 4];
        var pixels = source.Pixels;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // In units of 1 / (source size × result size), as fractions with whole numerators.
                long left = (long)x * source.Width, right = left + source.Width;
                long top = (long)y * source.Height, bottom = top + source.Height;
                for (var c = 0; c < 4; c++)
                {
                    long sum = 0;
                    for (var sy = 0; sy < source.Height; sy++)
                    {
                        var overlapY = Math.Min(bottom, (long)(sy + 1) * height) - Math.Max(top, (long)sy * height);
                        if (overlapY <= 0) continue;
                        for (var sx = 0; sx < source.Width; sx++)
                        {
                            var overlapX = Math.Min(right, (long)(sx + 1) * width) - Math.Max(left, (long)sx * width);
                            if (overlapX <= 0) continue;
                            sum += overlapX * overlapY * pixels[(sy * source.Stride) + (sx * 4) + c];
                        }
                    }
                    var area = (long)source.Width * source.Height;
                    // Round half up: floor(sum / area + 1/2).
                    result[(((y * width) + x) * 4) + c] = (byte)(((2 * sum) + area) / (2 * area));
                }
            }
        }
        return result;
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
