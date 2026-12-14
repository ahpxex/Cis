using System.Numerics;
using System.Runtime.InteropServices;

namespace Cis.Platform.MacOS;

/// <summary>Pixels of the screens as the system hands them over, made into a <see cref="Cis.Graphics.Bitmap"/>'s.</summary>
internal static class ScreenPixels
{
    /// <summary>
    /// Writes premultiplied BGRA pixels (CoreVideo's <c>32BGRA</c>: B, G, R, A in memory, rows
    /// <paramref name="sourceStride"/> bytes apart, which may be more than four bytes a pixel) as premultiplied RGBA in
    /// rows of <paramref name="width"/> pixels. Where the source is smaller than the destination the rest is cleared;
    /// where larger, what runs past is cut.
    /// </summary>
    public static void BgraToRgba(ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, int sourceStride, Span<byte> destination, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sourceWidth);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceHeight);
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceStride, sourceWidth * 4);
        if (destination.Length != width * height * 4) throw new ArgumentException("The destination's size does not match the dimensions.", nameof(destination));
        if (sourceHeight > 0 && source.Length < ((sourceHeight - 1) * sourceStride) + (sourceWidth * 4))
            throw new ArgumentException("The source is shorter than its rows.", nameof(source));
        var columns = Math.Min(width, sourceWidth);
        var rows = Math.Min(height, sourceHeight);
        if (columns < width || rows < height) destination.Clear();
        for (var y = 0; y < rows; y++)
        {
            var from = MemoryMarshal.Cast<byte, uint>(source.Slice(y * sourceStride, columns * 4));
            var to = MemoryMarshal.Cast<byte, uint>(destination.Slice(y * width * 4, columns * 4));
            SwapRedBlue(from, to);
        }
    }

    /// <summary>
    /// Swaps the first and third byte of each pixel: read as little-endian words, BGRA is <c>0xAARRGGBB</c> and RGBA
    /// <c>0xAABBGGRR</c>; green and alpha stay.
    /// </summary>
    private static void SwapRedBlue(ReadOnlySpan<uint> from, Span<uint> to)
    {
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var keep = new Vector<uint>(0xFF00FF00);
            var low = new Vector<uint>(0x000000FF);
            var high = new Vector<uint>(0x00FF0000);
            for (; i <= from.Length - Vector<uint>.Count; i += Vector<uint>.Count)
            {
                var pixels = new Vector<uint>(from[i..]);
                var swapped = (pixels & keep) | (Vector.ShiftRightLogical(pixels, 16) & low) | (Vector.ShiftLeft(pixels, 16) & high);
                swapped.CopyTo(to[i..]);
            }
        }
        for (; i < from.Length; i++)
        {
            var pixel = from[i];
            to[i] = (pixel & 0xFF00FF00) | ((pixel >> 16) & 0xFF) | ((pixel & 0xFF) << 16);
        }
    }
}
