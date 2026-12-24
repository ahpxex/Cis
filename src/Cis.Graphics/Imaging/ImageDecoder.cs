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

    /// <summary>SVG: shapes rather than pixels (<see cref="SvgImage"/>).</summary>
    Svg,
}

/// <summary>
/// Decodes an image in any of the <see cref="ImageFormat"/>s, telling which it is by how the data starts (not by a file
/// name or a media type, which may be wrong).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Decode"/> gives pixels: one picture, whatever the file (the first frame of an animation, an SVG at the
/// size it says it has). <see cref="DecodeImage"/> gives what the file is: an <see cref="AnimatedBitmap"/> for one that
/// moves, an <see cref="SvgImage"/> for one made of shapes.
/// </para>
/// <para>
/// A photo that says how it was held (the Exif orientation of a JPEG or a PNG) is turned upright, as browsers do it, and
/// its size is that of the turned picture, from every method here. <c>applyOrientation: false</c> gives the picture as it
/// is stored. No other format's is read: Chromium turns no WebP.
/// </para>
/// <para>
/// Data is untrusted, as each decoder takes it (<see cref="PngDecoder"/>, <see cref="JpegDecoder"/>,
/// <see cref="GifDecoder"/>, <see cref="WebPDecoder"/>, <see cref="BmpDecoder"/>, <see cref="IcoDecoder"/>,
/// <see cref="SvgImage"/>): anything that can't be decoded, including a format not read here, fails with
/// <see cref="InvalidDataException"/>, or false from the <c>Try</c> methods.
/// </para>
/// </remarks>
public static class ImageDecoder
{
    /// <summary>The default limit on width times height: 32 megapixels, 128 MB decoded.</summary>
    public const int DefaultMaxPixels = 32 << 20;

    /// <summary>Which format <paramref name="data"/> is in, from its first bytes (32 are enough, but for an SVG with a comment before its picture).</summary>
    public static ImageFormat Detect(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])) return ImageFormat.Png;
        // A JPEG's start-of-image marker, then the marker of its first segment.
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return ImageFormat.Jpeg;
        if (GifDecoder.HasSignature(data)) return ImageFormat.Gif;
        if (WebPDecoder.HasSignature(data)) return ImageFormat.WebP;
        if (BmpDecoder.HasSignature(data)) return ImageFormat.Bmp;
        if (IcoDecoder.HasSignature(data)) return ImageFormat.Ico;
        if (SvgImage.HasSignature(data)) return ImageFormat.Svg;
        return ImageFormat.Unknown;
    }

    /// <summary>
    /// Decodes an image to pixels, the first frame of an animated one, throwing <see cref="InvalidDataException"/> if it
    /// is in no format read here, malformed, unsupported or larger than <paramref name="maxPixels"/>.
    /// </summary>
    /// <param name="applyOrientation">Whether to turn a picture as its Exif orientation says; false for the pixels as they are stored.</param>
    public static Bitmap Decode(ReadOnlySpan<byte> data, int maxPixels = DefaultMaxPixels, bool applyOrientation = true) => Detect(data) switch
    {
        ImageFormat.Png => PngDecoder.Decode(data, maxPixels, applyOrientation),
        ImageFormat.Jpeg => JpegDecoder.Decode(data, maxPixels, applyOrientation),
        ImageFormat.Gif => GifDecoder.Decode(data, maxPixels),
        ImageFormat.WebP => WebPDecoder.Decode(data, maxPixels),
        ImageFormat.Bmp => BmpDecoder.Decode(data, maxPixels),
        ImageFormat.Ico => IcoDecoder.Decode(data, maxPixels),
        ImageFormat.Svg => Rasterize(SvgImage.Decode(data), maxPixels),
        _ => throw new InvalidDataException("The data is in none of the image formats read here (PNG, JPEG, GIF, WebP, BMP, ICO, SVG)."),
    };

    private static Bitmap Rasterize(SvgImage image, int maxPixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPixels);
        var (width, height) = PixelSize(image.NaturalSize);
        if ((long)width * height > Math.Min(maxPixels, DefaultMaxPixels)) throw new InvalidDataException($"The SVG is {width} x {height}, more than the {maxPixels} pixels allowed.");
        return image.Rasterize(width, height);
    }

    /// <summary>The whole pixels an SVG's size takes.</summary>
    private static (int Width, int Height) PixelSize(Size size) => (Math.Max(1, (int)MathF.Ceiling(size.Width)), Math.Max(1, (int)MathF.Ceiling(size.Height)));

    /// <summary>
    /// Decodes an image as what it is: an <see cref="AnimatedBitmap"/> if it has more than one frame, an
    /// <see cref="SvgImage"/> if it is made of shapes, else a <see cref="Bitmap"/>. Throws as <see cref="Decode"/> does;
    /// <paramref name="maxPixels"/> is the limit on one frame, and an SVG has none, as it has no pixels.
    /// </summary>
    /// <param name="applyOrientation">Whether to turn a picture as its Exif orientation says; false for the pixels as they are stored.</param>
    public static DrawableImage DecodeImage(ReadOnlySpan<byte> data, int maxPixels = DefaultMaxPixels, bool applyOrientation = true) =>
        Detect(data) == ImageFormat.Svg ? SvgImage.Decode(data) : AnimatedBitmap.Open(data, maxPixels, applyOrientation) ?? (DrawableImage)Decode(data, maxPixels, applyOrientation);

    /// <summary>Decodes an image to pixels; false if it is in no format read here, malformed, unsupported or larger than <paramref name="maxPixels"/>.</summary>
    /// <param name="applyOrientation">Whether to turn a picture as its Exif orientation says; false for the pixels as they are stored.</param>
    public static bool TryDecode(ReadOnlySpan<byte> data, [NotNullWhen(true)] out Bitmap? bitmap, int maxPixels = DefaultMaxPixels, bool applyOrientation = true)
    {
        try
        {
            bitmap = Decode(data, maxPixels, applyOrientation);
            return true;
        }
        catch (InvalidDataException)
        {
            bitmap = null;
            return false;
        }
    }

    /// <summary>Decodes an image as <see cref="DecodeImage"/> does; false where that throws.</summary>
    /// <param name="applyOrientation">Whether to turn a picture as its Exif orientation says; false for the pixels as they are stored.</param>
    public static bool TryDecodeImage(ReadOnlySpan<byte> data, [NotNullWhen(true)] out DrawableImage? image, int maxPixels = DefaultMaxPixels, bool applyOrientation = true)
    {
        try
        {
            image = DecodeImage(data, maxPixels, applyOrientation);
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
    /// <param name="applyOrientation">Whether to turn a picture as its Exif orientation says; false for the pixels as they are stored.</param>
    public static bool TryReadSize(ReadOnlySpan<byte> data, out int width, out int height, bool applyOrientation = true)
    {
        switch (Detect(data))
        {
            case ImageFormat.Png:
                return PngDecoder.TryReadSize(data, out width, out height, applyOrientation);
            case ImageFormat.Jpeg:
                return JpegDecoder.TryReadSize(data, out width, out height, applyOrientation);
            case ImageFormat.Gif:
                return GifDecoder.TryReadSize(data, out width, out height);
            case ImageFormat.WebP:
                return WebPDecoder.TryReadSize(data, out width, out height);
            case ImageFormat.Bmp:
                return BmpDecoder.TryReadSize(data, out width, out height);
            case ImageFormat.Ico:
                return IcoDecoder.TryReadSize(data, out width, out height);
            case ImageFormat.Svg when SvgImage.TryReadSize(data, out var size):
                (width, height) = PixelSize(size);
                return true;
            default:
                width = height = 0;
                return false;
        }
    }
}
