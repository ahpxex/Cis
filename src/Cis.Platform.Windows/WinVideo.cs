using System.Numerics;
using System.Runtime.InteropServices;
using Cis.Graphics;

namespace Cis.Platform.Windows;

/// <summary>
/// Copies pictures Media Foundation gives (BGRA from the media engine, BGRX from a source reader's RGB32) into a
/// <see cref="VideoSurface"/>, opaque: none of them is asked for an alpha channel, and RGB32 leaves the fourth byte
/// unset, so it is set to 255. Nothing here allocates.
/// </summary>
internal static unsafe class WinVideo
{
    /// <summary>
    /// Writes the <paramref name="width"/> x <paramref name="height"/> picture whose first row is at
    /// <paramref name="firstRow"/>, rows <paramref name="pitch"/> bytes apart (negative for one stored bottom-up), into
    /// <paramref name="surface"/>. Any thread.
    /// </summary>
    public static void Write(VideoSurface surface, byte* firstRow, int pitch, int width, int height, TimeSpan timestamp) =>
        surface.Write(width, height, new Source(firstRow, pitch, width, height), static (pixels, source) => source.CopyTo(pixels), timestamp);

    /// <summary>
    /// Copies <paramref name="height"/> rows of <paramref name="width"/> pixels, <paramref name="pitch"/> bytes apart
    /// from <paramref name="firstRow"/>, into <paramref name="destination"/> (rows <c>width * 4</c> apart), opaque.
    /// </summary>
    public static void CopyOpaque(byte* firstRow, int pitch, Span<byte> destination, int width, int height)
    {
        var rowBytes = width * 4;
        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * rowBytes, rowBytes);
            new ReadOnlySpan<byte>(firstRow + ((long)y * pitch), rowBytes).CopyTo(row);
            MakeOpaque(row);
        }
    }

    /// <summary>Sets every alpha of a row of BGRA pixels to 255.</summary>
    public static void MakeOpaque(Span<byte> row)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(row);
        // Alpha is the fourth byte: the high byte of a little-endian word.
        const uint Alpha = 0xFF000000u;
        var i = 0;
        if (Vector.IsHardwareAccelerated && pixels.Length >= Vector<uint>.Count)
        {
            var alphas = new Vector<uint>(Alpha);
            for (; i <= pixels.Length - Vector<uint>.Count; i += Vector<uint>.Count)
            {
                var slice = pixels.Slice(i, Vector<uint>.Count);
                (new Vector<uint>(slice) | alphas).CopyTo(slice);
            }
        }
        for (; i < pixels.Length; i++) pixels[i] |= Alpha;
    }

    private readonly struct Source(byte* firstRow, int pitch, int width, int height)
    {
        private readonly nint _firstRow = (nint)firstRow;

        public void CopyTo(Span<byte> pixels) => CopyOpaque((byte*)_firstRow, pitch, pixels, width, height);
    }
}
