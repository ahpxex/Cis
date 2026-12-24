using System.Runtime.CompilerServices;

namespace Cis.Graphics.Tests;

public sealed class ImageDecoderTests
{
    private static readonly string s_directory = SourceDirectory();

    [Fact]
    public void Each_format_is_told_by_how_its_data_starts_and_decoded_by_its_decoder()
    {
        var png = File.ReadAllBytes(System.IO.Path.Combine(s_directory, "PngSuite", "basn6a08.png"));
        var jpeg = File.ReadAllBytes(System.IO.Path.Combine(s_directory, "JpegSuite", "baseline-420.jpg"));
        Assert.Equal(ImageFormat.Png, ImageDecoder.Detect(png));
        Assert.Equal(ImageFormat.Jpeg, ImageDecoder.Detect(jpeg));
        Assert.True(PngDecoder.Decode(png).Pixels.SequenceEqual(ImageDecoder.Decode(png).Pixels));
        Assert.True(JpegDecoder.Decode(jpeg).Pixels.SequenceEqual(ImageDecoder.Decode(jpeg).Pixels));
        Assert.True(ImageDecoder.TryReadSize(png, out var w, out var h));
        Assert.Equal((32, 32), (w, h));
        Assert.True(ImageDecoder.TryReadSize(jpeg, out w, out h));
        Assert.Equal((61, 43), (w, h));
        // The limit reaches the decoder.
        Assert.Throws<InvalidDataException>(() => ImageDecoder.Decode(jpeg, maxPixels: 100));
        Assert.Throws<InvalidDataException>(() => ImageDecoder.Decode(png, maxPixels: 100));
    }

    [Theory]
    [InlineData("still.gif", ImageFormat.Gif)]
    [InlineData("keep.apng", ImageFormat.Png)]
    [InlineData("alpha.webp", ImageFormat.WebP)]
    [InlineData("bits-8.bmp", ImageFormat.Bmp)]
    [InlineData("mask.ico", ImageFormat.Ico)]
    public void The_other_formats_are_told_too(string name, ImageFormat format) =>
        Assert.Equal(format, ImageDecoder.Detect(File.ReadAllBytes(System.IO.Path.Combine(s_directory, "ImageSuite", name))));

    [Fact]
    public void An_icon_gives_the_picture_that_fits_a_size()
    {
        var png = PngEncoder.Encode(Bitmap.FromStraightRgba(16, 16, Enumerable.Repeat((byte)255, 16 * 16 * 4).ToArray()));
        var large = PngEncoder.Encode(Bitmap.FromStraightRgba(48, 48, new byte[48 * 48 * 4]));
        byte[] ico = [0, 0, 1, 0, 2, 0, .. Entry(16, png.Length, 38), .. Entry(48, large.Length, 38 + png.Length), .. png, .. large];
        Assert.Equal(48, IcoDecoder.Decode(ico).Width);
        Assert.Equal(16, IcoDecoder.DecodeToFit(ico, 12).Width);
        Assert.Equal(16, IcoDecoder.DecodeToFit(ico, 16).Width);
        Assert.Equal(48, IcoDecoder.DecodeToFit(ico, 17).Width);
        Assert.Equal(48, IcoDecoder.DecodeToFit(ico, 500).Width);

        static byte[] Entry(byte size, int length, int offset) =>
            [size, size, 0, 0, 1, 0, 32, 0, .. BitConverter.GetBytes(length), .. BitConverter.GetBytes(offset)];
    }

    [Fact]
    public void Other_formats_and_too_little_data_are_refused_as_invalid_data()
    {
        byte[][] others =
        [
            [],
            [0xFF],
            [0xFF, 0xD8],
            "GIF88a\x01\x00\x01\x00"u8.ToArray(),
            "RIFF\0\0\0\0WAVEfmt "u8.ToArray(),
            "%PDF-1.7 and more of it"u8.ToArray(),
            [0x89, (byte)'P', (byte)'N', (byte)'G'],
        ];
        foreach (var data in others)
        {
            Assert.Equal(ImageFormat.Unknown, ImageDecoder.Detect(data));
            Assert.Throws<InvalidDataException>(() => ImageDecoder.Decode(data));
            Assert.False(ImageDecoder.TryDecode(data, out var bitmap));
            Assert.Null(bitmap);
            Assert.False(ImageDecoder.TryReadSize(data, out _, out _));
        }
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
