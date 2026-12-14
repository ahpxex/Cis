namespace Cis.Generators.OpenType;

/// <summary>A point of a TrueType contour: on the curve, or a quadratic control point off it.</summary>
internal readonly record struct GlyphPoint(int X, int Y, bool OnCurve = true);

/// <summary>
/// A component of a composite glyph, as fontTools' <c>GlyphComponent</c> holds one: the glyph it draws, placed by an
/// offset (<see cref="X"/>, <see cref="Y"/>) or by matching a point of the glyph so far to one of the component
/// (<see cref="Points"/>), with an optional 2×2 <see cref="Transform"/> (the rows of fontTools' matrix:
/// <c>[[XX, XY], [YX, YY]]</c>) and the flags fontTools keeps rather than calculates (<see cref="Flags"/>).
/// </summary>
internal sealed record GlyphComponent(string Glyph)
{
    public const int ArgumentsAreWords = 0x0001;
    public const int ArgumentsAreXYValues = 0x0002;
    public const int RoundXYToGrid = 0x0004;
    public const int HaveScale = 0x0008;
    public const int NonOverlapping = 0x0010;
    public const int MoreComponents = 0x0020;
    public const int HaveXAndYScale = 0x0040;
    public const int HaveTwoByTwo = 0x0080;
    public const int UseMyMetrics = 0x0200;
    public const int OverlapCompound = 0x0400;
    public const int ScaledComponentOffset = 0x0800;
    public const int UnscaledComponentOffset = 0x1000;

    public double X { get; init; }
    public double Y { get; init; }

    /// <summary>The point of the glyph so far and the point of this component that are to coincide.</summary>
    public (int First, int Second)? Points { get; init; }

    public (double XX, double XY, double YX, double YY)? Transform { get; init; }

    public int Flags { get; init; }

    /// <summary>Whether the component is placed by a whole-unit offset alone, which fontTools measures without its points.</summary>
    public bool HasOnlyIntegerTranslate => Points is null && Transform is null && X == Math.Floor(X) && Y == Math.Floor(Y);

    /// <summary>
    /// The component's data, as <c>GlyphComponent.compile</c> writes it: the flags fontTools keeps from
    /// <see cref="Flags"/> and those it calculates (more components to come, the argument and scale forms), the glyph,
    /// the arguments in bytes when they fit, then the transform in the shortest form that holds it.
    /// </summary>
    public byte[] Compile(bool more, int glyphId)
    {
        var flags = Flags & (RoundXYToGrid | UseMyMetrics | ScaledComponentOffset | UnscaledComponentOffset | NonOverlapping | OverlapCompound);
        if (more) flags |= MoreComponents;
        var arguments = new ByteWriter();
        if (Points is var (first, second))
        {
            if (first is >= 0 and <= 255 && second is >= 0 and <= 255)
            {
                arguments.U8(first).U8(second);
            }
            else
            {
                arguments.U16(first).U16(second);
                flags |= ArgumentsAreWords;
            }
        }
        else
        {
            var x = OtRound(X);
            var y = OtRound(Y);
            flags |= ArgumentsAreXYValues;
            if (x is >= -128 and <= 127 && y is >= -128 and <= 127)
            {
                arguments.U8(x & 0xFF).U8(y & 0xFF);
            }
            else
            {
                arguments.I16(x).I16(y);
                flags |= ArgumentsAreWords;
            }
        }
        if (Transform is var (xx, xy, yx, yy))
        {
            int a = F2Dot14(xx), b = F2Dot14(xy), c = F2Dot14(yx), d = F2Dot14(yy);
            if (b != 0 || c != 0)
            {
                flags |= HaveTwoByTwo;
                arguments.I16(a).I16(b).I16(c).I16(d);
            }
            else if (a != d)
            {
                flags |= HaveXAndYScale;
                arguments.I16(a).I16(d);
            }
            else
            {
                flags |= HaveScale;
                arguments.I16(a);
            }
        }
        return [.. new ByteWriter().U16(flags).U16(glyphId).ToArray(), .. arguments.ToArray()];
    }

    /// <summary>fontTools' <c>otRound</c>: to the nearest whole number, halves upwards.</summary>
    public static int OtRound(double value) => (int)Math.Floor(value + 0.5);

    private static int F2Dot14(double value) => OtRound(value * 16384);
}

/// <summary>
/// A TrueType glyph as fontTools 4.63 compiles one into glyf: simple (contours of points, no instructions), its bounds
/// from its points and the coordinates as deltas packed greedily (the shortest form for each, equal flags run together,
/// as <c>Glyph.compileDeltasGreedy</c> does); or composite, its components after one another with no instructions, its
/// bounds those <see cref="GlyphSet"/> measures.
/// </summary>
internal sealed class TrueTypeGlyph
{
    private const int OnCurve = 0x01;
    private const int XShort = 0x02;
    private const int YShort = 0x04;
    private const int Repeat = 0x08;
    private const int XSame = 0x10;
    private const int YSame = 0x20;

    public TrueTypeGlyph(IReadOnlyList<IReadOnlyList<GlyphPoint>> contours)
    {
        Contours = contours;
    }

    private TrueTypeGlyph(IReadOnlyList<GlyphComponent> components)
    {
        Contours = [];
        Components = components;
    }

    /// <summary>A glyph with no outline (a space): no data in glyf.</summary>
    public static TrueTypeGlyph Empty { get; } = new(Array.Empty<IReadOnlyList<GlyphPoint>>());

    public IReadOnlyList<IReadOnlyList<GlyphPoint>> Contours { get; }

    /// <summary>A composite glyph's components; null for a simple glyph.</summary>
    public IReadOnlyList<GlyphComponent>? Components { get; }

    public bool IsComposite => Components is not null;

    /// <summary>A glyph with no data in glyf: neither contours nor components (fontTools' numberOfContours of 0).</summary>
    public bool IsEmpty => Contours.Count == 0 && Components is null;

    public static TrueTypeGlyph Composite(params GlyphComponent[] components) => new(components);

    /// <summary>A rectangle drawn as TTGlyphPen draws moveTo, three lineTos and closePath: from the lower left, upwards.</summary>
    public static TrueTypeGlyph Rectangle(int xMin, int yMin, int xMax, int yMax) =>
        new([[new(xMin, yMin), new(xMin, yMax), new(xMax, yMax), new(xMax, yMin)]]);

    /// <summary>The bounds of a simple glyph's points (xMin, yMin, xMax, yMax); zeros for an empty glyph.</summary>
    public (int XMin, int YMin, int XMax, int YMax) Bounds
    {
        get
        {
            if (IsComposite) throw new GeneratorException("a composite glyph is measured through its glyph set");
            if (Contours.Count == 0) return (0, 0, 0, 0);
            var points = Contours.SelectMany(c => c).ToList();
            return (points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));
        }
    }

    public int PointCount => Contours.Sum(c => c.Count);

    /// <summary>
    /// The glyph's glyf data (none for an empty glyph), unpadded, with the given bounds and, for a composite, its
    /// components' glyph ids.
    /// </summary>
    public byte[] Compile((int XMin, int YMin, int XMax, int YMax) bounds, Func<string, int> glyphId)
    {
        if (IsEmpty) return [];
        var (xMin, yMin, xMax, yMax) = bounds;
        if (Components is { } components)
        {
            var composite = new ByteWriter().I16(-1).I16(xMin).I16(yMin).I16(xMax).I16(yMax);
            for (var i = 0; i < components.Count; i++)
                composite.Bytes(components[i].Compile(i < components.Count - 1, glyphId(components[i].Glyph)));
            return composite.ToArray();
        }
        var data = new ByteWriter().I16(Contours.Count).I16(xMin).I16(yMin).I16(xMax).I16(yMax);
        var end = -1;
        foreach (var contour in Contours)
        {
            end += contour.Count;
            data.U16(end);
        }
        data.U16(0);

        var flags = new List<byte>();
        var xs = new ByteWriter();
        var ys = new ByteWriter();
        int lastX = 0, lastY = 0;
        int? lastFlag = null;
        var repeat = 0;
        foreach (var point in Contours.SelectMany(c => c))
        {
            var flag = point.OnCurve ? OnCurve : 0;
            flag |= Delta(point.X - lastX, XShort, XSame, xs);
            flag |= Delta(point.Y - lastY, YShort, YSame, ys);
            (lastX, lastY) = (point.X, point.Y);
            if (flag == lastFlag && repeat != 255)
            {
                repeat++;
                if (repeat == 1)
                {
                    flags.Add((byte)flag);
                }
                else
                {
                    flags[^2] = (byte)(flag | Repeat);
                    flags[^1] = (byte)repeat;
                }
            }
            else
            {
                repeat = 0;
                flags.Add((byte)flag);
            }
            lastFlag = flag;
        }
        return [.. data.ToArray(), .. flags, .. xs.ToArray(), .. ys.ToArray()];
    }

    /// <summary>Writes a coordinate delta in its shortest form and gives its flag bits.</summary>
    private static int Delta(int delta, int shortFlag, int sameFlag, ByteWriter bytes)
    {
        if (delta == 0) return sameFlag;
        if (delta is >= -255 and <= 255)
        {
            bytes.U8(Math.Abs(delta));
            return delta > 0 ? shortFlag | sameFlag : shortFlag;
        }
        bytes.I16(delta);
        return 0;
    }
}

/// <summary>
/// The glyphs of a font by name, measured as fontTools measures them: a simple glyph by its points; a composite placed
/// by whole-unit offsets alone by its components' bounds (empty components left out, <c>tryRecalcBoundsComposite</c>);
/// any other composite by its components' points flattened, transformed and placed (<c>getCoordinates</c>), rounded to
/// whole units by <c>otRound</c>. Also the maxp values of composites.
/// </summary>
internal sealed class GlyphSet(IReadOnlyDictionary<string, TrueTypeGlyph> glyphs)
{
    private readonly Dictionary<string, (int, int, int, int)> _bounds = new(StringComparer.Ordinal);

    public TrueTypeGlyph this[string name] =>
        glyphs.TryGetValue(name, out var glyph) ? glyph : throw new GeneratorException($"no outline for glyph '{name}'");

    public (int XMin, int YMin, int XMax, int YMax) Bounds(string name)
    {
        if (_bounds.TryGetValue(name, out var known)) return known;
        var glyph = this[name];
        if (!glyph.IsComposite) return _bounds[name] = glyph.Bounds;
        if (glyph.Components!.All(c => c.HasOnlyIntegerTranslate))
        {
            (int, int, int, int)? bounds = null;
            foreach (var component in glyph.Components!)
            {
                var (xMin, yMin, xMax, yMax) = Bounds(component.Glyph);
                if (xMin == xMax && yMin == yMax) continue;
                var (x, y) = ((int)component.X, (int)component.Y);
                bounds = bounds is var (a, b, c, d)
                    ? (Math.Min(a, xMin + x), Math.Min(b, yMin + y), Math.Max(c, xMax + x), Math.Max(d, yMax + y))
                    : (xMin + x, yMin + y, xMax + x, yMax + y);
            }
            return _bounds[name] = bounds ?? (0, 0, 0, 0);
        }
        var points = Coordinates(name, 0);
        if (points.Count == 0) return _bounds[name] = (0, 0, 0, 0);
        return _bounds[name] = (GlyphComponent.OtRound(points.Min(p => p.X)), GlyphComponent.OtRound(points.Min(p => p.Y)),
            GlyphComponent.OtRound(points.Max(p => p.X)), GlyphComponent.OtRound(points.Max(p => p.Y)));
    }

    /// <summary>A glyph's points, a composite's components flattened, as <c>getCoordinates</c> places them.</summary>
    private List<(double X, double Y)> Coordinates(string name, int depth)
    {
        if (depth > 100) throw new GeneratorException($"glyph '{name}' contains a recursive component reference");
        var glyph = this[name];
        if (!glyph.IsComposite) return [.. glyph.Contours.SelectMany(c => c).Select(p => ((double)p.X, (double)p.Y))];
        var all = new List<(double X, double Y)>();
        foreach (var component in glyph.Components!)
        {
            var points = Coordinates(component.Glyph, depth + 1);
            if (component.Points is var (first, second))
            {
                if (component.Transform is { } t) points = Transform(points, t);
                var (x1, y1) = all[first];
                var (x2, y2) = points[second];
                points = Translate(points, x1 - x2, y1 - y2);
            }
            else if (component.Transform is { } t)
            {
                // fontTools' default is Microsoft's: the offset isn't scaled unless the component says so.
                points = (component.Flags & GlyphComponent.ScaledComponentOffset) != 0
                    ? Transform(Translate(points, component.X, component.Y), t)
                    : Translate(Transform(points, t), component.X, component.Y);
            }
            else
            {
                points = Translate(points, component.X, component.Y);
            }
            all.AddRange(points);
        }
        return all;
    }

    private static List<(double X, double Y)> Transform(List<(double X, double Y)> points, (double XX, double XY, double YX, double YY) t) =>
        [.. points.Select(p => (p.X * t.XX + p.Y * t.YX, p.X * t.XY + p.Y * t.YY))];

    private static List<(double X, double Y)> Translate(List<(double X, double Y)> points, double x, double y) =>
        [.. points.Select(p => (p.X + x, p.Y + y))];

    /// <summary>
    /// A composite's points, contours and depth for maxp, as <c>getCompositeMaxpValues</c> counts them: the points
    /// and contours of the simple glyphs it draws, and how deeply its composites nest (1 for components that are all
    /// simple).
    /// </summary>
    public (int Points, int Contours, int Depth) CompositeMaxpValues(string name, int depth = 1)
    {
        int points = 0, contours = 0, maxDepth = depth;
        foreach (var component in this[name].Components!)
        {
            var glyph = this[component.Glyph];
            if (glyph.IsEmpty) continue;
            if (!glyph.IsComposite)
            {
                points += glyph.PointCount;
                contours += glyph.Contours.Count;
                continue;
            }
            var (p, c, d) = CompositeMaxpValues(component.Glyph, depth + 1);
            points += p;
            contours += c;
            maxDepth = Math.Max(maxDepth, d);
        }
        return (points, contours, maxDepth);
    }
}
