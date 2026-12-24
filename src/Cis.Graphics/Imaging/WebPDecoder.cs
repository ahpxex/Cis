using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Cis.Graphics;

/// <summary>
/// Decodes WebP images, lossy (with or without an alpha channel) and lossless, into <see cref="Bitmap"/>s, and animated
/// ones into <see cref="AnimatedBitmap"/>s.
/// </summary>
/// <remarks>
/// Pixels are libwebp's to the bit, before they are premultiplied. Colors are taken as sRGB: a color profile, like the
/// metadata, is skipped, an Exif orientation included (Chromium turns JPEGs and PNGs by theirs, but no WebP), and so is
/// the background color an animation names (browsers draw none either). Data is untrusted: sizes are checked against a
/// limit before anything is allocated, and what can't be decoded fails with <see cref="InvalidDataException"/>, a file cut
/// short included.
/// </remarks>
public static class WebPDecoder
{
    // Chunks' names, as the numbers they are read as.
    private const uint Vp8 = 0x20385056, Vp8L = 0x4C385056, Vp8X = 0x58385056, Alph = 0x48504C41, Anim = 0x4D494E41, Anmf = 0x464D4E41;

    /// <summary>Decodes a WebP image, the first frame of an animated one, throwing <see cref="InvalidDataException"/> if it is malformed or larger than <paramref name="maxPixels"/>.</summary>
    public static Bitmap Decode(ReadOnlySpan<byte> webp, int maxPixels = ImageDecoder.DefaultMaxPixels) => Read(webp, maxPixels, stopAfterFirst: true).DecodeFirst();

    /// <summary>Decodes a WebP image; false if it is malformed or larger than <paramref name="maxPixels"/>.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> webp, [NotNullWhen(true)] out Bitmap? bitmap, int maxPixels = ImageDecoder.DefaultMaxPixels)
    {
        try
        {
            bitmap = Decode(webp, maxPixels);
            return true;
        }
        catch (InvalidDataException)
        {
            bitmap = null;
            return false;
        }
    }

    /// <summary>Reads the size without decoding, from the file's first 30 bytes; false if they aren't a WebP's.</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> webp, out int width, out int height)
    {
        width = height = 0;
        if (webp.Length < 25 || !HasSignature(webp)) return false;
        var data = webp[20..];
        switch (BinaryPrimitives.ReadUInt32LittleEndian(webp[12..]))
        {
            case Vp8:
                return Vp8Decoder.TryReadSize(data, out width, out height);
            case Vp8L:
                return Vp8LDecoder.TryReadSize(data, out width, out height, out _);
            case Vp8X:
                if (data.Length < 10) return false;
                (width, height) = (ReadUInt24(data[4..]) + 1, ReadUInt24(data[7..]) + 1);
                return true;
            default:
                return false;
        }
    }

    internal static bool HasSignature(ReadOnlySpan<byte> data) => data.Length >= 12 && data.StartsWith("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8);

    /// <summary>The file's structure, for <see cref="AnimatedBitmap"/>.</summary>
    internal static AnimationData ReadAnimation(ReadOnlySpan<byte> webp, int maxPixels) => Read(webp, maxPixels, stopAfterFirst: false);

    private static int ReadUInt24(ReadOnlySpan<byte> data) => data[0] | (data[1] << 8) | (data[2] << 16);

    /// <summary>Reads the chunks: a still image is an animation of one frame, whose data is all there is.</summary>
    private static AnimationData Read(ReadOnlySpan<byte> webp, int maxPixels, bool stopAfterFirst)
    {
        if (!HasSignature(webp)) Fail("The data does not start with a WebP's header.");
        var size = BinaryPrimitives.ReadUInt32LittleEndian(webp[4..]);
        if (size > (uint)(webp.Length - 8)) FailEnd();
        webp = webp[..((int)size + 8)];
        if (webp.Length < 20) FailEnd();
        var type = BinaryPrimitives.ReadUInt32LittleEndian(webp[12..]);
        if (type != Vp8X)
        {
            // The simple formats: the picture and nothing else.
            var picture = FindPicture(webp, 12, webp.Length);
            CheckSize(picture.Width, picture.Height, maxPixels);
            return Still(webp, picture.Width, picture.Height, 12);
        }
        if (webp.Length < 30) FailEnd();
        var animated = (webp[20] & 2) != 0;
        int width = ReadUInt24(webp[24..]) + 1, height = ReadUInt24(webp[27..]) + 1;
        CheckSize(width, height, maxPixels);
        if (!animated)
        {
            var picture = FindPicture(webp, 12, webp.Length);
            if ((picture.Width, picture.Height) != (width, height)) Fail("The WebP's picture is not the size the file says.");
            return Still(webp, width, height, 12);
        }

        var frames = new List<AnimationFrame>();
        var plays = 0;
        for (var position = 12; position < webp.Length;)
        {
            var length = ChunkLength(webp, position, webp.Length);
            var data = webp.Slice(position + 8, length);
            switch (BinaryPrimitives.ReadUInt32LittleEndian(webp[position..]))
            {
                case Anim:
                    if (length < 6) Fail("The WebP's animation has a header too short.");
                    // Four bytes of background color first.
                    plays = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
                    break;
                case Anmf:
                    if (length < 16) Fail("A WebP frame has a header too short.");
                    int x = ReadUInt24(data) * 2, y = ReadUInt24(data[3..]) * 2, w = ReadUInt24(data[6..]) + 1, h = ReadUInt24(data[9..]) + 1;
                    if ((long)x + w > width || (long)y + h > height) Fail("A WebP frame reaches past the picture.");
                    var picture = FindPicture(webp, position + 24, position + 8 + length);
                    if ((picture.Width, picture.Height) != (w, h)) Fail("A WebP frame's picture is not the size the frame says.");
                    if (frames.Count == AnimatedBitmap.MaxFrames) AnimationData.TooManyFrames();
                    frames.Add(new AnimationFrame(x, y, w, h, AnimationFrame.Lasting(ReadUInt24(data[12..])), (data[15] & 1) != 0 ? FrameDisposal.Clear : FrameDisposal.Keep, (data[15] & 2) == 0)
                    {
                        Offset = position + 24,
                        Length = length - 16,
                    });
                    break;
                default:
                    break;
            }
            if (stopAfterFirst && frames.Count == 1) break;
            position += 8 + length + (length & 1);
        }
        if (frames.Count == 0) Fail("The WebP's animation has no frames.");
        return Create(webp, width, height, plays, [.. frames]);
    }

    private static AnimationData Still(ReadOnlySpan<byte> webp, int width, int height, int offset) =>
        Create(webp, width, height, 1, [new AnimationFrame(0, 0, width, height, 0, FrameDisposal.Keep, Blends: false) { Offset = offset, Length = webp.Length - offset }]);

    private static AnimationData Create(ReadOnlySpan<byte> webp, int width, int height, int plays, AnimationFrame[] frames) =>
        new(webp.ToArray(), width, height, plays, frames, static data => new FrameDecoder(data.File));

    private static void CheckSize(int width, int height, int maxPixels)
    {
        if ((long)width * height > Math.Min(Math.Max(0, maxPixels), Array.MaxLength / 4)) Fail($"The WebP is {width} x {height}, more than the {maxPixels} pixels allowed.");
    }

    /// <summary>The length of the data of the chunk at <paramref name="position"/>, which ends by <paramref name="end"/>.</summary>
    private static int ChunkLength(ReadOnlySpan<byte> webp, int position, int end)
    {
        if (end - position < 8) FailEnd();
        var length = BinaryPrimitives.ReadUInt32LittleEndian(webp[(position + 4)..]);
        if (length > (uint)(end - position - 8)) FailEnd();
        return (int)length;
    }

    /// <summary>A picture's chunks: where its data is, its size, and where its alpha is, if it has a chunk of its own.</summary>
    private readonly record struct Picture(bool Lossless, int Offset, int Length, int Width, int Height, int AlphaOffset, int AlphaLength);

    /// <summary>Finds the picture among the chunks from <paramref name="position"/> to <paramref name="end"/>, passing over others.</summary>
    private static Picture FindPicture(ReadOnlySpan<byte> webp, int position, int end)
    {
        int alphaOffset = 0, alphaLength = 0;
        while (position < end)
        {
            var length = ChunkLength(webp, position, end);
            var type = BinaryPrimitives.ReadUInt32LittleEndian(webp[position..]);
            var data = webp.Slice(position + 8, length);
            int width, height;
            switch (type)
            {
                case Alph:
                    (alphaOffset, alphaLength) = (position + 8, length);
                    break;
                case Vp8:
                    if (!Vp8Decoder.TryReadSize(data, out width, out height)) Fail("The WebP's lossy picture has a damaged header.");
                    return new Picture(false, position + 8, length, width, height, alphaOffset, alphaLength);
                case Vp8L:
                    if (!Vp8LDecoder.TryReadSize(data, out width, out height, out _)) Fail("The WebP's lossless picture has a damaged header.");
                    return new Picture(true, position + 8, length, width, height, 0, 0);
                default:
                    break;
            }
            position += 8 + length + (length & 1);
        }
        Fail("The WebP has no picture.");
        return default;
    }

    [DoesNotReturn]
    private static void FailEnd() => Fail("The WebP ends early.");

    [DoesNotReturn]
    private static void Fail(string message) => throw new InvalidDataException(message);

    private sealed class FrameDecoder(byte[] file) : AnimationFrameDecoder
    {
        private Vp8Decoder? _lossy;
        private Vp8LDecoder? _lossless;
        private byte[] _alpha = [];

        public override void Decode(in AnimationFrame frame, Span<byte> pixels)
        {
            var picture = FindPicture(file, frame.Offset, frame.Offset + frame.Length);
            if (picture.Lossless)
            {
                _lossless ??= new Vp8LDecoder();
                var argb = _lossless.Decode(file, picture.Offset, picture.Length, picture.Width, picture.Height, hasHeader: true);
                for (var i = 0; i < argb.Length; i++) Premultiply(pixels.Slice(i * 4, 4), argb[i]);
                return;
            }
            _lossy ??= new Vp8Decoder();
            _lossy.Decode(file, picture.Offset, picture.Length, picture.Width, picture.Height, pixels);
            if (picture.AlphaLength > 0) ApplyAlpha(picture, pixels);
        }

        private static void Premultiply(Span<byte> pixel, uint argb)
        {
            var alpha = argb >> 24;
            uint r = (argb >> 16) & 0xFF, g = (argb >> 8) & 0xFF, b = argb & 0xFF;
            if (alpha != 255) (r, g, b) = (((r * alpha) + 127) / 255, ((g * alpha) + 127) / 255, ((b * alpha) + 127) / 255);
            (pixel[0], pixel[1], pixel[2], pixel[3]) = ((byte)r, (byte)g, (byte)b, (byte)alpha);
        }

        /// <summary>Reads the alpha chunk (a byte a pixel, as it is or as the green of a lossless picture, less a prediction) and multiplies the pixels by it.</summary>
        private void ApplyAlpha(in Picture picture, Span<byte> pixels)
        {
            int width = picture.Width, count = width * picture.Height;
            int flags = file[picture.AlphaOffset], method = flags & 3, filter = (flags >> 2) & 3;
            if (method > 1 || flags >> 6 != 0) Fail("The WebP's alpha is compressed in a way there is none of.");
            if (_alpha.Length < count) _alpha = new byte[count];
            var alpha = _alpha.AsSpan(0, count);
            if (method == 0)
            {
                if (picture.AlphaLength - 1 < count) FailEnd();
                file.AsSpan(picture.AlphaOffset + 1, count).CopyTo(alpha);
            }
            else
            {
                _lossless ??= new Vp8LDecoder();
                var argb = _lossless.Decode(file, picture.AlphaOffset + 1, picture.AlphaLength - 1, width, picture.Height, hasHeader: false);
                for (var i = 0; i < argb.Length; i++) alpha[i] = (byte)(argb[i] >> 8);
            }
            if (filter != 0) Unfilter(alpha, width, filter);

            var rgba = MemoryMarshal.Cast<byte, uint>(pixels);
            for (var i = 0; i < alpha.Length; i++)
            {
                uint a = alpha[i];
                if (a == 255) continue;
                var pixel = pixels.Slice(i * 4, 4);
                if (a == 0)
                {
                    rgba[i] = 0;
                    continue;
                }
                pixel[0] = (byte)(((pixel[0] * a) + 127) / 255);
                pixel[1] = (byte)(((pixel[1] * a) + 127) / 255);
                pixel[2] = (byte)(((pixel[2] * a) + 127) / 255);
                pixel[3] = (byte)a;
            }
        }

        /// <summary>Adds each value to its prediction: the one to the left (1), above (2), or left plus above less the one between them (3).</summary>
        private static void Unfilter(Span<byte> alpha, int width, int filter)
        {
            for (var x = 1; x < width; x++) alpha[x] += alpha[x - 1];
            for (var start = width; start < alpha.Length; start += width)
            {
                var above = alpha.Slice(start - width, width);
                var row = alpha.Slice(start, width);
                row[0] += above[0];
                switch (filter)
                {
                    case 1:
                        for (var x = 1; x < width; x++) row[x] += row[x - 1];
                        break;
                    case 2:
                        for (var x = 1; x < width; x++) row[x] += above[x];
                        break;
                    default:
                        for (var x = 1; x < width; x++) row[x] += (byte)Math.Clamp(row[x - 1] + above[x] - above[x - 1], 0, 255);
                        break;
                }
            }
        }
    }
}
