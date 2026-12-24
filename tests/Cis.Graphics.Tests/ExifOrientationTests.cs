using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;

namespace Cis.Graphics.Tests;

/// <summary>
/// Which Exif data turns a picture, and that nothing about it fails one. The turned pixels are compared with Pillow's in
/// <see cref="ImageSuiteTests"/>. What counts is what Chromium 159 does with the same bytes in an <c>img</c>: each case
/// here was shown to it, but for the ones that say otherwise.
/// </summary>
public sealed class ExifOrientationTests
{
    private const int Width = 45, Height = 35;

    private static readonly byte[] s_jpeg = JpegEncoder.Encode(Picture());
    private static readonly byte[] s_png = PngEncoder.Encode(Picture());

    private static Bitmap Picture() => Bitmap.Create(Width, Height, 0, static (pixels, _) =>
    {
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i % 4 == 3 ? 255 : (i * 37) ^ (i >> 5));
    });

    /// <summary>One entry of a directory: a tag, a type, how many values, and four bytes of value.</summary>
    private static byte[] Entry(ushort tag, ushort type, uint count, ReadOnlySpan<byte> value, bool little = true)
    {
        var entry = new byte[12];
        Write(entry, tag, little);
        Write(entry.AsSpan(2), type, little);
        Write(entry.AsSpan(4), count, little);
        value.CopyTo(entry.AsSpan(8));
        return entry;
    }

    private static byte[] Orientation(ushort value, bool little = true, ushort type = 3, uint count = 1)
    {
        var bytes = new byte[4];
        if (type == 4) Write(bytes, (uint)value, little);
        else Write(bytes, value, little);
        return Entry(0x0112, type, count, bytes, little);
    }

    /// <summary>A TIFF header and one directory of <paramref name="entries"/>.</summary>
    private static byte[] Tiff(byte[][] entries, bool little = true, ushort magic = 42, uint? offset = null, ushort? count = null, int padding = 0)
    {
        var head = new byte[8 + padding + 2];
        head[0] = head[1] = (byte)(little ? 'I' : 'M');
        Write(head.AsSpan(2), magic, little);
        Write(head.AsSpan(4), offset ?? (uint)(8 + padding), little);
        Write(head.AsSpan(8 + padding), count ?? (ushort)entries.Length, little);
        return [.. head, .. entries.SelectMany(e => e), 0, 0, 0, 0];
    }

    private static byte[] Exif(ushort orientation) => Tiff([Orientation(orientation)]);

    private static void Write(Span<byte> data, ushort value, bool little)
    {
        if (little) BinaryPrimitives.WriteUInt16LittleEndian(data, value);
        else BinaryPrimitives.WriteUInt16BigEndian(data, value);
    }

    private static void Write(Span<byte> data, uint value, bool little)
    {
        if (little) BinaryPrimitives.WriteUInt32LittleEndian(data, value);
        else BinaryPrimitives.WriteUInt32BigEndian(data, value);
    }

    private static byte[] App1(byte[] data) => [0xFF, 0xE1, (byte)((data.Length + 2) >> 8), (byte)(data.Length + 2), .. data];

    private static byte[] Segment(byte[] tiff) => App1([.. "Exif\0\0"u8, .. tiff]);

    /// <summary>The JPEG with <paramref name="segments"/> put in at <paramref name="at"/>: by default first of all.</summary>
    private static byte[] Jpeg(int at, params byte[][] segments) => [.. s_jpeg[..at], .. segments.SelectMany(s => s), .. s_jpeg[at..]];

    private static byte[] Jpeg(params byte[][] segments) => Jpeg(2, segments);

    /// <summary>Where the segment with <paramref name="marker"/> starts.</summary>
    private static int Find(byte marker)
    {
        var position = 2;
        while (s_jpeg[position + 1] != marker) position += 2 + BinaryPrimitives.ReadUInt16BigEndian(s_jpeg.AsSpan(position + 2));
        return position;
    }

    private static byte[] Chunk(byte[] tiff, bool damaged = false)
    {
        byte[] body = [.. "eXIf"u8, .. tiff];
        var chunk = new byte[body.Length + 8];
        BinaryPrimitives.WriteInt32BigEndian(chunk, tiff.Length);
        body.CopyTo(chunk, 4);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(4 + body.Length), PngDecoder.Crc(body) ^ (damaged ? 1u : 0));
        return chunk;
    }

    /// <summary>The PNG with <paramref name="chunks"/> after its header, or before its end.</summary>
    private static byte[] Png(byte[][] chunks, bool last = false)
    {
        var at = last ? s_png.Length - 12 : 33;
        return [.. s_png[..at], .. chunks.SelectMany(c => c), .. s_png[at..]];
    }

    /// <summary>Checks that the picture is the stored one turned as <paramref name="orientation"/> says, whichever way it is asked for, and the stored one when that is.</summary>
    private static void AssertTurned(string what, int orientation, byte[] data)
    {
        var stored = ImageDecoder.Decode(data.AsSpan(0, 3).SequenceEqual(s_jpeg.AsSpan(0, 3)) ? s_jpeg : s_png);
        var turned = ImageDecoder.Decode(data);
        var (width, height) = orientation >= 5 ? (Height, Width) : (Width, Height);
        Assert.True((width, height) == (turned.Width, turned.Height), $"{what}: {turned.Width} x {turned.Height}");
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                // Where the stored picture's pixel at x, y goes, as the Exif standard says it: 2 has the stored first
                // row at the top and its first column at the right, and so on.
                int right = Width - 1 - x, down = Height - 1 - y;
                var (tx, ty) = orientation switch { 1 => (x, y), 2 => (right, y), 3 => (right, down), 4 => (x, down), 5 => (y, x), 6 => (down, x), 7 => (down, right), _ => (y, right) };
                Assert.True(stored.Pixels.Slice(((y * Width) + x) * 4, 4).SequenceEqual(turned.Pixels.Slice(((ty * width) + tx) * 4, 4)), $"{what}: the pixel stored at {x}, {y}");
            }
        }
        Assert.True(ImageDecoder.TryReadSize(data, out var w, out var h), what);
        Assert.True((width, height) == (w, h), $"{what}: read as {w} x {h}");
        Assert.True(ImageDecoder.TryDecode(data, out var tried) && tried.Pixels.SequenceEqual(turned.Pixels), what);
        Assert.Equal(turned.NaturalSize, ImageDecoder.DecodeImage(data).NaturalSize);

        Assert.True(ImageDecoder.Decode(data, applyOrientation: false).Pixels.SequenceEqual(stored.Pixels), what);
        Assert.Equal(new Size(Width, Height), ImageDecoder.DecodeImage(data, applyOrientation: false).NaturalSize);
        Assert.True(ImageDecoder.TryReadSize(data, out w, out h, applyOrientation: false));
        Assert.Equal((Width, Height), (w, h));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Each_orientation_moves_the_stored_pixels(bool little)
    {
        for (ushort orientation = 1; orientation <= 8; orientation++)
        {
            var tiff = Tiff([Orientation(orientation, little)], little);
            AssertTurned($"JPEG {orientation}", orientation, Jpeg(Segment(tiff)));
            AssertTurned($"PNG {orientation}", orientation, Png([Chunk(tiff)]));
        }
    }

    [Fact]
    public void Exif_data_that_says_nothing_sensible_is_ignored()
    {
        var good = Exif(6);
        var cases = new (string What, int Orientation, byte[] Tiff)[]
        {
            ("nothing", 1, []),
            ("a byte", 1, [(byte)'I']),
            ("another byte order", 1, [(byte)'I', (byte)'M', .. good[2..]]),
            ("the wrong magic number", 1, Tiff([Orientation(6)], magic: 43)),
            ("0", 1, Exif(0)),
            ("9", 1, Exif(9)),
            ("65535", 1, Exif(65535)),
            ("a 32-bit number", 1, Tiff([Orientation(6, type: 4)])),
            ("a byte", 1, Tiff([Orientation(6, type: 1)])),
            ("a signed number", 1, Tiff([Orientation(6, type: 8)])),
            ("no values", 1, Tiff([Orientation(6, count: 0)])),
            ("two values", 1, Tiff([Orientation(6, count: 2)])),
            ("four thousand million values", 1, Tiff([Orientation(6, count: uint.MaxValue)])),
            ("a directory past the end", 1, Tiff([Orientation(6)], offset: 9999)),
            ("a directory as far as it goes", 1, Tiff([Orientation(6)], offset: uint.MaxValue)),
            ("a directory at the header", 1, Tiff([Orientation(6)], offset: 0)),
            ("no entries", 1, Tiff([Orientation(6)], count: 0)),
            ("an entry cut off", 1, good[..^5]),
            ("nothing after the entries", 6, good[..^4]),
            ("more entries than there are", 6, Tiff([Orientation(6)], count: 65535)),
            ("a directory further on", 6, Tiff([Orientation(6)], padding: 12)),
            ("a directory at an odd place", 6, Tiff([Orientation(6)], padding: 1)),
            ("something in the value's spare bytes", 6, Tiff([Entry(0x0112, 3, 1, [6, 0, 7, 0])])),
            ("entries out of order", 6, Tiff([Entry(0x0200, 3, 1, [9]), Orientation(6), Entry(0x0100, 3, 1, [9])])),
            ("two", 6, Tiff([Orientation(6), Orientation(3)])),
            ("two, the first bad", 3, Tiff([Orientation(0), Orientation(3)])),
            ("two, the first a 32-bit number", 3, Tiff([Orientation(6, type: 4), Orientation(3)])),
        };
        foreach (var (what, orientation, tiff) in cases)
        {
            AssertTurned($"JPEG, {what}", orientation, Jpeg(Segment(tiff)));
            AssertTurned($"PNG, {what}", orientation, Png([Chunk(tiff)]));
        }
    }

    [Fact]
    public void The_first_exif_segment_before_a_jpegs_data_counts()
    {
        var xmp = App1([.. "http://ns.adobe.com/xap/1.0/\0<x/>"u8]);
        int tables = Find(0xDB), frame = Find(0xC0), scan = Find(0xDA);
        AssertTurned("after the JFIF segment", 6, Jpeg(tables, Segment(Exif(6))));
        AssertTurned("after the frame header", 6, Jpeg(scan, Segment(Exif(6))));
        AssertTurned("before and after the frame header", 6, [.. s_jpeg[..frame], .. Segment(Exif(6)), .. s_jpeg[frame..scan], .. Segment(Exif(3)), .. s_jpeg[scan..]]);
        AssertTurned("at the end", 1, Jpeg(s_jpeg.Length - 2, Segment(Exif(6))));
        AssertTurned("after XMP", 6, Jpeg(xmp, Segment(Exif(6))));
        AssertTurned("two", 6, Jpeg(Segment(Exif(6)), Segment(Exif(3))));
        AssertTurned("upright, then turned", 1, Jpeg(Segment(Exif(1)), Segment(Exif(6))));
        AssertTurned("malformed, then turned", 1, Jpeg(Segment([1, 2]), Segment(Exif(6))));
        AssertTurned("a header and no data, then turned", 6, Jpeg(App1([.. "Exif\0\0"u8]), Segment(Exif(6))));
        AssertTurned("other padding", 6, Jpeg(App1([.. "Exif\0"u8, 0xFF, .. Exif(6)])));
        AssertTurned("capitals", 1, Jpeg(App1([.. "EXIF\0\0"u8, .. Exif(6)])));

        // Of the start of a file, what is there counts: the size, and the orientation if it has come.
        var late = Jpeg(scan, Segment(Exif(6)));
        Assert.True(JpegDecoder.TryReadSize(late.AsSpan(0, scan), out var width, out var height));
        Assert.Equal((Width, Height), (width, height));
        Assert.True(JpegDecoder.TryReadSize(late.AsSpan(0, scan + Segment(Exif(6)).Length), out width, out height));
        Assert.Equal((Height, Width), (width, height));
    }

    [Fact]
    public void The_first_good_exif_chunk_before_a_pngs_data_counts()
    {
        AssertTurned("after the data", 1, Png([Chunk(Exif(6))], last: true));
        AssertTurned("a JPEG segment's header", 1, Png([Chunk([.. "Exif\0\0"u8, .. Exif(6)])]));
        AssertTurned("damaged", 1, Png([Chunk(Exif(6), damaged: true)]));
        AssertTurned("damaged, then good", 3, Png([Chunk(Exif(6), damaged: true), Chunk(Exif(3))]));
        AssertTurned("two", 6, Png([Chunk(Exif(6)), Chunk(Exif(3))]));
        AssertTurned("malformed, then good", 1, Png([Chunk([1, 2, 3]), Chunk(Exif(3))]));

        // 24 bytes have a size, but the orientation comes later.
        var data = Png([Chunk(Exif(6))]);
        Assert.True(PngDecoder.TryReadSize(data.AsSpan(0, 24), out var width, out var height));
        Assert.Equal((Width, Height), (width, height));
    }

    [Fact]
    public void A_picture_in_an_svg_is_turned()
    {
        var svg = $"""<svg xmlns="http://www.w3.org/2000/svg" width="{Height}" height="{Width}"><image width="{Height}" height="{Width}" href="data:image/png;base64,{Convert.ToBase64String(Png([Chunk(Exif(6))]))}"/></svg>""";
        var upright = PngDecoder.Decode(Png([Chunk(Exif(6))]));
        Assert.True(ImageDecoder.Decode(Encoding.UTF8.GetBytes(svg)).Pixels.SequenceEqual(upright.Pixels));
    }

    [Fact]
    public void An_animation_asked_for_as_stored_has_its_frames_unturned()
    {
        var data = File.ReadAllBytes(System.IO.Path.Combine(SourceDirectory(), "ImageSuite", "orientation-6.apng"));
        AnimatedBitmap turned = AnimatedBitmap.Decode(data), stored = AnimatedBitmap.Decode(data, applyOrientation: false);
        Assert.Equal((36, 48), (turned.Width, turned.Height));
        Assert.Equal((48, 36), (stored.Width, stored.Height));
        var last = stored.DecodeFrame(2);
        Assert.True(ExifOrientation.Turn(last.Pixels.ToArray(), 48, 36, 6).Pixels.SequenceEqual(turned.DecodeFrame(2).Pixels));
    }

    /// <summary>Not Chromium's: whatever the bytes, an orientation comes out and nothing is thrown.</summary>
    [Fact]
    public void Any_bytes_give_an_orientation()
    {
        var random = new Random(112);
        for (var round = 0; round < 20000; round++)
        {
            var data = Tiff([Orientation(6, round % 2 == 0), Orientation(3, round % 2 == 0)], round % 2 == 0);
            for (var i = random.Next(1, 5); i > 0; i--) data[random.Next(data.Length)] = (byte)random.Next(256);
            Assert.InRange(ExifOrientation.Read(data.AsSpan(0, random.Next(data.Length + 1))), 1, 8);
        }
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
