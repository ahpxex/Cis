using System.Numerics;
using Cis.Graphics;

namespace Cis.Rendering.Software;

/// <summary>
/// What a primitive is filled with, evaluated per device pixel: a solid color, a gradient, a bitmap or a video frame. Colors are
/// premultiplied, in [0, 1], ordered B, G, R, A like the target's bytes.
/// </summary>
/// <remarks>
/// Every sample is computed from the pixel's absolute device position (its center), never by stepping from a
/// neighbor, so a pixel gets the same value however the drawn region is cut by clips, layers or damage.
/// </remarks>
internal readonly struct Paint
{
    private readonly PaintKind _kind;
    private readonly Vector4 _color0;
    private readonly Vector4 _color1;

    // Linear gradient: t = _a * x + _b * y + _c at device pixel centers.
    private readonly float _a;
    private readonly float _b;
    private readonly float _c;

    // Radial gradient and bitmap: device to local coordinates.
    private readonly Matrix3x2 _inverse;
    private readonly Point _center;
    private readonly float _radius;
    // The image a bitmap paint samples: a Bitmap (RGBA) or a VideoFrame (BGRA).
    private readonly object? _image;
    private readonly Rect _destination;
    private readonly Rect _source;

    private Paint(PaintKind kind, Vector4 color0, Vector4 color1)
    {
        _kind = kind;
        _color0 = color0;
        _color1 = color1;
    }

    private Paint(Vector4 color0, Vector4 color1, float a, float b, float c) : this(PaintKind.Linear, color0, color1)
    {
        _a = a;
        _b = b;
        _c = c;
    }

    private Paint(Vector4 color0, Vector4 color1, Matrix3x2 inverse, Point center, float radius) : this(PaintKind.Radial, color0, color1)
    {
        _inverse = inverse;
        _center = center;
        _radius = radius;
    }

    private Paint(object image, PaintKind kind, Matrix3x2 inverse, Rect destination, Rect source) : this(kind, default, default)
    {
        _image = image;
        _inverse = inverse;
        _destination = destination;
        _source = source;
    }

    public static Paint Solid(Color color) => new(PaintKind.Solid, Premultiply(color), default);

    /// <summary>
    /// Creates the paint of <paramref name="brush"/>, whose gradient geometry is in the local space that
    /// <paramref name="transform"/> maps to device pixels. False when the transform is degenerate (nothing to draw).
    /// </summary>
    public static bool TryCreate(in Brush brush, in Matrix3x2 transform, out Paint paint)
    {
        var c0 = Premultiply(brush.Color0);
        var c1 = Premultiply(brush.Color1);
        switch (brush.Kind)
        {
            case BrushKind.LinearGradient:
                {
                    if (!Matrix3x2.Invert(transform, out var inv)) break;
                    var d = brush.Point1 - brush.Point0;
                    var lengthSquared = d.LengthSquared;
                    if (lengthSquared <= 1e-12f)
                    {
                        // A gradient with no length shows its end color, as in CSS.
                        paint = new Paint(PaintKind.Solid, c1, default);
                        return true;
                    }
                    // t = dot(local - p0, d) / |d|^2 with local = device * inv, expanded into an affine function of device.
                    var a = ((inv.M11 * d.X) + (inv.M12 * d.Y)) / lengthSquared;
                    var b = ((inv.M21 * d.X) + (inv.M22 * d.Y)) / lengthSquared;
                    var c = (((inv.M31 - brush.Point0.X) * d.X) + ((inv.M32 - brush.Point0.Y) * d.Y)) / lengthSquared;
                    paint = new Paint(c0, c1, a, b, c);
                    return true;
                }
            case BrushKind.RadialGradient:
                {
                    if (!Matrix3x2.Invert(transform, out var inv)) break;
                    if (brush.Radius <= 1e-6f)
                    {
                        paint = new Paint(PaintKind.Solid, c1, default);
                        return true;
                    }
                    paint = new Paint(c0, c1, inv, brush.Point0, brush.Radius);
                    return true;
                }
            default:
                paint = new Paint(PaintKind.Solid, c0, default);
                return true;
        }
        paint = default;
        return false;
    }

    /// <summary>
    /// Samples <paramref name="source"/> (pixels of <paramref name="bitmap"/>) stretched over
    /// <paramref name="destination"/> in local space, with bilinear filtering.
    /// </summary>
    public static bool TryCreate(Bitmap bitmap, Rect destination, Rect source, in Matrix3x2 transform, out Paint paint)
    {
        if (!Matrix3x2.Invert(transform, out var inv) || destination.IsEmpty || source.IsEmpty)
        {
            paint = default;
            return false;
        }
        paint = new Paint(bitmap, PaintKind.Bitmap, inv, destination, source);
        return true;
    }

    /// <summary>As the bitmap paint, sampling a video frame's premultiplied BGRA pixels.</summary>
    public static bool TryCreate(VideoFrame frame, Rect destination, Rect source, in Matrix3x2 transform, out Paint paint)
    {
        if (!Matrix3x2.Invert(transform, out var inv) || destination.IsEmpty || source.IsEmpty)
        {
            paint = default;
            return false;
        }
        paint = new Paint(frame, PaintKind.VideoFrame, inv, destination, source);
        return true;
    }

    /// <summary>Whether every sample is the same color, so callers can hoist <see cref="Sample"/> out of loops.</summary>
    public bool IsSolid => _kind == PaintKind.Solid;

    public Vector4 Sample(int x, int y)
    {
        switch (_kind)
        {
            case PaintKind.Solid:
                return _color0;
            case PaintKind.Linear:
                return Gradient((_a * (x + 0.5f)) + (_b * (y + 0.5f)) + _c);
            case PaintKind.Radial:
                {
                    var local = new Point(x + 0.5f, y + 0.5f).Transform(_inverse);
                    return Gradient((local - _center).Length / _radius);
                }
            default:
                {
                    var local = new Point(x + 0.5f, y + 0.5f).Transform(_inverse);
                    var u = _source.X + ((local.X - _destination.X) * _source.Width / _destination.Width);
                    var v = _source.Y + ((local.Y - _destination.Y) * _source.Height / _destination.Height);
                    return SampleBilinear(u, v);
                }
        }
    }

    private Vector4 Gradient(float t)
    {
        t = Math.Clamp(t, 0, 1);
        // Weighted sum rather than c0 + (c1 - c0) * t, so both ends reproduce their stop colors exactly.
        return (_color0 * (1 - t)) + (_color1 * t);
    }

    private Vector4 SampleBilinear(float u, float v)
    {
        ReadOnlySpan<byte> pixels;
        int width, height;
        if (_kind == PaintKind.Bitmap)
        {
            var bitmap = (Bitmap)_image!;
            pixels = bitmap.Pixels;
            (width, height) = (bitmap.Width, bitmap.Height);
        }
        else
        {
            var frame = (VideoFrame)_image!;
            pixels = frame.Pixels;
            (width, height) = (frame.Width, frame.Height);
        }
        // Texel centers sit at half-integer coordinates; clamp to the source rectangle so its edges do not bleed in
        // neighboring pixels of the bitmap.
        int minX = Math.Max(0, (int)MathF.Floor(_source.Left)), maxX = Math.Min(width - 1, (int)MathF.Ceiling(_source.Right) - 1);
        int minY = Math.Max(0, (int)MathF.Floor(_source.Top)), maxY = Math.Min(height - 1, (int)MathF.Ceiling(_source.Bottom) - 1);
        if (maxX < minX || maxY < minY) return default;
        var fx = u - 0.5f;
        var fy = v - 0.5f;
        var x0f = MathF.Floor(fx);
        var y0f = MathF.Floor(fy);
        float tx = fx - x0f, ty = fy - y0f;
        int x0 = (int)x0f, y0 = (int)y0f;
        int xa = Math.Clamp(x0, minX, maxX), xb = Math.Clamp(x0 + 1, minX, maxX);
        int ya = Math.Clamp(y0, minY, maxY), yb = Math.Clamp(y0 + 1, minY, maxY);
        var stride = width * 4;
        var bgra = _kind == PaintKind.VideoFrame;
        var top = (Texel(pixels, (ya * stride) + (xa * 4), bgra) * (1 - tx)) + (Texel(pixels, (ya * stride) + (xb * 4), bgra) * tx);
        var bottom = (Texel(pixels, (yb * stride) + (xa * 4), bgra) * (1 - tx)) + (Texel(pixels, (yb * stride) + (xb * 4), bgra) * tx);
        return (top * (1 - ty)) + (bottom * ty);
    }

    /// <summary>A premultiplied RGBA8 (or BGRA8) texel as a B, G, R, A vector in [0, 1].</summary>
    private static Vector4 Texel(ReadOnlySpan<byte> pixels, int i, bool bgra) => bgra
        ? new Vector4(pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) * (1f / 255f)
        : new Vector4(pixels[i + 2], pixels[i + 1], pixels[i], pixels[i + 3]) * (1f / 255f);

    /// <summary>Converts a straight-alpha sRGB color to premultiplied B, G, R, A in [0, 1].</summary>
    public static Vector4 Premultiply(Color color)
    {
        var a = Math.Clamp(color.A, 0, 1);
        return new Vector4(Math.Clamp(color.B, 0, 1) * a, Math.Clamp(color.G, 0, 1) * a, Math.Clamp(color.R, 0, 1) * a, a);
    }

    private enum PaintKind : byte
    {
        Solid,
        Linear,
        Radial,
        Bitmap,
        VideoFrame,
    }
}
