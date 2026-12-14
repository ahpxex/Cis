namespace Cis.Generators.OpenType;

/// <summary>A point of a TrueType contour: on the curve, or a quadratic control point off it.</summary>
internal readonly record struct GlyphPoint(int X, int Y, bool OnCurve = true);

/// <summary>
/// A simple TrueType glyph (contours of points, no instructions), compiled into glyf data as fontTools 4.63 compiles
/// one: its bounds from its points, and the coordinates as deltas packed greedily (the shortest form for each, equal
/// flags run together), as <c>Glyph.compileDeltasGreedy</c> does.
/// </summary>
internal sealed class TrueTypeGlyph(IReadOnlyList<IReadOnlyList<GlyphPoint>> contours)
{
    private const int OnCurve = 0x01;
    private const int XShort = 0x02;
    private const int YShort = 0x04;
    private const int Repeat = 0x08;
    private const int XSame = 0x10;
    private const int YSame = 0x20;

    /// <summary>A glyph with no outline (a space): no data in glyf.</summary>
    public static TrueTypeGlyph Empty { get; } = new([]);

    public IReadOnlyList<IReadOnlyList<GlyphPoint>> Contours { get; } = contours;

    public bool IsEmpty => Contours.Count == 0;

    /// <summary>A rectangle drawn as TTGlyphPen draws moveTo, three lineTos and closePath: from the lower left, upwards.</summary>
    public static TrueTypeGlyph Rectangle(int xMin, int yMin, int xMax, int yMax) =>
        new([[new(xMin, yMin), new(xMin, yMax), new(xMax, yMax), new(xMax, yMin)]]);

    /// <summary>The bounds of the points (xMin, yMin, xMax, yMax); zeros for an empty glyph.</summary>
    public (int XMin, int YMin, int XMax, int YMax) Bounds
    {
        get
        {
            if (IsEmpty) return (0, 0, 0, 0);
            var points = Contours.SelectMany(c => c).ToList();
            return (points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));
        }
    }

    public int PointCount => Contours.Sum(c => c.Count);

    /// <summary>The glyph's glyf data (none for an empty glyph), unpadded.</summary>
    public byte[] Compile()
    {
        if (IsEmpty) return [];
        var (xMin, yMin, xMax, yMax) = Bounds;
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
