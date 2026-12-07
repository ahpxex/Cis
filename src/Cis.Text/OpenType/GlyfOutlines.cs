using System.Buffers;

namespace Cis.Text;

/// <summary>
/// The <c>glyf</c> and <c>loca</c> tables: TrueType outlines, simple and composite, with <c>gvar</c> variations.
/// </summary>
internal sealed class GlyfOutlines
{
    /// <summary>
    /// How deep composites may nest. Real fonts use two or three levels; this stops reference cycles, and the
    /// component and variation budgets bound the work of anything that nests legitimately.
    /// </summary>
    internal const int MaxDepth = 16;

    /// <summary>How many components one glyph may expand to, so nesting cannot multiply the work without bound.</summary>
    private const int MaxComponents = 4096;

    /// <summary>
    /// The gvar work one glyph may take (see <see cref="GlyphVariations.Apply"/>): far above a real glyph (a thousand
    /// points times a few dozen tuples), far below what crafted data could otherwise demand.
    /// </summary>
    private const int MaxVariationWork = 1 << 23;

    private const int OnCurve = 0x01;
    private const int XShort = 0x02;
    private const int YShort = 0x04;
    private const int Repeat = 0x08;
    private const int XSameOrPositive = 0x10;
    private const int YSameOrPositive = 0x20;

    private const int ArgsAreWords = 0x0001;
    private const int ArgsAreXYValues = 0x0002;
    private const int HaveScale = 0x0008;
    private const int MoreComponents = 0x0020;
    private const int HaveXYScale = 0x0040;
    private const int HaveTwoByTwo = 0x0080;
    private const int ScaledComponentOffset = 0x0800;
    private const int UnscaledComponentOffset = 0x1000;

    private readonly FontBytes _glyf;
    private readonly FontBytes _loca;
    private readonly bool _longOffsets;
    private readonly int _glyphCount;

    public GlyfOutlines(FontBytes glyf, FontBytes loca, int indexToLocFormat, int glyphCount)
    {
        if (indexToLocFormat is not (0 or 1)) InvalidFontException.Throw("The head table has an unknown loca format.");
        _longOffsets = indexToLocFormat == 1;
        loca.CheckArray(0, glyphCount + 1, _longOffsets ? 4 : 2, "loca table");
        _glyf = glyf;
        _loca = loca;
        _glyphCount = glyphCount;
    }

    private readonly record struct Component(int Flags, ushort Glyph, int Arg1, int Arg2, float A, float B, float C, float D);

    /// <summary>
    /// Decodes <paramref name="glyph"/> into <paramref name="points"/>, varied to <paramref name="coordinates"/>
    /// (empty for the default instance), with its origin moved to the left phantom point.
    /// </summary>
    /// <returns>The glyph's advance width (the distance between its phantom points).</returns>
    public float Decode(int glyph, GlyphPoints points, HorizontalMetrics metrics, GlyphVariations? gvar, ReadOnlySpan<float> coordinates)
    {
        var context = new Context(points, metrics, coordinates.IsEmpty ? null : gvar);
        Load(glyph, 0, ref context, coordinates, out var left, out var right);
        if (left != 0)
        {
            foreach (ref var x in points.X) x -= left;
        }
        return right - left;
    }

    /// <summary>What one glyph's decoding shares across its components, including the budgets they draw on.</summary>
    private ref struct Context(GlyphPoints points, HorizontalMetrics metrics, GlyphVariations? gvar)
    {
        public readonly GlyphPoints Points = points;
        public readonly HorizontalMetrics Metrics = metrics;
        public readonly GlyphVariations? Gvar = gvar;
        public int Components = MaxComponents;
        public int VariationWork = MaxVariationWork;
    }

    private FontBytes GlyphData(int glyph)
    {
        if (glyph >= _glyphCount) InvalidFontException.Throw($"Glyph {glyph} does not exist.");
        var (start, end) = _longOffsets
            ? ((long)_loca.U32(4L * glyph), (long)_loca.U32((4L * glyph) + 4))
            : (2L * _loca.U16(2L * glyph), 2L * _loca.U16((2L * glyph) + 2));
        if (end < start) InvalidFontException.Throw($"Glyph {glyph} ends before it starts in loca.");
        return end == start ? default : _glyf.Slice(start, end - start);
    }

    private void Load(int glyph, int depth, ref Context context, ReadOnlySpan<float> coordinates, out float left, out float right)
    {
        var data = GlyphData(glyph);
        var lsb = context.Metrics.LeftSideBearing(glyph);
        var advance = context.Metrics.Advance(glyph);
        if (data.IsEmpty)
        {
            // No outline, but the phantom points still vary (the advance of a space can change).
            Span<float> px = [-lsb, advance - lsb, 0, 0];
            Span<float> py = [0, 0, 0, 0];
            context.Gvar?.Apply(glyph, coordinates, px, py, [], ref context.VariationWork);
            (left, right) = (px[0], px[1]);
            return;
        }
        if (data.Length < 10) InvalidFontException.Throw($"Glyph {glyph} is too short for its header.");
        var contours = data.I16(0);
        var xMin = data.I16(2);
        var leftX = xMin - lsb;
        if (contours >= 0) LoadSimple(glyph, data, contours, leftX, leftX + advance, ref context, coordinates, out left, out right);
        else LoadComposite(glyph, data, depth, leftX, leftX + advance, ref context, coordinates, out left, out right);
    }

    private static void LoadSimple(int glyph, FontBytes data, int contours, float leftX, float rightX, ref Context context, ReadOnlySpan<float> coordinates, out float left, out float right)
    {
        var points = context.Points;
        data.CheckArray(10, contours, 2, "glyph contour list");
        var count = contours == 0 ? 0 : data.U16(8 + (2L * contours)) + 1;
        var localEnds = contours <= 64 ? stackalloc int[contours] : new int[contours];
        var previous = -1;
        for (var c = 0; c < contours; c++)
        {
            var end = data.U16(10 + (2L * c));
            if (end <= previous) InvalidFontException.Throw($"Glyph {glyph} has contours out of order.");
            localEnds[c] = previous = end;
        }

        var instructions = data.U16(10 + (2L * contours));
        var at = 12 + (2L * contours) + instructions;
        var start = points.Count;
        points.Extend(count + 4);
        var xs = points.X[start..];
        var ys = points.Y[start..];
        var flags = points.Flags[start..];

        for (var i = 0; i < count;)
        {
            var flag = data.U8(at++);
            var repeat = (flag & Repeat) != 0 ? data.U8(at++) + 1 : 1;
            if (i + repeat > count) InvalidFontException.Throw($"Glyph {glyph} repeats flags past its last point.");
            for (var r = 0; r < repeat; r++) flags[i++] = flag;
        }
        var value = 0;
        for (var i = 0; i < count; i++)
        {
            var flag = flags[i];
            if ((flag & XShort) != 0)
            {
                var d = data.U8(at++);
                value += (flag & XSameOrPositive) != 0 ? d : -d;
            }
            else if ((flag & XSameOrPositive) == 0)
            {
                value += data.I16(at);
                at += 2;
            }
            xs[i] = value;
        }
        value = 0;
        for (var i = 0; i < count; i++)
        {
            var flag = flags[i];
            if ((flag & YShort) != 0)
            {
                var d = data.U8(at++);
                value += (flag & YSameOrPositive) != 0 ? d : -d;
            }
            else if ((flag & YSameOrPositive) == 0)
            {
                value += data.I16(at);
                at += 2;
            }
            ys[i] = value;
            flags[i] = (byte)(flag & OnCurve);
        }

        SetPhantoms(xs[count..], ys[count..], flags[count..], leftX, rightX);
        context.Gvar?.Apply(glyph, coordinates, xs, ys, localEnds, ref context.VariationWork);
        (left, right) = (xs[count], xs[count + 1]);
        points.Truncate(start + count);
        foreach (var end in localEnds) points.AddContourEnd(start + end);
    }

    private void LoadComposite(int glyph, FontBytes data, int depth, float leftX, float rightX, ref Context context, ReadOnlySpan<float> coordinates, out float left, out float right)
    {
        if (depth >= MaxDepth) InvalidFontException.Throw($"Glyph {glyph} nests composites more than {MaxDepth} deep.");
        var components = ArrayPool<Component>.Shared.Rent(16);
        var offsetsX = Array.Empty<float>();
        var offsetsY = Array.Empty<float>();
        try
        {
            var count = 0;
            long at = 10;
            int flags;
            do
            {
                flags = data.U16(at);
                var component = data.U16(at + 2);
                at += 4;
                int arg1, arg2;
                var xy = (flags & ArgsAreXYValues) != 0;
                if ((flags & ArgsAreWords) != 0)
                {
                    (arg1, arg2) = xy ? ((int)data.I16(at), (int)data.I16(at + 2)) : (data.U16(at), data.U16(at + 2));
                    at += 4;
                }
                else
                {
                    (arg1, arg2) = xy ? ((int)data.I8(at), (int)data.I8(at + 1)) : (data.U8(at), data.U8(at + 1));
                    at += 2;
                }
                float a = 1, b = 0, c = 0, d = 1;
                if ((flags & HaveScale) != 0)
                {
                    a = d = data.F2Dot14(at);
                    at += 2;
                }
                else if ((flags & HaveXYScale) != 0)
                {
                    (a, d) = (data.F2Dot14(at), data.F2Dot14(at + 2));
                    at += 4;
                }
                else if ((flags & HaveTwoByTwo) != 0)
                {
                    (a, b, c, d) = (data.F2Dot14(at), data.F2Dot14(at + 2), data.F2Dot14(at + 4), data.F2Dot14(at + 6));
                    at += 8;
                }
                if (--context.Components < 0) InvalidFontException.Throw($"Glyph {glyph} expands to more than {MaxComponents} components.");
                if (count == components.Length)
                {
                    var larger = ArrayPool<Component>.Shared.Rent(count * 2);
                    components.AsSpan(0, count).CopyTo(larger);
                    ArrayPool<Component>.Shared.Return(components);
                    components = larger;
                }
                components[count++] = new Component(flags, component, arg1, arg2, a, b, c, d);
            }
            while ((flags & MoreComponents) != 0);

            // The composite's own variation "points" are its component offsets, then its phantom points.
            offsetsX = ArrayPool<float>.Shared.Rent(count + 4);
            offsetsY = ArrayPool<float>.Shared.Rent(count + 4);
            Span<byte> unusedFlags = stackalloc byte[4];
            for (var i = 0; i < count; i++) (offsetsX[i], offsetsY[i]) = (components[i].Arg1, components[i].Arg2);
            SetPhantoms(offsetsX.AsSpan(count, 4), offsetsY.AsSpan(count, 4), unusedFlags, leftX, rightX);
            context.Gvar?.Apply(glyph, coordinates, offsetsX.AsSpan(0, count + 4), offsetsY.AsSpan(0, count + 4), [], ref context.VariationWork);
            (left, right) = (offsetsX[count], offsetsX[count + 1]);

            var points = context.Points;
            var first = points.Count;
            for (var i = 0; i < count; i++)
            {
                var component = components[i];
                var start = points.Count;
                Load(component.Glyph, depth + 1, ref context, coordinates, out _, out _);
                var xs = points.X[start..];
                var ys = points.Y[start..];
                var transformed = component.A != 1 || component.B != 0 || component.C != 0 || component.D != 1;
                if (transformed)
                {
                    for (var p = 0; p < xs.Length; p++)
                    {
                        var (x, y) = (xs[p], ys[p]);
                        xs[p] = (component.A * x) + (component.C * y);
                        ys[p] = (component.B * x) + (component.D * y);
                    }
                }

                float dx, dy;
                if ((component.Flags & ArgsAreXYValues) != 0)
                {
                    (dx, dy) = (offsetsX[i], offsetsY[i]);
                    var scaled = (component.Flags & (ScaledComponentOffset | UnscaledComponentOffset)) == ScaledComponentOffset;
                    if (scaled && transformed) (dx, dy) = ((component.A * dx) + (component.C * dy), (component.B * dx) + (component.D * dy));
                }
                else
                {
                    // Point matching: place the component so its point Arg2 lands on the composite's point Arg1.
                    var parent = first + component.Arg1;
                    var child = start + component.Arg2;
                    if (parent >= start || child >= points.Count) InvalidFontException.Throw($"Glyph {glyph} matches a point that does not exist.");
                    (dx, dy) = (points.X[parent] - points.X[child], points.Y[parent] - points.Y[child]);
                }
                if (dx != 0 || dy != 0)
                {
                    for (var p = 0; p < xs.Length; p++)
                    {
                        xs[p] += dx;
                        ys[p] += dy;
                    }
                }
            }
        }
        finally
        {
            ArrayPool<Component>.Shared.Return(components);
            if (offsetsX.Length > 0) ArrayPool<float>.Shared.Return(offsetsX);
            if (offsetsY.Length > 0) ArrayPool<float>.Shared.Return(offsetsY);
        }
    }

    private static void SetPhantoms(Span<float> x, Span<float> y, Span<byte> flags, float leftX, float rightX)
    {
        // Left and right side bearing points; the vertical pair is unused without vmtx but takes part in gvar.
        (x[0], x[1], x[2], x[3]) = (leftX, rightX, 0, 0);
        y[..4].Clear();
        flags[..4].Clear();
    }
}
