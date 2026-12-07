using System.Buffers;

namespace Cis.Graphics;

/// <summary>
/// An immutable CPU image in premultiplied-alpha RGBA8 (byte order R, G, B, A).
/// </summary>
/// <remarks>
/// Immutable so a scene that references it can be rendered on another thread while the UI thread keeps working.
/// To change an image, create a new <see cref="Bitmap"/>. Renderers upload each instance once and key their GPU
/// copies by <see cref="Id"/>.
/// </remarks>
public sealed class Bitmap
{
    private static int s_nextId;
    private readonly byte[] _pixels;

    /// <param name="premultipliedRgba">Pixel data, <c>width * height * 4</c> bytes, premultiplied alpha; copied.</param>
    public Bitmap(int width, int height, ReadOnlySpan<byte> premultipliedRgba)
        : this(width, height, CopyChecked(width, height, premultipliedRgba))
    {
    }

    private Bitmap(int width, int height, byte[] ownedPixels)
    {
        Width = width;
        Height = height;
        _pixels = ownedPixels;
        Id = Interlocked.Increment(ref s_nextId);
    }

    /// <summary>Process-wide identity, used by renderers to key uploaded textures.</summary>
    public int Id { get; }

    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;

    /// <summary>Premultiplied RGBA8 pixels, row-major with <see cref="Stride"/> bytes per row.</summary>
    public ReadOnlySpan<byte> Pixels => _pixels;

    /// <summary>
    /// Creates a bitmap whose premultiplied RGBA8 pixels are written by <paramref name="fill"/>, without an extra copy.
    /// The span passed to <paramref name="fill"/> starts zeroed (transparent) and must not be kept.
    /// </summary>
    public static Bitmap Create<TState>(int width, int height, TState state, SpanAction<byte, TState> fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        var pixels = Allocate(width, height);
        fill(pixels, state);
        return new Bitmap(width, height, pixels);
    }

    /// <summary>Creates a bitmap from straight-alpha RGBA8 data, premultiplying it.</summary>
    public static Bitmap FromStraightRgba(int width, int height, ReadOnlySpan<byte> rgba)
    {
        var dst = Allocate(width, height);
        if (rgba.Length != dst.Length)
            throw new ArgumentException("Pixel buffer size does not match the dimensions.", nameof(rgba));
        for (var i = 0; i < dst.Length; i += 4)
        {
            int a = rgba[i + 3];
            dst[i] = (byte)((rgba[i] * a + 127) / 255);
            dst[i + 1] = (byte)((rgba[i + 1] * a + 127) / 255);
            dst[i + 2] = (byte)((rgba[i + 2] * a + 127) / 255);
            dst[i + 3] = (byte)a;
        }
        return new Bitmap(width, height, dst);
    }

    /// <summary>
    /// Takes ownership of <paramref name="premultipliedRgba"/> (exactly <c>width * height * 4</c> bytes) without
    /// copying it; the caller must not touch the array afterwards.
    /// </summary>
    internal static Bitmap Adopt(int width, int height, byte[] premultipliedRgba)
    {
        if (premultipliedRgba.Length != (long)width * height * 4)
            throw new ArgumentException("Pixel buffer size does not match the dimensions.", nameof(premultipliedRgba));
        return new Bitmap(width, height, premultipliedRgba);
    }

    /// <summary>Reads pixel (x, y) as a straight-alpha color.</summary>
    public Color GetPixel(int x, int y)
    {
        var i = (y * Width + x) * 4;
        var a = _pixels[i + 3] / 255f;
        if (a <= 0) return Color.Transparent;
        return new Color(_pixels[i] / 255f / a, _pixels[i + 1] / 255f / a, _pixels[i + 2] / 255f / a, a);
    }

    private static byte[] Allocate(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return new byte[checked(width * height * 4)];
    }

    private static byte[] CopyChecked(int width, int height, ReadOnlySpan<byte> pixels)
    {
        var copy = Allocate(width, height);
        if (pixels.Length != copy.Length)
            throw new ArgumentException("Pixel buffer size does not match the dimensions.", nameof(pixels));
        pixels.CopyTo(copy);
        return copy;
    }
}
