using System.Diagnostics.CodeAnalysis;

namespace Cis.Graphics;

/// <summary>The formats <see cref="ImageDecoder"/> reads.</summary>
public enum ImageFormat
{
    /// <summary>Data that starts like none of the formats read here (or like nothing at all).</summary>
    Unknown,
    Png,
    Jpeg,
}

/// <summary>
/// Decodes an image in any of the <see cref="ImageFormat"/>s, telling which it is by how the data starts (not by a file
/// name or a media type, which may be wrong).
/// </summary>
/// <remarks>
/// Data is untrusted, as each decoder takes it (<see cref="PngDecoder"/>, <see cref="JpegDecoder"/>): anything that
/// can't be decoded, including a format not read here, fails with <see cref="InvalidDataException"/>, or false from the
/// <c>Try</c> methods.
/// </remarks>
public static class ImageDecoder
{
    /// <summary>The default limit on width times height: 32 megapixels, 128 MB decoded.</summary>
    public const int DefaultMaxPixels = 32 << 20;

    /// <summary>Which format <paramref name="data"/> is in, from its first bytes (eight are enough).</summary>
    public static ImageFormat Detect(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])) return ImageFormat.Png;
        // A JPEG's start-of-image marker, then the marker of its first segment.
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return ImageFormat.Jpeg;
        return ImageFormat.Unknown;
    }

    /// <summary>
    /// Decodes an image, throwing <see cref="InvalidDataException"/> if it is in no format read here, malformed,
    /// unsupported or larger than <paramref name="maxPixels"/>.
    /// </summary>
    public static Bitmap Decode(ReadOnlySpan<byte> data, int maxPixels = DefaultMaxPixels) => Detect(data) switch
    {
        ImageFormat.Png => PngDecoder.Decode(data, maxPixels),
        ImageFormat.Jpeg => JpegDecoder.Decode(data, maxPixels),
        _ => throw new InvalidDataException("The data is in none of the image formats read here (PNG, JPEG)."),
    };

    /// <summary>Decodes an image; false if it is in no format read here, malformed, unsupported or larger than <paramref name="maxPixels"/>.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> data, [NotNullWhen(true)] out Bitmap? bitmap, int maxPixels = DefaultMaxPixels)
    {
        try
        {
            bitmap = Decode(data, maxPixels);
            return true;
        }
        catch (InvalidDataException)
        {
            bitmap = null;
            return false;
        }
    }

    /// <summary>
    /// Reads an image's size without decoding it; false if it is in no format read here or its header can't be read
    /// from <paramref name="data"/> (for a JPEG the header may come after other segments, so give more than the start).
    /// </summary>
    public static bool TryReadSize(ReadOnlySpan<byte> data, out int width, out int height)
    {
        switch (Detect(data))
        {
            case ImageFormat.Png:
                return PngDecoder.TryReadSize(data, out width, out height);
            case ImageFormat.Jpeg:
                return JpegDecoder.TryReadSize(data, out width, out height);
            default:
                width = height = 0;
                return false;
        }
    }
}
