using Cis.Graphics;

namespace Cis.Text;

/// <summary>
/// Scratch storage for a decoded glyph: TrueType points (with on-curve flags and contour ends) or path commands from
/// a CFF charstring. One per thread, reused across glyphs, so decoding a glyph allocates nothing once it has grown.
/// </summary>
/// <remarks>
/// Glyphs decode completely into here before anything reaches the caller's sink, so a glyph that turns out to be
/// malformed halfway through never leaves a partial outline behind.
/// </remarks>
internal sealed class GlyphPoints
{
    /// <summary>
    /// The most points (or path coordinates) one glyph may produce. Real glyphs stay far below it (a dense CJK
    /// glyph has about a thousand); it bounds the work and memory a malicious composite or charstring can demand.
    /// </summary>
    public const int MaxPoints = 1 << 16;

    /// <summary>
    /// The largest coordinate magnitude, in font units, a glyph may reach: sixteen times the largest em the format
    /// allows. Anything beyond it (or not finite, which charstring arithmetic can produce) is malformed data, and
    /// would otherwise reach layout and rasterization as huge or meaningless geometry.
    /// </summary>
    public const float MaxCoordinate = 16 * 16384;

    [ThreadStatic]
    private static GlyphPoints? s_current;

    private float[] _x = new float[256];
    private float[] _y = new float[256];
    private byte[] _flags = new byte[256];
    private int[] _contourEnds = new int[32];

    public int Count { get; private set; }

    public int ContourCount { get; private set; }

    public Span<float> X => _x.AsSpan(0, Count);

    public Span<float> Y => _y.AsSpan(0, Count);

    /// <summary>Per point: <see cref="OnCurve"/> for TrueType points, or the <see cref="Command"/> for path commands.</summary>
    public Span<byte> Flags => _flags.AsSpan(0, Count);

    public ReadOnlySpan<int> ContourEnds => _contourEnds.AsSpan(0, ContourCount);

    public const byte OnCurve = 1;

    /// <summary>Path commands, stored one point per command; a cubic stores two control points before its end.</summary>
    public enum Command : byte
    {
        MoveTo = 1,
        LineTo = 2,
        CubicControl = 3,
        CubicTo = 4,
        Close = 5,
    }

    private bool _rented;

    /// <summary>
    /// The calling thread's scratch, emptied; hand it back with <see cref="Return"/>. A nested call on the same
    /// thread (a sink that asks the typeface for another glyph) gets a fresh one rather than overwriting it.
    /// </summary>
    public static GlyphPoints Rent()
    {
        var points = s_current ??= new GlyphPoints();
        if (points._rented) points = new GlyphPoints();
        points._rented = true;
        points.Clear();
        return points;
    }

    public void Return() => _rented = false;

    public void Clear()
    {
        Count = 0;
        ContourCount = 0;
    }

    public void Add(float x, float y, byte flags)
    {
        if (Count == _x.Length) Grow(Count + 1);
        _x[Count] = x;
        _y[Count] = y;
        _flags[Count] = flags;
        Count++;
    }

    /// <summary>Makes room for <paramref name="count"/> more points, which the caller fills through the spans.</summary>
    public void Extend(int count)
    {
        if ((long)Count + count > MaxPoints) InvalidFontException.Throw($"A glyph has more than {MaxPoints} points.");
        Grow(Count + count);
        Count += count;
    }

    /// <summary>Ends a contour at point <paramref name="index"/>.</summary>
    public void AddContourEnd(int index)
    {
        if (ContourCount == _contourEnds.Length) Array.Resize(ref _contourEnds, ContourCount * 2);
        _contourEnds[ContourCount++] = index;
    }

    /// <summary>Removes points from the end (a composite's phantom points once they are used).</summary>
    public void Truncate(int count) => Count = count;

    private void Grow(int needed)
    {
        if (needed > MaxPoints) InvalidFontException.Throw($"A glyph has more than {MaxPoints} points.");
        if (needed <= _x.Length) return;
        var size = Math.Min(Math.Max(needed, _x.Length * 2), MaxPoints);
        Array.Resize(ref _x, size);
        Array.Resize(ref _y, size);
        Array.Resize(ref _flags, size);
    }

    /// <summary>Throws <see cref="InvalidFontException"/> if any coordinate is not finite or exceeds <see cref="MaxCoordinate"/>.</summary>
    public void CheckCoordinates()
    {
        for (var i = 0; i < Count; i++)
        {
            // Written so NaN fails too.
            if (!(MathF.Abs(_x[i]) <= MaxCoordinate && MathF.Abs(_y[i]) <= MaxCoordinate)) InvalidFontException.Throw("A glyph has coordinates out of range.");
        }
    }

    /// <summary>The bounds of every point (control points included, so the outline lies inside).</summary>
    public Rect Bounds()
    {
        if (Count == 0) return Rect.Empty;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (var i = 0; i < Count; i++)
        {
            minX = MathF.Min(minX, _x[i]);
            maxX = MathF.Max(maxX, _x[i]);
            minY = MathF.Min(minY, _y[i]);
            maxY = MathF.Max(maxY, _y[i]);
        }
        return Rect.FromLTRB(minX, minY, maxX, maxY);
    }

    /// <summary>
    /// Writes TrueType contours as lines and quadratic curves: between two off-curve points lies an implied on-curve
    /// point at their midpoint. A contour starts at its first on-curve point (or, with none, at the midpoint of its
    /// last and first points), and a final line back to the start is left to <see cref="IPathSink.Close"/>.
    /// </summary>
    public void WriteQuadratic(IPathSink sink)
    {
        var first = 0;
        foreach (var last in ContourEnds)
        {
            WriteContour(sink, first, last);
            first = last + 1;
        }
    }

    private void WriteContour(IPathSink sink, int first, int last)
    {
        var count = last - first + 1;
        if (count <= 0) return;
        var start = -1;
        for (var i = first; i <= last; i++)
        {
            if ((_flags[i] & OnCurve) != 0)
            {
                start = i;
                break;
            }
        }

        Point origin;
        int steps;
        int index;
        if (start < 0)
        {
            origin = Mid(last, first);
            index = first;
            steps = count;
        }
        else
        {
            origin = new Point(_x[start], _y[start]);
            index = start == last ? first : start + 1;
            steps = count - 1;
        }
        sink.MoveTo(origin);

        Point? control = null;
        for (var s = 0; s < steps; s++, index = index == last ? first : index + 1)
        {
            var p = new Point(_x[index], _y[index]);
            var on = (_flags[index] & OnCurve) != 0;
            if (on)
            {
                if (control is { } c) sink.QuadTo(c, p);
                else sink.LineTo(p);
                control = null;
            }
            else
            {
                if (control is { } c) sink.QuadTo(c, new Point((c.X + p.X) / 2, (c.Y + p.Y) / 2));
                control = p;
            }
        }
        // Back to the start: a pending curve ends there; a straight line is implied by closing.
        if (control is { } pending) sink.QuadTo(pending, origin);
        sink.Close();
    }

    private Point Mid(int a, int b) => new((_x[a] + _x[b]) / 2, (_y[a] + _y[b]) / 2);

    /// <summary>Writes the path commands a CFF charstring produced.</summary>
    public void WriteCommands(IPathSink sink)
    {
        for (var i = 0; i < Count; i++)
        {
            var p = new Point(_x[i], _y[i]);
            switch ((Command)_flags[i])
            {
                case Command.MoveTo:
                    sink.MoveTo(p);
                    break;
                case Command.LineTo:
                    sink.LineTo(p);
                    break;
                case Command.CubicControl:
                    // The two controls come first and the end point last.
                    sink.CubicTo(p, new Point(_x[i + 1], _y[i + 1]), new Point(_x[i + 2], _y[i + 2]));
                    i += 2;
                    break;
                case Command.Close:
                    sink.Close();
                    break;
            }
        }
    }
}
