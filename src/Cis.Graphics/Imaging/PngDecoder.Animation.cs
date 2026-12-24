using System.Buffers;
using System.Buffers.Binary;

namespace Cis.Graphics;

/// <content>
/// Animated PNG (part of the PNG specification since its third edition): <c>acTL</c> says how many frames there are and
/// how often to play them, an <c>fcTL</c> before each frame's data where the frame goes. The first frame's data is the
/// still image's <c>IDAT</c> if an <c>fcTL</c> comes before it; every other frame's is in <c>fdAT</c> chunks, which are
/// <c>IDAT</c> with a sequence number in front.
/// </content>
public static partial class PngDecoder
{
    private const uint Actl = 0x6163544C, Fctl = 0x6663544C, Fdat = 0x66644154;

    /// <summary>
    /// The animation's structure; null if the image has none, or one that breaks the specification, in which case it is
    /// to be shown as the still image it also is.
    /// </summary>
    internal static AnimationData? ReadAnimation(ReadOnlySpan<byte> png, int maxPixels)
    {
        // What the still image says of the format holds for every frame. Most images aren't animated, so ask that first.
        if (!HasAnimationControl(png)) return null;
        var header = ReadChunks(png, maxPixels, out var compressed, out _);
        ArrayPool<byte>.Shared.Return(compressed);

        var frames = new List<AnimationFrame>();
        int declared = 0, plays = 0, sequence = 0, chunks = 0;
        AnimationFrame? open = null;
        // ReadChunks checked that each chunk is within the data and that an IEND ends them.
        for (var position = 8; ;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png[position..]);
            var type = BinaryPrimitives.ReadUInt32BigEndian(png[(position + 4)..]);
            var data = png.Slice(position + 8, length);
            if (type is Actl or Fctl or Fdat && Crc(png.Slice(position + 4, length + 4)) != BinaryPrimitives.ReadUInt32BigEndian(png[(position + 8 + length)..])) return null;
            switch (type)
            {
                case Actl:
                    if (length != 8 || declared != 0) return null;
                    var count = BinaryPrimitives.ReadUInt32BigEndian(data);
                    if (count is 0 or > AnimatedBitmap.MaxFrames) return null;
                    declared = (int)count;
                    plays = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data[4..]), int.MaxValue);
                    break;
                case Fctl:
                    if (declared == 0 || length != 26 || BinaryPrimitives.ReadUInt32BigEndian(data) != sequence++) return null;
                    if (!Close(frames, open, chunks) || frames.Count == declared) return null;
                    if (ReadFrame(data, header) is not { } frame) return null;
                    open = frame;
                    chunks = 0;
                    break;
                case Idat:
                    // With no fcTL before it the still image isn't a frame.
                    if (open is not { } first || frames.Count > 0) break;
                    if (chunks++ == 0) open = first with { Offset = position };
                    if ((first.X, first.Y, first.Width, first.Height) != (0, 0, header.Width, header.Height)) return null;
                    break;
                case Fdat:
                    if (open is not { } current || length < 4 || BinaryPrimitives.ReadUInt32BigEndian(data) != sequence++) return null;
                    if (chunks == 0) open = current with { Offset = position };
                    else if (BinaryPrimitives.ReadUInt32BigEndian(png[(current.Offset + 4)..]) != Fdat) return null;
                    chunks++;
                    break;
                case Iend:
                    if (!Close(frames, open, chunks) || frames.Count != declared) return null;
                    if (frames[0].Disposal == FrameDisposal.Previous) frames[0] = frames[0] with { Disposal = FrameDisposal.Clear };
                    return new AnimationData(png.ToArray(), header.Width, header.Height, plays, [.. frames], data => new FrameDecoder(data.File, header.ForFrames()));
                default:
                    break;
            }
            position += 12 + length;
        }
    }

    /// <summary>Whether an <c>acTL</c> chunk comes before the image data, walking the chunks only as far as the data has them whole.</summary>
    private static bool HasAnimationControl(ReadOnlySpan<byte> png)
    {
        long position = 8;
        while (png.Length - position >= 12)
        {
            var type = BinaryPrimitives.ReadUInt32BigEndian(png[((int)position + 4)..]);
            if (type == Actl) return true;
            if (type is Idat or Iend) return false;
            position += 12L + BinaryPrimitives.ReadUInt32BigEndian(png[(int)position..]);
        }
        return false;
    }

    /// <summary>Adds a frame whose chunks have all been read; false if it had none.</summary>
    private static bool Close(List<AnimationFrame> frames, AnimationFrame? open, int chunks)
    {
        if (open is not { } frame) return true;
        if (chunks == 0) return false;
        frames.Add(frame with { Length = chunks });
        return true;
    }

    private static AnimationFrame? ReadFrame(ReadOnlySpan<byte> data, Header header)
    {
        uint width = BinaryPrimitives.ReadUInt32BigEndian(data[4..]), height = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        uint x = BinaryPrimitives.ReadUInt32BigEndian(data[12..]), y = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
        if (width == 0 || height == 0 || (ulong)x + width > (uint)header.Width || (ulong)y + height > (uint)header.Height) return null;
        int numerator = BinaryPrimitives.ReadUInt16BigEndian(data[20..]), denominator = BinaryPrimitives.ReadUInt16BigEndian(data[22..]);
        if (data[24] > 2 || data[25] > 1) return null;
        var milliseconds = (int)((numerator * 1000L) / (denominator == 0 ? 100 : denominator));
        var disposal = data[24] switch { 1 => FrameDisposal.Clear, 2 => FrameDisposal.Previous, _ => FrameDisposal.Keep };
        return new AnimationFrame((int)x, (int)y, (int)width, (int)height, AnimationFrame.Lasting(milliseconds), disposal, Blends: data[25] == 1);
    }

    private sealed class FrameDecoder(byte[] file, Header header) : AnimationFrameDecoder
    {
        private readonly Inflater _inflate = new();
        private readonly byte[] _current = new byte[RowLength(header) + 1];
        private readonly byte[] _previous = new byte[RowLength(header) + 1];
        private byte[] _compressed = [];

        public override void Decode(in AnimationFrame frame, Span<byte> pixels)
        {
            var total = Gather(frame, []);
            if (_compressed.Length < total) _compressed = new byte[total];
            Gather(frame, _compressed);
            (header.Width, header.Height) = (frame.Width, frame.Height);
            _inflate.Start(_compressed, total);
            DecodeRows(header, _inflate, pixels, _current, _previous);
        }

        /// <summary>Copies the frame's chunks' data one after another into <paramref name="output"/>, unless it is empty; returns how much there is.</summary>
        private int Gather(in AnimationFrame frame, Span<byte> output)
        {
            var total = 0;
            var position = frame.Offset;
            for (var chunk = 0; chunk < frame.Length;)
            {
                var length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(position));
                var type = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(position + 4));
                // Other chunks may come between a frame's.
                if (type is Idat or Fdat)
                {
                    var skip = type == Fdat ? 4 : 0;
                    if (output.Length > 0) file.AsSpan(position + 8 + skip, length - skip).CopyTo(output[total..]);
                    total += length - skip;
                    chunk++;
                }
                position += 12 + length;
            }
            return total;
        }
    }
}
