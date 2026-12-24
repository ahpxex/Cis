using System.Buffers.Binary;
using Cis.Books.Epub;

namespace Cis.Books.Tests;

/// <summary>Reads images' sizes from their headers, as encoders write them, and never throws on what isn't one.</summary>
public sealed class ImageHeadersTests
{
    public static TheoryData<string, byte[], int, int> Headers { get; } = new()
    {
        { "PNG", Png(120, 80), 120, 80 },
        { "GIF87a", Gif("GIF87a", 300, 2), 300, 2 },
        { "GIF89a", Gif("GIF89a", 1, 640), 1, 640 },
        // Metadata segments before the frame, and fill bytes before a marker.
        { "JPEG baseline", Jpeg(0xC0, 1024, 768, segments: [Segment(0xE0, 14), Segment(0xE1, 3000), [0xFF, 0xFF], Segment(0xDB, 65)]), 1024, 768 },
        { "JPEG progressive", Jpeg(0xC2, 33, 44, segments: [Segment(0xC4, 20)]), 33, 44 },
        // A photo held on its side: the size is that of the picture upright.
        { "JPEG with an orientation", Jpeg(0xC0, 1024, 768, segments: [[0xFF, 0xE1, 0, 34, .. "Exif\0\0MM\0*\0\0\0\u0008\0\u0001\u0001\u0012\0\u0003\0\0\0\u0001\0\u0006\0\0\0\0\0\0"u8]]), 768, 1024 },
        { "WebP extended", WebP("VP8X", [0x10, 0, 0, 0, .. U24(1999), .. U24(2999)]), 2000, 3000 },
        { "WebP lossy", WebP("VP8 ", [0x10, 0x02, 0x00, 0x9D, 0x01, 0x2A, .. U16(400 | (1 << 14)), .. U16(250)]), 400, 250 },
        { "WebP lossless", WebP("VP8L", [0x2F, .. U32(511 | (99 << 14))]), 512, 100 },
    };

    [Theory]
    [MemberData(nameof(Headers))]
    public void Sizes_are_read_from_headers(string format, byte[] data, int width, int height)
    {
        Assert.Equal((width, height), ImageHeaders.TryReadSize(data));
        // Cut anywhere, a header gives its size or none.
        for (var length = 0; length < data.Length; length++)
        {
            var size = ImageHeaders.TryReadSize(data.AsSpan(0, length));
            Assert.True(size is null || size == (width, height), $"{format} cut to {length} bytes read as {size}.");
        }
    }

    [Fact]
    public void An_svg_has_the_size_it_says_and_the_start_of_one_is_enough()
    {
        Assert.Equal((120, 80), ImageHeaders.TryReadSize("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 120 80\"><path d=\"M0 0"u8));
        // One that says none has the size a web page gives it.
        Assert.Equal((300, 150), ImageHeaders.TryReadSize("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8));
    }

    [Fact]
    public void Headers_that_give_no_size_or_one_past_the_limit_give_none()
    {
        Assert.Null(ImageHeaders.TryReadSize([]));
        Assert.Null(ImageHeaders.TryReadSize("<html><body/></html>"u8));
        Assert.Null(ImageHeaders.TryReadSize(Png(0, 10)));
        Assert.Null(ImageHeaders.TryReadSize(Png(ImageHeaders.MaxSide + 1, 10)));
        Assert.Null(ImageHeaders.TryReadSize(Png(uint.MaxValue, 10)));
        Assert.Equal((ImageHeaders.MaxSide, 1), ImageHeaders.TryReadSize(Png(ImageHeaders.MaxSide, 1)));
        // A JPEG whose scan starts before any frame, or with a segment that can't be one.
        Assert.Null(ImageHeaders.TryReadSize(Jpeg(0xC0, 10, 10, segments: [Segment(0xDA, 10)])));
        Assert.Null(ImageHeaders.TryReadSize(Jpeg(0xC0, 10, 10, segments: [[0xFF, 0xE0, 0, 1]])));
        // A huffman table's marker is in the start-of-frame range but isn't one.
        Assert.Null(ImageHeaders.TryReadSize(Jpeg(0xC4, 10, 10)));
        Assert.Null(ImageHeaders.TryReadSize(WebP("VP8 ", [0x10, 0x02, 0x00, 0x00, 0x00, 0x00, 1, 0, 1, 0])));
        Assert.Null(ImageHeaders.TryReadSize(WebP("VP8L", [0x00, 0, 0, 0, 0])));
    }

    [Fact]
    public void Arbitrary_bytes_never_throw()
    {
        var random = new Random(0x1A6E);
        byte[][] seeds = [.. Headers.Select(row => row.Data.Item2)];
        for (var i = 0; i < 20_000; i++)
        {
            // Headers with bytes changed, mostly, so the parsers get past their signatures.
            var data = i % 4 == 0 ? new byte[random.Next(64)] : (byte[])seeds[random.Next(seeds.Length)].Clone();
            if (i % 4 == 0) random.NextBytes(data);
            for (var c = random.Next(1, 6); c > 0 && data.Length > 0; c--) data[random.Next(data.Length)] = (byte)random.Next(256);
            if (ImageHeaders.TryReadSize(data) is var (width, height))
            {
                Assert.InRange(width, 1, ImageHeaders.MaxSide);
                Assert.InRange(height, 1, ImageHeaders.MaxSide);
            }
        }
    }

    private static byte[] Png(uint width, uint height) =>
        [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', .. U32BigEndian(width), .. U32BigEndian(height), 8, 6, 0, 0, 0];

    private static byte[] Gif(string version, int width, int height) => [.. System.Text.Encoding.ASCII.GetBytes(version), .. U16(width), .. U16(height), 0xF7, 0, 0];

    /// <summary>A JPEG: its start, the segments given, then a frame of the size given and the start of its scan.</summary>
    private static byte[] Jpeg(byte frame, int width, int height, byte[][]? segments = null)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };
        foreach (var segment in segments ?? []) bytes.AddRange(segment);
        bytes.AddRange([0xFF, frame, 0, 17, 8, .. U16BigEndian(height), .. U16BigEndian(width), 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1]);
        bytes.AddRange(Segment(0xDA, 12));
        return [.. bytes];
    }

    /// <summary>A segment with <paramref name="marker"/> and <paramref name="length"/> bytes after its marker (its length counted).</summary>
    private static byte[] Segment(byte marker, int length) => [0xFF, marker, .. U16BigEndian(length), .. new byte[length - 2]];

    private static byte[] WebP(string chunk, byte[] data)
    {
        byte[] body = [.. "WEBP"u8, .. System.Text.Encoding.ASCII.GetBytes(chunk), .. U32((uint)data.Length), .. data, .. new byte[16]];
        return [.. "RIFF"u8, .. U32((uint)body.Length), .. body];
    }

    private static byte[] U16(int value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)value);
        return bytes;
    }

    private static byte[] U16BigEndian(int value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)value);
        return bytes;
    }

    private static byte[] U24(int value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16)];

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] U32BigEndian(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }
}
