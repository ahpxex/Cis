using System.Numerics;

namespace Cis.Graphics.Rasterization;

/// <summary>
/// Rasterizes color glyphs into premultiplied sRGB RGBA8 pixels: the CPU compositor behind every renderer's color
/// glyphs, so all of them draw the same pixels.
/// </summary>
/// <remarks>
/// <para>
/// It follows COLR version 1: layers hold linear-light colors with premultiplied alpha, gradient colors are
/// interpolated and layers composited in that space, and the result is encoded back to sRGB once at the end. Clips
/// are 8-bit coverage masks from <see cref="CoverageRasterizer"/>, multiplied together as they nest.
/// </para>
/// <para>
/// The space is the specification's, not a choice: CPAL's "Interpolation of Colors" requires gradients to be
/// interpolated in linear light with premultiplied alpha, and COLR's PaintComposite section requires compositing and
/// blending to be computed "after applying the inverse transfer function to derive linear-light RGB values".
/// Browsers composite in sRGB instead, so translucent layers and gradients draw slightly differently there.
/// </para>
/// <para>
/// Not thread-safe: use one instance per thread. Buffers grow to the largest glyph drawn and are reused, so steady
/// rendering allocates nothing. Nesting beyond <see cref="MaxDepth"/> layers or clips draws nothing for the nested
/// part.
/// </para>
/// </remarks>
public sealed class ColorGlyphRasterizer : IColorGlyphSink
{
    /// <summary>How many layers, and separately clips, may be open at once.</summary>
    public const int MaxDepth = 16;

    /// <summary>The largest number of pixels a glyph may cover (each open layer holds 16 bytes per pixel).</summary>
    public const int MaxPixels = 1024 * 1024;

    private const float Tolerance = 0.1f;
    private const int MaxStops = 256;

    private static readonly byte[] s_toSrgb = BuildToSrgb();

    private readonly CoverageRasterizer _coverage = new();
    private readonly RasterizerSink _sink = new();
    private readonly List<Matrix3x2> _transforms = new();
    private readonly List<byte[]> _clips = new();
    private readonly List<PixelRect> _clipBounds = new();
    private readonly List<float[]> _layers = new();
    private readonly float[] _stopOffsets = new float[MaxStops];
    private readonly Vector4[] _stopColors = new Vector4[MaxStops];

    private IGlyphTypeface? _face;
    private Color _foreground;
    private bool _usesForeground;
    private int _width;
    private int _height;
    private int _clipDepth;
    private int _layerDepth;

    /// <summary>Operations ignored because they are nested inside a layer or clip past <see cref="MaxDepth"/>.</summary>
    private int _suppressed;

    /// <summary>
    /// Draws <paramref name="face"/>'s color glyph into <paramref name="pixels"/>, overwriting
    /// <paramref name="width"/> x <paramref name="height"/> premultiplied sRGB RGBA8 pixels at <paramref name="stride"/>
    /// bytes per row. <paramref name="fontToPixels"/> maps font units (y up) to pixel coordinates (y down, pixel
    /// centers at half-integers).
    /// </summary>
    /// <param name="usesForeground">Whether the glyph used <paramref name="foreground"/>: if not, the pixels are the same for any foreground.</param>
    /// <returns>False, leaving the pixels alone, when the glyph is not a color glyph.</returns>
    public bool Render(IGlyphTypeface face, ushort glyphId, Matrix3x2 fontToPixels, Color foreground, Span<byte> pixels, int width, int height, int stride, out bool usesForeground)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels) throw new ArgumentOutOfRangeException(nameof(width), "The glyph covers too many pixels.");
        if (stride < width * 4 || pixels.Length < ((height - 1) * stride) + (width * 4)) throw new ArgumentException("The pixel buffer is too small.", nameof(pixels));
        usesForeground = false;
        if (!face.IsColorGlyph(glyphId)) return false;

        _face = face;
        _foreground = foreground;
        _usesForeground = false;
        _width = width;
        _height = height;
        _transforms.Clear();
        _transforms.Add(fontToPixels);
        _clipDepth = 0;
        _layerDepth = 0;
        _suppressed = 0;
        var root = Layer(0);
        Array.Clear(root, 0, width * height * 4);
        _layerDepth = 1;
        try
        {
            // The em's size in pixels: the square root of the area an em square covers.
            var pixelsPerEm = MathF.Sqrt(MathF.Abs(fontToPixels.GetDeterminant())) * face.UnitsPerEm;
            face.TryGetColorGlyph(glyphId, pixelsPerEm, this);
        }
        finally
        {
            _face = null;
        }

        Encode(root, pixels, stride);
        usesForeground = _usesForeground;
        return true;
    }

    // ---- state ---------------------------------------------------------------------------------------------

    public void PushTransform(Matrix3x2 transform)
    {
        if (_suppressed > 0) return;
        _transforms.Add(transform * Current);
    }

    public void PopTransform()
    {
        if (_suppressed > 0) return;
        if (_transforms.Count > 1) _transforms.RemoveAt(_transforms.Count - 1);
    }

    public void PushClipGlyph(ushort glyphId)
    {
        if (!BeginClip(out var mask)) return;
        _coverage.Reset(_width, _height);
        _sink.Begin(_coverage, Current, Tolerance);
        _face?.TryGetGlyphOutline(glyphId, _sink);
        _sink.End();
        EndClip(mask);
    }

    public void PushClipRect(Rect rect)
    {
        if (!BeginClip(out var mask)) return;
        _coverage.Reset(_width, _height);
        _sink.Begin(_coverage, Current, Tolerance);
        if (!rect.IsEmpty)
        {
            _sink.MoveTo(new Point(rect.Left, rect.Top));
            _sink.LineTo(new Point(rect.Right, rect.Top));
            _sink.LineTo(new Point(rect.Right, rect.Bottom));
            _sink.LineTo(new Point(rect.Left, rect.Bottom));
            _sink.Close();
        }
        _sink.End();
        EndClip(mask);
    }

    public void PopClip()
    {
        if (_suppressed > 0)
        {
            _suppressed--;
            return;
        }
        if (_clipDepth > 0) _clipDepth--;
    }

    public void PushLayer()
    {
        if (_suppressed > 0 || _layerDepth >= MaxDepth)
        {
            _suppressed++;
            return;
        }
        var layer = Layer(_layerDepth);
        Array.Clear(layer, 0, _width * _height * 4);
        _layerDepth++;
    }

    public void PopLayer(CompositeMode mode)
    {
        if (_suppressed > 0)
        {
            _suppressed--;
            return;
        }
        if (_layerDepth <= 1) return;
        _layerDepth--;
        Composite(_layers[_layerDepth], _layers[_layerDepth - 1], _width * _height, mode);
    }

    private Matrix3x2 Current => _transforms[^1];

    private float[] Layer(int depth)
    {
        var size = _width * _height * 4;
        while (_layers.Count <= depth) _layers.Add([]);
        if (_layers[depth].Length < size) _layers[depth] = new float[size];
        return _layers[depth];
    }

    private bool BeginClip(out byte[] mask)
    {
        mask = [];
        if (_suppressed > 0 || _clipDepth >= MaxDepth)
        {
            _suppressed++;
            return false;
        }
        var size = _width * _height;
        while (_clips.Count <= _clipDepth)
        {
            _clips.Add([]);
            _clipBounds.Add(default);
        }
        if (_clips[_clipDepth].Length < size) _clips[_clipDepth] = new byte[size];
        mask = _clips[_clipDepth];
        return true;
    }

    /// <summary>Resolves the rasterized shape into <paramref name="mask"/>, intersected with the enclosing clip.</summary>
    private void EndClip(byte[] mask)
    {
        var size = _width * _height;
        _coverage.Resolve(mask.AsSpan(0, size), _width, FillRule.NonZero);
        var outer = _clipDepth > 0 ? _clips[_clipDepth - 1] : null;
        int left = _width, top = _height, right = 0, bottom = 0;
        for (var y = 0; y < _height; y++)
        {
            var row = y * _width;
            for (var x = 0; x < _width; x++)
            {
                int c = mask[row + x];
                if (outer is not null) c = ((c * outer[row + x]) + 127) / 255;
                mask[row + x] = (byte)c;
                if (c == 0) continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x + 1);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y + 1);
            }
        }
        _clipBounds[_clipDepth] = right > left ? new PixelRect(left, top, right - left, bottom - top) : default;
        _clipDepth++;
    }

    // ---- fills ---------------------------------------------------------------------------------------------

    public void FillSolid(GlyphColor color)
    {
        if (_suppressed > 0) return;
        var c = Linear(color);
        if (c.W <= 0) return;
        var layer = _layers[_layerDepth - 1];
        var window = Window;
        for (var y = window.Y; y < window.Bottom; y++)
        {
            for (var x = window.X; x < window.Right; x++)
            {
                var coverage = Coverage(x, y);
                if (coverage > 0) Over(layer, (y * _width) + x, c * coverage);
            }
        }
    }

    public void FillLinearGradient(Point p0, Point p1, Point p2, ReadOnlySpan<GradientStop> stops, GradientExtend extend)
    {
        if (_suppressed > 0 || !TryInvert(out var inverse) || !PrepareStops(stops, extend, out var count)) return;
        // Equal-color lines run parallel to p0p2; the color line is p1 projected onto the perpendicular through p0.
        Vector2 rotation = p2 - p0;
        Vector2 axis = p1 - p0;
        var normal = new Vector2(rotation.Y, -rotation.X);
        if (normal.LengthSquared() > 0) axis = normal * (Vector2.Dot(axis, normal) / normal.LengthSquared());
        var length = axis.LengthSquared();
        if (length <= 0 || !float.IsFinite(length)) return;
        FillGradient(inverse, count, extend, new LinearPosition(p0, axis / length));
    }

    public void FillRadialGradient(Point c0, float r0, Point c1, float r1, ReadOnlySpan<GradientStop> stops, GradientExtend extend)
    {
        if (_suppressed > 0 || (c0 == c1 && r0 == r1) || !TryInvert(out var inverse) || !PrepareStops(stops, extend, out var count)) return;
        FillGradient(inverse, count, extend, new RadialPosition(c0, r0, c1 - c0, r1 - r0));
    }

    public void FillSweepGradient(Point center, float startAngle, float endAngle, ReadOnlySpan<GradientStop> stops, GradientExtend extend)
    {
        if (_suppressed > 0 || !TryInvert(out var inverse)) return;
        if (startAngle == endAngle && extend != GradientExtend.Pad) return;
        if (!PrepareStops(stops, extend, out var count)) return;
        FillGradient(inverse, count, extend, new SweepPosition(center, startAngle, endAngle - startAngle));
    }

    public void DrawImage(Bitmap image, Rect destination)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (_suppressed > 0 || destination.IsEmpty || !TryInvert(out var inverse)) return;
        var layer = _layers[_layerDepth - 1];
        var window = Window;
        var pixels = image.Pixels;
        // Image pixels per font unit, and per device pixel along each axis, to pick how many samples a pixel takes.
        var sx = image.Width / destination.Width;
        var sy = image.Height / destination.Height;
        var footprintX = MathF.Sqrt((inverse.M11 * inverse.M11) + (inverse.M12 * inverse.M12)) * sx;
        var footprintY = MathF.Sqrt((inverse.M21 * inverse.M21) + (inverse.M22 * inverse.M22)) * sy;
        var samplesX = Math.Clamp((int)MathF.Ceiling(footprintX), 1, 8);
        var samplesY = Math.Clamp((int)MathF.Ceiling(footprintY), 1, 8);
        var weight = 1f / (samplesX * samplesY);
        for (var y = window.Y; y < window.Bottom; y++)
        {
            for (var x = window.X; x < window.Right; x++)
            {
                var coverage = Coverage(x, y);
                if (coverage <= 0) continue;
                var sum = Vector4.Zero;
                for (var j = 0; j < samplesY; j++)
                {
                    for (var i = 0; i < samplesX; i++)
                    {
                        var p = Vector2.Transform(new Vector2(x + ((i + 0.5f) / samplesX), y + ((j + 0.5f) / samplesY)), inverse);
                        if (p.X < destination.Left || p.X >= destination.Right || p.Y < destination.Top || p.Y >= destination.Bottom) continue;
                        // The image's first row lies along the top (maximum y) of the destination.
                        var u = ((p.X - destination.Left) * sx) - 0.5f;
                        var v = ((destination.Bottom - p.Y) * sy) - 0.5f;
                        sum += Bilinear(pixels, image.Width, image.Height, u, v);
                    }
                }
                var c = ToLinearPremultiplied(sum * weight);
                if (c.W > 0) Over(layer, (y * _width) + x, c * coverage);
            }
        }
    }

    /// <summary>The pixels fills may touch: the clip's extent, or the whole glyph when nothing clips.</summary>
    private PixelRect Window => _clipDepth > 0 ? _clipBounds[_clipDepth - 1] : new PixelRect(0, 0, _width, _height);

    private float Coverage(int x, int y) => _clipDepth > 0 ? _clips[_clipDepth - 1][(y * _width) + x] / 255f : 1f;

    private bool TryInvert(out Matrix3x2 inverse) => Matrix3x2.Invert(Current, out inverse) && float.IsFinite(inverse.M11 + inverse.M12 + inverse.M21 + inverse.M22 + inverse.M31 + inverse.M32);

    /// <summary>Fills the clip with the color line at the position <paramref name="position"/> gives each pixel center; NaN paints nothing.</summary>
    private void FillGradient<TPosition>(Matrix3x2 inverse, int count, GradientExtend extend, TPosition position)
        where TPosition : struct, IGradientPosition
    {
        var layer = _layers[_layerDepth - 1];
        var window = Window;
        for (var y = window.Y; y < window.Bottom; y++)
        {
            for (var x = window.X; x < window.Right; x++)
            {
                var coverage = Coverage(x, y);
                if (coverage <= 0) continue;
                var t = position.At(Vector2.Transform(new Vector2(x + 0.5f, y + 0.5f), inverse));
                if (float.IsNaN(t)) continue;
                var c = ColorAt(t, count, extend);
                if (c.W > 0) Over(layer, (y * _width) + x, c * coverage);
            }
        }
    }

    /// <summary>Where a point in font units falls on a gradient's color line.</summary>
    private interface IGradientPosition
    {
        float At(Vector2 point);
    }

    private readonly struct LinearPosition(Vector2 start, Vector2 step) : IGradientPosition
    {
        public float At(Vector2 point) => Vector2.Dot(point - start, step);
    }

    /// <summary>
    /// Solves |p - c(w)| = r(w) for c(w) = c0 + w (c1 - c0) and r(w) = r0 + w (r1 - r0), taking the largest w whose
    /// radius is not negative: later circles cover earlier ones.
    /// </summary>
    private readonly struct RadialPosition(Vector2 c0, float r0, Vector2 cd, float dr) : IGradientPosition
    {
        private readonly float _a = Vector2.Dot(cd, cd) - (dr * dr);

        public float At(Vector2 point)
        {
            var pd = point - c0;
            var b = Vector2.Dot(pd, cd) + (r0 * dr);
            var c = Vector2.Dot(pd, pd) - (r0 * r0);
            if (MathF.Abs(_a) <= 1e-6f * MathF.Max(1, Vector2.Dot(cd, cd)))
            {
                // The circles grow as fast as their centers move apart: one solution.
                if (b == 0) return float.NaN;
                var w = c / (2 * b);
                return r0 + (w * dr) >= 0 ? w : float.NaN;
            }
            var discriminant = (b * b) - (_a * c);
            if (discriminant < 0) return float.NaN;
            var root = MathF.Sqrt(discriminant);
            var w1 = (b + root) / _a;
            var w2 = (b - root) / _a;
            var (high, low) = w1 > w2 ? (w1, w2) : (w2, w1);
            if (r0 + (high * dr) >= 0) return high;
            return r0 + (low * dr) >= 0 ? low : float.NaN;
        }
    }

    private readonly struct SweepPosition(Vector2 center, float start, float span) : IGradientPosition
    {
        public float At(Vector2 point)
        {
            var d = point - center;
            // Font units point up, so atan2 counts counter-clockwise; only angles from 0 up to 360 are drawn.
            var angle = MathF.Atan2(d.Y, d.X) * (180 / MathF.PI);
            if (angle < 0) angle += 360;
            if (span == 0) return angle < start ? float.NegativeInfinity : float.PositiveInfinity;
            return (angle - start) / span;
        }
    }

    // ---- color lines ---------------------------------------------------------------------------------------

    /// <summary>
    /// Sorts the stops by offset (keeping font order among equal offsets) and converts their colors to linear
    /// premultiplied. Returns false when the line draws nothing.
    /// </summary>
    private bool PrepareStops(ReadOnlySpan<GradientStop> stops, GradientExtend extend, out int count)
    {
        count = Math.Min(stops.Length, MaxStops);
        for (var i = 0; i < count; i++)
        {
            var offset = stops[i].Offset;
            var color = Linear(stops[i].Color);
            var j = i;
            for (; j > 0 && _stopOffsets[j - 1] > offset; j--)
            {
                _stopOffsets[j] = _stopOffsets[j - 1];
                _stopColors[j] = _stopColors[j - 1];
            }
            _stopOffsets[j] = offset;
            _stopColors[j] = color;
        }
        for (var i = 0; i < count; i++)
        {
            if (!float.IsFinite(_stopOffsets[i])) return false;
        }
        // A line whose stops all sit at one offset cannot repeat or reflect.
        return count == 0 || _stopOffsets[0] != _stopOffsets[count - 1] || extend == GradientExtend.Pad;
    }

    private Vector4 ColorAt(float t, int count, GradientExtend extend)
    {
        if (count == 0) return Vector4.Zero;
        if (count == 1) return _stopColors[0];
        var first = _stopOffsets[0];
        var last = _stopOffsets[count - 1];
        var length = last - first;
        if (length > 0 && extend != GradientExtend.Pad && float.IsFinite(t))
        {
            var u = t - first;
            if (extend == GradientExtend.Repeat)
            {
                u -= MathF.Floor(u / length) * length;
            }
            else
            {
                u -= MathF.Floor(u / (2 * length)) * 2 * length;
                if (u > length) u = (2 * length) - u;
            }
            t = first + u;
        }
        if (t < first) return _stopColors[0];
        if (t >= last) return _stopColors[count - 1];
        // The last stop at or below t: among stops at one offset, the first colors what lies below and the last what
        // lies at or above it.
        var i = count - 1;
        while (_stopOffsets[i] > t) i--;
        var span = _stopOffsets[i + 1] - _stopOffsets[i];
        return span <= 0 ? _stopColors[i] : Vector4.Lerp(_stopColors[i], _stopColors[i + 1], (t - _stopOffsets[i]) / span);
    }

    /// <summary>A glyph color in linear light, premultiplied.</summary>
    private Vector4 Linear(GlyphColor color)
    {
        if (color.IsForeground) _usesForeground = true;
        var c = color.Resolve(_foreground);
        var a = Math.Clamp(c.A, 0, 1);
        return new Vector4(ToLinear(c.R) * a, ToLinear(c.G) * a, ToLinear(c.B) * a, a);
    }

    // ---- compositing ---------------------------------------------------------------------------------------

    private static void Over(float[] layer, int pixel, Vector4 source)
    {
        var i = pixel * 4;
        var keep = 1 - source.W;
        layer[i] = source.X + (layer[i] * keep);
        layer[i + 1] = source.Y + (layer[i + 1] * keep);
        layer[i + 2] = source.Z + (layer[i + 2] * keep);
        layer[i + 3] = source.W + (layer[i + 3] * keep);
    }

    /// <summary>Composites <paramref name="source"/> onto <paramref name="backdrop"/> pixel by pixel.</summary>
    private static void Composite(float[] source, float[] backdrop, int pixels, CompositeMode mode)
    {
        for (var p = 0; p < pixels; p++)
        {
            var i = p * 4;
            var s = new Vector4(source[i], source[i + 1], source[i + 2], source[i + 3]);
            var b = new Vector4(backdrop[i], backdrop[i + 1], backdrop[i + 2], backdrop[i + 3]);
            var result = Compositing.Apply(mode, s, b);
            backdrop[i] = result.X;
            backdrop[i + 1] = result.Y;
            backdrop[i + 2] = result.Z;
            backdrop[i + 3] = result.W;
        }
    }

    // ---- color spaces --------------------------------------------------------------------------------------

    private static float ToLinear(float srgb)
    {
        srgb = Math.Clamp(srgb, 0, 1);
        return srgb <= 0.04045f ? srgb / 12.92f : MathF.Pow((srgb + 0.055f) / 1.055f, 2.4f);
    }

    private static float ToSrgb(float linear)
    {
        linear = Math.Clamp(linear, 0, 1);
        return linear <= 0.0031308f ? linear * 12.92f : (1.055f * MathF.Pow(linear, 1 / 2.4f)) - 0.055f;
    }

    /// <summary>Linear light quantized to 4096 steps, encoded to 8-bit sRGB.</summary>
    private static byte[] BuildToSrgb()
    {
        var table = new byte[4097];
        for (var i = 0; i < table.Length; i++) table[i] = (byte)((ToSrgb(i / 4096f) * 255) + 0.5f);
        return table;
    }

    /// <summary>Premultiplied sRGB (0 to 1) to premultiplied linear light.</summary>
    private static Vector4 ToLinearPremultiplied(Vector4 srgb)
    {
        var a = srgb.W;
        if (a <= 0) return Vector4.Zero;
        return new Vector4(ToLinear(srgb.X / a) * a, ToLinear(srgb.Y / a) * a, ToLinear(srgb.Z / a) * a, a);
    }

    /// <summary>
    /// Samples premultiplied sRGB RGBA8 pixels bilinearly at texel coordinates (texel centers at integers), clamping
    /// to the edge texels; returns premultiplied sRGB (0 to 1).
    /// </summary>
    private static Vector4 Bilinear(ReadOnlySpan<byte> pixels, int width, int height, float u, float v)
    {
        u = Math.Clamp(u, 0, width - 1);
        v = Math.Clamp(v, 0, height - 1);
        var x0 = (int)u;
        var y0 = (int)v;
        var fx = u - x0;
        var fy = v - y0;
        var top = Vector4.Lerp(Texel(pixels, width, height, x0, y0), Texel(pixels, width, height, x0 + 1, y0), fx);
        var bottom = Vector4.Lerp(Texel(pixels, width, height, x0, y0 + 1), Texel(pixels, width, height, x0 + 1, y0 + 1), fx);
        return Vector4.Lerp(top, bottom, fy);
    }

    private static Vector4 Texel(ReadOnlySpan<byte> pixels, int width, int height, int x, int y)
    {
        x = Math.Min(x, width - 1);
        y = Math.Min(y, height - 1);
        var i = ((y * width) + x) * 4;
        return new Vector4(pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) / 255f;
    }

    /// <summary>Encodes the linear premultiplied layer as premultiplied sRGB RGBA8.</summary>
    private void Encode(float[] layer, Span<byte> pixels, int stride)
    {
        for (var y = 0; y < _height; y++)
        {
            var row = pixels.Slice(y * stride, _width * 4);
            for (var x = 0; x < _width; x++)
            {
                var i = ((y * _width) + x) * 4;
                var a = Math.Clamp(layer[i + 3], 0, 1);
                var o = x * 4;
                if (a <= 0)
                {
                    row[o] = row[o + 1] = row[o + 2] = row[o + 3] = 0;
                    continue;
                }
                var alpha = (byte)((a * 255) + 0.5f);
                // Unpremultiply, encode, and premultiply by the alpha byte actually stored, keeping color <= alpha.
                row[o] = Encode(layer[i] / a, alpha);
                row[o + 1] = Encode(layer[i + 1] / a, alpha);
                row[o + 2] = Encode(layer[i + 2] / a, alpha);
                row[o + 3] = alpha;
            }
        }
    }

    private static byte Encode(float linear, byte alpha)
    {
        var srgb = s_toSrgb[(int)((Math.Clamp(linear, 0, 1) * 4096) + 0.5f)];
        return (byte)(((srgb * alpha) + 127) / 255);
    }
}
