using System.Runtime.CompilerServices;
using Cis.Generators.Jpeg;

namespace Cis.Graphics.Tests;

/// <summary>The JPEG encoder against libjpeg-turbo's cjpeg, whose files are in the decoder's suite, and against the decoder.</summary>
public sealed class JpegEncoderTests
{
    private static readonly string s_suite = System.IO.Path.Combine(SourceDirectory(), "JpegSuite");
    private static readonly int[] s_qualities = [1, 20, 50, 80, 95, 100];

    /// <summary>The seeds are the images' places among the generator's (<c>JpegSuite.cs</c>), which draws their pictures from them.</summary>
    [Theory]
    [InlineData("baseline-420", 61, 43, 2, 85, JpegSubsampling.Both)]
    [InlineData("baseline-420-17x17", 17, 17, 3, 85, JpegSubsampling.Both)]
    [InlineData("baseline-420-1x1", 1, 1, 4, 85, JpegSubsampling.Both)]
    [InlineData("baseline-420-3x5", 3, 5, 5, 85, JpegSubsampling.Both)]
    [InlineData("baseline-420-large", 160, 112, 6, 90, JpegSubsampling.Both)]
    [InlineData("baseline-420-q100", 61, 43, 7, 100, JpegSubsampling.Both)]
    [InlineData("baseline-422", 61, 43, 9, 85, JpegSubsampling.Horizontal)]
    [InlineData("baseline-422-4x3", 4, 3, 10, 85, JpegSubsampling.Horizontal)]
    [InlineData("baseline-444", 61, 43, 12, 85, JpegSubsampling.None)]
    public void Files_are_byte_for_byte_those_of_cjpeg(string name, int width, int height, int seed, int quality, JpegSubsampling subsampling)
    {
        var expected = File.ReadAllBytes(System.IO.Path.Combine(s_suite, name + ".jpg"));
        var actual = JpegEncoder.Encode(Picture(width, height, seed), quality, subsampling);
        var common = expected.AsSpan().CommonPrefixLength(actual);
        Assert.True(common == expected.Length && common == actual.Length, $"The files part at byte {common} of {actual.Length}, expected {expected.Length}.");
    }

    [Fact]
    public void Quality_trades_size_for_likeness_and_every_size_comes_back()
    {
        var picture = Picture(160, 112, 6);
        var sizes = s_qualities.Select(quality =>
        {
            var data = JpegEncoder.Encode(picture, quality, JpegSubsampling.None);
            return (data.Length, Error: Error(picture, JpegDecoder.Decode(data)));
        }).ToArray();
        Assert.Equal(sizes.OrderBy(s => s.Length), sizes);
        Assert.Equal(sizes.OrderByDescending(s => s.Error), sizes);
        Assert.True(sizes[^1].Error < 1, $"At quality 100 a channel is {sizes[^1].Error} off on average.");

        foreach (var subsampling in Enum.GetValues<JpegSubsampling>())
        {
            for (var size = 1; size <= 34; size++)
            {
                var decoded = JpegDecoder.Decode(JpegEncoder.Encode(Picture(size, 35 - size, size), 90, subsampling));
                Assert.Equal((size, 35 - size), (decoded.Width, decoded.Height));
            }
        }
    }

    [Fact]
    public void What_a_bitmap_lets_through_is_the_background()
    {
        // Red at half over white is pink, over black dark red.
        var red = new Bitmap(8, 8, Enumerable.Repeat<byte[]>([128, 0, 0, 128], 64).SelectMany(p => p).ToArray());
        Near(Color.FromRgba(255, 127, 127, 255), JpegDecoder.Decode(JpegEncoder.Encode(red, 95)));
        Near(Color.FromRgba(128, 0, 0, 255), JpegDecoder.Decode(JpegEncoder.Encode(red, 95, background: Colors.Black)));

        static void Near(Color expected, Bitmap actual)
        {
            var pixel = actual.GetPixel(4, 4);
            Assert.True(Math.Abs(expected.R - pixel.R) < 0.02 && Math.Abs(expected.G - pixel.G) < 0.02 && Math.Abs(expected.B - pixel.B) < 0.02, $"{pixel}, expected {expected}");
        }
    }

    [Fact]
    public void Qualities_out_of_range_and_sides_too_long_are_refused()
    {
        var picture = Picture(4, 4, 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => JpegEncoder.Encode(picture, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => JpegEncoder.Encode(picture, 101));
        Assert.Throws<ArgumentOutOfRangeException>(() => JpegEncoder.Encode(picture, 85, (JpegSubsampling)3));
        Assert.Throws<ArgumentException>(() => JpegEncoder.Encode(new Bitmap(JpegEncoder.MaxSize + 1, 1, new byte[(JpegEncoder.MaxSize + 1) * 4])));
    }

    private static Bitmap Picture(int width, int height, int seed)
    {
        var rgb = SuitePicture.Draw(width, height, seed);
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++) (rgba[i * 4], rgba[(i * 4) + 1], rgba[(i * 4) + 2], rgba[(i * 4) + 3]) = (rgb[i * 3], rgb[(i * 3) + 1], rgb[(i * 3) + 2], 255);
        return new Bitmap(width, height, rgba);
    }

    private static double Error(Bitmap a, Bitmap b)
    {
        double sum = 0;
        for (var i = 0; i < a.Pixels.Length; i++) sum += Math.Abs(a.Pixels[i] - b.Pixels[i]);
        return sum / (a.Width * a.Height * 3);
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
