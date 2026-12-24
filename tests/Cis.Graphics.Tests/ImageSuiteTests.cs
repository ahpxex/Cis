using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using Cis.Testing;

namespace Cis.Graphics.Tests;

/// <summary>
/// The GIF, APNG, WebP, BMP and ICO decoders, and JPEGs and PNGs with an Exif orientation, against the images of
/// <c>ImageSuite</c>, whose pixels, frames and times Pillow (and so libwebp) decoded, and turned, in
/// <c>ImageSuite/make_images.py</c>, and against damaged ones.
/// </summary>
public sealed class ImageSuiteTests
{
    private static readonly string s_suite = System.IO.Path.Combine(SourceDirectory(), "ImageSuite");

    private sealed record Expected(int Width, int Height, int Plays, int[] Milliseconds, byte[][] Frames);

    public static TheoryData<string> Images { get; } = new(Names(animated: null));

    public static TheoryData<string> Animations { get; } = new(Names(animated: true));

    private static IEnumerable<string> Names(bool? animated) =>
        Directory.GetFiles(System.IO.Path.Combine(s_suite, "expected"), "*.gz").Select(f => System.IO.Path.GetFileNameWithoutExtension(f)!)
            .Where(n => animated is null || Read(n).Frames.Length > 1 == animated).Order();

    private static byte[] Data(string name) => File.ReadAllBytes(System.IO.Path.Combine(s_suite, name));

    private static Expected Read(string name)
    {
        using var file = new GZipStream(File.OpenRead(System.IO.Path.Combine(s_suite, "expected", name + ".gz")), CompressionMode.Decompress);
        using var memory = new MemoryStream();
        file.CopyTo(memory);
        var data = memory.ToArray().AsSpan();
        int width = Next(ref data), height = Next(ref data), plays = Next(ref data), count = Next(ref data);
        var milliseconds = new int[count];
        var frames = new byte[count][];
        for (var i = 0; i < count; i++)
        {
            milliseconds[i] = Next(ref data);
            frames[i] = Bitmap.FromStraightRgba(width, height, data[..(width * height * 4)]).Pixels.ToArray();
            data = data[(width * height * 4)..];
        }
        return new Expected(width, height, plays, milliseconds, frames);

        static int Next(ref Span<byte> data)
        {
            var value = BinaryPrimitives.ReadInt32BigEndian(data);
            data = data[4..];
            return value;
        }
    }

    private static void AssertPixels(string what, int width, ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, int tolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < actual.Length; i++)
        {
            if (Math.Abs(actual[i] - expected[i]) > tolerance) Assert.Fail($"{what}: channel {i % 4} of pixel {i / 4 % width}, {i / 4 / width} is {actual[i]}, expected {expected[i]}");
        }
    }

    [Theory]
    [MemberData(nameof(Images))]
    public void Images_decode_to_their_pixels(string name)
    {
        var data = Data(name);
        var expected = Read(name);
        var bitmap = ImageDecoder.Decode(data);
        Assert.Equal((expected.Width, expected.Height), (bitmap.Width, bitmap.Height));
        // Pillow cuts off what five or six bits scaled to eight leave; here they are rounded.
        var tolerance = name is "bits-16.bmp" or "masks-565.bmp" ? 1 : 0;
        // An APNG's still image may be none of its frames; the animation's test has the rest.
        if (name != "poster.apng") AssertPixels(name, expected.Width, expected.Frames[0], bitmap.Pixels, tolerance);
        Assert.True(ImageDecoder.TryReadSize(data, out var width, out var height));
        Assert.Equal((expected.Width, expected.Height), (width, height));
        var image = ImageDecoder.DecodeImage(data);
        Assert.Equal(expected.Frames.Length > 1, image is AnimatedBitmap);
        Assert.Equal(new Size(expected.Width, expected.Height), image.NaturalSize);
    }

    [Theory]
    [MemberData(nameof(Animations))]
    public void Animations_have_their_frames_times_and_number_of_plays(string name)
    {
        var animation = AnimatedBitmap.Decode(Data(name));
        var expected = Read(name);
        Assert.Equal((expected.Width, expected.Height, expected.Plays, expected.Frames.Length), (animation.Width, animation.Height, animation.PlayCount, animation.FrameCount));
        var times = expected.Milliseconds.Select(m => m <= 10 ? 100 : m).ToArray();
        Assert.Equal(times, Enumerable.Range(0, animation.FrameCount).Select(i => (int)animation.GetFrameDuration(i).TotalMilliseconds));
        Assert.Equal(times.Sum(), animation.Duration.TotalMilliseconds);

        // The others blend a soft frame over another in straight colors, and round otherwise; a frame that covers is exact.
        var tolerance = name is "over.apng" or "mixed-frames.webp" ? 2 : 0;
        AssertPixels(name, expected.Width, expected.Frames[0], animation.FirstFrame.Pixels, tolerance);
        var reader = animation.CreateReader();
        Assert.Equal(-1, reader.Index);
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < expected.Frames.Length; i++)
            {
                reader.MoveNext();
                Assert.Equal(i, reader.Index);
                AssertPixels($"{name}, frame {i} of round {round}", expected.Width, expected.Frames[i], reader.Pixels, tolerance);
            }
        }
        reader.Reset();
        reader.MoveNext();
        Assert.Equal(0, reader.Index);
        AssertPixels(name, expected.Width, expected.Frames[^1], animation.DecodeFrame(expected.Frames.Length - 1).Pixels, tolerance);
    }

    [Theory]
    [MemberData(nameof(Animations))]
    public void Reading_frames_again_allocates_nothing(string name)
    {
        Allocations.SkipUnlessOptimized();
        var reader = AnimatedBitmap.Decode(Data(name)).CreateReader();
        for (var i = 0; i < reader.Bitmap.FrameCount; i++) reader.MoveNext();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < reader.Bitmap.FrameCount; i++) reader.MoveNext();
        }));
    }

    [Theory]
    [MemberData(nameof(Images))]
    public void Images_cut_short_are_refused_or_what_came_of_them_is_shown(string name)
    {
        var data = Data(name);
        // Every length of a small file; some of a large one.
        var step = Math.Max(1, data.Length / 400);
        for (var length = 0; length < data.Length; length += step) Exercise(name, data.AsSpan(0, length).ToArray());
    }

    [Theory]
    [MemberData(nameof(Images))]
    public void Damaged_images_are_refused_with_the_documented_exception(string name)
    {
        var data = Data(name);
        var random = new Random(name.Length * 397);
        var rounds = data.Length > 20000 ? 60 : 400;
        for (var round = 0; round < rounds; round++)
        {
            var damaged = data.ToArray();
            for (var i = random.Next(1, 6); i > 0; i--)
            {
                // Headers and tables are where the damage does something other than noise.
                var at = random.Next(random.Next(3) == 0 ? damaged.Length : Math.Min(damaged.Length, 120));
                damaged[at] = random.Next(4) switch { 0 => 0, 1 => 255, 2 => (byte)(damaged[at] ^ (1 << random.Next(8))), _ => (byte)random.Next(256) };
            }
            Exercise($"{name}, round {round}", damaged);
        }
    }

    /// <summary>Decodes data every way there is, with a limit of a megapixel: only the documented exception may come, within bounds of time and memory.</summary>
    private static void Exercise(string what, byte[] data)
    {
        const int MaxPixels = 1 << 20;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            ImageDecoder.TryReadSize(data, out _, out _);
            ImageDecoder.TryDecode(data, out _, MaxPixels);
            if (ImageDecoder.TryDecodeImage(data, out var image, MaxPixels) && image is AnimatedBitmap animation)
            {
                var reader = animation.CreateReader();
                try
                {
                    for (var i = 0; i < Math.Min(8, animation.FrameCount); i++) reader.MoveNext();
                }
                catch (InvalidDataException)
                {
                }
            }
        }
        catch (Exception e) when (e is not Xunit.Sdk.XunitException)
        {
            Assert.Fail($"{what}: {e}");
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 200L << 20, $"{what} allocated {allocated >> 20} MB.");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{what} took {clock.Elapsed}.");
    }

    [Theory]
    [MemberData(nameof(Images))]
    public void Images_larger_than_the_limit_are_refused(string name)
    {
        var data = Data(name);
        Assert.True(ImageDecoder.TryReadSize(data, out var width, out var height));
        var error = Assert.Throws<InvalidDataException>(() => ImageDecoder.Decode(data, (width * height) - 1));
        Assert.Contains("more than the", error.Message, StringComparison.Ordinal);
        Assert.False(ImageDecoder.TryDecodeImage(data, out _, (width * height) - 1));
        Assert.True(ImageDecoder.TryDecode(data, out _, width * height));
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
