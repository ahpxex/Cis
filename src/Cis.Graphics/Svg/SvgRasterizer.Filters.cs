using System.Numerics;
using Cis.Graphics.Rasterization;

namespace Cis.Graphics.Svg;

/// <content>
/// Filters: an element's pixels go through steps, each a picture of the same size, and what the last makes is drawn.
/// Steps are worked out at the pixels shown, so a filtered element is as sharp as any other; one that is turned or
/// skewed is filtered upright, as filters are of its own space, and turned then.
/// </content>
internal sealed partial class SvgRasterizer
{
    /// <summary>The most a blur spreads, in pixels: what is blurred further is nearly even already.</summary>
    private const float MaxDeviation = 500;

    /// <summary>The most pixels an element is filtered in, as browsers have it too: a larger one is filtered smaller and stretched.</summary>
    private const int MaxFiltered = 4096 * 4096;

    private static readonly float[] s_toLinear = Table(x => x <= 0.04045f ? x / 12.92f : MathF.Pow((x + 0.055f) / 1.055f, 2.4f));

    /// <summary>By the square root of the light, which spreads out the dark end, where the curve is steep.</summary>
    private static readonly float[] s_toEncoded = Table(x => x * x <= 0.0031308f ? x * x * 12.92f : (1.055f * MathF.Pow(x * x, 1 / 2.4f)) - 0.055f);

    private void DrawFiltered(SvgGroup group, SvgFilter filter, Matrix3x2 transform, in Layer layer)
    {
        if (filter.Steps.Count == 0 || !SvgGeometry.IsFinite(transform)) return;
        // Straight into the layer's pixels, if they lie as the element's space does; else into pixels of its own.
        var isDirect = transform.M12 == 0 && transform.M21 == 0 && transform.M11 > 0 && transform.M22 > 0;
        var space = isDirect ? transform : Matrix3x2.CreateScale(new Vector2(transform.M11, transform.M12).Length(), new Vector2(transform.M21, transform.M22).Length());
        if (!Matrix3x2.Invert(transform, out var inverse)) return;
        var area = Room(filter, space, inverse * space, layer.Area);
        var count = (long)area.Width * area.Height;
        if (count > MaxFiltered)
        {
            isDirect = false;
            space = Matrix3x2.CreateScale(space.M11, space.M22) * Matrix3x2.CreateScale((float)Math.Sqrt((double)MaxFiltered / count));
            area = Room(filter, space, inverse * space, layer.Area);
        }
        var back = inverse * space;
        if (!SvgGeometry.IsFinite(back) || !TryTake(area)) return;
        var source = new Layer(area);
        foreach (var child in group.Children) Draw(child, space, source);
        if (new Filtering(this, filter, space, source).Run() is { } result)
        {
            if (isDirect)
            {
                var common = Intersect(area, layer.Area);
                for (var y = common.Y; y < common.Bottom; y++) result.Row(y, common.X, common.Width).CopyTo(layer.Row(y, common.X, common.Width));
            }
            else
            {
                Turn(result, back, layer);
            }
        }
        _pixelsLeft += (long)area.Width * area.Height;
    }

    /// <summary>The pixels of <paramref name="space"/> a filter needs for what is shown in <paramref name="shown"/>, which <paramref name="back"/> puts there.</summary>
    private static PixelRect Room(SvgFilter filter, Matrix3x2 space, Matrix3x2 back, PixelRect shown)
    {
        // A pixel may be mixed from the four around where it comes from.
        var seen = new Rect(shown.X, shown.Y, shown.Width, shown.Height).TransformBounds(back).Inflate(1);
        // Some more than it needs: how far is rounded to pixels in every step.
        var reach = filter.Reach;
        float across = Within(reach.Width * space.M11) + (2 * filter.Steps.Count), down = Within(reach.Height * space.M22) + (2 * filter.Steps.Count);
        var limit = Pixels(Rect.FromLTRB(seen.Left - across, seen.Top - down, seen.Right + across, seen.Bottom + down), new PixelRect(-(1 << 29), -(1 << 29), 1 << 30, 1 << 30));
        return Pixels(filter.Region.TransformBounds(space), limit);

        static float Within(float length) => length < 1 << 28 ? length : 1 << 28;
    }

    private bool TryTake(PixelRect area)
    {
        var count = (long)area.Width * area.Height;
        if (count == 0 || count > _pixelsLeft || !Spend(area)) return false;
        _pixelsLeft -= count;
        return true;
    }

    private static PixelRect Intersect(PixelRect a, PixelRect b)
    {
        int left = Math.Max(a.X, b.X), top = Math.Max(a.Y, b.Y);
        return new PixelRect(left, top, Math.Max(0, Math.Min(a.Right, b.Right) - left), Math.Max(0, Math.Min(a.Bottom, b.Bottom) - top));
    }

    private static void Turn(in Layer from, Matrix3x2 back, in Layer to)
    {
        for (var y = 0; y < to.Area.Height; y++)
        {
            for (var x = 0; x < to.Area.Width; x++)
            {
                var at = Vector2.Transform(new Vector2(to.Area.X + x + 0.5f, to.Area.Y + y + 0.5f), back) - new Vector2(from.Area.X + 0.5f, from.Area.Y + 0.5f);
                // Also what isn't a number is outside.
                if (!(at.X > -1 && at.Y > -1 && at.X < from.Area.Width && at.Y < from.Area.Height)) continue;
                int column = (int)MathF.Floor(at.X), row = (int)MathF.Floor(at.Y);
                to.Pixels[(y * to.Area.Width) + x] = Vector4.Lerp(
                    Vector4.Lerp(Pixel(from, column, row), Pixel(from, column + 1, row), at.X - column),
                    Vector4.Lerp(Pixel(from, column, row + 1), Pixel(from, column + 1, row + 1), at.X - column), at.Y - row);
            }
        }

        static Vector4 Pixel(in Layer layer, int x, int y) =>
            x < 0 || y < 0 || x >= layer.Area.Width || y >= layer.Area.Height ? Vector4.Zero : layer.Pixels[(y * layer.Area.Width) + x];
    }

    // ---- colors --------------------------------------------------------------------------------------------

    private static float[] Table(Func<float, float> curve)
    {
        var table = new float[4098];
        for (var i = 0; i < table.Length; i++) table[i] = curve(MathF.Min(1, i / 4096f));
        return table;
    }

    private static float Look(float[] table, float at)
    {
        at = Fraction(at) * 4096;
        var index = (int)at;
        return float.Lerp(table[index], table[index + 1], at - index);
    }

    /// <summary>A number kept from 0 to 1; one that isn't a number is 0.</summary>
    private static float Fraction(float value) => value > 0 ? MathF.Min(value, 1) : 0;

    private static Color ToLinear(Color color) => new(Look(s_toLinear, color.R), Look(s_toLinear, color.G), Look(s_toLinear, color.B), color.A);

    private static void Encode(Span<Vector4> pixels, bool toLinear)
    {
        for (var i = 0; i < pixels.Length; i++)
        {
            var pixel = pixels[i];
            // Black and nothing are the same in both.
            if (pixel.W <= 0 || (pixel.X == 0 && pixel.Y == 0 && pixel.Z == 0)) continue;
            var over = 1 / pixel.W;
            pixels[i] = toLinear
                ? new Vector4(Look(s_toLinear, pixel.X * over) * pixel.W, Look(s_toLinear, pixel.Y * over) * pixel.W, Look(s_toLinear, pixel.Z * over) * pixel.W, pixel.W)
                : new Vector4(
                    Look(s_toEncoded, MathF.Sqrt(Fraction(pixel.X * over))) * pixel.W, Look(s_toEncoded, MathF.Sqrt(Fraction(pixel.Y * over))) * pixel.W,
                    Look(s_toEncoded, MathF.Sqrt(Fraction(pixel.Z * over))) * pixel.W, pixel.W);
        }
    }

    // ---- steps ---------------------------------------------------------------------------------------------

    /// <summary>One filter at work on one element. A step changes the pixels it takes, which are a copy unless no later step takes them too.</summary>
    private sealed class Filtering(SvgRasterizer owner, SvgFilter filter, Matrix3x2 space, Layer source)
    {
        private readonly PixelRect _area = source.Area;
        private readonly Vector4[]?[] _results = new Vector4[]?[filter.Steps.Count];
        private readonly int[] _uses = new int[filter.Steps.Count];
        private readonly Stack<Vector4[]> _spare = new();
        private long _taken;

        /// <summary>What the last step makes; null if that takes more than there is left.</summary>
        public Layer? Run()
        {
            var steps = filter.Steps;
            foreach (var step in steps)
            {
                foreach (var input in step.Inputs)
                {
                    if (input >= 0) _uses[input]++;
                }
            }
            _uses[^1]++;
            try
            {
                for (var i = 0; i < steps.Count; i++)
                {
                    // One nothing is made of.
                    if (_uses[i] == 0) continue;
                    if (!owner.Spend(_area) || Make(steps[i]) is not { } made) return null;
                    Cut(made, Pixels(steps[i].Region.TransformBounds(space), _area));
                    _results[i] = made;
                }
                return Take(steps.Count - 1, isLinear: false) is { } last ? new Layer(_area, last) : null;
            }
            finally
            {
                owner._pixelsLeft += _taken;
            }
        }

        /// <summary>Pixels with anything in them; null if there are no more.</summary>
        private Vector4[]? Rent()
        {
            if (_spare.TryPop(out var pixels)) return pixels;
            if (source.Pixels.Length > owner._pixelsLeft) return null;
            owner._pixelsLeft -= source.Pixels.Length;
            _taken += source.Pixels.Length;
            return new Vector4[source.Pixels.Length];
        }

        /// <summary>An input's pixels to change, in the colors asked for.</summary>
        private Vector4[]? Take(int input, bool isLinear)
        {
            var from = input >= 0 ? _results[input]! : source.Pixels;
            var pixels = from;
            if (input >= 0 && --_uses[input] == 0)
            {
                _results[input] = null;
            }
            else
            {
                if ((pixels = Rent()) is null) return null;
                from.CopyTo(pixels, 0);
            }
            if (input == SvgFilterStep.Alpha)
            {
                for (var i = 0; i < pixels.Length; i++) pixels[i] = new Vector4(0, 0, 0, pixels[i].W);
            }
            else if (isLinear != (input >= 0 && filter.Steps[input].IsLinear))
            {
                Encode(pixels, isLinear);
            }
            return pixels;
        }

        /// <summary>Leaves only what is inside a rectangle.</summary>
        private void Cut(Vector4[] pixels, PixelRect to)
        {
            if (to == _area) return;
            for (var y = _area.Y; y < _area.Bottom; y++)
            {
                var row = pixels.AsSpan((y - _area.Y) * _area.Width, _area.Width);
                if (y < to.Y || y >= to.Bottom)
                {
                    row.Clear();
                    continue;
                }
                row[..(to.X - _area.X)].Clear();
                row[(to.Right - _area.X)..].Clear();
            }
        }

        private Vector4[]? Make(SvgFilterStep step)
        {
            if (step is SvgFilterStep.Flood flood)
            {
                var filled = Rent();
                filled?.AsSpan().Fill(Premultiply(step.IsLinear ? ToLinear(flood.Color) : flood.Color, 1));
                return filled;
            }
            if (step is SvgFilterStep.Merge && step.Inputs.Length == 0)
            {
                var empty = Rent();
                empty?.AsSpan().Clear();
                return empty;
            }
            if (Take(step.Inputs[0], step.IsLinear) is not { } pixels) return null;
            switch (step)
            {
                case SvgFilterStep.Offset offset:
                    return Shift(pixels, offset.X * space.M11, offset.Y * space.M22);
                case SvgFilterStep.Blur blur:
                    return Blur(pixels, blur.X * space.M11, blur.Y * space.M22);
                case SvgFilterStep.Shadow shadow:
                    return Shadow(pixels, shadow);
                case SvgFilterStep.Morphology morphology:
                    return Spread(pixels, morphology.Dilates, morphology.X * space.M11, morphology.Y * space.M22);
                case SvgFilterStep.ColorMatrix matrix:
                    Transform(pixels, matrix.Matrix);
                    return pixels;
                case SvgFilterStep.Transfer transfer:
                    Transform(pixels, transfer.Functions);
                    return pixels;
                case SvgFilterStep.Blend blend:
                    if (Take(step.Inputs[1], step.IsLinear) is not { } backdrop) return null;
                    SvgBlend.Mix(pixels, backdrop, blend.Mode);
                    _spare.Push(backdrop);
                    return pixels;
                case SvgFilterStep.Composite composite:
                    if (Take(step.Inputs[1], step.IsLinear) is not { } under) return null;
                    SvgBlend.Compose(pixels, under, composite.Operator, composite.Numbers);
                    _spare.Push(under);
                    return pixels;
                case SvgFilterStep.Merge:
                    foreach (var input in step.Inputs.AsSpan(1))
                    {
                        if (!owner.Spend(_area) || Take(input, step.IsLinear) is not { } above) return null;
                        for (var i = 0; i < pixels.Length; i++) pixels[i] = Over(above[i], pixels[i]);
                        _spare.Push(above);
                    }
                    return pixels;
                case SvgFilterStep.Tiled tiled:
                    return Repeat(pixels, Pixels(tiled.Tile.TransformBounds(space), _area));
                default:
                    return pixels;
            }
        }

        private Vector4[]? Shadow(Vector4[] pixels, SvgFilterStep.Shadow shadow)
        {
            if (Rent() is not { } cast) return null;
            var color = Premultiply(shadow.IsLinear ? ToLinear(shadow.Color) : shadow.Color, 1);
            for (var i = 0; i < cast.Length; i++) cast[i] = color * pixels[i].W;
            if (Blur(cast, shadow.BlurX * space.M11, shadow.BlurY * space.M22) is not { } blurred || Shift(blurred, shadow.X * space.M11, shadow.Y * space.M22) is not { } moved) return null;
            for (var i = 0; i < pixels.Length; i++) pixels[i] = Over(pixels[i], moved[i]);
            _spare.Push(moved);
            return pixels;
        }

        /// <summary>Moves by whole pixels, so nothing blurs.</summary>
        private Vector4[]? Shift(Vector4[] pixels, float x, float y)
        {
            int dx = Whole(x, _area.Width), dy = Whole(y, _area.Height), width = _area.Width;
            if (dx == 0 && dy == 0) return pixels;
            if (Rent() is not { } moved) return null;
            moved.AsSpan().Clear();
            var count = width - Math.Abs(dx);
            for (var row = Math.Max(0, dy); row < Math.Min(_area.Height, _area.Height + dy); row++)
            {
                pixels.AsSpan(((row - dy) * width) + Math.Max(0, -dx), count).CopyTo(moved.AsSpan((row * width) + Math.Max(0, dx)));
            }
            _spare.Push(pixels);
            return moved;

            // As far as the side is, all is gone.
            static int Whole(float distance, int side) => (int)Math.Clamp(MathF.Round(distance), -side, side);
        }

        private Vector4[]? Repeat(Vector4[] pixels, PixelRect tile)
        {
            if (Rent() is not { } repeated) return null;
            repeated.AsSpan().Clear();
            if (tile.Width > 0 && tile.Height > 0)
            {
                for (var y = 0; y < _area.Height; y++)
                {
                    var from = pixels.AsSpan((((Modulo(_area.Y + y - tile.Y, tile.Height) + tile.Y - _area.Y) * _area.Width) + tile.X) - _area.X, tile.Width);
                    var to = repeated.AsSpan(y * _area.Width, _area.Width);
                    for (var x = 0; x < to.Length; x++) to[x] = from[Modulo(_area.X + x - tile.X, tile.Width)];
                }
            }
            _spare.Push(pixels);
            return repeated;

            static int Modulo(int value, int by) => ((value % by) + by) % by;
        }

        // ---- blur ------------------------------------------------------------------------------------------

        /// <summary>Blurs across, then down: each pass writes its rows as columns, so the second finds columns as rows and leaves everything the right way round.</summary>
        private Vector4[]? Blur(Vector4[] pixels, float x, float y)
        {
            if (!(x > 0 || y > 0)) return pixels;
            if (Rent() is not { } turned) return null;
            BlurRows(pixels, turned, _area.Width, _area.Height, x);
            BlurRows(turned, pixels, _area.Height, _area.Width, y);
            _spare.Push(turned);
            return pixels;
        }

        private void BlurRows(Vector4[] from, Vector4[] to, int width, int height, float deviation)
        {
            deviation = deviation > 0 ? MathF.Min(deviation, MaxDeviation) : 0;
            if (deviation < 0.05f)
            {
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x++) to[(x * height) + y] = from[(y * width) + x];
                }
                return;
            }
            if (deviation < 2)
            {
                // Few enough pixels to weigh each.
                var reach = (int)MathF.Ceiling(deviation * 3);
                var weights = new float[(2 * reach) + 1];
                var total = 0f;
                for (var i = 0; i < weights.Length; i++) total += weights[i] = MathF.Exp((i - reach) * (i - reach) / (-2 * deviation * deviation));
                for (var i = 0; i < weights.Length; i++) weights[i] /= total;
                owner._workLeft -= (long)width * height * weights.Length / 4;
                for (var y = 0; y < height; y++)
                {
                    var row = from.AsSpan(y * width, width);
                    for (var x = 0; x < width; x++)
                    {
                        var sum = Vector4.Zero;
                        for (var i = Math.Max(0, reach - x); i < Math.Min(weights.Length, width - x + reach); i++) sum += row[x + i - reach] * weights[i];
                        to[(x * height) + y] = sum;
                    }
                }
                return;
            }
            // Three means of a row of pixels, one of the other, are as good as the curve, however wide.
            var box = (int)MathF.Floor((deviation * 3 * MathF.Sqrt(2 * MathF.PI) / 4) + 0.5f);
            // Of an even number there is no middle: one mean leans to the left, one to the right, and the third takes one more.
            var half = box / 2;
            var isOdd = box % 2 == 1;
            var margin = (3 * half) + 1;
            var line = new Vector4[width + (2 * margin)];
            var next = new Vector4[line.Length];
            owner._workLeft -= (long)line.Length * height * 3;
            for (var y = 0; y < height; y++)
            {
                line.AsSpan().Clear();
                from.AsSpan(y * width, width).CopyTo(line.AsSpan(margin));
                Mean(line, next, half, isOdd ? half : half - 1);
                Mean(next, line, isOdd ? half : half - 1, half);
                Mean(line, next, half, half);
                // What rounding leaves of the sums is not less than nothing.
                for (var x = 0; x < width; x++) to[(x * height) + y] = Vector4.Max(next[margin + x], Vector4.Zero);
            }
        }

        /// <summary>Makes each pixel the mean of itself, those before it and those after it.</summary>
        private static void Mean(Vector4[] from, Vector4[] to, int before, int after)
        {
            var part = 1f / (before + after + 1);
            var sum = Vector4.Zero;
            for (var i = 0; i < Math.Min(after, from.Length); i++) sum += from[i];
            for (var i = 0; i < from.Length; i++)
            {
                if (i + after < from.Length) sum += from[i + after];
                to[i] = sum * part;
                if (i - before >= 0) sum -= from[i - before];
            }
        }

        // ---- morphology ------------------------------------------------------------------------------------

        private Vector4[]? Spread(Vector4[] pixels, bool dilates, float x, float y)
        {
            // Of no more than the area there is nothing further away; what is outside is empty.
            int across = (int)Math.Clamp(MathF.Round(x), 0, _area.Width), down = (int)Math.Clamp(MathF.Round(y), 0, _area.Height);
            if (across == 0 && down == 0) return pixels;
            if (Rent() is not { } turned) return null;
            SpreadRows(pixels, turned, _area.Width, _area.Height, across, dilates);
            SpreadRows(turned, pixels, _area.Height, _area.Width, down, dilates);
            _spare.Push(turned);
            return pixels;
        }

        /// <summary>
        /// The most (or least) of the pixels up to <paramref name="radius"/> to both sides, written as columns. Rows are
        /// cut into pieces as long as that window, and the window's is that of the end of one piece and the start of the
        /// next, so it takes as long for any radius.
        /// </summary>
        private static void SpreadRows(Vector4[] from, Vector4[] to, int width, int height, int radius, bool dilates)
        {
            var window = (2 * radius) + 1;
            var line = new Vector4[width + (2 * radius)];
            var starts = new Vector4[line.Length];
            var ends = new Vector4[line.Length];
            for (var y = 0; y < height; y++)
            {
                from.AsSpan(y * width, width).CopyTo(line.AsSpan(radius));
                for (var i = 0; i < line.Length; i++) starts[i] = i % window == 0 ? line[i] : Best(starts[i - 1], line[i], dilates);
                for (var i = line.Length - 1; i >= 0; i--) ends[i] = i == line.Length - 1 || i % window == window - 1 ? line[i] : Best(ends[i + 1], line[i], dilates);
                for (var x = 0; x < width; x++) to[(x * height) + y] = Best(ends[x], starts[x + window - 1], dilates);
            }

            static Vector4 Best(Vector4 a, Vector4 b, bool dilates) => dilates ? Vector4.Max(a, b) : Vector4.Min(a, b);
        }

        // ---- colors ----------------------------------------------------------------------------------------

        private static void Transform(Vector4[] pixels, float[] m)
        {
            Vector4 red = new(m[0], m[5], m[10], m[15]), green = new(m[1], m[6], m[11], m[16]), blue = new(m[2], m[7], m[12], m[17]), alpha = new(m[3], m[8], m[13], m[18]), added = new(m[4], m[9], m[14], m[19]);
            for (var i = 0; i < pixels.Length; i++)
            {
                var color = Divided(pixels[i]);
                pixels[i] = Multiplied((red * color.X) + (green * color.Y) + (blue * color.Z) + (alpha * color.W) + added);
            }
        }

        private static void Transform(Vector4[] pixels, Func<float, float>?[] functions)
        {
            for (var i = 0; i < pixels.Length; i++)
            {
                var color = Divided(pixels[i]);
                if (functions[0] is { } red) color.X = red(Fraction(color.X));
                if (functions[1] is { } green) color.Y = green(Fraction(color.Y));
                if (functions[2] is { } blue) color.Z = blue(Fraction(color.Z));
                if (functions[3] is { } alpha) color.W = alpha(Fraction(color.W));
                pixels[i] = Multiplied(color);
            }
        }

        private static Vector4 Divided(Vector4 pixel) => pixel.W > 0 ? new Vector4(pixel.X / pixel.W, pixel.Y / pixel.W, pixel.Z / pixel.W, pixel.W) : Vector4.Zero;

        private static Vector4 Multiplied(Vector4 color)
        {
            var alpha = Fraction(color.W);
            return new Vector4(Fraction(color.X) * alpha, Fraction(color.Y) * alpha, Fraction(color.Z) * alpha, alpha);
        }
    }
}
