namespace Cis.Graphics;

/// <summary>
/// A CPU image in premultiplied-alpha RGBA8 (byte order R, G, B, A). Renderers upload it lazily and re-upload
/// when <see cref="Version"/> changes.
/// </summary>
public sealed class Bitmap
{
    private static int s_nextId;

    public Bitmap(int width, int height)
        : this(width, height, new byte[checked(width * height * 4)])
    {
    }

    /// <param name="premultipliedRgba">Pixel data, <c>width * height * 4</c> bytes, premultiplied alpha.</param>
    public Bitmap(int width, int height, byte[] premultipliedRgba)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (premultipliedRgba.Length != width * height * 4)
            throw new ArgumentException("Pixel buffer size does not match the dimensions.", nameof(premultipliedRgba));
        Width = width;
        Height = height;
        Pixels = premultipliedRgba;
        Id = Interlocked.Increment(ref s_nextId);
    }

    public int Id { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;

    /// <summary>Premultiplied RGBA8 pixels. Call <see cref="Invalidate"/> after modifying them.</summary>
    public byte[] Pixels { get; }

    /// <summary>Incremented by <see cref="Invalidate"/>; renderers compare it to decide when to re-upload.</summary>
    public int Version { get; private set; }

    public void Invalidate() => Version++;

    /// <summary>Creates a bitmap from straight-alpha RGBA8 data, premultiplying it.</summary>
    public static Bitmap FromStraightRgba(int width, int height, ReadOnlySpan<byte> rgba)
    {
        var bmp = new Bitmap(width, height);
        var dst = bmp.Pixels;
        for (int i = 0; i < dst.Length; i += 4)
        {
            int a = rgba[i + 3];
            dst[i] = (byte)((rgba[i] * a + 127) / 255);
            dst[i + 1] = (byte)((rgba[i + 1] * a + 127) / 255);
            dst[i + 2] = (byte)((rgba[i + 2] * a + 127) / 255);
            dst[i + 3] = (byte)a;
        }
        return bmp;
    }

    /// <summary>Reads pixel (x, y) as a straight-alpha color.</summary>
    public Color GetPixel(int x, int y)
    {
        int i = (y * Width + x) * 4;
        float a = Pixels[i + 3] / 255f;
        if (a <= 0) return Color.Transparent;
        return new Color(Pixels[i] / 255f / a, Pixels[i + 1] / 255f / a, Pixels[i + 2] / 255f / a, a);
    }
}
