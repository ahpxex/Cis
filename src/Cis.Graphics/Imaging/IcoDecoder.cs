using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace Cis.Graphics;

/// <summary>
/// Decodes Windows icons and cursors (<c>.ico</c>, <c>.cur</c>): files of one picture at several sizes, each a BMP
/// without its file header or a PNG.
/// </summary>
/// <remarks>
/// The largest picture is decoded, the one of most colors among those (<see cref="Decode"/>), or the one that suits a
/// size (<see cref="DecodeToFit"/>). Data is untrusted: anything that can't be decoded fails with
/// <see cref="InvalidDataException"/>.
/// </remarks>
public static class IcoDecoder
{
    /// <summary>Decodes an icon's largest picture, throwing <see cref="InvalidDataException"/> if it is malformed or larger than <paramref name="maxPixels"/>.</summary>
    public static Bitmap Decode(ReadOnlySpan<byte> ico, int maxPixels = ImageDecoder.DefaultMaxPixels) => DecodeEntry(ico, int.MaxValue, maxPixels);

    /// <summary>
    /// Decodes the picture to draw <paramref name="size"/> pixels wide: the smallest at least that wide, else the
    /// largest. Throws as <see cref="Decode"/> does.
    /// </summary>
    public static Bitmap DecodeToFit(ReadOnlySpan<byte> ico, int size, int maxPixels = ImageDecoder.DefaultMaxPixels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        return DecodeEntry(ico, size, maxPixels);
    }

    /// <summary>Decodes an icon's largest picture; false if it is malformed or larger than <paramref name="maxPixels"/>.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> ico, [NotNullWhen(true)] out Bitmap? bitmap, int maxPixels = ImageDecoder.DefaultMaxPixels)
    {
        try
        {
            bitmap = Decode(ico, maxPixels);
            return true;
        }
        catch (InvalidDataException)
        {
            bitmap = null;
            return false;
        }
    }

    /// <summary>Reads the largest picture's size, as its own header gives it, without decoding it; false if the data doesn't start like an icon.</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> ico, out int width, out int height)
    {
        width = height = 0;
        if (!HasSignature(ico) || !TryFind(ico, int.MaxValue, out var picture)) return false;
        if (PngDecoder.TryReadSize(picture, out width, out height)) return true;
        if (picture.Length < 12) return false;
        width = BinaryPrimitives.ReadInt32LittleEndian(picture[4..]);
        height = BinaryPrimitives.ReadInt32LittleEndian(picture[8..]);
        height = height == int.MinValue ? 0 : Math.Max(1, Math.Abs(height) / 2);
        return width > 0 && height > 0;
    }

    /// <summary>Whether the data starts with an icon's (or cursor's) directory: it has no signature, so its first entry has to make sense too.</summary>
    internal static bool HasSignature(ReadOnlySpan<byte> data) =>
        data.Length >= 6 + 16 && data[0] == 0 && data[1] == 0 && data[2] is 1 or 2 && data[3] == 0 && BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) > 0
        && data[9] == 0 && BinaryPrimitives.ReadUInt32LittleEndian(data[18..]) >= 6 + (16 * (uint)BinaryPrimitives.ReadUInt16LittleEndian(data[4..]));

    private static Bitmap DecodeEntry(ReadOnlySpan<byte> ico, int size, int maxPixels)
    {
        if (!HasSignature(ico)) Fail("The data does not start with an icon's directory.");
        if (!TryFind(ico, size, out var picture)) Fail("The icon has no picture within its data.");
        return PngDecoder.TryReadSize(picture, out _, out _) ? PngDecoder.Decode(picture, maxPixels) : BmpDecoder.DecodeIcon(picture, maxPixels);
    }

    /// <summary>The data of the picture for <paramref name="size"/>, passing over ones said to lie outside the file.</summary>
    private static bool TryFind(ReadOnlySpan<byte> ico, int size, out ReadOnlySpan<byte> picture)
    {
        picture = default;
        var count = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(ico[4..]), (ico.Length - 6) / 16);
        (int Width, int Colors) best = (0, 0);
        for (var i = 0; i < count; i++)
        {
            var entry = ico.Slice(6 + (i * 16), 16);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]), offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
            if (offset >= (uint)ico.Length || length == 0) continue;
            var width = entry[0] == 0 ? 256 : entry[0];
            // A cursor has its hot spot where an icon has its depth.
            var colors = ico[2] == 1 ? BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]) : 0;
            var better = width == best.Width ? colors > best.Colors : best.Width < size ? width > best.Width : width >= size && width < best.Width;
            if (!better && picture.Length > 0) continue;
            best = (width, colors);
            picture = ico.Slice((int)offset, (int)Math.Min(length, (uint)ico.Length - offset));
        }
        return picture.Length > 0;
    }

    [DoesNotReturn]
    private static void Fail(string message) => throw new InvalidDataException(message);
}
