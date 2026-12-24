using System.Numerics;
using Cis.Graphics.Rasterization;

namespace Cis.Graphics.Svg;

/// <summary>
/// Draws nodes into pixels on the CPU: all that an SVG has, among it what renderers have no operation for (clips and
/// masks of any shape, filters, blend modes, gradients of many colors, repeated, from a focus or squeezed).
/// </summary>
/// <remarks>Colors are composited as they are encoded, in sRGB, and gradients interpolated before they are multiplied by alpha, as browsers do both.</remarks>
internal sealed partial class SvgRasterizer
{
    private const float Tolerance = 0.1f;

    /// <summary>How many tiles of a pattern are each drawn on their own.</summary>
    private const int MaxTiles = 100;

    private readonly CoverageRasterizer _coverage = new();
    private readonly RasterizerSink _sink = new();
    private readonly Flattener _flattener = new();
    private readonly Stroker _stroker = new();
    private readonly Contours _lines = new();
    private readonly Contours _outline = new();
    private byte[] _mask = [];

    /// <summary>How many more pixels may be painted. A file can ask for any number of layers over one another; past this the rest isn't drawn.</summary>
    private long _workLeft;

    /// <summary>How many more pixels the layers of groups inside groups may hold at once; one past it isn't drawn.</summary>
    private long _pixelsLeft;

    /// <summary>How many more points the paths painted may have, counted as the pixels are.</summary>
    private long _pointsLeft = 64 << 20;

    /// <summary>For pictures of up to <paramref name="pixels"/>, all together: how often they may be painted over is a multiple of it that no picture has reason to go past.</summary>
    public SvgRasterizer(long pixels)
    {
        _workLeft = (256 * pixels) + (64 << 20);
        _pixelsLeft = (4 * pixels) + (4 << 20);
    }

    /// <summary>Pixels of an area: colors multiplied by alpha, 0 to 1.</summary>
    private readonly struct Layer(PixelRect area, Vector4[] pixels)
    {
        public readonly PixelRect Area = area;
        public readonly Vector4[] Pixels = pixels;

        public Layer(PixelRect area)
            : this(area, new Vector4[area.Width * area.Height])
        {
        }

        public Span<Vector4> Row(int y, int left, int width) => Pixels.AsSpan(((y - Area.Y) * Area.Width) + left - Area.X, width);
    }

    /// <summary>The pixels of <paramref name="area"/> of the nodes, drawn in order; <paramref name="toPixels"/> puts their space into pixels.</summary>
    public Bitmap Render(ReadOnlySpan<SvgNode> nodes, Matrix3x2 toPixels, PixelRect area)
    {
        var layer = new Layer(area);
        foreach (var node in nodes) Draw(node, toPixels, layer);
        return Bitmap.Create(area.Width, area.Height, layer.Pixels, static (bytes, pixels) =>
        {
            for (var i = 0; i < pixels.Length; i++)
            {
                var pixel = Vector4.Clamp(pixels[i], Vector4.Zero, Vector4.One) * 255;
                var alpha = (byte)(pixel.W + 0.5f);
                bytes[(i * 4) + 3] = alpha;
                bytes[i * 4] = Math.Min(alpha, (byte)(pixel.X + 0.5f));
                bytes[(i * 4) + 1] = Math.Min(alpha, (byte)(pixel.Y + 0.5f));
                bytes[(i * 4) + 2] = Math.Min(alpha, (byte)(pixel.Z + 0.5f));
            }
        });
    }

    /// <summary>The whole pixels <paramref name="bounds"/> touches, inside <paramref name="limit"/>.</summary>
    public static PixelRect Pixels(Rect bounds, PixelRect limit)
    {
        if (!(bounds.Width >= 0) || !(bounds.Height >= 0)) return default;
        // A hair more than it, for what rounding moves.
        var left = (int)Math.Clamp(MathF.Floor(bounds.Left + 0.001f), limit.X, limit.Right);
        var top = (int)Math.Clamp(MathF.Floor(bounds.Top + 0.001f), limit.Y, limit.Bottom);
        var right = (int)Math.Clamp(MathF.Ceiling(bounds.Right - 0.001f), left, limit.Right);
        var bottom = (int)Math.Clamp(MathF.Ceiling(bounds.Bottom - 0.001f), top, limit.Bottom);
        return new PixelRect(left, top, right - left, bottom - top);
    }

    private void Draw(SvgNode node, Matrix3x2 transform, in Layer layer)
    {
        switch (node)
        {
            case SvgShape shape:
                if (shape.Fill is { } fill)
                {
                    var tiles = Tiles(fill.Pattern, shape.Outline.Path.Bounds.TransformBounds(transform), transform, layer.Area);
                    Paint(Cover(shape.Outline.Path, transform, layer.Area, shape.Outline.Path.FillRule), fill, transform, layer, tiles);
                }
                if (shape.Stroke is { } stroke)
                {
                    var tiles = Tiles(stroke.Pattern, shape.Bounds.TransformBounds(transform), transform, layer.Area);
                    Paint(CoverStroke(shape, transform, layer.Area), stroke, transform, layer, tiles);
                }
                break;
            case SvgPicture picture:
                DrawPicture(picture, transform, layer);
                break;
            case SvgGroup group:
                DrawGroup(group, transform, layer);
                break;
            default:
                break;
        }
    }

    private void DrawGroup(SvgGroup group, Matrix3x2 around, in Layer layer)
    {
        var transform = group.Transform * around;
        if (!group.HasLayer)
        {
            foreach (var child in group.Children) Draw(child, transform, layer);
            return;
        }
        var area = Pixels(group.Bounds.TransformBounds(around), layer.Area);
        var count = (long)area.Width * area.Height;
        if (count == 0 || count > _pixelsLeft || !Spend(area)) return;
        _pixelsLeft -= count;
        var own = new Layer(area);
        if (group.Filter is { } filter)
        {
            DrawFiltered(group, filter, transform, own);
        }
        else
        {
            foreach (var child in group.Children) Draw(child, transform, own);
        }
        if (group.Clip is { } clip) Multiply(own, CoverClip(clip, transform, area));
        if (group.Mask is { } mask) Multiply(own, CoverMask(mask, transform, area));
        for (var y = area.Y; y < area.Bottom; y++)
        {
            var source = own.Row(y, area.X, area.Width);
            var target = layer.Row(y, area.X, area.Width);
            for (var x = 0; x < source.Length; x++) source[x] *= group.Opacity;
            SvgBlend.Mix(source, target, group.BlendMode ?? "normal");
            source.CopyTo(target);
        }
        _pixelsLeft += count;
    }

    private static Vector4 Over(Vector4 source, Vector4 under) => source + (under * (1 - source.W));

    private static void Multiply(in Layer layer, byte[] coverage)
    {
        var pixels = layer.Pixels;
        for (var i = 0; i < pixels.Length; i++) pixels[i] *= coverage[i] / 255f;
    }

    private bool Spend(PixelRect area)
    {
        _workLeft -= (long)area.Width * area.Height;
        return _workLeft >= 0;
    }

    private bool Spend(Path path)
    {
        _pointsLeft -= path.Points.Length;
        return _pointsLeft >= 0;
    }

    // ---- coverage ------------------------------------------------------------------------------------------

    /// <summary>The pixels of a shape and how much of each it covers, in <see cref="_mask"/>.</summary>
    private PixelRect Cover(Path path, Matrix3x2 transform, PixelRect limit, FillRule rule)
    {
        var area = Pixels(path.Bounds.TransformBounds(transform), limit);
        if (area.Width == 0 || area.Height == 0 || !Spend(area) || !Spend(path)) return default;
        _coverage.Reset(area.Width, area.Height);
        _sink.Begin(_coverage, transform * Matrix3x2.CreateTranslation(-area.X, -area.Y), Tolerance);
        path.Replay(_sink);
        _sink.End();
        return Resolve(area, rule);
    }

    private PixelRect CoverStroke(SvgShape shape, Matrix3x2 transform, PixelRect limit)
    {
        var area = Pixels(shape.Bounds.TransformBounds(transform), limit);
        // The stroke is as wide as the shape's space says, whichever way that is stretched: outlined there, then moved.
        var scale = MathF.Sqrt(MathF.Max((transform.M11 * transform.M11) + (transform.M12 * transform.M12), (transform.M21 * transform.M21) + (transform.M22 * transform.M22)));
        if (area.Width == 0 || area.Height == 0 || !(scale > 0) || !Spend(area) || !Spend(shape.StrokePath)) return default;
        var tolerance = Tolerance / scale;
        _lines.Clear();
        _outline.Clear();
        _flattener.Begin(_lines, Matrix3x2.Identity, tolerance);
        shape.StrokePath.Replay(_flattener);
        _flattener.End();
        _stroker.Stroke(_lines, shape.StrokeStyle, tolerance, _outline);
        _outline.Transform(transform * Matrix3x2.CreateTranslation(-area.X, -area.Y));
        _coverage.Reset(area.Width, area.Height);
        _coverage.AddContours(_outline);
        return Resolve(area, FillRule.NonZero);
    }

    private PixelRect Resolve(PixelRect area, FillRule rule)
    {
        var count = area.Width * area.Height;
        if (_mask.Length < count) _mask = new byte[count];
        _coverage.Resolve(_mask.AsSpan(0, count), area.Width, rule);
        return area;
    }

    /// <summary>How much of each pixel of <paramref name="area"/> a clip lets through.</summary>
    private byte[] CoverClip(SvgClip clip, Matrix3x2 transform, PixelRect area)
    {
        var covered = new byte[area.Width * area.Height];
        // Clips in clips each take a byte a pixel, where a layer takes sixteen.
        var taken = (covered.Length / 16) + 1;
        if (!Spend(area) || taken > _pixelsLeft) return covered;
        _pixelsLeft -= taken;
        foreach (var part in clip.Parts)
        {
            var place = part.Transform * transform;
            var inner = part.Clip is null ? null : CoverClip(part.Clip, place, area);
            var own = Cover(part.Outline.Path, place, area, part.Rule);
            for (var y = own.Y; y < own.Bottom; y++)
            {
                var source = (y - own.Y) * own.Width;
                var target = ((y - area.Y) * area.Width) + own.X - area.X;
                for (var x = 0; x < own.Width; x++)
                {
                    int c = _mask[source + x];
                    if (inner is not null) c = ((c * inner[target + x]) + 127) / 255;
                    // Shapes that share a pixel cover more of it together.
                    covered[target + x] = (byte)(c + covered[target + x] - (((c * covered[target + x]) + 127) / 255));
                }
            }
        }
        if (clip.Outer is { } around)
        {
            var outer = CoverClip(around, transform, area);
            for (var i = 0; i < covered.Length; i++) covered[i] = (byte)(((covered[i] * outer[i]) + 127) / 255);
        }
        _pixelsLeft += taken;
        return covered;
    }

    private byte[] CoverMask(SvgMask mask, Matrix3x2 transform, PixelRect area)
    {
        var layer = new Layer(area);
        Draw(mask.Content, transform, layer);
        var covered = CoverClip(new SvgClip([new SvgClip.Part(new SvgOutline(Path.Rectangle(mask.Region)), FillRule.NonZero, Matrix3x2.Identity, null)]), transform, area);
        for (var i = 0; i < covered.Length; i++)
        {
            var pixel = layer.Pixels[i];
            var through = mask.IsAlpha ? pixel.W : (0.2125f * pixel.X) + (0.7154f * pixel.Y) + (0.0721f * pixel.Z);
            covered[i] = (byte)((covered[i] * Math.Clamp(through, 0, 1)) + 0.5f);
        }
        return covered;
    }

    // ---- paint ---------------------------------------------------------------------------------------------

    private void Paint(PixelRect area, SvgPaint paint, Matrix3x2 transform, in Layer layer, Layer? tiles)
    {
        if (area.Width == 0) return;
        if (paint.Pattern is not null)
        {
            if (tiles is not { } pattern) return;
            for (var y = area.Y; y < area.Bottom; y++)
            {
                var coverage = _mask.AsSpan((y - area.Y) * area.Width, area.Width);
                var source = pattern.Row(y, area.X, area.Width);
                var target = layer.Row(y, area.X, area.Width);
                for (var x = 0; x < target.Length; x++) target[x] = Over(source[x] * (paint.Opacity * coverage[x] / 255f), target[x]);
            }
            return;
        }
        if (paint.Gradient is not { } gradient)
        {
            var color = Premultiply(paint.Color, paint.Opacity);
            for (var y = area.Y; y < area.Bottom; y++)
            {
                var coverage = _mask.AsSpan((y - area.Y) * area.Width, area.Width);
                var target = layer.Row(y, area.X, area.Width);
                for (var x = 0; x < target.Length; x++)
                {
                    if (coverage[x] != 0) target[x] = Over(color * (coverage[x] / 255f), target[x]);
                }
            }
            return;
        }
        if (!Matrix3x2.Invert(gradient.Transform * transform, out var inverse) || !SvgGeometry.IsFinite(inverse)) return;
        var position = new Position(gradient);
        for (var y = area.Y; y < area.Bottom; y++)
        {
            var coverage = _mask.AsSpan((y - area.Y) * area.Width, area.Width);
            var target = layer.Row(y, area.X, area.Width);
            for (var x = 0; x < target.Length; x++)
            {
                if (coverage[x] == 0) continue;
                var t = position.At(Vector2.Transform(new Vector2(area.X + x + 0.5f, y + 0.5f), inverse));
                if (!float.IsNaN(t)) target[x] = Over(Premultiply(ColorAt(gradient, t), paint.Opacity) * (coverage[x] / 255f), target[x]);
            }
        }
    }

    /// <summary>
    /// The pixels of a pattern over the part of a layer a shape's <paramref name="bounds"/> are in; null without a pattern.
    /// Few tiles are each drawn where they are, as sharp as anything else, if they meet between pixels; else one is made
    /// of whole pixels and repeated, so nothing shows where two meet.
    /// </summary>
    private Layer? Tiles(SvgPattern? pattern, Rect bounds, Matrix3x2 around, PixelRect limit)
    {
        if (pattern is null) return null;
        var area = Pixels(bounds, limit);
        var count = (long)area.Width * area.Height;
        var transform = pattern.Transform * around;
        if (count == 0 || count > _pixelsLeft || !Spend(area) || !Matrix3x2.Invert(transform, out var inverse) || !SvgGeometry.IsFinite(inverse)) return null;
        _pixelsLeft -= count;
        var layer = new Layer(area);
        var tile = pattern.Tile;
        // A shape filled with one picture has the tile it is in, give or take what rounding does.
        var inside = bounds.TransformBounds(inverse).Deflate(MathF.Min(tile.Width, tile.Height) * 0.001f);
        var isOne = SvgGeometry.KeepsAxes(transform) && tile.Contains(inside);
        var shown = isOne ? inside : new Rect(area.X, area.Y, area.Width, area.Height).TransformBounds(inverse);
        float left = MathF.Floor((shown.Left - tile.X) / tile.Width), right = MathF.Ceiling((shown.Right - tile.X) / tile.Width);
        float top = MathF.Floor((shown.Top - tile.Y) / tile.Height), bottom = MathF.Ceiling((shown.Bottom - tile.Y) / tile.Height);
        if (isOne || ((right - left) * (bottom - top) <= MaxTiles && IsOnPixels(tile.TransformBounds(transform)) && SvgGeometry.KeepsAxes(transform)))
        {
            for (var row = top; row < bottom; row++)
            {
                for (var column = left; column < right; column++) DrawTile(pattern, Matrix3x2.CreateTranslation(column * tile.Width, row * tile.Height) * transform, layer);
            }
        }
        else
        {
            RepeatTile(pattern, transform, inverse, layer);
        }
        _pixelsLeft += count;
        return layer;
    }

    private static bool IsOnPixels(Rect rect)
    {
        return IsWhole(rect.X) && IsWhole(rect.Y) && IsWhole(rect.Width) && IsWhole(rect.Height);

        static bool IsWhole(float x) => MathF.Abs(x - MathF.Round(x)) < 0.01f;
    }

    private void DrawTile(SvgPattern pattern, Matrix3x2 transform, in Layer layer)
    {
        var area = Pixels(pattern.Tile.TransformBounds(transform), layer.Area);
        var count = (long)area.Width * area.Height;
        if (count == 0 || count > _pixelsLeft || !Spend(area)) return;
        _pixelsLeft -= count;
        var own = new Layer(area);
        Draw(pattern.Content, transform, own);
        var covered = Cover(Path.Rectangle(pattern.Tile), transform, area, FillRule.NonZero);
        for (var y = covered.Y; y < covered.Bottom; y++)
        {
            var source = own.Row(y, covered.X, covered.Width);
            var target = layer.Row(y, covered.X, covered.Width);
            // Tiles that share a pixel share it out: neither is over the other.
            for (var x = 0; x < source.Length; x++) target[x] += source[x] * (_mask[((y - covered.Y) * covered.Width) + x] / 255f);
        }
        _pixelsLeft += count;
    }

    private void RepeatTile(SvgPattern pattern, Matrix3x2 transform, Matrix3x2 inverse, in Layer layer)
    {
        var tile = pattern.Tile;
        static int Side(float x, float y, float length) => Math.Clamp((int)MathF.Round(MathF.Sqrt((x * x) + (y * y)) * length), 1, 1024);
        int width = Side(transform.M11, transform.M12, tile.Width), height = Side(transform.M21, transform.M22, tile.Height);
        var own = new Layer(new PixelRect(0, 0, width, height));
        if (!Spend(own.Area)) return;
        Draw(pattern.Content, Matrix3x2.CreateTranslation(-tile.X, -tile.Y) * Matrix3x2.CreateScale(width / tile.Width, height / tile.Height), own);
        for (var y = 0; y < layer.Area.Height; y++)
        {
            for (var x = 0; x < layer.Area.Width; x++)
            {
                var at = Vector2.Transform(new Vector2(layer.Area.X + x + 0.5f, layer.Area.Y + y + 0.5f), inverse);
                float u = (at.X - tile.X) / tile.Width, v = (at.Y - tile.Y) / tile.Height;
                u = ((u - MathF.Floor(u)) * width) - 0.5f;
                v = ((v - MathF.Floor(v)) * height) - 0.5f;
                int column = (int)MathF.Floor(u), row = (int)MathF.Floor(v);
                layer.Pixels[(y * layer.Area.Width) + x] = Vector4.Lerp(
                    Vector4.Lerp(Pixel(own, column, row), Pixel(own, column + 1, row), u - column),
                    Vector4.Lerp(Pixel(own, column, row + 1), Pixel(own, column + 1, row + 1), u - column), v - row);
            }
        }

        static Vector4 Pixel(in Layer tile, int x, int y) =>
            tile.Pixels[((y + tile.Area.Height) % tile.Area.Height * tile.Area.Width) + ((x + tile.Area.Width) % tile.Area.Width)];
    }

    private static Vector4 Premultiply(Color color, float opacity)
    {
        var alpha = color.A * opacity;
        return new Vector4(color.R * alpha, color.G * alpha, color.B * alpha, alpha);
    }

    private static Color ColorAt(SvgGradient gradient, float t)
    {
        t = gradient.Spread switch
        {
            SvgSpread.Repeat => t - MathF.Floor(t),
            SvgSpread.Reflect => MathF.Abs(t - (2 * MathF.Floor((t + 1) / 2))),
            _ => t,
        };
        var stops = gradient.Stops;
        if (t < stops[0].Offset) return stops[0].Color;
        if (!(t < stops[^1].Offset)) return stops[^1].Color;
        // The last stop at or before it.
        int low = 0, high = stops.Length - 1;
        while (high - low > 1)
        {
            var middle = (low + high) / 2;
            if (stops[middle].Offset <= t) low = middle;
            else high = middle;
        }
        var span = stops[high].Offset - stops[low].Offset;
        return span > 0 ? Color.Lerp(stops[low].Color, stops[high].Color, (t - stops[low].Offset) / span) : stops[high].Color;
    }

    /// <summary>
    /// Where a point of a gradient's space is along it. Of circles from the inner to the outer and on past both, a point
    /// is on the furthest one whose radius isn't negative; one that none goes through isn't painted.
    /// </summary>
    private readonly struct Position
    {
        private readonly bool _isRadial;
        private readonly Vector2 _start;
        private readonly Vector2 _along;
        private readonly float _radius;
        private readonly float _growth;
        private readonly float _a;

        public Position(SvgGradient gradient)
        {
            _isRadial = gradient.IsRadial;
            _start = gradient.Start;
            _along = gradient.End - gradient.Start;
            if (!_isRadial)
            {
                _along /= _along.LengthSquared();
                return;
            }
            _radius = gradient.StartRadius;
            _growth = gradient.EndRadius - gradient.StartRadius;
            _a = _along.LengthSquared() - (_growth * _growth);
        }

        public float At(Vector2 point)
        {
            var from = point - _start;
            if (!_isRadial) return Vector2.Dot(from, _along);
            var b = Vector2.Dot(from, _along) + (_radius * _growth);
            var c = from.LengthSquared() - (_radius * _radius);
            if (MathF.Abs(_a) <= 1e-6f * MathF.Max(_growth * _growth, 1e-12f))
            {
                var t = c / (2 * b);
                return b != 0 && _radius + (t * _growth) >= 0 ? t : float.NaN;
            }
            var root = (b * b) - (_a * c);
            if (root < 0) return float.NaN;
            root = MathF.Sqrt(root);
            float t1 = (b + root) / _a, t2 = (b - root) / _a;
            var (far, near) = t1 > t2 ? (t1, t2) : (t2, t1);
            return _radius + (far * _growth) >= 0 ? far : _radius + (near * _growth) >= 0 ? near : float.NaN;
        }
    }

    /// <summary>Draws a picture, each pixel the mean of samples taken bilinearly, more of them the smaller it is drawn.</summary>
    private void DrawPicture(SvgPicture picture, Matrix3x2 transform, in Layer layer)
    {
        var toBitmap = Matrix3x2.CreateScale(picture.Destination.Width / picture.Source.Width, picture.Destination.Height / picture.Source.Height);
        toBitmap = Matrix3x2.CreateTranslation(-picture.Source.X, -picture.Source.Y) * toBitmap * Matrix3x2.CreateTranslation(picture.Destination.X, picture.Destination.Y) * transform;
        if (!Matrix3x2.Invert(toBitmap, out var inverse) || !SvgGeometry.IsFinite(inverse)) return;
        var area = Cover(Path.Rectangle(picture.Destination), transform, layer.Area, FillRule.NonZero);
        var across = Samples(inverse.M11, inverse.M12);
        var down = Samples(inverse.M21, inverse.M22);
        _workLeft -= (long)area.Width * area.Height * across * down;
        var bitmap = picture.Bitmap;
        for (var y = area.Y; y < area.Bottom; y++)
        {
            var coverage = _mask.AsSpan((y - area.Y) * area.Width, area.Width);
            var target = layer.Row(y, area.X, area.Width);
            for (var x = 0; x < target.Length; x++)
            {
                if (coverage[x] == 0) continue;
                var sum = Vector4.Zero;
                for (var j = 0; j < down; j++)
                {
                    for (var i = 0; i < across; i++)
                    {
                        sum += Sample(bitmap, Vector2.Transform(new Vector2(area.X + x + ((i + 0.5f) / across), y + ((j + 0.5f) / down)), inverse));
                    }
                }
                target[x] = Over(sum * (coverage[x] / (255f * 255 * across * down)), target[x]);
            }
        }

        static int Samples(float x, float y) => Math.Clamp((int)MathF.Ceiling(MathF.Sqrt((x * x) + (y * y))), 1, 16);
    }

    private static Vector4 Sample(Bitmap bitmap, Vector2 at)
    {
        var u = Math.Clamp(at.X - 0.5f, 0, bitmap.Width - 1);
        var v = Math.Clamp(at.Y - 0.5f, 0, bitmap.Height - 1);
        int x = (int)u, y = (int)v, right = Math.Min(x + 1, bitmap.Width - 1), below = Math.Min(y + 1, bitmap.Height - 1);
        var pixels = bitmap.Pixels;
        var stride = bitmap.Stride;
        return Vector4.Lerp(
            Vector4.Lerp(Pixel(pixels, (y * stride) + (x * 4)), Pixel(pixels, (y * stride) + (right * 4)), u - x),
            Vector4.Lerp(Pixel(pixels, (below * stride) + (x * 4)), Pixel(pixels, (below * stride) + (right * 4)), u - x), v - y);

        static Vector4 Pixel(ReadOnlySpan<byte> pixels, int i) => new(pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
    }
}
