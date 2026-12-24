using Cis.Graphics;

namespace Cis.Books.Epub;

/// <summary>
/// The size of an image in a book, read from its header, in the formats the app shows (<see cref="ImageDecoder"/>). Only
/// the start of the file is needed (see <see cref="PrefixLength"/>); what can't be read gives no size, never an
/// exception.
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

    /// <summary>The image's size in pixels (an SVG's, in units), if <paramref name="data"/> (the start of the file) gives one in a format read here.</summary>
    public static (int Width, int Height)? TryReadSize(ReadOnlySpan<byte> data) =>
        ImageDecoder.TryReadSize(data, out var width, out var height) && width is > 0 and <= MaxSide && height is > 0 and <= MaxSide ? (width, height) : null;
}
