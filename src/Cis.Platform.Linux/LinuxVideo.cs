using System.Numerics;
using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Copies the pictures of GStreamer samples (raw video in <c>BGRA</c>, as the media's <c>appsink</c>s ask for) into a
/// <see cref="VideoSurface"/>, premultiplying the alpha: GStreamer's alpha is straight, and a picture converted from a
/// format without alpha has every alpha at 255.
/// </summary>
/// <remarks>
/// <para>
/// The sinks don't offer video metadata in the allocation query, so the buffers that reach them have GStreamer's
/// default layout: rows of <c>width × 4</c> bytes (already a multiple of four), one after the other. A buffer smaller
/// than that is left alone.
/// </para>
/// <para>
/// Video is nearly always opaque: a row whose every alpha is 255 is copied as it is (checked a vector at a time), and
/// only rows with transparency (VP8 or VP9 with alpha) are premultiplied. Nothing here allocates.
/// </para>
/// </remarks>
internal static unsafe class LinuxVideo
{
    private static ReadOnlySpan<byte> WidthField => "width"u8;
    private static ReadOnlySpan<byte> HeightField => "height"u8;

    /// <summary>The size of the pictures a sample's caps describe, or null when they don't say.</summary>
    public static (int Width, int Height)? SizeOf(nint sample)
    {
        var caps = GStreamer.gst_sample_get_caps(sample);
        if (caps == 0) return null;
        var structure = GStreamer.gst_caps_get_structure(caps, 0);
        if (structure == 0) return null;
        int width, height;
        fixed (byte* widthName = WidthField)
        fixed (byte* heightName = HeightField)
        {
            if (GStreamer.gst_structure_get_int(structure, widthName, &width) == 0 || GStreamer.gst_structure_get_int(structure, heightName, &height) == 0) return null;
        }
        return width > 0 && height > 0 ? (width, height) : null;
    }

    /// <summary>
    /// Writes the BGRA picture of <paramref name="sample"/> into <paramref name="surface"/>, at its buffer's time in its
    /// stream; returns its size, or null for a sample without a picture of the layout expected. Any thread.
    /// </summary>
    public static (int Width, int Height)? Write(VideoSurface surface, nint sample)
    {
        var buffer = GStreamer.gst_sample_get_buffer(sample);
        if (buffer == 0 || SizeOf(sample) is not var (width, height)) return null;
        GStreamer.MapInfo map;
        if (GStreamer.gst_buffer_map(buffer, &map, GStreamer.MapRead) == 0) return null;
        try
        {
            var rowBytes = width * 4;
            if (map.Data is null || (long)map.Size < (long)rowBytes * height) return null;
            surface.Write(width, height, new Source(map.Data, rowBytes, width, height),
                static (pixels, source) => Copy(source.Pixels, source.Stride, pixels, source.Width, source.Height), StreamTime(sample, buffer));
            return (width, height);
        }
        finally
        {
            GStreamer.gst_buffer_unmap(buffer, &map);
        }
    }

    /// <summary>Where a sample's buffer belongs in its stream: its presentation time in its segment's stream time.</summary>
    public static TimeSpan StreamTime(nint sample, nint buffer)
    {
        var pts = GStreamer.BufferHeader(buffer)->Pts;
        if (pts == GStreamer.ClockTimeNone) return TimeSpan.Zero;
        var segment = GStreamer.gst_sample_get_segment(sample);
        var time = segment == 0 ? pts : GStreamer.gst_segment_to_stream_time(segment, GStreamer.FormatTime, pts);
        return time == GStreamer.ClockTimeNone ? Gst.FromNanoseconds((long)pts) : Gst.FromNanoseconds((long)time);
    }

    /// <summary>
    /// Copies <paramref name="height"/> rows of <paramref name="width"/> straight-alpha BGRA pixels,
    /// <paramref name="sourceStride"/> bytes apart in <paramref name="source"/>, into <paramref name="destination"/>
    /// (rows <c>width * 4</c> apart), premultiplying each row that isn't opaque.
    /// </summary>
    public static void Copy(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int width, int height)
    {
        var rowBytes = width * 4;
        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * rowBytes, rowBytes);
            source.Slice(y * sourceStride, rowBytes).CopyTo(row);
            if (!IsOpaque(row)) Premultiply(row);
        }
    }

    /// <summary>Whether every pixel of a BGRA row has alpha 255.</summary>
    public static bool IsOpaque(ReadOnlySpan<byte> row)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(row);
        // Alpha is the fourth byte: the high byte of a little-endian word.
        var mask = BitConverter.IsLittleEndian ? 0xFF000000u : 0x000000FFu;
        var i = 0;
        if (Vector.IsHardwareAccelerated && pixels.Length >= Vector<uint>.Count)
        {
            var masks = new Vector<uint>(mask);
            for (; i <= pixels.Length - Vector<uint>.Count; i += Vector<uint>.Count)
            {
                if (!Vector.EqualsAll(new Vector<uint>(pixels.Slice(i, Vector<uint>.Count)) & masks, masks)) return false;
            }
        }
        for (; i < pixels.Length; i++)
        {
            if ((pixels[i] & mask) != mask) return false;
        }
        return true;
    }

    /// <summary>Premultiplies a row of straight-alpha BGRA pixels in place, rounding to the nearest.</summary>
    public static void Premultiply(Span<byte> row)
    {
        for (var i = 0; i + 3 < row.Length; i += 4)
        {
            var alpha = row[i + 3];
            if (alpha == 255) continue;
            row[i] = Scale(row[i], alpha);
            row[i + 1] = Scale(row[i + 1], alpha);
            row[i + 2] = Scale(row[i + 2], alpha);
        }
    }

    // c * a / 255, rounded: the exact form of the division by 255 for products up to 255 * 255.
    private static byte Scale(byte value, byte alpha)
    {
        var product = (value * alpha) + 128;
        return (byte)((product + (product >> 8)) >> 8);
    }

    private readonly struct Source(byte* pixels, int stride, int width, int height)
    {
        private readonly nint _pixels = (nint)pixels;
        public readonly int Stride = stride;
        public readonly int Width = width;
        public readonly int Height = height;

        public ReadOnlySpan<byte> Pixels => new((void*)_pixels, (Stride * (Height - 1)) + (Width * 4));
    }
}
