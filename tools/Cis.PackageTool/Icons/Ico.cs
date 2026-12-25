using System.Buffers.Binary;

namespace Cis.PackageTool;

/// <summary>
/// Windows's icon container: a directory of entries (each with its size, bits per pixel, length and offset), then
/// the images, little-endian. An image is a PNG file or a bitmap as a <c>BITMAPINFOHEADER</c> describes it.
/// </summary>
internal static class Ico
{
    private const int DirectoryLength = 6;
    private const int EntryLength = 16;
    private const int BitmapHeaderLength = 40;

    /// <summary>
    /// An image as a 32-bit bitmap: the header (with the height doubled, as an icon's counts its mask), the colors
    /// as straight-alpha BGRA rows from the bottom up, then the 1-bit mask, set where the image is fully see-through,
    /// its rows also from the bottom and each padded to four bytes. Windows draws by the alpha; the mask is for
    /// whatever reads the image without it.
    /// </summary>
    public static byte[] Bitmap(int pixels, ReadOnlySpan<byte> rgba)
    {
        var maskStride = ((pixels + 31) / 32) * 4;
        var colorLength = pixels * pixels * 4;
        var bytes = new byte[BitmapHeaderLength + colorLength + (maskStride * pixels)];
        var header = bytes.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(header, BitmapHeaderLength);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], pixels);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], pixels * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header[12..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[14..], 32);
        // Compression BI_RGB (0), then the image's length; resolution and palette stay 0.
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], colorLength + (maskStride * pixels));
        var colors = bytes.AsSpan(BitmapHeaderLength, colorLength);
        var mask = bytes.AsSpan(BitmapHeaderLength + colorLength);
        for (var y = 0; y < pixels; y++)
        {
            var row = pixels - 1 - y;
            for (var x = 0; x < pixels; x++)
            {
                var from = ((y * pixels) + x) * 4;
                var to = ((row * pixels) + x) * 4;
                colors[to] = rgba[from + 2];
                colors[to + 1] = rgba[from + 1];
                colors[to + 2] = rgba[from];
                colors[to + 3] = rgba[from + 3];
                if (rgba[from + 3] == 0) mask[(row * maskStride) + (x / 8)] |= (byte)(0x80 >> (x % 8));
            }
        }
        return bytes;
    }

    public static byte[] Write(IEnumerable<(int Pixels, byte[] Image)> entries)
    {
        var list = entries.ToList();
        var bytes = new byte[DirectoryLength + (EntryLength * list.Count) + list.Sum(e => e.Image.Length)];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), checked((ushort)list.Count));
        var at = DirectoryLength + (EntryLength * list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            var (pixels, image) = list[i];
            if (pixels is < 1 or > 256) throw new PackageException($"an icon image of {pixels} pixels doesn't fit an ico entry");
            var entry = bytes.AsSpan(DirectoryLength + (EntryLength * i), EntryLength);
            // Width and height, where 0 stands for 256; no palette; one plane of 32 bits.
            entry[0] = entry[1] = (byte)(pixels & 0xFF);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[4..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[6..], 32);
            BinaryPrimitives.WriteInt32LittleEndian(entry[8..], image.Length);
            BinaryPrimitives.WriteInt32LittleEndian(entry[12..], at);
            image.CopyTo(bytes, at);
            at += image.Length;
        }
        return bytes;
    }
}
