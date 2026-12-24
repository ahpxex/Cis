using System.Buffers;

namespace Cis.Graphics;

/// <summary>
/// An immutable CPU image in premultiplied-alpha RGBA8 (byte order R, G, B, A).
/// </summary>
/// <remarks>
/// Immutable so a scene that references it can be rendered on another thread while the UI thread keeps working.
/// To change an image, create a new <see cref="Bitmap"/>. Renderers upload each instance once and key their GPU
/// copies by <see cref="TextureKey"/>, made for its <see cref="Id"/>. A frame of a stream rented from a
/// <see cref="BitmapPool"/> is immutable for as long as it is valid: see there.
/// </remarks>
public sealed class Bitmap : DrawableImage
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
        Id = NextId();
    }

    /// <summary>A frame of <paramref name="pooled"/>'s pool, on rent <paramref name="generation"/> of the buffer.</summary>
    internal Bitmap(PooledPixels pooled, int generation)
    {
        Width = pooled.Pool.Width;
        Height = pooled.Pool.Height;
        _pixels = pooled.Pixels;
        Id = NextId();
        Pooled = pooled;
        Generation = generation;
    }

    /// <summary>Process-wide identity of the pixels: a renderer whose GPU copy was made for another id writes them again.</summary>
    public int Id { get; }

    /// <summary>
    /// What renderers key their GPU copy of the bitmap by: its <see cref="Id"/>, or for a frame of a
    /// <see cref="BitmapPool"/> its buffer's, which the bitmaps the buffer makes in turn share. A renderer finding its
    /// copy under this key made for another <see cref="Id"/> (of the same size) writes this bitmap's pixels into it.
    /// </summary>
    public int TextureKey => Pooled?.TextureKey ?? Id;

    /// <summary>The pool buffer the pixels are, for a frame of a <see cref="BitmapPool"/>; null for any other bitmap.</summary>
    internal PooledPixels? Pooled { get; }

    /// <summary>The rent of <see cref="Pooled"/> this bitmap is.</summary>
    internal int Generation { get; }

    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;

    public override Size NaturalSize => new(Width, Height);

    /// <summary>Premultiplied RGBA8 pixels, row-major with <see cref="Stride"/> bytes per row.</summary>
    /// <exception cref="InvalidOperationException">A frame of a <see cref="BitmapPool"/> whose pixels are another frame's now.</exception>
    public ReadOnlySpan<byte> Pixels
    {
        get
        {
            if (Pooled is { } pooled && Volatile.Read(ref pooled.Generation) != Generation)
            {
                throw new InvalidOperationException(
                    "The frame's pixels were given to a later frame of its pool (BitmapPool): copy a frame to keep it.");
            }
            return _pixels;
        }
    }

    /// <summary>Whether the bitmap is a frame of a <see cref="BitmapPool"/> (whose pixels are reused once it is let go).</summary>
    public bool IsPooled => Pooled is not null;

    /// <summary>
    /// Holds a frame of a pool for a display list or scene that draws it, so its pixels aren't reused meanwhile;
    /// nothing for another bitmap. Balanced by <see cref="ReleaseHold"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The frame was let go: its pixels are (or will be) another frame's.</exception>
    internal void Hold()
    {
        if (Pooled is { } pooled) pooled.Pool.Hold(this, pooled);
    }

    /// <summary>Lets go of a hold of <see cref="Hold"/>.</summary>
    internal void ReleaseHold()
    {
        if (Pooled is { } pooled) pooled.Pool.Release(pooled);
    }

    internal static int NextId() => Interlocked.Increment(ref s_nextId);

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

    /// <summary>A copy of the part <paramref name="width"/> × <paramref name="height"/> pixels large whose corner is at (<paramref name="x"/>, <paramref name="y"/>); inside the bitmap.</summary>
    public Bitmap Crop(int x, int y, int width, int height)
    {
        if (x < 0 || y < 0 || width < 1 || height < 1 || width > Width - x || height > Height - y)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"A {Width} × {Height} bitmap has no {width} × {height} part at {x}, {y}.");
        }
        return Create(width, height, (Bitmap: this, X: x, Y: y, Stride: width * 4), static (pixels, part) =>
        {
            for (var row = 0; row * part.Stride < pixels.Length; row++)
            {
                part.Bitmap.Pixels.Slice(((part.Y + row) * part.Bitmap.Stride) + (part.X * 4), part.Stride).CopyTo(pixels[(row * part.Stride)..]);
            }
        });
    }

    /// <summary>Reads pixel (x, y) as a straight-alpha color.</summary>
    public Color GetPixel(int x, int y)
    {
        var pixels = Pixels;
        var i = (y * Width + x) * 4;
        var a = pixels[i + 3] / 255f;
        if (a <= 0) return Color.Transparent;
        return new Color(pixels[i] / 255f / a, pixels[i + 1] / 255f / a, pixels[i + 2] / 255f / a, a);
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
