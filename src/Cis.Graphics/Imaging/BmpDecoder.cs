using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Cis.Graphics;

/// <summary>
/// Decodes BMP images (device-independent bitmaps): 1, 4, 8, 16, 24 and 32 bits a pixel, uncompressed, run-length
/// encoded or with color masks, in every version of the header from OS/2's to Windows' fifth, either way up.
/// </summary>
/// <remarks>
/// Colors are taken as sRGB. The fourth byte of a 32-bit pixel is alpha where the header gives a mask for it (and some
/// pixel uses it: many say so and leave it zero), else unused. A pixel run-length data skips is transparent. Data is
/// untrusted: sizes are checked before anything is allocated, and what can't be decoded, JPEG or PNG inside a BMP
/// included (printers read those), fails with <see cref="InvalidDataException"/>.
/// </remarks>
public static class BmpDecoder
{
    private const int FileHeaderSize = 14;

    private enum Compression
    {
        None = 0,
        RunLength8 = 1,
        RunLength4 = 2,
        Masks = 3,
        AlphaMasks = 6,
    }

    /// <summary>Whether a pixel's fourth byte, where no mask says what it is, is alpha.</summary>
    internal enum UnmaskedAlpha
    {
        /// <summary>No: a file's is unused.</summary>
        Ignored,

        /// <summary>If some pixel's isn't zero: apps write icons and clipboard pictures so, without saying.</summary>
        IfUsed,
    }

    /// <summary>Decodes a BMP file, throwing <see cref="InvalidDataException"/> if it is malformed, unsupported or larger than <paramref name="maxPixels"/>.</summary>
    public static Bitmap Decode(ReadOnlySpan<byte> bmp, int maxPixels = ImageDecoder.DefaultMaxPixels)
    {
        if (bmp.Length < FileHeaderSize + 12 || !bmp.StartsWith("BM"u8)) Fail("The data does not start with a BMP's header.");
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(bmp[10..]);
        // Zero, or a place inside the headers, is no offset: the pixels follow the headers then.
        var pixels = offset > FileHeaderSize && offset <= (uint)bmp.Length ? (int)offset - FileHeaderSize : -1;
        var header = Header.Read(bmp[FileHeaderSize..], maxPixels);
        return DecodePixels(header, bmp[FileHeaderSize..], pixels < header.End ? header.End : pixels, UnmaskedAlpha.Ignored, out _);
    }

    /// <summary>Decodes a BMP file; false if it is malformed, unsupported or larger than <paramref name="maxPixels"/>.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> bmp, [NotNullWhen(true)] out Bitmap? bitmap, int maxPixels = ImageDecoder.DefaultMaxPixels)
    {
        try
        {
            bitmap = Decode(bmp, maxPixels);
            return true;
        }
        catch (InvalidDataException)
        {
            bitmap = null;
            return false;
        }
    }

    /// <summary>
    /// Decodes a bitmap that has no file header, its color table and pixels following its own: what Windows passes
    /// between apps. A 32-bit pixel's fourth byte is alpha where the header says so, or if some pixel's isn't zero, as apps
    /// write it without saying. Throws <see cref="InvalidDataException"/> as <see cref="Decode"/> does.
    /// </summary>
    public static Bitmap DecodeHeaderless(ReadOnlySpan<byte> dib, int maxPixels = ImageDecoder.DefaultMaxPixels)
    {
        var header = Header.Read(dib, maxPixels);
        return DecodePixels(header, dib, header.End, UnmaskedAlpha.IfUsed, out _);
    }

    /// <summary>Reads a BMP file's size without decoding it; false if the data doesn't start like one.</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> bmp, out int width, out int height)
    {
        width = height = 0;
        if (bmp.Length < FileHeaderSize + 12 || !bmp.StartsWith("BM"u8)) return false;
        var dib = bmp[FileHeaderSize..];
        var size = BinaryPrimitives.ReadUInt32LittleEndian(dib);
        if (size == 12)
        {
            width = BinaryPrimitives.ReadUInt16LittleEndian(dib[4..]);
            height = BinaryPrimitives.ReadUInt16LittleEndian(dib[6..]);
        }
        else if (size is >= 16 and <= 124)
        {
            width = BinaryPrimitives.ReadInt32LittleEndian(dib[4..]);
            height = BinaryPrimitives.ReadInt32LittleEndian(dib[8..]);
            if (height == int.MinValue) return false;
            height = Math.Abs(height);
        }
        return width > 0 && height > 0;
    }

    /// <summary>Whether the data starts with a BMP's two letters and a header of a size there is: the letters alone are a common start.</summary>
    internal static bool HasSignature(ReadOnlySpan<byte> data) =>
        data.Length >= FileHeaderSize + 4 && data.StartsWith("BM"u8) && BinaryPrimitives.ReadUInt32LittleEndian(data[FileHeaderSize..]) is 12 or (>= 16 and <= 124);

    /// <summary>
    /// The picture of an icon's bitmap: its upper half in rows; the lower is a mask of one bit a pixel, which says what
    /// is transparent if the pixels have no alpha of their own.
    /// </summary>
    internal static Bitmap DecodeIcon(ReadOnlySpan<byte> dib, int maxPixels)
    {
        var header = Header.Read(dib, int.MaxValue);
        // Both halves are counted in the header's height, though the mask may be missing.
        if (header.Height > 1) header.Height /= 2;
        if ((long)header.Width * header.Height > maxPixels) FailSize(header.Width, header.Height, maxPixels);
        var bitmap = DecodePixels(header, dib, header.End, UnmaskedAlpha.IfUsed, out var hasAlpha);
        if (hasAlpha) return bitmap;
        var stride = Stride(header.Width, 1);
        var start = header.End + ((long)Stride(header.Width, header.Bits) * header.Height);
        if (header.Compression is Compression.RunLength8 or Compression.RunLength4 || start + ((long)stride * header.Height) > dib.Length) return bitmap;
        var pixels = bitmap.Pixels.ToArray();
        for (var y = 0; y < header.Height; y++)
        {
            var row = dib.Slice((int)start + ((header.TopDown ? y : header.Height - 1 - y) * stride), stride);
            for (var x = 0; x < header.Width; x++)
            {
                if ((row[x >> 3] & (0x80 >> (x & 7))) != 0) pixels.AsSpan(((y * header.Width) + x) * 4, 4).Clear();
            }
        }
        return Bitmap.Adopt(header.Width, header.Height, pixels);
    }

    private static int Stride(int width, int bits) => (int)((((long)width * bits) + 31) / 32 * 4);

    /// <summary>What comes before the pixels, checked.</summary>
    private sealed class Header
    {
        public int Width;
        public int Height;
        public bool TopDown;
        public int Bits;
        public Compression Compression;
        public uint Red, Green, Blue, Alpha;

        /// <summary>The color table as RGBA pixels; 256 entries, those past the table transparent.</summary>
        public byte[]? Palette;

        /// <summary>Where the headers, masks and color table end.</summary>
        public int End;

        public static Header Read(ReadOnlySpan<byte> dib, int maxPixels)
        {
            if (dib.Length < 12) Fail("The BMP ends in its header.");
            var size = BinaryPrimitives.ReadUInt32LittleEndian(dib);
            if (size is not (12 or (>= 16 and <= 124)) || size > (uint)dib.Length) Fail("The BMP has a header of a size there is none of.");
            // Fields an older, shorter header doesn't have are zero.
            Span<byte> fields = stackalloc byte[124];
            fields.Clear();
            dib[..(int)size].CopyTo(fields);
            var old = size == 12;
            var header = new Header();
            int width, height, bits, colors;
            uint compression;
            if (old)
            {
                (width, height) = (BinaryPrimitives.ReadUInt16LittleEndian(fields[4..]), BinaryPrimitives.ReadUInt16LittleEndian(fields[6..]));
                (bits, compression, colors) = (BinaryPrimitives.ReadUInt16LittleEndian(fields[10..]), 0, 0);
            }
            else
            {
                (width, height) = (BinaryPrimitives.ReadInt32LittleEndian(fields[4..]), BinaryPrimitives.ReadInt32LittleEndian(fields[8..]));
                (bits, compression) = (BinaryPrimitives.ReadUInt16LittleEndian(fields[14..]), BinaryPrimitives.ReadUInt32LittleEndian(fields[16..]));
                colors = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(fields[32..]), int.MaxValue);
            }
            if (height < 0 && height != int.MinValue) (height, header.TopDown) = (-height, true);
            if (width <= 0 || height <= 0) Fail("The BMP's dimensions are out of range.");
            if ((long)width * height > Math.Max(0, maxPixels)) FailSize(width, height, maxPixels);
            if ((long)width * height > Array.MaxLength / 4) Fail($"The BMP is {width} x {height}, more than an array can hold.");
            if (bits is not (1 or 4 or 8 or 16 or 24 or 32)) Fail($"The BMP has {bits} bits a pixel.");
            var supported = compression switch
            {
                0 => true,
                1 => bits == 8 && !header.TopDown,
                2 => bits == 4 && !header.TopDown,
                // OS/2's second header has other meanings for 3 and up.
                3 or 6 => bits is 16 or 32 && size != 64,
                _ => false,
            };
            if (!supported) Fail($"The BMP is compressed in a way not read here ({compression}, {bits} bits a pixel).");
            (header.Width, header.Height, header.Bits, header.Compression) = (width, height, bits, (Compression)compression);

            var at = (int)size;
            if (header.Compression is Compression.Masks or Compression.AlphaMasks)
            {
                if (size < 52)
                {
                    // The plain header's masks follow it.
                    var count = header.Compression == Compression.AlphaMasks ? 16 : 12;
                    if (dib.Length - at < count) Fail("The BMP ends in its color masks.");
                    dib.Slice(at, count).CopyTo(fields[40..]);
                    if (count == 16) size = 56;
                    at += count;
                }
                header.Red = BinaryPrimitives.ReadUInt32LittleEndian(fields[40..]);
                header.Green = BinaryPrimitives.ReadUInt32LittleEndian(fields[44..]);
                header.Blue = BinaryPrimitives.ReadUInt32LittleEndian(fields[48..]);
                if (size >= 56) header.Alpha = BinaryPrimitives.ReadUInt32LittleEndian(fields[52..]);
            }
            else if (bits == 16)
            {
                (header.Red, header.Green, header.Blue) = (0x7C00, 0x03E0, 0x001F);
            }
            else if (bits == 32)
            {
                (header.Red, header.Green, header.Blue) = (0x00FF0000, 0x0000FF00, 0x000000FF);
                if (size >= 56 && size != 64) header.Alpha = BinaryPrimitives.ReadUInt32LittleEndian(fields[52..]);
            }

            if (bits <= 8)
            {
                var entry = old ? 3 : 4;
                var count = colors is > 0 and <= 256 ? colors : 1 << bits;
                // A table cut short by the pixels, or by the end, has the entries it has.
                count = Math.Min(count, (dib.Length - at) / entry);
                header.Palette = new byte[256 * 4];
                for (var i = 0; i < count; i++)
                {
                    var color = dib.Slice(at + (i * entry), 3);
                    (header.Palette[i * 4], header.Palette[(i * 4) + 1], header.Palette[(i * 4) + 2], header.Palette[(i * 4) + 3]) = (color[2], color[1], color[0], 255);
                }
                at += count * entry;
            }
            else if (colors is > 0 and <= 256 && (long)at + (colors * 4) <= dib.Length)
            {
                // A deeper bitmap may have a table too, for a display with fewer colors.
                at += colors * 4;
            }
            header.End = at;
            return header;
        }
    }

    private static Bitmap DecodePixels(Header header, ReadOnlySpan<byte> dib, int start, UnmaskedAlpha unmasked, out bool hasAlpha)
    {
        hasAlpha = false;
        int width = header.Width, height = header.Height;
        if (header.Compression is Compression.RunLength8 or Compression.RunLength4)
        {
            var runs = new byte[width * height * 4];
            ExpandRuns(header, dib[Math.Min(start, dib.Length)..], runs);
            return Bitmap.Adopt(width, height, runs);
        }
        var stride = Stride(width, header.Bits);
        if ((long)stride * height > dib.Length - start) Fail("The BMP ends before its last row.");
        var rgba = new byte[width * height * 4];
        var alpha = header.Alpha != 0 ? header.Alpha : unmasked == UnmaskedAlpha.IfUsed && header.Bits == 32 ? ~(header.Red | header.Green | header.Blue) : 0;
        for (var y = 0; y < height; y++)
        {
            var row = dib.Slice(start + ((header.TopDown ? y : height - 1 - y) * stride), stride);
            var output = rgba.AsSpan(y * width * 4, width * 4);
            switch (header.Bits)
            {
                case <= 8:
                    for (var x = 0; x < width; x++)
                    {
                        var bit = x * header.Bits;
                        var index = (row[bit >> 3] >> (8 - header.Bits - (bit & 7))) & ((1 << header.Bits) - 1);
                        header.Palette.AsSpan(index * 4, 4).CopyTo(output[(x * 4)..]);
                    }
                    break;
                case 24:
                    for (var x = 0; x < width; x++)
                    {
                        (output[x * 4], output[(x * 4) + 1], output[(x * 4) + 2], output[(x * 4) + 3]) = (row[(x * 3) + 2], row[(x * 3) + 1], row[x * 3], 255);
                    }
                    break;
                default:
                    var (red, green, blue) = (new Channel(header.Red), new Channel(header.Green), new Channel(header.Blue));
                    var alphas = new Channel(alpha);
                    for (var x = 0; x < width; x++)
                    {
                        var value = header.Bits == 16 ? BinaryPrimitives.ReadUInt16LittleEndian(row[(x * 2)..]) : BinaryPrimitives.ReadUInt32LittleEndian(row[(x * 4)..]);
                        output[x * 4] = red.Of(value);
                        output[(x * 4) + 1] = green.Of(value);
                        output[(x * 4) + 2] = blue.Of(value);
                        var a = alpha == 0 ? (byte)255 : alphas.Of(value);
                        output[(x * 4) + 3] = a;
                        hasAlpha |= alpha != 0 && a != 0;
                    }
                    break;
            }
        }
        if (alpha != 0 && !hasAlpha && (header.Alpha == 0 || unmasked == UnmaskedAlpha.Ignored))
        {
            // Every alpha is zero: written by something that didn't mean it.
            for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        }
        return hasAlpha ? Bitmap.FromStraightRgba(width, height, rgba) : Bitmap.Adopt(width, height, rgba);
    }

    /// <summary>The bits of a pixel a mask picks, scaled to eight.</summary>
    private readonly struct Channel(uint mask)
    {
        private readonly int _shift = mask == 0 ? 0 : BitOperations.TrailingZeroCount(mask);
        private readonly uint _largest = mask == 0 ? 0 : mask >> BitOperations.TrailingZeroCount(mask);

        public byte Of(uint pixel) => _largest == 0 ? (byte)0 : (byte)((((ulong)((pixel & mask) >> _shift) * 255) + (_largest / 2)) / _largest);
    }

    /// <summary>
    /// Expands run-length data, from the bottom row up: pairs of a count and a value (two pixels' colors in turn, at four
    /// bits), or a zero and an escape: the end of a row, the end, a step right and up, or that many literal pixels.
    /// </summary>
    private static void ExpandRuns(Header header, ReadOnlySpan<byte> data, byte[] rgba)
    {
        var nibbles = header.Compression == Compression.RunLength4;
        int x = 0, y = 0, at = 0;
        while (true)
        {
            // Files without the end code are read by everyone, once a row's worth has come.
            if (data.Length - at < 2)
            {
                if (at == 0) Fail("The BMP has no pixels.");
                return;
            }
            int count = data[at], value = data[at + 1];
            at += 2;
            if (count > 0)
            {
                for (var i = 0; i < count; i++) Set(header, rgba, ref x, y, nibbles ? (i & 1) == 0 ? value >> 4 : value & 15 : value);
                continue;
            }
            switch (value)
            {
                case 0:
                    (x, y) = (0, y + 1);
                    break;
                case 1:
                    return;
                case 2:
                    if (data.Length - at < 2) Fail("The BMP ends in the middle of a step.");
                    (x, y) = (Math.Min(x + data[at], header.Width), y + data[at + 1]);
                    at += 2;
                    break;
                default:
                    var bytes = nibbles ? (value + 1) / 2 : value;
                    if (data.Length - at < bytes) Fail("The BMP ends in the middle of its pixels.");
                    for (var i = 0; i < value; i++) Set(header, rgba, ref x, y, nibbles ? (i & 1) == 0 ? data[at + (i >> 1)] >> 4 : data[at + (i >> 1)] & 15 : data[at + i]);
                    at += bytes + (bytes & 1);
                    break;
            }
            if (y >= header.Height) return;
        }
    }

    private static void Set(Header header, byte[] rgba, ref int x, int y, int index)
    {
        if (x >= header.Width) return;
        header.Palette.AsSpan(index * 4, 4).CopyTo(rgba.AsSpan((((header.Height - 1 - y) * header.Width) + x) * 4));
        x++;
    }

    [DoesNotReturn]
    private static void FailSize(int width, int height, int maxPixels) => Fail($"The BMP is {width} x {height}, more than the {maxPixels} pixels allowed.");

    [DoesNotReturn]
    private static void Fail(string message) => throw new InvalidDataException(message);
}
