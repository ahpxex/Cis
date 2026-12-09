using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;

namespace Cis.Graphics.Tests;

/// <summary>
/// <see cref="JpegDecoder"/> against images libjpeg-turbo and Pillow wrote (every sampling, sequential and progressive
/// scans, restart intervals, 16-bit tables, gray, RGB, CMYK), decoded by Pillow in <c>JpegSuite/make_suite.py</c>; the
/// modes it rejects; and malformed, truncated and mutated data.
/// </summary>
public sealed class JpegDecoderTests
{
    private static readonly string s_suite = System.IO.Path.Combine(SourceDirectory(), "JpegSuite");

    public static TheoryData<string> SupportedImages { get; } =
        new(Directory.GetFiles(s_suite, "*.jpg").Select(System.IO.Path.GetFileName).Where(n => !n!.StartsWith("u-", StringComparison.Ordinal)).Order()!);

    public static TheoryData<string> UnsupportedImages { get; } =
        new(Directory.GetFiles(s_suite, "u-*.jpg").Select(System.IO.Path.GetFileName).Order()!);

    [Theory]
    [MemberData(nameof(SupportedImages))]
    public void Images_decode_to_the_pixels_libjpeg_gives(string name)
    {
        var data = File.ReadAllBytes(System.IO.Path.Combine(s_suite, name));
        var bitmap = JpegDecoder.Decode(data);
        var (width, height, expected) = Expected(name);
        Assert.Equal((width, height), (bitmap.Width, bitmap.Height));
        var actual = bitmap.Pixels;
        var different = 0;
        var first = -1;
        for (var i = 0; i < actual.Length; i++)
        {
            if (actual[i] == expected[i]) continue;
            different++;
            if (first < 0) first = i;
        }
        Assert.True(different == 0,
            $"{name}: {different} of {actual.Length} bytes differ; the first is byte {first} (pixel {first / 4 % width}, {first / 4 / width}, channel {first % 4}): {(first >= 0 ? actual[first] : 0)}, expected {(first >= 0 ? expected[first] : 0)}");
        Assert.True(JpegDecoder.TryReadSize(data, out var w, out var h));
        Assert.Equal((width, height), (w, h));
    }

    [Theory]
    [MemberData(nameof(UnsupportedImages))]
    public void Arithmetic_coded_lossless_and_12_bit_images_are_refused_by_name(string name)
    {
        var data = File.ReadAllBytes(System.IO.Path.Combine(s_suite, name));
        var error = Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(data));
        Assert.Contains(name switch
        {
            "u-arithmetic.jpg" => "arithmetic",
            "u-lossless.jpg" => "lossless",
            _ => "12-bit",
        }, error.Message, StringComparison.Ordinal);
        Assert.False(JpegDecoder.TryDecode(data, out var bitmap));
        Assert.Null(bitmap);
    }

    [Fact]
    public void Images_larger_than_the_limit_are_refused_before_anything_is_allocated()
    {
        var data = Suite("baseline-420.jpg");
        var frame = Find(data, 0xC0);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(frame + 5), 60000);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(frame + 7), 60000);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var error = Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(data));
        Assert.Contains("more than the", error.Message, StringComparison.Ordinal);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 1 << 20);
        Assert.True(JpegDecoder.TryReadSize(data, out var w, out var h));
        Assert.Equal((60000, 60000), (w, h));
        Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(Suite("baseline-420.jpg"), maxPixels: (61 * 43) - 1));
        Assert.Equal(61, JpegDecoder.Decode(Suite("baseline-420.jpg"), maxPixels: 61 * 43).Width);
    }

    [Fact]
    public void The_size_is_read_from_the_start_of_a_file_alone()
    {
        var data = Suite("progressive-420.jpg");
        var frame = Find(data, 0xC2);
        Assert.True(JpegDecoder.TryReadSize(data.AsSpan(0, frame + 9), out var w, out var h));
        Assert.Equal((61, 43), (w, h));
        Assert.False(JpegDecoder.TryReadSize(data.AsSpan(0, frame + 3), out _, out _));
        Assert.False(JpegDecoder.TryReadSize("not a jpeg"u8, out _, out _));
        Assert.False(JpegDecoder.TryReadSize(File.ReadAllBytes(System.IO.Path.Combine(SourceDirectory(), "PngSuite", "basn2c08.png")), out _, out _));
    }

    [Fact]
    public void Data_that_ends_early_is_refused_and_a_missing_end_marker_is_not()
    {
        foreach (var name in new[] { "baseline-420-large.jpg", "progressive-420-large.jpg" })
        {
            var data = Suite(name);
            // Cut in the middle of the (last) scan's data.
            var cut = data[..(data.Length - 400)];
            Assert.Contains("ends early", Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(cut)).Message, StringComparison.Ordinal);
            // Without its end-of-image marker, the image is all there.
            var whole = JpegDecoder.Decode(data);
            var unended = JpegDecoder.Decode(data.AsSpan(0, data.Length - 2));
            Assert.True(whole.Pixels.SequenceEqual(unended.Pixels));
        }
        Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(Suite("baseline-420.jpg").AsSpan(0, 200)));
        var tablesOnly = Suite("baseline-420.jpg");
        Assert.Contains("ends before the image's data", Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(tablesOnly.AsSpan(0, Find(tablesOnly, 0xDA)))).Message, StringComparison.Ordinal);
        Assert.Contains("no data", Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode([.. tablesOnly[..Find(tablesOnly, 0xDA)], 0xFF, 0xD9])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_restart_marker_is_refused()
    {
        var data = Suite("baseline-restart-every-mcu.jpg");
        var scan = Find(data, 0xDA);
        var restart = -1;
        for (var i = scan; i + 1 < data.Length; i++)
        {
            if (data[i] == 0xFF && data[i + 1] == 0xD3)
            {
                restart = i;
                break;
            }
        }
        Assert.True(restart > 0);
        data[restart + 1] = 0xD5;
        Assert.Contains("restart marker", Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(data)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Tables_frames_and_scans_that_dont_add_up_are_refused()
    {
        var baseline = Suite("baseline-420.jpg");

        // A Huffman table with more codes than fit in their lengths: two codes of one bit take every code there is,
        // so the longer ones (two of them moved to one bit, keeping the table's size) can't fit.
        var huffman = (byte[])baseline.Clone();
        var counts = Find(huffman, 0xC4) + 5;
        Assert.Equal(0, huffman[counts]);
        var longer = Enumerable.Range(1, 15).First(i => huffman[counts + i] >= 2);
        huffman[counts + longer] -= 2;
        huffman[counts] = 2;
        Assert.Contains("more codes than fit", Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(huffman)).Message, StringComparison.Ordinal);

        // A frame of two components, and one with a sampling factor of zero.
        var two = (byte[])baseline.Clone();
        two[Find(two, 0xC0) + 9] = 2;
        Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(two));
        var zero = (byte[])baseline.Clone();
        zero[Find(zero, 0xC0) + 11] = 0x01;
        Assert.Contains("sampling factor", Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(zero)).Message, StringComparison.Ordinal);

        // A scan that names a component the frame doesn't have, or a table no segment defined.
        var stranger = (byte[])baseline.Clone();
        stranger[Find(stranger, 0xDA) + 5] = 9;
        Assert.Contains("doesn't have", Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(stranger)).Message, StringComparison.Ordinal);
        var undefined = (byte[])baseline.Clone();
        undefined[Find(undefined, 0xDA) + 6] = 0x33;
        Assert.Contains("isn't defined", Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(undefined)).Message, StringComparison.Ordinal);

        // A scan before the frame, and no start-of-image marker.
        var early = (byte[])baseline.Clone();
        early[Find(early, 0xC0) + 1] = 0xFE;
        Assert.Contains("before the frame", Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(early)).Message, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(baseline.AsSpan(2)));

        // A progressive scan with a bad band: DC and AC together.
        var progressive = Suite("progressive-420.jpg");
        progressive[Find(progressive, 0xDA) + 4 + (2 * progressive[Find(progressive, 0xDA) + 4]) + 2] = 5;
        Assert.Contains("band of coefficients", Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(progressive)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Scans_going_over_the_coefficients_too_many_times_are_refused_before_they_are_decoded()
    {
        // The last scan of a progressive image, again and again.
        var data = Suite("progressive-420.jpg");
        var last = FindLast(data, 0xDA);
        var end = data.Length - 2;
        var repeated = new List<byte>(data[..end]);
        for (var i = 0; i < 200; i++) repeated.AddRange(data[last..end]);
        repeated.AddRange(data[end..]);
        Assert.Contains("more than", Assert.Throws<InvalidDataException>(() => JpegDecoder.Decode(repeated.ToArray())).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Gray_comes_out_gray_and_every_pixel_opaque()
    {
        var bitmap = JpegDecoder.Decode(Suite("baseline-gray.jpg"));
        var pixels = bitmap.Pixels;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            Assert.Equal(255, pixels[i + 3]);
            Assert.Equal(pixels[i], pixels[i + 1]);
            Assert.Equal(pixels[i], pixels[i + 2]);
        }
    }

    [Fact]
    public void Random_bytes_and_mutated_images_fail_only_with_InvalidDataException_and_quickly()
    {
        var random = new Random(2026);
        var sources = Directory.GetFiles(s_suite, "*.jpg").Select(File.ReadAllBytes).ToArray();
        var slowest = TimeSpan.Zero;
        for (var i = 0; i < 4000; i++)
        {
            var data = (byte[])sources[random.Next(sources.Length)].Clone();
            var flips = 1 + random.Next(8);
            for (var f = 0; f < flips && data.Length > 0; f++)
            {
                switch (random.Next(4))
                {
                    case 0:
                        data[random.Next(data.Length)] ^= (byte)(1 << random.Next(8));
                        break;
                    case 1:
                        data[random.Next(data.Length)] = (byte)random.Next(256);
                        break;
                    case 2:
                        data = data[..random.Next(data.Length)];
                        break;
                    default:
                        // A stretch of the file repeated, as a marker segment or scan appearing twice.
                        var start = random.Next(data.Length);
                        var length = random.Next(Math.Min(400, data.Length - start));
                        data = [.. data[..start], .. data.AsSpan(start, length), .. data[start..]];
                        break;
                }
            }
            var started = Stopwatch.GetTimestamp();
            try
            {
                _ = JpegDecoder.TryDecode(data, out _, maxPixels: 1 << 20);
                _ = JpegDecoder.TryReadSize(data, out _, out _);
            }
            catch (Exception e)
            {
                Assert.Fail($"Mutant {i} threw {e}");
            }
            var took = Stopwatch.GetElapsedTime(started);
            if (took > slowest) slowest = took;
        }
        Assert.True(slowest < TimeSpan.FromSeconds(1), $"The slowest mutant took {slowest.TotalMilliseconds:0} ms.");
    }

    private static byte[] Suite(string name) => File.ReadAllBytes(System.IO.Path.Combine(s_suite, name));

    /// <summary>Where the first marker <c>FF</c> <paramref name="marker"/> is (at its FF).</summary>
    private static int Find(byte[] data, byte marker)
    {
        for (var i = 0; i + 1 < data.Length; i++)
        {
            if (data[i] == 0xFF && data[i + 1] == marker) return i;
        }
        throw new InvalidOperationException($"No marker FF{marker:X2}.");
    }

    private static int FindLast(byte[] data, byte marker)
    {
        for (var i = data.Length - 2; i >= 0; i--)
        {
            if (data[i] == 0xFF && data[i + 1] == marker) return i;
        }
        throw new InvalidOperationException($"No marker FF{marker:X2}.");
    }

    private static (int Width, int Height, byte[] Rgba) Expected(string name)
    {
        using var file = new GZipStream(File.OpenRead(System.IO.Path.Combine(s_suite, "expected", name[..^4] + ".rgba.gz")), CompressionMode.Decompress);
        using var data = new MemoryStream();
        file.CopyTo(data);
        var bytes = data.ToArray();
        return ((int)BinaryPrimitives.ReadUInt32BigEndian(bytes), (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4)), bytes[8..]);
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
