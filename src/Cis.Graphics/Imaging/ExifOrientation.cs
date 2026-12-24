using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Cis.Graphics;

/// <summary>
/// The orientation a camera writes beside a picture's pixels (tag 0x0112 of its Exif data): how the stored picture is to
/// be turned to show it upright. Phones store what the sensor saw and say here how they were held.
/// </summary>
/// <remarks>
/// Orientations are the tag's own numbers: 1 is as stored, 2 mirrored left to right, 3 turned halfway round, 4 mirrored
/// top to bottom, 5 rows for columns, 6 turned a quarter clockwise, 7 rows for columns across the other diagonal, 8
/// turned a quarter counterclockwise; 5 to 8 swap the width and the height. What data counts was checked against
/// Chromium, case by case (<c>ExifOrientationTests</c>).
/// </remarks>
internal static class ExifOrientation
{
    /// <summary>The orientation of a picture that says none.</summary>
    public const int Stored = 1;

    private const int EntryLength = 12;
    private const ushort Tag = 0x0112, Short = 3;

    /// <summary>Whether a JPEG's APP1 segment is Exif (it may be XMP): <c>Exif</c>, a zero and a byte of padding, then the data.</summary>
    public static bool IsExif(ReadOnlySpan<byte> segment) => segment.Length > 6 && segment.StartsWith("Exif\0"u8);

    /// <summary>The orientation an Exif segment (<see cref="IsExif"/>) gives.</summary>
    public static int ReadSegment(ReadOnlySpan<byte> segment) => Read(segment[6..]);

    /// <summary>
    /// The orientation Exif data (a TIFF header and its directories, in either byte order) gives: the first entry of the
    /// first directory that is one, a single 16-bit number from 1 to 8. Never fails: data that is malformed, or cut off
    /// before the entry, gives <see cref="Stored"/>. It looks at each entry of one directory once, 65535 at most.
    /// </summary>
    public static int Read(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8) return Stored;
        var little = tiff[0] == 'I' && tiff[1] == 'I';
        if (!little && !(tiff[0] == 'M' && tiff[1] == 'M')) return Stored;
        if (ReadUInt16(tiff[2..], little) != 42) return Stored;
        var offset = little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]) : BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]);
        if (offset > (uint)(tiff.Length - 2)) return Stored;
        var directory = tiff[(int)offset..];
        int count = ReadUInt16(directory, little);
        directory = directory[2..];
        for (; count > 0 && directory.Length >= EntryLength; count--, directory = directory[EntryLength..])
        {
            if (ReadUInt16(directory, little) != Tag || ReadUInt16(directory[2..], little) != Short) continue;
            var values = little ? BinaryPrimitives.ReadUInt32LittleEndian(directory[4..]) : BinaryPrimitives.ReadUInt32BigEndian(directory[4..]);
            int orientation = ReadUInt16(directory[8..], little);
            if (values == 1 && orientation is >= 1 and <= 8) return orientation;
        }
        return Stored;
    }

    /// <summary>The size of a picture of <paramref name="width"/> by <paramref name="height"/> stored pixels once turned.</summary>
    public static (int Width, int Height) Turn(int width, int height, int orientation) => orientation >= 5 ? (height, width) : (width, height);

    /// <summary>The picture of <paramref name="pixels"/> (RGBA8, not copied) turned as <paramref name="orientation"/> says.</summary>
    public static Bitmap Turn(byte[] pixels, int width, int height, int orientation)
    {
        if (orientation == Stored) return Bitmap.Adopt(width, height, pixels);
        var turned = GC.AllocateUninitializedArray<byte>(pixels.Length);
        Turn(pixels, turned, width, height, orientation);
        (width, height) = Turn(width, height, orientation);
        return Bitmap.Adopt(width, height, turned);
    }

    /// <summary>
    /// Moves the pixels of a picture of <paramref name="width"/> by <paramref name="height"/> to where
    /// <paramref name="orientation"/> puts them in <paramref name="turned"/>, which is as long and not the same memory.
    /// </summary>
    public static void Turn(ReadOnlySpan<byte> pixels, Span<byte> turned, int width, int height, int orientation)
    {
        var source = MemoryMarshal.Cast<byte, uint>(pixels)[..(width * height)];
        var target = MemoryMarshal.Cast<byte, uint>(turned)[..source.Length];
        if (orientation < 5)
        {
            for (var y = 0; y < height; y++)
            {
                var row = target.Slice((orientation is 3 or 4 ? height - 1 - y : y) * width, width);
                source.Slice(y * width, width).CopyTo(row);
                if (orientation is 2 or 3) row.Reverse();
            }
            return;
        }
        // Rows become columns: a step right in the source is one down in the target (or up), a step down one right (or
        // left). In squares, whose rows and columns both stay in the cache.
        const int Side = 32;
        var right = orientation is 5 or 6 ? height : -height;
        var down = orientation is 5 or 8 ? 1 : -1;
        var start = (right < 0 ? (width - 1) * height : 0) + (down < 0 ? height - 1 : 0);
        for (var top = 0; top < height; top += Side)
        {
            var bottom = Math.Min(height, top + Side);
            for (var left = 0; left < width; left += Side)
            {
                var length = Math.Min(Side, width - left);
                for (var y = top; y < bottom; y++)
                {
                    var at = start + (left * right) + (y * down);
                    foreach (var pixel in source.Slice((y * width) + left, length))
                    {
                        target[at] = pixel;
                        at += right;
                    }
                }
            }
        }
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);
}
