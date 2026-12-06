namespace Cis.Graphics;

/// <summary>Builds immutable <see cref="Path"/> instances.</summary>
public sealed class PathBuilder : IPathSink
{
    /// <summary>Cubic Bézier control distance for approximating a quarter circle: 4/3 * (sqrt(2) - 1).</summary>
    public const float Kappa = 0.5522847498f;

    private readonly List<PathVerb> _verbs = [];
    private readonly List<Point> _points = [];
    private FillRule _fillRule = FillRule.NonZero;
    private Point _start;
    private Point _current;
    private bool _hasCurrent;

    public Point CurrentPoint => _current;

    public PathBuilder SetFillRule(FillRule rule)
    {
        _fillRule = rule;
        return this;
    }

    public PathBuilder MoveTo(float x, float y) => MoveTo(new Point(x, y));
    public PathBuilder LineTo(float x, float y) => LineTo(new Point(x, y));

    public PathBuilder MoveTo(Point p)
    {
        _verbs.Add(PathVerb.MoveTo);
        _points.Add(p);
        _start = _current = p;
        _hasCurrent = true;
        return this;
    }

    public PathBuilder LineTo(Point p)
    {
        EnsureStarted();
        _verbs.Add(PathVerb.LineTo);
        _points.Add(p);
        _current = p;
        return this;
    }

    public PathBuilder QuadTo(Point control, Point end)
    {
        EnsureStarted();
        _verbs.Add(PathVerb.QuadTo);
        _points.Add(control);
        _points.Add(end);
        _current = end;
        return this;
    }

    public PathBuilder CubicTo(Point control1, Point control2, Point end)
    {
        EnsureStarted();
        _verbs.Add(PathVerb.CubicTo);
        _points.Add(control1);
        _points.Add(control2);
        _points.Add(end);
        _current = end;
        return this;
    }

    public PathBuilder Close()
    {
        if (_hasCurrent && _verbs.Count > 0 && _verbs[^1] != PathVerb.Close)
        {
            _verbs.Add(PathVerb.Close);
            _current = _start;
        }
        return this;
    }

    /// <summary>
    /// Appends an elliptical arc to <paramref name="end"/> using SVG arc semantics
    /// (radii, x-axis rotation in degrees, large-arc and sweep flags).
    /// </summary>
    public PathBuilder ArcTo(float radiusX, float radiusY, float rotationDegrees, bool largeArc, bool sweep, Point end)
    {
        EnsureStarted();
        var start = _current;
        if (start == end) return this;
        float rx = MathF.Abs(radiusX), ry = MathF.Abs(radiusY);
        if (rx < 1e-6f || ry < 1e-6f) return LineTo(end);

        // SVG implementation notes, appendix B.2.4: endpoint to center parameterization.
        float phi = rotationDegrees * MathF.PI / 180f;
        float cos = MathF.Cos(phi), sin = MathF.Sin(phi);
        float dx2 = (start.X - end.X) / 2, dy2 = (start.Y - end.Y) / 2;
        float x1p = cos * dx2 + sin * dy2;
        float y1p = -sin * dx2 + cos * dy2;
        float lambda = x1p * x1p / (rx * rx) + y1p * y1p / (ry * ry);
        if (lambda > 1)
        {
            float s = MathF.Sqrt(lambda);
            rx *= s;
            ry *= s;
        }
        float num = rx * rx * ry * ry - rx * rx * y1p * y1p - ry * ry * x1p * x1p;
        float den = rx * rx * y1p * y1p + ry * ry * x1p * x1p;
        float coef = MathF.Sqrt(MathF.Max(0, num / den)) * (largeArc == sweep ? -1 : 1);
        float cxp = coef * rx * y1p / ry;
        float cyp = -coef * ry * x1p / rx;
        float cx = cos * cxp - sin * cyp + (start.X + end.X) / 2;
        float cy = sin * cxp + cos * cyp + (start.Y + end.Y) / 2;

        static float Angle(float ux, float uy, float vx, float vy)
        {
            float a = MathF.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
            return a;
        }
        float theta1 = Angle(1, 0, (x1p - cxp) / rx, (y1p - cyp) / ry);
        float dTheta = Angle((x1p - cxp) / rx, (y1p - cyp) / ry, (-x1p - cxp) / rx, (-y1p - cyp) / ry);
        if (!sweep && dTheta > 0) dTheta -= 2 * MathF.PI;
        else if (sweep && dTheta < 0) dTheta += 2 * MathF.PI;

        int segments = (int)MathF.Ceiling(MathF.Abs(dTheta) / (MathF.PI / 2) - 1e-4f);
        segments = Math.Max(1, segments);
        float delta = dTheta / segments;
        float t = 4f / 3f * MathF.Tan(delta / 4);
        float theta = theta1;
        for (int i = 0; i < segments; i++)
        {
            float c1 = MathF.Cos(theta), s1 = MathF.Sin(theta);
            float c2 = MathF.Cos(theta + delta), s2 = MathF.Sin(theta + delta);
            Point Map(float x, float y) => new(cos * rx * x - sin * ry * y + cx, sin * rx * x + cos * ry * y + cy);
            var p1 = Map(c1 - t * s1, s1 + t * c1);
            var p2 = Map(c2 + t * s2, s2 - t * c2);
            var p3 = i == segments - 1 ? end : Map(c2, s2);
            CubicTo(p1, p2, p3);
            theta += delta;
        }
        return this;
    }

    public PathBuilder AddRect(Rect r)
    {
        MoveTo(r.Left, r.Top);
        LineTo(r.Right, r.Top);
        LineTo(r.Right, r.Bottom);
        LineTo(r.Left, r.Bottom);
        return Close();
    }

    public PathBuilder AddRoundedRect(Rect r, CornerRadius radius)
    {
        radius = radius.ClampTo(r.Size);
        if (radius.IsZero) return AddRect(r);
        float k = 1 - Kappa;
        MoveTo(r.Left + radius.TopLeft, r.Top);
        LineTo(r.Right - radius.TopRight, r.Top);
        if (radius.TopRight > 0)
            CubicTo(new(r.Right - radius.TopRight * k, r.Top), new(r.Right, r.Top + radius.TopRight * k), new(r.Right, r.Top + radius.TopRight));
        LineTo(r.Right, r.Bottom - radius.BottomRight);
        if (radius.BottomRight > 0)
            CubicTo(new(r.Right, r.Bottom - radius.BottomRight * k), new(r.Right - radius.BottomRight * k, r.Bottom), new(r.Right - radius.BottomRight, r.Bottom));
        LineTo(r.Left + radius.BottomLeft, r.Bottom);
        if (radius.BottomLeft > 0)
            CubicTo(new(r.Left + radius.BottomLeft * k, r.Bottom), new(r.Left, r.Bottom - radius.BottomLeft * k), new(r.Left, r.Bottom - radius.BottomLeft));
        LineTo(r.Left, r.Top + radius.TopLeft);
        if (radius.TopLeft > 0)
            CubicTo(new(r.Left, r.Top + radius.TopLeft * k), new(r.Left + radius.TopLeft * k, r.Top), new(r.Left + radius.TopLeft, r.Top));
        return Close();
    }

    public PathBuilder AddEllipse(Rect r)
    {
        float rx = r.Width / 2, ry = r.Height / 2;
        float cx = r.X + rx, cy = r.Y + ry;
        float kx = rx * Kappa, ky = ry * Kappa;
        MoveTo(cx + rx, cy);
        CubicTo(new(cx + rx, cy + ky), new(cx + kx, cy + ry), new(cx, cy + ry));
        CubicTo(new(cx - kx, cy + ry), new(cx - rx, cy + ky), new(cx - rx, cy));
        CubicTo(new(cx - rx, cy - ky), new(cx - kx, cy - ry), new(cx, cy - ry));
        CubicTo(new(cx + kx, cy - ry), new(cx + rx, cy - ky), new(cx + rx, cy));
        return Close();
    }

    public PathBuilder AddPath(Path path)
    {
        path.Replay(this);
        return this;
    }

    public Path Build() => new([.. _verbs], [.. _points], _fillRule);

    public void Clear()
    {
        _verbs.Clear();
        _points.Clear();
        _hasCurrent = false;
    }

    private void EnsureStarted()
    {
        if (!_hasCurrent) MoveTo(Point.Zero);
    }

    void IPathSink.MoveTo(Point p) => MoveTo(p);
    void IPathSink.LineTo(Point p) => LineTo(p);
    void IPathSink.QuadTo(Point c, Point e) => QuadTo(c, e);
    void IPathSink.CubicTo(Point c1, Point c2, Point e) => CubicTo(c1, c2, e);
    void IPathSink.Close() => Close();
}
