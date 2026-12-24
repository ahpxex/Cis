using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;

namespace Cis.Graphics;

/// <summary>
/// Decodes PNG images into <see cref="Bitmap"/>s: every color type and bit depth of the PNG specification, palette
/// and color-key transparency (<c>tRNS</c>), and Adam7 interlacing. An animated PNG decodes to its still image, as the
/// format means it to; <see cref="AnimatedBitmap"/> plays it.
/// </summary>
/// <remarks>
/// <para>
/// Samples are taken as sRGB: color-space chunks (<c>gAMA</c>, <c>cHRM</c>, <c>iCCP</c>, <c>sRGB</c>) and the other
/// ancillary chunks are skipped. Sixteen-bit samples are rounded to eight bits.
/// </para>
/// <para>
/// A picture whose Exif data (<c>eXIf</c>) gives an orientation is turned as it says, like a JPEG's
/// (<see cref="JpegDecoder"/>), if the chunk comes before the image data and passes its CRC check: what Chromium does.
/// Malformed Exif data never fails the picture. Pass <c>applyOrientation: false</c> for the picture as stored.
/// </para>
/// <para>
/// Data is untrusted. The image's size is checked against a limit before anything is allocated, image data is
/// inflated one row at a time into buffers sized from the header (a small file cannot inflate past them), critical
/// chunks are checked against their CRCs, and anything the specification calls an error fails the whole image
/// with <see cref="InvalidDataException"/>: an unknown critical chunk, chunks out of order, a missing <c>IEND</c>,
/// image data that ends early, a palette index past the palette.
/// </para>
/// </remarks>
public static partial class PngDecoder
{
    /// <summary>The default limit on width times height: 32 megapixels, 128 MB decoded.</summary>
    public const int DefaultMaxPixels = 32 << 20;

    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    private const uint Ihdr = 0x49484452, Plte = 0x504C5445, Idat = 0x49444154, Iend = 0x49454E44, Trns = 0x74524E53, Exif = 0x65584966;

    /// <summary>The seven Adam7 passes: first column, first row, column step, row step.</summary>
    private static ReadOnlySpan<byte> Adam7 => [0, 0, 8, 8, 4, 0, 8, 8, 0, 4, 4, 8, 2, 0, 4, 4, 0, 2, 2, 4, 1, 0, 2, 2, 0, 1, 1, 2];

    /// <summary>Decodes a PNG image, throwing <see cref="InvalidDataException"/> if it is malformed or larger than <paramref name="maxPixels"/>.</summary>
    /// <param name="applyOrientation">Whether to turn the picture as its Exif orientation says; false for the pixels as they are stored.</param>
    public static Bitmap Decode(ReadOnlySpan<byte> png, int maxPixels = DefaultMaxPixels, bool applyOrientation = true)
    {
        var header = ReadChunks(png, maxPixels, out var compressed, out var compressedLength);
        try
        {
            return Inflate(header, compressed, compressedLength, applyOrientation);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(compressed);
        }
    }

    /// <summary>Decodes a PNG image; false if it is malformed or larger than <paramref name="maxPixels"/>.</summary>
    /// <param name="applyOrientation">Whether to turn the picture as its Exif orientation says; false for the pixels as they are stored.</param>
    public static bool TryDecode(ReadOnlySpan<byte> png, [NotNullWhen(true)] out Bitmap? bitmap, int maxPixels = DefaultMaxPixels, bool applyOrientation = true)
    {
        try
        {
            bitmap = Decode(png, maxPixels, applyOrientation);
            return true;
        }
        catch (InvalidDataException)
        {
            bitmap = null;
            return false;
        }
    }

    /// <summary>Reads the size from a PNG's header without decoding it; false if the data does not start like a PNG.</summary>
    /// <param name="applyOrientation">
    /// Whether the size is the turned picture's, as <see cref="Decode"/> gives it by default. The size itself is in the
    /// first 24 bytes; the orientation, if there is one, in a chunk before the image data, and counts if that is in the
    /// data given.
    /// </param>
    public static bool TryReadSize(ReadOnlySpan<byte> png, out int width, out int height, bool applyOrientation = true)
    {
        width = height = 0;
        if (png.Length < 24 || !png[..8].SequenceEqual(Signature)) return false;
        if (BinaryPrimitives.ReadUInt32BigEndian(png[8..]) != 13 || BinaryPrimitives.ReadUInt32BigEndian(png[12..]) != Ihdr) return false;
        var w = BinaryPrimitives.ReadUInt32BigEndian(png[16..]);
        var h = BinaryPrimitives.ReadUInt32BigEndian(png[20..]);
        if (w is 0 or > int.MaxValue || h is 0 or > int.MaxValue) return false;
        (width, height) = ((int)w, (int)h);
        if (applyOrientation) (width, height) = ExifOrientation.Turn(width, height, FindOrientation(png));
        return true;
    }

    /// <summary>The orientation of the first good <c>eXIf</c> before the image data, walking the chunks as far as the data has them whole.</summary>
    private static int FindOrientation(ReadOnlySpan<byte> png)
    {
        for (var position = 8; png.Length - position >= 12;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(png[position..]);
            var type = BinaryPrimitives.ReadUInt32BigEndian(png[(position + 4)..]);
            if (type is Idat or Iend || length > (uint)(png.Length - position - 12)) break;
            if (type == Exif && HasCrc(png, position, (int)length)) return ExifOrientation.Read(png.Slice(position + 8, (int)length));
            position += 12 + (int)length;
        }
        return ExifOrientation.Stored;
    }

    /// <summary>Whether the chunk at <paramref name="position"/>, whose data is <paramref name="length"/> bytes and all there, passes its CRC check.</summary>
    private static bool HasCrc(ReadOnlySpan<byte> png, int position, int length) =>
        Crc(png.Slice(position + 4, length + 4)) == BinaryPrimitives.ReadUInt32BigEndian(png[(position + 8 + length)..]);

    /// <summary>What the chunks before the image data say about decoding it.</summary>
    private sealed class Header
    {
        public int Width;
        public int Height;
        public int BitDepth;
        public int ColorType;
        public bool Interlaced;

        /// <summary>What the first <c>eXIf</c> before the image data says (<see cref="ExifOrientation"/>).</summary>
        public int Orientation = ExifOrientation.Stored;

        /// <summary>The header of a frame of this image: the same but for the size.</summary>
        public Header ForFrames() => (Header)MemberwiseClone();

        /// <summary>Palette as premultiplied RGBA, alpha from <c>tRNS</c>; 256 entries, those past the palette unused.</summary>
        public byte[]? Palette;
        public int PaletteCount;

        /// <summary>The color key from <c>tRNS</c> for gray and truecolor images, in samples at the bit depth; -1 for none.</summary>
        public int KeyR = -1, KeyG = -1, KeyB = -1;

        public int Channels => ColorType switch { 0 or 3 => 1, 2 => 3, 4 => 2, _ => 4 };

        public int BitsPerPixel => Channels * BitDepth;

        /// <summary>The bytes the filter works in: one pixel, or one byte when a pixel is smaller.</summary>
        public int FilterUnit => Math.Max(1, BitsPerPixel / 8);

        public long RowBytes(int pixels) => ((long)pixels * BitsPerPixel + 7) / 8;
    }

    private static Header ReadChunks(ReadOnlySpan<byte> png, int maxPixels, out byte[] compressed, out int compressedLength)
    {
        if (png.Length < 8 || !png[..8].SequenceEqual(Signature)) Fail("The data does not start with the PNG signature.");
        Header? header = null;
        var position = 8;
        var sawPalette = false;
        var sawTransparency = false;
        var sawExif = false;
        var idatStart = -1;
        var idatEnded = false;
        var idatTotal = 0L;
        var idatRanges = new List<(int Offset, int Length)>();
        while (true)
        {
            if (png.Length - position < 12) Fail("The PNG ends in the middle of a chunk.");
            var length = BinaryPrimitives.ReadUInt32BigEndian(png[position..]);
            var type = BinaryPrimitives.ReadUInt32BigEndian(png[(position + 4)..]);
            if (length > (uint)(png.Length - position - 12)) Fail("A PNG chunk runs past the end of the data.");
            var data = png.Slice(position + 8, (int)length);
            var critical = (type & 0x20000000) == 0;
            if (critical && !HasCrc(png, position, (int)length)) Fail("A critical PNG chunk fails its CRC check.");
            var chunk = position;
            var dataOffset = position + 8;
            position += 12 + (int)length;

            if (header is null && type != Ihdr) Fail("The PNG does not start with an IHDR chunk.");
            if (type != Idat && idatStart >= 0) idatEnded = true;
            switch (type)
            {
                case Ihdr:
                    if (header is not null) Fail("The PNG has a second IHDR chunk.");
                    header = ReadHeader(data, maxPixels);
                    break;
                case Plte:
                    if (sawPalette || idatStart >= 0 || sawTransparency) Fail("The PNG's PLTE chunk is out of place.");
                    if (header!.ColorType is 0 or 4) Fail("A grayscale PNG has a PLTE chunk.");
                    sawPalette = true;
                    if (header.ColorType == 3) ReadPalette(header, data);
                    break;
                case Trns:
                    if (sawTransparency || idatStart >= 0) Fail("The PNG's tRNS chunk is out of place.");
                    if (header!.ColorType == 3 && !sawPalette) Fail("The PNG's tRNS chunk comes before its palette.");
                    sawTransparency = true;
                    ReadTransparency(header, data);
                    break;
                case Idat:
                    if (idatEnded) Fail("The PNG's IDAT chunks are not consecutive.");
                    if (header!.ColorType == 3 && !sawPalette) Fail("A palette PNG has no PLTE chunk.");
                    if (idatStart < 0) idatStart = dataOffset;
                    idatRanges.Add((dataOffset, (int)length));
                    idatTotal += length;
                    break;
                case Exif when !sawExif && idatStart < 0 && HasCrc(png, chunk, (int)length):
                    sawExif = true;
                    header!.Orientation = ExifOrientation.Read(data);
                    break;
                case Iend:
                    if (idatStart < 0) Fail("The PNG has no image data.");
                    compressedLength = (int)idatTotal;
                    compressed = ArrayPool<byte>.Shared.Rent(Math.Max(1, compressedLength));
                    var at = 0;
                    foreach (var (offset, size) in idatRanges)
                    {
                        png.Slice(offset, size).CopyTo(compressed.AsSpan(at));
                        at += size;
                    }
                    return header!;
                default:
                    if (critical) Fail("The PNG has a critical chunk this decoder does not know.");
                    break;
            }
        }
    }

    private static Header ReadHeader(ReadOnlySpan<byte> data, int maxPixels)
    {
        if (data.Length != 13) Fail("The PNG's IHDR chunk has the wrong length.");
        var width = BinaryPrimitives.ReadUInt32BigEndian(data);
        var height = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue) Fail("The PNG's dimensions are out of range.");
        if ((ulong)width * height > (ulong)Math.Max(0, maxPixels)) Fail($"The PNG is {width} x {height}, more than the {maxPixels} pixels allowed.");
        if ((ulong)width * height * 4 > (ulong)Array.MaxLength) Fail($"The PNG is {width} x {height}, more than an array can hold.");
        var header = new Header { Width = (int)width, Height = (int)height, BitDepth = data[8], ColorType = data[9] };
        var depthAllowed = header.ColorType switch
        {
            0 => header.BitDepth is 1 or 2 or 4 or 8 or 16,
            3 => header.BitDepth is 1 or 2 or 4 or 8,
            2 or 4 or 6 => header.BitDepth is 8 or 16,
            _ => false,
        };
        if (!depthAllowed) Fail($"The PNG has color type {header.ColorType} at bit depth {header.BitDepth}.");
        if (data[10] != 0 || data[11] != 0) Fail("The PNG uses an unknown compression or filter method.");
        if (data[12] > 1) Fail("The PNG uses an unknown interlace method.");
        header.Interlaced = data[12] == 1;
        return header;
    }

    private static void ReadPalette(Header header, ReadOnlySpan<byte> data)
    {
        var count = data.Length / 3;
        if (data.Length % 3 != 0 || count == 0 || count > 256 || count > 1 << header.BitDepth) Fail("The PNG's palette has the wrong size.");
        var palette = new byte[256 * 4];
        for (var i = 0; i < count; i++)
        {
            palette[(i * 4) + 0] = data[i * 3];
            palette[(i * 4) + 1] = data[(i * 3) + 1];
            palette[(i * 4) + 2] = data[(i * 3) + 2];
            palette[(i * 4) + 3] = 255;
        }
        header.Palette = palette;
        header.PaletteCount = count;
    }

    private static void ReadTransparency(Header header, ReadOnlySpan<byte> data)
    {
        switch (header.ColorType)
        {
            case 0:
                if (data.Length != 2) Fail("The PNG's tRNS chunk has the wrong length.");
                header.KeyR = BinaryPrimitives.ReadUInt16BigEndian(data);
                break;
            case 2:
                if (data.Length != 6) Fail("The PNG's tRNS chunk has the wrong length.");
                header.KeyR = BinaryPrimitives.ReadUInt16BigEndian(data);
                header.KeyG = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
                header.KeyB = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
                break;
            case 3:
                if (data.Length > header.PaletteCount) Fail("The PNG's tRNS chunk has more entries than its palette.");
                for (var i = 0; i < data.Length; i++) header.Palette![(i * 4) + 3] = data[i];
                break;
            default:
                // Images with an alpha channel need no tRNS; decoders ignore one.
                break;
        }
        // Premultiply the palette once, now its alphas are known.
        if (header.Palette is { } palette)
        {
            for (var i = 0; i < header.PaletteCount; i++) Premultiply(palette.AsSpan(i * 4, 4));
        }
    }

    private static Bitmap Inflate(Header header, byte[] compressed, int compressedLength, bool applyOrientation)
    {
        var pixels = new byte[(long)header.Width * header.Height * 4];
        var rowLength = RowLength(header);
        var current = ArrayPool<byte>.Shared.Rent(rowLength + 1);
        var previous = ArrayPool<byte>.Shared.Rent(rowLength + 1);
        try
        {
            using var source = new MemoryStream(compressed, 0, compressedLength, writable: false);
            using var zlib = new ZLibStream(source, CompressionMode.Decompress);
            DecodeRows(header, new InflatedStream(zlib), pixels, current, previous);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(current);
            ArrayPool<byte>.Shared.Return(previous);
        }
        return ExifOrientation.Turn(pixels, header.Width, header.Height, applyOrientation ? header.Orientation : ExifOrientation.Stored);
    }

    /// <summary>The runtime's inflater, for a still image.</summary>
    private readonly struct InflatedStream(ZLibStream stream) : IInflatedData
    {
        public bool TryFill(Span<byte> buffer) => stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) == buffer.Length;
    }

    private static int RowLength(Header header)
    {
        var length = header.RowBytes(header.Width);
        if (length > int.MaxValue - 1) Fail("The PNG's rows are too long.");
        return (int)length;
    }

    /// <summary>Reads the image's rows (its passes', when interlaced) from inflated <paramref name="data"/> into <paramref name="pixels"/>.</summary>
    private static void DecodeRows<T>(Header header, T data, Span<byte> pixels, byte[] current, byte[] previous)
        where T : IInflatedData
    {
        if (!header.Interlaced)
        {
            DecodePass(header, data, pixels, 0, 0, 1, 1, header.Width, header.Height, current, previous);
            return;
        }
        var adam7 = Adam7;
        for (var pass = 0; pass < 7; pass++)
        {
            int x0 = adam7[pass * 4], y0 = adam7[(pass * 4) + 1], dx = adam7[(pass * 4) + 2], dy = adam7[(pass * 4) + 3];
            var columns = (header.Width - x0 + dx - 1) / dx;
            var rows = (header.Height - y0 + dy - 1) / dy;
            if (columns <= 0 || rows <= 0) continue;
            DecodePass(header, data, pixels, x0, y0, dx, dy, columns, rows, current, previous);
        }
    }

    /// <summary>Inflates, unfilters and converts one pass's rows (the whole image when not interlaced).</summary>
    private static void DecodePass<T>(Header header, T data, Span<byte> pixels, int x0, int y0, int dx, int dy, int columns, int rows,
        byte[] currentBuffer, byte[] previousBuffer)
        where T : IInflatedData
    {
        var length = (int)header.RowBytes(columns);
        var unit = header.FilterUnit;
        var current = currentBuffer.AsSpan(0, length + 1);
        var previous = previousBuffer.AsSpan(0, length + 1);
        previous.Clear();
        for (var row = 0; row < rows; row++)
        {
            if (!data.TryFill(current)) Fail("The PNG's image data ends early.");
            Unfilter(current[0], current[1..], previous[1..], unit);
            Convert(header, current[1..], pixels, x0, y0 + (row * dy), dx, columns);
            var swap = current;
            current = previous;
            previous = swap;
        }
    }

    private static void Unfilter(byte filter, Span<byte> row, ReadOnlySpan<byte> previous, int unit)
    {
        switch (filter)
        {
            case 0:
                break;
            case 1:
                for (var i = unit; i < row.Length; i++) row[i] += row[i - unit];
                break;
            case 2:
                for (var i = 0; i < row.Length; i++) row[i] += previous[i];
                break;
            case 3:
                for (var i = 0; i < row.Length; i++) row[i] += (byte)(((i >= unit ? row[i - unit] : 0) + previous[i]) >> 1);
                break;
            case 4:
                for (var i = 0; i < row.Length; i++)
                {
                    int left = i >= unit ? row[i - unit] : 0, up = previous[i], upLeft = i >= unit ? previous[i - unit] : 0;
                    row[i] += (byte)Paeth(left, up, upLeft);
                }
                break;
            default:
                Fail($"The PNG uses an unknown filter type {filter}.");
                break;
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    /// <summary>Writes one unfiltered row's pixels, premultiplied, at every <paramref name="dx"/>th column from <paramref name="x0"/>.</summary>
    private static void Convert(Header header, ReadOnlySpan<byte> row, Span<byte> pixels, int x0, int y, int dx, int columns)
    {
        var output = pixels[(y * header.Width * 4)..];
        var depth = header.BitDepth;
        for (var i = 0; i < columns; i++)
        {
            var o = (x0 + (i * dx)) * 4;
            byte r, g, b, a;
            switch (header.ColorType)
            {
                case 0:
                    {
                        var v = depth == 16 ? BinaryPrimitives.ReadUInt16BigEndian(row[(i * 2)..]) : Packed(row, i, depth);
                        r = g = b = Scale(v, depth);
                        a = v == header.KeyR ? (byte)0 : (byte)255;
                        break;
                    }
                case 2:
                    {
                        int vr, vg, vb;
                        if (depth == 16)
                        {
                            vr = BinaryPrimitives.ReadUInt16BigEndian(row[(i * 6)..]);
                            vg = BinaryPrimitives.ReadUInt16BigEndian(row[((i * 6) + 2)..]);
                            vb = BinaryPrimitives.ReadUInt16BigEndian(row[((i * 6) + 4)..]);
                        }
                        else
                        {
                            (vr, vg, vb) = (row[i * 3], row[(i * 3) + 1], row[(i * 3) + 2]);
                        }
                        (r, g, b) = (Scale(vr, depth), Scale(vg, depth), Scale(vb, depth));
                        a = vr == header.KeyR && vg == header.KeyG && vb == header.KeyB ? (byte)0 : (byte)255;
                        break;
                    }
                case 3:
                    {
                        var index = Packed(row, i, depth);
                        if (index >= header.PaletteCount) Fail("A PNG pixel refers past the palette.");
                        header.Palette.AsSpan(index * 4, 4).CopyTo(output[o..]);
                        continue;
                    }
                case 4:
                    if (depth == 16)
                    {
                        r = g = b = Scale(BinaryPrimitives.ReadUInt16BigEndian(row[(i * 4)..]), 16);
                        a = Scale(BinaryPrimitives.ReadUInt16BigEndian(row[((i * 4) + 2)..]), 16);
                    }
                    else
                    {
                        (r, a) = (row[i * 2], row[(i * 2) + 1]);
                        g = b = r;
                    }
                    break;
                default:
                    if (depth == 16)
                    {
                        r = Scale(BinaryPrimitives.ReadUInt16BigEndian(row[(i * 8)..]), 16);
                        g = Scale(BinaryPrimitives.ReadUInt16BigEndian(row[((i * 8) + 2)..]), 16);
                        b = Scale(BinaryPrimitives.ReadUInt16BigEndian(row[((i * 8) + 4)..]), 16);
                        a = Scale(BinaryPrimitives.ReadUInt16BigEndian(row[((i * 8) + 6)..]), 16);
                    }
                    else
                    {
                        (r, g, b, a) = (row[i * 4], row[(i * 4) + 1], row[(i * 4) + 2], row[(i * 4) + 3]);
                    }
                    break;
            }
            output[o] = r;
            output[o + 1] = g;
            output[o + 2] = b;
            output[o + 3] = a;
            Premultiply(output.Slice(o, 4));
        }
    }

    /// <summary>Sample <paramref name="i"/> of a row packed at <paramref name="depth"/> bits (1, 2, 4 or 8), most significant first.</summary>
    private static int Packed(ReadOnlySpan<byte> row, int i, int depth)
    {
        if (depth == 8) return row[i];
        var bit = i * depth;
        return (row[bit >> 3] >> (8 - depth - (bit & 7))) & ((1 << depth) - 1);
    }

    /// <summary>A sample at <paramref name="depth"/> bits scaled to eight, rounding.</summary>
    private static byte Scale(int value, int depth) => depth switch
    {
        1 => (byte)(value * 255),
        2 => (byte)(value * 85),
        4 => (byte)(value * 17),
        8 => (byte)value,
        _ => (byte)((value + 128) / 257),
    };

    private static void Premultiply(Span<byte> rgba)
    {
        int a = rgba[3];
        if (a == 255) return;
        rgba[0] = (byte)((rgba[0] * a + 127) / 255);
        rgba[1] = (byte)((rgba[1] * a + 127) / 255);
        rgba[2] = (byte)((rgba[2] * a + 127) / 255);
    }

    private static readonly uint[] s_crcTable = CrcTable();

    /// <summary>The CRC-32 of ISO 3309 and ITU-T V.42 that PNG chunks carry.</summary>
    internal static uint Crc(ReadOnlySpan<byte> data)
    {
        var table = s_crcTable;
        var crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] CrcTable()
    {
        var table = new uint[256];
        for (var n = 0u; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    [DoesNotReturn]
    private static void Fail(string message) => throw new InvalidDataException(message);
}
