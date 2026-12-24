using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Cis.Graphics;

/// <summary>
/// Decodes GIF images (87a and 89a), interlaced ones included, into <see cref="Bitmap"/>s, and animated ones into
/// <see cref="AnimatedBitmap"/>s: frame placement, disposal, transparency, delays and the loop count of the Netscape
/// extension.
/// </summary>
/// <remarks>
/// <para>
/// Data is untrusted: sizes are checked against a limit before anything is allocated, a frame's LZW data writes no
/// more than the frame's pixels whatever it expands to, and what can't be decoded fails with
/// <see cref="InvalidDataException"/>.
/// </para>
/// <para>
/// Old encoders wrote files the specification has no meaning for; these are read as browsers read them. The picture
/// grows to hold its first frame, and later frames are clipped to it. A background color is not drawn: what no frame
/// covers is transparent. A frame whose data gives fewer pixels than it has leaves the rest transparent. A missing
/// trailer, or bytes that aren't a block, end the file, if a frame came before them.
/// </para>
/// </remarks>
public static class GifDecoder
{
    private const byte Extension = 0x21, ImageDescriptor = 0x2C, Trailer = 0x3B;

    /// <summary>Decodes a GIF's first frame, throwing <see cref="InvalidDataException"/> if it is malformed or larger than <paramref name="maxPixels"/>.</summary>
    public static Bitmap Decode(ReadOnlySpan<byte> gif, int maxPixels = ImageDecoder.DefaultMaxPixels)
    {
        var (width, height, _, frames) = ReadBlocks(gif, maxPixels, stopAfterFirst: true);
        return new AnimationData(gif.ToArray(), width, height, 1, frames, static data => new FrameDecoder(data.File)).DecodeFirst();
    }

    /// <summary>Decodes a GIF's first frame; false if it is malformed or larger than <paramref name="maxPixels"/>.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> gif, [NotNullWhen(true)] out Bitmap? bitmap, int maxPixels = ImageDecoder.DefaultMaxPixels)
    {
        try
        {
            bitmap = Decode(gif, maxPixels);
            return true;
        }
        catch (InvalidDataException)
        {
            bitmap = null;
            return false;
        }
    }

    /// <summary>
    /// Reads the size without decoding: false if the data doesn't start like a GIF. The size is the one the header
    /// gives; decoding a file whose first frame reaches past it gives a larger one.
    /// </summary>
    public static bool TryReadSize(ReadOnlySpan<byte> gif, out int width, out int height)
    {
        width = height = 0;
        if (gif.Length < 10 || !HasSignature(gif)) return false;
        width = BinaryPrimitives.ReadUInt16LittleEndian(gif[6..]);
        height = BinaryPrimitives.ReadUInt16LittleEndian(gif[8..]);
        return width > 0 && height > 0;
    }

    internal static bool HasSignature(ReadOnlySpan<byte> data) => data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8);

    /// <summary>The file's structure, for <see cref="AnimatedBitmap"/>.</summary>
    internal static AnimationData ReadAnimation(ReadOnlySpan<byte> gif, int maxPixels)
    {
        var (width, height, playCount, frames) = ReadBlocks(gif, maxPixels, stopAfterFirst: false);
        return new AnimationData(gif.ToArray(), width, height, playCount, frames, static data => new FrameDecoder(data.File));
    }

    private static (int Width, int Height, int PlayCount, AnimationFrame[] Frames) ReadBlocks(ReadOnlySpan<byte> gif, int maxPixels, bool stopAfterFirst)
    {
        if (gif.Length < 13 || !HasSignature(gif)) Fail("The data does not start with a GIF's header.");
        int width = BinaryPrimitives.ReadUInt16LittleEndian(gif[6..]), height = BinaryPrimitives.ReadUInt16LittleEndian(gif[8..]);
        CheckSize(width, height, maxPixels);
        var flags = gif[10];
        var hasGlobal = (flags & 0x80) != 0;
        var position = 13 + (hasGlobal ? 3 << ((flags & 7) + 1) : 0);
        if (position > gif.Length) Fail("The GIF ends in its color table.");

        var frames = new List<AnimationFrame>();
        // An animation without the loop extension plays once.
        var playCount = 1;
        int milliseconds = 0, transparent = -1;
        var disposal = FrameDisposal.Keep;
        while (true)
        {
            // Files cut off between blocks, or with something else after the last, are shown by every browser.
            var block = position < gif.Length ? gif[position++] : Trailer;
            switch (block)
            {
                case Extension:
                    if (position >= gif.Length) Fail("The GIF ends in an extension.");
                    var label = gif[position++];
                    var content = position;
                    if (label == 0xF9 && gif.Length - position >= 5 && gif[position] >= 4)
                    {
                        var control = gif[position + 1];
                        disposal = ((control >> 2) & 7) switch
                        {
                            2 => FrameDisposal.Clear,
                            // 3 is what the specification says; 4 is what some encoders wrote for it.
                            3 or 4 => FrameDisposal.Previous,
                            _ => FrameDisposal.Keep,
                        };
                        milliseconds = BinaryPrimitives.ReadUInt16LittleEndian(gif[(position + 2)..]) * 10;
                        transparent = (control & 1) != 0 ? gif[position + 4] : -1;
                    }
                    else if (label == 0xFF && gif.Length - position >= 16 && gif[position] == 11
                        && (gif.Slice(position + 1, 11).SequenceEqual("NETSCAPE2.0"u8) || gif.Slice(position + 1, 11).SequenceEqual("ANIMEXTS1.0"u8))
                        && gif[position + 12] >= 3 && (gif[position + 13] & 7) == 1)
                    {
                        // The number of times to repeat after the first play; 0 for ever.
                        var repeats = BinaryPrimitives.ReadUInt16LittleEndian(gif[(position + 14)..]);
                        playCount = repeats == 0 ? 0 : repeats + 1;
                    }
                    position = SkipSubBlocks(gif, content);
                    break;
                case ImageDescriptor:
                    var start = position;
                    if (gif.Length - position < 9) Fail("The GIF ends in an image descriptor.");
                    int x = BinaryPrimitives.ReadUInt16LittleEndian(gif[position..]), y = BinaryPrimitives.ReadUInt16LittleEndian(gif[(position + 2)..]);
                    int w = BinaryPrimitives.ReadUInt16LittleEndian(gif[(position + 4)..]), h = BinaryPrimitives.ReadUInt16LittleEndian(gif[(position + 6)..]);
                    var local = gif[position + 8];
                    position += 9;
                    if (frames.Count == 0)
                    {
                        if (w == 0) w = width;
                        if (h == 0) h = height;
                        (width, height) = (Math.Max(width, x + w), Math.Max(height, y + h));
                    }
                    if (w == 0) w = width;
                    if (h == 0) h = height;
                    if (w == 0 || h == 0) Fail("The GIF has no size.");
                    CheckSize(width, height, maxPixels);
                    CheckSize(w, h, maxPixels);
                    if ((local & 0x80) != 0) position += 3 << ((local & 7) + 1);
                    else if (!hasGlobal) Fail("A GIF frame has no color table.");
                    if (position >= gif.Length) Fail("The GIF ends before a frame's data.");
                    if (gif[position] is < 1 or > 8) Fail("A GIF frame's codes have a size there is none of.");
                    position = SkipSubBlocks(gif, position + 1);
                    if (frames.Count == AnimatedBitmap.MaxFrames) AnimationData.TooManyFrames();
                    // Nothing came before the first frame to go back to.
                    if (frames.Count == 0 && disposal == FrameDisposal.Previous) disposal = FrameDisposal.Clear;
                    frames.Add(new AnimationFrame(x, y, w, h, AnimationFrame.Lasting(milliseconds), disposal, Blends: true)
                    {
                        Offset = start,
                        Length = position - start,
                        Transparent = transparent,
                    });
                    if (stopAfterFirst) return (width, height, playCount, [.. frames]);
                    (milliseconds, transparent, disposal) = (0, -1, FrameDisposal.Keep);
                    break;
                default:
                    if (frames.Count == 0) Fail("The GIF has no image.");
                    return (width, height, playCount, [.. frames]);
            }
        }
    }

    private static void CheckSize(int width, int height, int maxPixels)
    {
        if ((long)width * height > Math.Min(Math.Max(0, maxPixels), Array.MaxLength / 4)) Fail($"The GIF is {width} x {height}, more than the {maxPixels} pixels allowed.");
    }

    /// <summary>The position after the sub-blocks starting at <paramref name="position"/> and the empty one that ends them.</summary>
    private static int SkipSubBlocks(ReadOnlySpan<byte> gif, int position)
    {
        while (true)
        {
            if (position >= gif.Length) Fail("The GIF ends in the middle of a block.");
            var length = gif[position];
            position += 1 + length;
            if (length == 0) return position;
        }
    }

    [DoesNotReturn]
    private static void Fail(string message) => throw new InvalidDataException(message);

    /// <summary>Decodes frames' LZW data; <see cref="AnimationFrame.Offset"/> is where the image descriptor's fields start.</summary>
    private sealed class FrameDecoder(byte[] file) : AnimationFrameDecoder
    {
        private const int MaxCodes = 4096;
        private readonly uint[] _palette = new uint[256];

        // The dictionary: a code's string is its prefix code's followed by its suffix byte.
        private readonly ushort[] _prefixes = new ushort[MaxCodes];
        private readonly byte[] _suffixes = new byte[MaxCodes];
        private readonly byte[] _firsts = new byte[MaxCodes];
        private readonly ushort[] _lengths = new ushort[MaxCodes];

        /// <summary>The frame's palette indices, in the order the data gives them.</summary>
        private byte[] _indices = [];

        public override void Decode(in AnimationFrame frame, Span<byte> pixels)
        {
            var position = frame.Offset + 9;
            var flags = file[frame.Offset + 8];
            ReadPalette(ref position, flags, frame.Transparent);
            var count = frame.Width * frame.Height;
            if (_indices.Length < count) _indices = new byte[count];
            var written = Expand(position, _indices.AsSpan(0, count));

            var output = MemoryMarshal.Cast<byte, uint>(pixels);
            if (written < count) output.Clear();
            if ((flags & 0x40) == 0)
            {
                for (var i = 0; i < written; i++) output[i] = _palette[_indices[i]];
                return;
            }
            // Four passes over the rows: every eighth, the ones between them, then every fourth's and every second's.
            var source = 0;
            for (var pass = 0; pass < 4; pass++)
            {
                var (first, step) = pass switch { 0 => (0, 8), 1 => (4, 8), 2 => (2, 4), _ => (1, 2) };
                for (var y = first; y < frame.Height; y += step)
                {
                    var length = Math.Min(frame.Width, written - source);
                    if (length <= 0) return;
                    var row = output.Slice(y * frame.Width, length);
                    for (var x = 0; x < length; x++) row[x] = _palette[_indices[source + x]];
                    source += length;
                }
            }
        }

        /// <summary>The frame's own colors, else the file's, as RGBA pixels; entries past the table, and the transparent one, are transparent.</summary>
        private void ReadPalette(ref int position, byte flags, int transparent)
        {
            int start, count;
            if ((flags & 0x80) != 0)
            {
                (start, count) = (position, 2 << (flags & 7));
                position += count * 3;
            }
            else
            {
                (start, count) = (13, 2 << (file[10] & 7));
            }
            Array.Clear(_palette, count, 256 - count);
            Span<byte> rgba = stackalloc byte[4];
            rgba[3] = 255;
            for (var i = 0; i < count; i++)
            {
                file.AsSpan(start + (i * 3), 3).CopyTo(rgba);
                _palette[i] = MemoryMarshal.Read<uint>(rgba);
            }
            if (transparent >= 0) _palette[transparent] = 0;
        }

        /// <summary>Expands the LZW data at <paramref name="position"/>; returns how many of <paramref name="indices"/> it gave.</summary>
        private int Expand(int position, Span<byte> indices)
        {
            int minimum = file[position++];
            int clear = 1 << minimum, end = clear + 1, next = end + 1, size = minimum + 1;
            for (var i = 0; i < clear; i++)
            {
                _suffixes[i] = _firsts[i] = (byte)i;
                _lengths[i] = 1;
            }
            var previous = -1;
            var written = 0;
            uint bits = 0;
            var available = 0;
            var blockLeft = 0;
            while (written < indices.Length)
            {
                while (available < size)
                {
                    if (blockLeft == 0)
                    {
                        blockLeft = file[position++];
                        if (blockLeft == 0) return written;
                    }
                    bits |= (uint)file[position++] << available;
                    available += 8;
                    blockLeft--;
                }
                var code = (int)(bits & ((1u << size) - 1));
                bits >>= size;
                available -= size;

                if (code == clear)
                {
                    (next, size, previous) = (end + 1, minimum + 1, -1);
                    continue;
                }
                if (code == end) break;
                if (previous < 0)
                {
                    if (code >= clear) Fail("A GIF frame's data starts with a code that is not a color.");
                    indices[written++] = (byte)code;
                    previous = code;
                    continue;
                }
                if (code > next || (code == next && next == MaxCodes)) Fail("A GIF frame's data has a code not in its dictionary.");
                if (next < MaxCodes)
                {
                    // The new string is the previous one and the first byte of this one (its own, when this is the new one).
                    _prefixes[next] = (ushort)previous;
                    _firsts[next] = _firsts[previous];
                    _suffixes[next] = _firsts[code == next ? previous : code];
                    _lengths[next] = (ushort)(_lengths[previous] + 1);
                    next++;
                    if (next == 1 << size && size < 12) size++;
                }
                Write(code, indices, ref written);
                previous = code;
            }
            return written;
        }

        /// <summary>Writes a code's string, from its end back; what reaches past the frame is dropped.</summary>
        private void Write(int code, Span<byte> indices, ref int written)
        {
            int length = _lengths[code], at = written + length - 1;
            while (at >= indices.Length)
            {
                code = _prefixes[code];
                at--;
            }
            for (var i = at; i >= written; i--)
            {
                indices[i] = _suffixes[code];
                code = _prefixes[code];
            }
            written = at + 1;
        }
    }
}
