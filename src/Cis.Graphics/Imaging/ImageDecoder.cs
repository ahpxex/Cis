using System.Diagnostics.CodeAnalysis;

namespace Cis.Graphics;

/// <summary>The formats <see cref="ImageDecoder"/> reads.</summary>
public enum ImageFormat
{
    /// <summary>Data that starts like none of the formats read here (or like nothing at all).</summary>
    Unknown,

    /// <summary>PNG, animated (APNG) or not.</summary>
    Png,
    Jpeg,

    /// <summary>GIF, animated or not.</summary>
    Gif,

    /// <summary>WebP: lossy, lossless, animated.</summary>
    WebP,
    Bmp,

    /// <summary>A Windows icon or cursor.</summary>
    Ico,
}

/// <summary>
/// Decodes an image in any of the <see cref="ImageFormat"/>s, telling which it is by how the data starts (not by a file
/// name or a media type, which may be wrong).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Decode"/> gives pixels: one picture, whatever the file (the first frame of an animation).
/// <see cref="DecodeImage"/> gives what the file is: an <see cref="AnimatedBitmap"/> for one that moves.
/// </para>
/// <para>
/// Data is untrusted, as each decoder takes it (<see cref="PngDecoder"/>, <see cref="JpegDecoder"/>,
/// <see cref="GifDecoder"/>, <see cref="WebPDecoder"/>, <see cref="BmpDecoder"/>, <see cref="IcoDecoder"/>): anything
/// that can't be decoded, including a format not read here, fails with <see cref="InvalidDataException"/>, or false from
/// the <c>Try</c> methods.
/// </para>
/// </remarks>
public static class ImageDecoder
{
    /// <summary>The default limit on width times height: 32 megapixels, 128 MB decoded.</summary>
    public const int DefaultMaxPixels = 32 << 20;

    /// <summary>Which format <paramref name="data"/> is in, from its first bytes (32 are enough).</summary>
    public static ImageFormat Detect(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])) return ImageFormat.Png;
        // A JPEG's start-of-image marker, then the marker of its first segment.
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return ImageFormat.Jpeg;
        if (GifDecoder.HasSignature(data)) return ImageFormat.Gif;
        if (WebPDecoder.HasSignature(data)) return ImageFormat.WebP;
        if (BmpDecoder.HasSignature(data)) return ImageFormat.Bmp;
        if (IcoDecoder.HasSignature(data)) return ImageFormat.Ico;
        return ImageFormat.Unknown;
    }

    /// <summary>
    /// Decodes an image to pixels, the first frame of an animated one, throwing <see cref="InvalidDataException"/> if it
    /// is in no format read here, malformed, unsupported or larger than <paramref name="maxPixels"/>.
    /// </summary>
    public static Bitmap Decode(ReadOnlySpan<byte> data, int maxPixels = DefaultMaxPixels) => Detect(data) switch
    {
        ImageFormat.Png => PngDecoder.Decode(data, maxPixels),
        ImageFormat.Jpeg => JpegDecoder.Decode(data, maxPixels),
        ImageFormat.Gif => GifDecoder.Decode(data, maxPixels),
        ImageFormat.WebP => WebPDecoder.Decode(data, maxPixels),
        ImageFormat.Bmp => BmpDecoder.Decode(data, maxPixels),
        ImageFormat.Ico => IcoDecoder.Decode(data, maxPixels),
        _ => throw new InvalidDataException("The data is in none of the image formats read here (PNG, JPEG, GIF, WebP, BMP, ICO)."),
    };

    /// <summary>
    /// Decodes an image as what it is: an <see cref="AnimatedBitmap"/> if it has more than one frame, else a
    /// <see cref="Bitmap"/>. Throws as <see cref="Decode"/> does; <paramref name="maxPixels"/> is the limit on one frame.
    /// </summary>
    public static DrawableImage DecodeImage(ReadOnlySpan<byte> data, int maxPixels = DefaultMaxPixels) =>
        AnimatedBitmap.Open(data, maxPixels) ?? (DrawableImage)Decode(data, maxPixels);

    /// <summary>Decodes an image to pixels; false if it is in no format read here, malformed, unsupported or larger than <paramref name="maxPixels"/>.</summary>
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

    /// <summary>Decodes an image as <see cref="DecodeImage"/> does; false where that throws.</summary>
    public static bool TryDecodeImage(ReadOnlySpan<byte> data, [NotNullWhen(true)] out DrawableImage? image, int maxPixels = DefaultMaxPixels)
    {
        try
        {
            image = DecodeImage(data, maxPixels);
            return true;
        }
        catch (InvalidDataException)
        {
            image = null;
            return false;
        }
    }

    /// <summary>
    /// Reads an image's size without decoding it; false if it is in no format read here or its header can't be read
    /// from <paramref name="data"/> (for a JPEG the header may come after other segments, so give more than the start;
    /// an icon's largest picture may be anywhere in it).
    /// </summary>
    public static bool TryReadSize(ReadOnlySpan<byte> data, out int width, out int height)
    {
        switch (Detect(data))
        {
            case ImageFormat.Png:
                return PngDecoder.TryReadSize(data, out width, out height);
            case ImageFormat.Jpeg:
                return JpegDecoder.TryReadSize(data, out width, out height);
            case ImageFormat.Gif:
                return GifDecoder.TryReadSize(data, out width, out height);
            case ImageFormat.WebP:
                return WebPDecoder.TryReadSize(data, out width, out height);
            case ImageFormat.Bmp:
                return BmpDecoder.TryReadSize(data, out width, out height);
            case ImageFormat.Ico:
                return IcoDecoder.TryReadSize(data, out width, out height);
            default:
                width = height = 0;
                return false;
        }
    }
}
