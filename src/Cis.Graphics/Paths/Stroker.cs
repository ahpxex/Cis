namespace Cis.Graphics;

/// <summary>
/// Converts polylines into the polygons that make up their stroked outline.
/// </summary>
/// <remarks>
/// Every output polygon (segment bodies, joins, caps) is emitted with the same (positive) orientation, so the
/// union is exact under the non-zero fill rule; overlaps simply accumulate winding. This keeps the stroker
/// simple and robust for sharp turns and self-intersecting input, at the cost of a few extra edges.
/// </remarks>
public static class Stroker
{
    /// <param name="tolerance">Maximum flattening error for round joins and caps.</param>
    public static List<Point[]> Stroke(List<Polyline> polylines, StrokeStyle style, float tolerance)
    {
        var output = new List<Point[]>();
        float hw = style.Width / 2;
        if (hw <= 0) return output;
        foreach (var pl in polylines)
        {
            var pts = Dedupe(pl.Points);
            if (pts.Count == 0) continue;
            if (pts.Count == 1)
            {
                // A zero-length subpath draws a dot for round and square caps, like SVG.
                if (style.Cap == LineCap.Round) output.Add(Circle(pts[0], hw, tolerance));
                else if (style.Cap == LineCap.Square) output.Add(Square(pts[0], hw));
                continue;
            }
            bool closed = pl.Closed && pts.Count > 2;
            int segCount = closed ? pts.Count : pts.Count - 1;
            for (int i = 0; i < segCount; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % pts.Count];
                var n = Normal(a, b) * hw;
                Emit(output, [a + n, b + n, b - n, a - n]);
            }
            int joinStart = closed ? 0 : 1;
            int joinEnd = closed ? pts.Count : pts.Count - 1;
            for (int i = joinStart; i < joinEnd; i++)
            {
                var prev = pts[(i - 1 + pts.Count) % pts.Count];
                var cur = pts[i];
                var next = pts[(i + 1) % pts.Count];
                AddJoin(output, prev, cur, next, hw, style, tolerance);
            }
            if (!closed)
            {
                AddCap(output, pts[1], pts[0], hw, style.Cap, tolerance);
                AddCap(output, pts[^2], pts[^1], hw, style.Cap, tolerance);
            }
        }
        return output;
    }

    private static List<Point> Dedupe(List<Point> points)
    {
        var result = new List<Point>(points.Count);
        foreach (var p in points)
        {
            if (result.Count == 0 || (p - result[^1]).LengthSquared > 1e-10f) result.Add(p);
        }
        if (result.Count > 1 && (result[0] - result[^1]).LengthSquared <= 1e-10f) result.RemoveAt(result.Count - 1);
        return result;
    }

    private static Point Normal(Point a, Point b)
    {
        var d = b - a;
        float len = d.Length;
        return len == 0 ? Point.Zero : new Point(-d.Y / len, d.X / len);
    }

    private static void AddJoin(List<Point[]> output, Point prev, Point cur, Point next, float hw, StrokeStyle style, float tolerance)
    {
        var n0 = Normal(prev, cur);
        var n1 = Normal(cur, next);
        float cross = Point.Cross(cur - prev, next - cur);
        if (MathF.Abs(cross) < 1e-9f && Point.Dot(n0, n1) > 0) return; // collinear, no gap to fill

        if (style.Join == LineJoin.Round)
        {
            output.Add(Circle(cur, hw, tolerance));
            return;
        }
        // The outer side of the turn is opposite to the turn direction.
        float side = cross > 0 ? -1f : 1f;
        var o0 = cur + n0 * (hw * side);
        var o1 = cur + n1 * (hw * side);
        if (style.Join == LineJoin.Miter)
        {
            var bisector = n0 + n1;
            float bl = bisector.Length;
            if (bl > 1e-6f)
            {
                float cosHalf = bl / 2; // cos of half the angle between the normals
                float miterLength = 1f / cosHalf; // in units of half-width
                if (miterLength <= style.MiterLimit)
                {
                    var tip = cur + bisector / bl * (hw * miterLength * side);
                    Emit(output, [cur, o0, tip, o1]);
                    return;
                }
            }
        }
        Emit(output, [cur, o0, o1]);
    }

    private static void AddCap(List<Point[]> output, Point from, Point end, float hw, LineCap cap, float tolerance)
    {
        switch (cap)
        {
            case LineCap.Round:
                output.Add(Circle(end, hw, tolerance));
                break;
            case LineCap.Square:
                var d = end - from;
                d /= d.Length;
                var n = new Point(-d.Y, d.X) * hw;
                var ext = d * hw;
                Emit(output, [end + n, end + n + ext, end - n + ext, end - n]);
                break;
        }
    }

    private static Point[] Circle(Point c, float r, float tolerance)
    {
        // Segment count so the chord error r(1 - cos(θ/2)) stays within tolerance.
        float theta = 2 * MathF.Acos(MathF.Max(-1, 1 - tolerance / MathF.Max(r, tolerance)));
        int n = Math.Clamp((int)MathF.Ceiling(2 * MathF.PI / MathF.Max(theta, 1e-3f)), 8, 256);
        var pts = new Point[n];
        for (int i = 0; i < n; i++)
        {
            float a = 2 * MathF.PI * i / n;
            pts[i] = new Point(c.X + r * MathF.Cos(a), c.Y + r * MathF.Sin(a));
        }
        return pts;
    }

    private static Point[] Square(Point c, float hw) =>
        [new(c.X - hw, c.Y - hw), new(c.X + hw, c.Y - hw), new(c.X + hw, c.Y + hw), new(c.X - hw, c.Y + hw)];

    private static void Emit(List<Point[]> output, Point[] polygon)
    {
        if (SignedArea(polygon) < 0) Array.Reverse(polygon);
        output.Add(polygon);
    }

    private static float SignedArea(ReadOnlySpan<Point> p)
    {
        float a = 0;
        for (int i = 0; i < p.Length; i++)
        {
            var q = p[(i + 1) % p.Length];
            a += p[i].X * q.Y - q.X * p[i].Y;
        }
        return a / 2;
    }
}
