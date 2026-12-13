namespace Cis.Graphics;

/// <summary>
/// Converts polylines into the polygons that make up their stroked outline.
/// </summary>
/// <remarks>
/// Every output polygon (segment bodies, joins, caps) is emitted with the same (positive) orientation, so the
/// union is exact under the non-zero fill rule; overlaps simply accumulate winding. This keeps the stroker
/// simple and robust for sharp turns and self-intersecting input, at the cost of a few extra edges. Reuse one instance
/// and one output for every stroke: stroking then allocates nothing once their buffers have grown.
/// </remarks>
public sealed class Stroker
{
    // The points of the polyline being stroked, without repeats; reused from one polyline to the next.
    private Point[] _points = new Point[64];
    private int _count;

    /// <summary>
    /// Writes the outline of <paramref name="polylines"/> stroked with <paramref name="style"/> into
    /// <paramref name="output"/>, after what it holds, as closed polygons.
    /// </summary>
    /// <param name="tolerance">Maximum flattening error for round joins and caps.</param>
    public void Stroke(Contours polylines, StrokeStyle style, float tolerance, Contours output)
    {
        ArgumentNullException.ThrowIfNull(polylines);
        ArgumentNullException.ThrowIfNull(output);
        var hw = style.Width / 2;
        if (hw <= 0) return;
        for (var c = 0; c < polylines.Count; c++)
        {
            Dedupe(polylines[c]);
            var pts = _points.AsSpan(0, _count);
            if (pts.Length == 0) continue;
            if (pts.Length == 1)
            {
                // A zero-length subpath draws a dot for round and square caps, like SVG.
                if (style.Cap == LineCap.Round) Circle(output, pts[0], hw, tolerance);
                else if (style.Cap == LineCap.Square) Square(output, pts[0], hw);
                continue;
            }
            var closed = polylines.IsClosed(c) && pts.Length > 2;
            var segCount = closed ? pts.Length : pts.Length - 1;
            for (var i = 0; i < segCount; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % pts.Length];
                var n = Normal(a, b) * hw;
                Emit(output, a + n, b + n, b - n, a - n);
            }
            var joinStart = closed ? 0 : 1;
            var joinEnd = closed ? pts.Length : pts.Length - 1;
            for (var i = joinStart; i < joinEnd; i++)
            {
                var prev = pts[(i - 1 + pts.Length) % pts.Length];
                var cur = pts[i];
                var next = pts[(i + 1) % pts.Length];
                AddJoin(output, prev, cur, next, hw, style, tolerance);
            }
            if (!closed)
            {
                AddCap(output, pts[1], pts[0], hw, style.Cap, tolerance);
                AddCap(output, pts[^2], pts[^1], hw, style.Cap, tolerance);
            }
        }
    }

    /// <summary>Strokes <paramref name="polylines"/> into a new <see cref="Contours"/>.</summary>
    public static Contours Stroke(Contours polylines, StrokeStyle style, float tolerance)
    {
        var output = new Contours();
        new Stroker().Stroke(polylines, style, tolerance, output);
        return output;
    }

    private void Dedupe(ReadOnlySpan<Point> points)
    {
        if (_points.Length < points.Length) _points = new Point[Math.Max(points.Length, _points.Length * 2)];
        _count = 0;
        foreach (var p in points)
        {
            if (_count == 0 || (p - _points[_count - 1]).LengthSquared > 1e-10f) _points[_count++] = p;
        }
        if (_count > 1 && (_points[0] - _points[_count - 1]).LengthSquared <= 1e-10f) _count--;
    }

    private static Point Normal(Point a, Point b)
    {
        var d = b - a;
        var len = d.Length;
        return len == 0 ? Point.Zero : new Point(-d.Y / len, d.X / len);
    }

    private static void AddJoin(Contours output, Point prev, Point cur, Point next, float hw, StrokeStyle style, float tolerance)
    {
        var n0 = Normal(prev, cur);
        var n1 = Normal(cur, next);
        var cross = Point.Cross(cur - prev, next - cur);
        if (MathF.Abs(cross) < 1e-9f && Point.Dot(n0, n1) > 0) return; // collinear, no gap to fill

        if (style.Join == LineJoin.Round)
        {
            Circle(output, cur, hw, tolerance);
            return;
        }
        // The outer side of the turn is opposite to the turn direction.
        var side = cross > 0 ? -1f : 1f;
        var o0 = cur + n0 * (hw * side);
        var o1 = cur + n1 * (hw * side);
        if (style.Join == LineJoin.Miter)
        {
            var bisector = n0 + n1;
            var bl = bisector.Length;
            if (bl > 1e-6f)
            {
                var cosHalf = bl / 2; // cos of half the angle between the normals
                var miterLength = 1f / cosHalf; // in units of half-width
                if (miterLength <= style.MiterLimit)
                {
                    var tip = cur + bisector / bl * (hw * miterLength * side);
                    Emit(output, cur, o0, tip, o1);
                    return;
                }
            }
        }
        Emit(output, cur, o0, o1);
    }

    private static void AddCap(Contours output, Point from, Point end, float hw, LineCap cap, float tolerance)
    {
        switch (cap)
        {
            case LineCap.Round:
                Circle(output, end, hw, tolerance);
                break;
            case LineCap.Square:
                var d = end - from;
                d /= d.Length;
                var n = new Point(-d.Y, d.X) * hw;
                var ext = d * hw;
                Emit(output, end + n, end + n + ext, end - n + ext, end - n);
                break;
        }
    }

    private static void Circle(Contours output, Point c, float r, float tolerance)
    {
        // Segment count so the chord error r(1 - cos(θ/2)) stays within tolerance.
        var theta = 2 * MathF.Acos(MathF.Max(-1, 1 - tolerance / MathF.Max(r, tolerance)));
        var n = Math.Clamp((int)MathF.Ceiling(2 * MathF.PI / MathF.Max(theta, 1e-3f)), 8, 256);
        output.Begin();
        for (var i = 0; i < n; i++)
        {
            var a = 2 * MathF.PI * i / n;
            output.Add(new Point(c.X + r * MathF.Cos(a), c.Y + r * MathF.Sin(a)));
        }
        output.End(true);
    }

    private static void Square(Contours output, Point c, float hw)
    {
        output.Begin();
        output.Add(new(c.X - hw, c.Y - hw));
        output.Add(new(c.X + hw, c.Y - hw));
        output.Add(new(c.X + hw, c.Y + hw));
        output.Add(new(c.X - hw, c.Y + hw));
        output.End(true);
    }

    private static void Emit(Contours output, Point a, Point b, Point c)
    {
        output.Begin();
        output.Add(a);
        output.Add(b);
        output.Add(c);
        Orient(output);
    }

    private static void Emit(Contours output, Point a, Point b, Point c, Point d)
    {
        output.Begin();
        output.Add(a);
        output.Add(b);
        output.Add(c);
        output.Add(d);
        Orient(output);
    }

    /// <summary>Ends the polygon being built, turned to the positive orientation every polygon has.</summary>
    private static void Orient(Contours output)
    {
        if (SignedArea(output.Open) < 0) output.ReverseOpen();
        output.End(true);
    }

    private static float SignedArea(ReadOnlySpan<Point> p)
    {
        float a = 0;
        for (var i = 0; i < p.Length; i++)
        {
            var q = p[(i + 1) % p.Length];
            a += p[i].X * q.Y - q.X * p[i].Y;
        }
        return a / 2;
    }
}
