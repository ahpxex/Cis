using System.Numerics;
using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Copies CoreVideo pixel buffers (32BGRA, as the player's output and the camera's data output are asked for) into a
/// <see cref="VideoSurface"/>, premultiplying the alpha unless the buffer says it is premultiplied already.
/// </summary>
/// <remarks>
/// Video is nearly always opaque: a row whose every alpha is 255 is copied as it is (checked a vector at a time), and
/// only rows with transparency (HEVC with alpha, which decodes to straight alpha) are premultiplied. Nothing here
/// allocates.
/// </remarks>
internal static unsafe class MacVideo
{
    private static readonly Lazy<(nint Key, nint Premultiplied)> s_alphaMode = new(() => (
        CoreMedia.CoreVideoConstant("kCVImageBufferAlphaChannelModeKey"),
        CoreMedia.CoreVideoConstant("kCVImageBufferAlphaChannelMode_PremultipliedAlpha")));

    /// <summary>
    /// Writes the picture in <paramref name="pixelBuffer"/> (a <c>CVPixelBufferRef</c> of 32BGRA) into
    /// <paramref name="surface"/>. Returns false for a buffer of another format, which it leaves alone. Any thread.
    /// </summary>
    public static bool Write(VideoSurface surface, nint pixelBuffer, TimeSpan timestamp)
    {
        if (CoreMedia.CVPixelBufferGetPixelFormatType(pixelBuffer) != CoreMedia.PixelFormat32Bgra || CoreMedia.CVPixelBufferIsPlanar(pixelBuffer) != 0)
            return false;
        if (CoreMedia.CVPixelBufferLockBaseAddress(pixelBuffer, CoreMedia.LockReadOnly) != 0) return false;
        try
        {
            var source = new Source(
                CoreMedia.CVPixelBufferGetBaseAddress(pixelBuffer),
                (int)CoreMedia.CVPixelBufferGetBytesPerRow(pixelBuffer),
                (int)CoreMedia.CVPixelBufferGetWidth(pixelBuffer),
                (int)CoreMedia.CVPixelBufferGetHeight(pixelBuffer),
                IsPremultiplied(pixelBuffer));
            if (source.Base == 0 || source.Width <= 0 || source.Height <= 0 || source.Stride < source.Width * 4) return false;
            surface.Write(source.Width, source.Height, source, static (pixels, source) => Copy(source.Pixels, source.Stride, pixels, source.Width, source.Height, source.Premultiplied), timestamp);
            return true;
        }
        finally
        {
            _ = CoreMedia.CVPixelBufferUnlockBaseAddress(pixelBuffer, CoreMedia.LockReadOnly);
        }
    }

    /// <summary>
    /// Copies <paramref name="height"/> rows of <paramref name="width"/> BGRA pixels, <paramref name="sourceStride"/>
    /// bytes apart in <paramref name="source"/>, into <paramref name="destination"/> (rows <c>width * 4</c> apart),
    /// premultiplying each row that isn't opaque unless <paramref name="premultiplied"/>.
    /// </summary>
    public static void Copy(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int width, int height, bool premultiplied)
    {
        var rowBytes = width * 4;
        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * rowBytes, rowBytes);
            source.Slice(y * sourceStride, rowBytes).CopyTo(row);
            if (!premultiplied && !IsOpaque(row)) Premultiply(row);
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

    // Only a buffer that says so has premultiplied alpha: CoreVideo's alpha is straight unless attached otherwise.
    private static bool IsPremultiplied(nint pixelBuffer)
    {
        var (key, premultiplied) = s_alphaMode.Value;
        var mode = CoreMedia.CVBufferCopyAttachment(pixelBuffer, key, null);
        if (mode == 0) return false;
        try
        {
            return CoreFoundation.CFEqual(mode, premultiplied) != 0;
        }
        finally
        {
            CoreFoundation.CFRelease(mode);
        }
    }

    private readonly struct Source(nint pixels, int stride, int width, int height, bool premultiplied)
    {
        public readonly nint Base = pixels;
        public readonly int Stride = stride;
        public readonly int Width = width;
        public readonly int Height = height;
        public readonly bool Premultiplied = premultiplied;

        public ReadOnlySpan<byte> Pixels => new((void*)Base, (Stride * (Height - 1)) + (Width * 4));
    }
}
