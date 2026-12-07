using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;

namespace Cis.Graphics.Tests;

/// <summary>
/// <see cref="PngDecoder"/> against PngSuite (every color type, bit depth and interlace method, decoded by Pillow in
/// <c>PngSuite/make_expected.py</c>), its corrupted files, and the malformations and limits it does not cover.
/// </summary>
public sealed class PngDecoderTests
{
    private static readonly string s_suite = System.IO.Path.Combine(SourceDirectory(), "PngSuite");

    public static TheoryData<string> ValidImages { get; } =
        new(Directory.GetFiles(s_suite, "*.png").Select(System.IO.Path.GetFileName).Where(n => !n!.StartsWith('x')).Order()!);

    public static TheoryData<string> CorruptImages { get; } =
        new(Directory.GetFiles(s_suite, "x*.png").Select(System.IO.Path.GetFileName).Order()!);

    [Theory]
    [MemberData(nameof(ValidImages))]
    public void PngSuite_images_decode_to_their_pixels(string name)
    {
        var bitmap = PngDecoder.Decode(File.ReadAllBytes(System.IO.Path.Combine(s_suite, name)));
        var (width, height, straight) = Expected(name);
        Assert.Equal((width, height), (bitmap.Width, bitmap.Height));
        var expected = Bitmap.FromStraightRgba(width, height, straight).Pixels;
        var actual = bitmap.Pixels;
        for (var i = 0; i < actual.Length; i++)
        {
            // Pillow truncates 16-bit color samples where the decoder rounds them.
            if (Math.Abs(actual[i] - expected[i]) > 1) Assert.Fail($"{name}: byte {i} (pixel {i / 4 % width}, {i / 4 / width}) is {actual[i]}, expected {expected[i]}");
        }
        Assert.True(PngDecoder.TryReadSize(File.ReadAllBytes(System.IO.Path.Combine(s_suite, name)), out var w, out var h));
        Assert.Equal((width, height), (w, h));
    }

    [Theory]
    [MemberData(nameof(CorruptImages))]
    public void Corrupted_PngSuite_images_are_rejected(string name)
    {
        var data = File.ReadAllBytes(System.IO.Path.Combine(s_suite, name));
        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(data));
        Assert.False(PngDecoder.TryDecode(data, out var bitmap));
        Assert.Null(bitmap);
    }

    [Fact]
    public void Images_larger_than_the_limit_are_rejected_before_anything_is_allocated()
    {
        // A header claiming 60000 x 60000 pixels, with a few bytes of image data.
        var png = Build(60000, 60000, 8, 6, 0, Chunk("IDAT", Deflate(new byte[16])));
        var error = Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(png));
        Assert.Contains("more than the", error.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(Build(4, 4, 8, 6, 0, Chunk("IDAT", Deflate(new byte[4 * 17]))), maxPixels: 15));
        Assert.True(PngDecoder.TryReadSize(png, out var w, out var h));
        Assert.Equal((60000, 60000), (w, h));
    }

    [Fact]
    public void Image_data_that_inflates_past_the_image_is_not_read_past_it()
    {
        // 2 x 2 RGBA needs 2 rows of 1 + 8 bytes; a megabyte of zeros follows them.
        var bitmap = PngDecoder.Decode(Build(2, 2, 8, 6, 0, Chunk("IDAT", Deflate(new byte[1 << 20]))));
        Assert.Equal(16, bitmap.Pixels.Length);
    }

    public static TheoryData<string, byte[]> Malformed { get; } = new()
    {
        { "no IEND", Build(1, 1, 8, 0, 0, Chunk("IDAT", Deflate([0, 7])))[..^12] },
        { "image data ends early", Build(2, 2, 8, 0, 0, Chunk("IDAT", Deflate([0, 7, 7]))) },
        { "an unknown filter type", Build(1, 1, 8, 0, 0, Chunk("IDAT", Deflate([5, 7]))) },
        { "an unknown critical chunk", Build(1, 1, 8, 0, 0, Chunk("ABCD", []), Chunk("IDAT", Deflate([0, 7]))) },
        { "IDAT chunks split by another chunk", Build(1, 2, 8, 0, 0, Chunk("IDAT", Deflate([0, 7, 0, 7])[..4]), Chunk("tEXt", [65, 0, 66]), Chunk("IDAT", Deflate([0, 7, 0, 7])[4..])) },
        { "a palette image with no palette", Build(1, 1, 8, 3, 0, Chunk("IDAT", Deflate([0, 0]))) },
        { "a pixel past the palette", Build(1, 1, 8, 3, 0, Chunk("PLTE", [1, 2, 3]), Chunk("IDAT", Deflate([0, 1]))) },
        { "a palette larger than the bit depth allows", Build(1, 1, 1, 3, 0, Chunk("PLTE", new byte[9]), Chunk("IDAT", Deflate([0, 0]))) },
        { "more transparency entries than palette entries", Build(1, 1, 8, 3, 0, Chunk("PLTE", [1, 2, 3]), Chunk("tRNS", [1, 2]), Chunk("IDAT", Deflate([0, 0]))) },
        { "a gray image with a palette", Build(1, 1, 8, 0, 0, Chunk("PLTE", [1, 2, 3]), Chunk("IDAT", Deflate([0, 0]))) },
        { "a second IHDR", Build(1, 1, 8, 0, 0, Chunk("IHDR", Header(1, 1, 8, 0, 0)), Chunk("IDAT", Deflate([0, 0]))) },
        { "an unknown interlace method", Build(1, 1, 8, 0, 2, Chunk("IDAT", Deflate([0, 0]))) },
        { "a zero width", Build(0, 1, 8, 0, 0, Chunk("IDAT", Deflate([0]))) },
        { "image data that is not zlib", Build(1, 1, 8, 0, 0, Chunk("IDAT", [1, 2, 3, 4, 5])) },
        { "no image data", Build(1, 1, 8, 0, 0) },
        { "a chunk running past the end", Build(1, 1, 8, 0, 0, Chunk("IDAT", Deflate([0, 0])))[..^20] },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void Malformed_images_are_rejected(string what, byte[] png)
    {
        Assert.False(PngDecoder.TryDecode(png, out _), what);
    }

    [Fact]
    public void Ancillary_chunks_are_skipped_even_with_a_bad_CRC()
    {
        var text = Chunk("tEXt", [65, 0, 66]);
        text[^1] ^= 0xFF;
        var bitmap = PngDecoder.Decode(Build(1, 1, 8, 0, 0, text, Chunk("IDAT", Deflate([0, 200]))));
        Assert.Equal([200, 200, 200, 255], bitmap.Pixels.ToArray());
    }

    [Fact]
    public void Colors_come_out_premultiplied()
    {
        // One RGBA pixel, half transparent.
        var bitmap = PngDecoder.Decode(Build(1, 1, 8, 6, 0, Chunk("IDAT", Deflate([0, 200, 100, 50, 128]))));
        Assert.Equal([100, 50, 25, 128], bitmap.Pixels.ToArray());
    }

    [Fact]
    public void Random_bytes_and_mutated_images_fail_only_with_InvalidDataException()
    {
        var random = new Random(1234);
        var sources = Directory.GetFiles(s_suite, "*.png").Select(File.ReadAllBytes).ToArray();
        for (var i = 0; i < 4000; i++)
        {
            var data = (byte[])sources[random.Next(sources.Length)].Clone();
            var flips = 1 + random.Next(6);
            for (var f = 0; f < flips; f++)
            {
                switch (random.Next(3))
                {
                    case 0:
                        data[random.Next(data.Length)] ^= (byte)(1 << random.Next(8));
                        break;
                    case 1:
                        data[random.Next(data.Length)] = (byte)random.Next(256);
                        break;
                    default:
                        data = data[..random.Next(data.Length)];
                        break;
                }
                if (data.Length == 0) break;
            }
            // Mutations mostly break a CRC; fix them so the damage reaches the chunk contents.
            if (random.Next(2) == 0) FixCrcs(data);
            try
            {
                _ = PngDecoder.TryDecode(data, out _, maxPixels: 1 << 20);
            }
            catch (Exception e)
            {
                Assert.Fail($"Mutant {i} threw {e}");
            }
        }
    }

    /// <summary>The pixels Pillow decodes the image to: width, height, straight-alpha RGBA.</summary>
    private static (int Width, int Height, byte[] Rgba) Expected(string name)
    {
        using var file = new GZipStream(File.OpenRead(System.IO.Path.Combine(s_suite, "expected", name[..^4] + ".rgba.gz")), CompressionMode.Decompress);
        using var data = new MemoryStream();
        file.CopyTo(data);
        var bytes = data.ToArray();
        return ((int)BinaryPrimitives.ReadUInt32BigEndian(bytes), (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4)), bytes[8..]);
    }

    private static void FixCrcs(byte[] png)
    {
        var position = 8;
        while (position + 12 <= png.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(position));
            if (length > png.Length - position - 12) return;
            BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(position + 8 + (int)length), Crc(png.AsSpan(position + 4, (int)length + 4)));
            position += 12 + (int)length;
        }
    }

    private static byte[] Header(uint width, uint height, byte depth, byte colorType, byte interlace)
    {
        var data = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(data, width);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), height);
        (data[8], data[9], data[12]) = (depth, colorType, interlace);
        return data;
    }

    private static byte[] Build(uint width, uint height, byte depth, byte colorType, byte interlace, params byte[][] chunks)
    {
        var output = new List<byte>([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        output.AddRange(Chunk("IHDR", Header(width, height, depth, colorType, interlace)));
        foreach (var chunk in chunks) output.AddRange(chunk);
        output.AddRange(Chunk("IEND", []));
        return [.. output];
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        var chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)data.Length);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(chunk, 4);
        data.CopyTo(chunk, 8);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), Crc(chunk.AsSpan(4, 4 + data.Length)));
        return chunk;
    }

    private static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal)) zlib.Write(data);
        return output.ToArray();
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return crc ^ 0xFFFFFFFFu;
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
