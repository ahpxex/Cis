using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace Cis.Graphics;

/// <summary>
/// Decodes JPEG images into <see cref="Bitmap"/>s: baseline and extended sequential, and progressive, Huffman-coded,
/// eight bits per sample; gray, YCbCr or RGB, and CMYK; any whole-number chroma subsampling; restart intervals.
/// </summary>
/// <remarks>
/// <para>
/// The arithmetic follows libjpeg's defaults (the accurate integer inverse DCT, triangular "fancy" upsampling of
/// chroma subsampled by two, and its fixed-point YCbCr conversion), so an image decodes to the same pixels as in
/// libjpeg and the many programs built on it. Samples are taken as sRGB: color profiles are ignored, as is the other
/// metadata but for the orientation.
/// </para>
/// <para>
/// A phone's photo is stored as its sensor lay and says in its Exif data how to turn it. It is turned here, as browsers
/// do, so the size and the pixels are those of the picture upright; the pixels are the stored ones, moved. The first Exif
/// segment before the image's data counts, and one that is malformed is as good as none: it never fails the picture.
/// Pass <c>applyOrientation: false</c> for the picture as stored.
/// </para>
/// <para>
/// Data is untrusted. The image's size is checked against a limit before anything is allocated, and the work its scans
/// can ask for is bounded by its size (progressive scans may go over each coefficient only so many times). Anything
/// malformed fails the whole image with <see cref="InvalidDataException"/>: unknown or misplaced markers, tables that
/// don't add up, scans that name what the frame doesn't have, data that ends early, a missing restart marker. Lossless,
/// hierarchical, arithmetic-coded and 12-bit images, and YCCK, aren't supported, and fail the same way.
/// </para>
/// </remarks>
public static partial class JpegDecoder
{
    /// <summary>The most pixels an image may have unless the caller says otherwise: 32 Mi (some 128 MiB decoded).</summary>
    public const int DefaultMaxPixels = 32 << 20;

    /// <summary>
    /// How many times, at most, the scans of an image may go over each of its coefficients. A progressive image's scans
    /// each cover a band of coefficients at a bit position; libjpeg's progression covers each about three times.
    /// </summary>
    internal const int MaxPasses = 16;

    /// <summary>Decodes a JPEG image, throwing <see cref="InvalidDataException"/> if it is malformed, unsupported or larger than <paramref name="maxPixels"/>.</summary>
    /// <param name="applyOrientation">Whether to turn the picture as its Exif orientation says; false for the pixels as they are stored.</param>
    public static Bitmap Decode(ReadOnlySpan<byte> jpeg, int maxPixels = DefaultMaxPixels, bool applyOrientation = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPixels);
        var decoder = new Decoder(jpeg, maxPixels, applyOrientation);
        return decoder.Run();
    }

    /// <summary>Decodes a JPEG image, or returns false if it is malformed, unsupported or too large.</summary>
    /// <param name="applyOrientation">Whether to turn the picture as its Exif orientation says; false for the pixels as they are stored.</param>
    public static bool TryDecode(ReadOnlySpan<byte> jpeg, [NotNullWhen(true)] out Bitmap? bitmap, int maxPixels = DefaultMaxPixels, bool applyOrientation = true)
    {
        try
        {
            bitmap = Decode(jpeg, maxPixels, applyOrientation);
            return true;
        }
        catch (InvalidDataException)
        {
            bitmap = null;
            return false;
        }
    }

    /// <summary>
    /// Reads an image's size from its frame header, without decoding it; false if no frame header is found before the
    /// data ends (only the start of a file need be given) or it is malformed.
    /// </summary>
    /// <param name="applyOrientation">
    /// Whether the size is the turned picture's, as <see cref="Decode"/> gives it by default. An orientation comes before
    /// the frame header in the files cameras write; one after it counts if it is in the data given.
    /// </param>
    public static bool TryReadSize(ReadOnlySpan<byte> jpeg, out int width, out int height, bool applyOrientation = true)
    {
        width = height = 0;
        var orientation = applyOrientation ? 0 : ExifOrientation.Stored;
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return false;
        var position = 2;
        while (true)
        {
            // Fill bytes (0xFF repeated) may come before a marker.
            if (position >= jpeg.Length || jpeg[position] != 0xFF) break;
            while (position < jpeg.Length && jpeg[position] == 0xFF) position++;
            if (position >= jpeg.Length) break;
            var marker = jpeg[position++];
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) continue;
            if (marker is 0xD9 or 0xDA) break;
            if (position + 2 > jpeg.Length) break;
            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[position..]);
            if (length < 2) break;
            if (IsFrameMarker(marker) && width == 0)
            {
                if (position + 7 > jpeg.Length || length < 8) return false;
                height = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(position + 3)..]);
                width = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(position + 5)..]);
                if (width == 0 || height == 0) return false;
            }
            else if (marker == 0xE1 && orientation == 0 && position + length <= jpeg.Length && jpeg.Slice(position + 2, length - 2) is var segment && ExifOrientation.IsExif(segment))
            {
                orientation = ExifOrientation.ReadSegment(segment);
            }
            // The frame header is all there is to wait for, once the orientation is known (or not wanted).
            if (width > 0 && orientation != 0) break;
            position += length;
        }
        (width, height) = ExifOrientation.Turn(width, height, orientation);
        return width > 0;
    }

    /// <summary>Whether <paramref name="marker"/> starts a frame (SOF0 to SOF15, which leave out DHT, JPG and DAC).</summary>
    private static bool IsFrameMarker(byte marker) => marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC);

    [DoesNotReturn]
    private static void Fail(string message) => throw new InvalidDataException(message);

    /// <summary>A component of the frame, and what decoding it keeps.</summary>
    private sealed class Component
    {
        public required int Id;
        public required int H;
        public required int V;
        public required int QuantIndex;

        /// <summary>The quantization table, in natural order, taken when the component's first scan starts (as libjpeg does).</summary>
        public int[]? Quant;

        /// <summary>The component's samples at its own resolution (before upsampling): its width and height.</summary>
        public int SampledWidth, SampledHeight;

        /// <summary>The blocks a non-interleaved scan of the component goes through: those holding its samples.</summary>
        public int WidthInBlocks, HeightInBlocks;

        /// <summary>The blocks kept for the component: whole MCUs' worth across and down.</summary>
        public int BlocksPerLine, BlocksPerColumn;

        /// <summary>The decoded samples, <see cref="BlocksPerLine"/> * 8 across.</summary>
        public byte[] Plane = [];

        /// <summary>A progressive image's coefficients, 64 a block in zigzag order, until the last scan.</summary>
        public short[]? Coefficients;

        public int DcPredictor;
        public HuffmanTable? Dc;
        public HuffmanTable? Ac;

        public int PlaneStride => BlocksPerLine * 8;
    }

    /// <summary>How the components turn into color, from the frame and the JFIF and Adobe markers.</summary>
    private enum ColorTransform
    {
        Gray,
        YCbCr,
        Rgb,
        Cmyk,
    }
}
