using System.Buffers.Binary;

namespace Cis.Books.Epub;

/// <summary>
/// The size of an image in a book, read from its header: PNG, JPEG, GIF and WebP. Only the start of the file is
/// needed (see <see cref="PrefixLength"/>); what can't be read gives no size, never an exception.
/// </summary>
internal static class ImageHeaders
{
    /// <summary>
    /// How much of a file is read for its size. A JPEG's size comes after its metadata (EXIF, a color profile), which
    /// can run to hundreds of kilobytes; one whose size comes later still gives none.
    /// </summary>
    public const int PrefixLength = 1 << 20;

    /// <summary>The largest side an image is taken to have; a header that claims more isn't believed.</summary>
    public const int MaxSide = 1 << 15;

    /// <summary>The image's size in pixels, if <paramref name="data"/> (the start of the file) gives one in a format read here.</summary>
    public static (int Width, int Height)? TryReadSize(ReadOnlySpan<byte> data)
    {
        var size = Png(data) ?? Jpeg(data) ?? Gif(data) ?? WebP(data);
        return size is var (width, height) && width is > 0 and <= MaxSide && height is > 0 and <= MaxSide ? size : null;
    }

    private static (int, int)? Png(ReadOnlySpan<byte> data)
    {
        // The signature, then IHDR first: its length (13), its type, then the width and height, big-endian.
        ReadOnlySpan<byte> signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10];
        if (data.Length < 24 || !data[..8].SequenceEqual(signature) || !data[12..16].SequenceEqual("IHDR"u8)) return null;
        return Side(BinaryPrimitives.ReadUInt32BigEndian(data[16..]), BinaryPrimitives.ReadUInt32BigEndian(data[20..]));
    }

    private static (int, int)? Gif(ReadOnlySpan<byte> data)
    {
        if (data.Length < 10 || !(data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8))) return null;
        return (BinaryPrimitives.ReadUInt16LittleEndian(data[6..]), BinaryPrimitives.ReadUInt16LittleEndian(data[8..]));
    }

    private static (int, int)? Jpeg(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) return null;
        // Segments one after another, each a marker and (but for a few) a big-endian length that counts itself; the
        // size is in the first start-of-frame segment.
        var i = 2;
        while (i + 4 <= data.Length)
        {
            if (data[i] != 0xFF)
            {
                return null;
            }
            var marker = data[i + 1];
            if (marker == 0xFF)
            {
                // Fill bytes before a marker.
                i++;
                continue;
            }
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                i += 2;
                continue;
            }
            if (marker is 0xD9 or 0xDA) return null;
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(i + 2)..]);
            if (length < 2) return null;
            // Start of frame: 0xC0–0xCF but for the huffman (C4), arithmetic-conditioning (CC) and JPG (C8) markers.
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                if (i + 9 > data.Length || length < 7) return null;
                // Precision, then height, then width.
                return (BinaryPrimitives.ReadUInt16BigEndian(data[(i + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(i + 5)..]));
            }
            i += 2 + length;
        }
        return null;
    }

    private static (int, int)? WebP(ReadOnlySpan<byte> data)
    {
        if (data.Length < 30 || !data[..4].SequenceEqual("RIFF"u8) || !data[8..12].SequenceEqual("WEBP"u8)) return null;
        var chunk = data[12..16];
        if (chunk.SequenceEqual("VP8X"u8))
        {
            // The canvas: 24-bit little-endian sizes, each one less than it.
            return ((data[24] | (data[25] << 8) | (data[26] << 16)) + 1, (data[27] | (data[28] << 8) | (data[29] << 16)) + 1);
        }
        if (chunk.SequenceEqual("VP8 "u8))
        {
            // A key frame's start code, then 14-bit sizes.
            if (data[23] != 0x9D || data[24] != 0x01 || data[25] != 0x2A) return null;
            return (BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) & 0x3FFF);
        }
        if (chunk.SequenceEqual("VP8L"u8))
        {
            // The signature byte, then 14-bit sizes, each one less than it, packed.
            if (data[20] != 0x2F) return null;
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..]);
            return ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }
        return null;
    }

    private static (int, int)? Side(uint width, uint height) => width <= int.MaxValue && height <= int.MaxValue ? ((int)width, (int)height) : null;
}
