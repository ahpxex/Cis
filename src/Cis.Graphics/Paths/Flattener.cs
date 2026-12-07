using System.Numerics;

namespace Cis.Graphics;

/// <summary>A polyline produced by flattening one subpath.</summary>
public sealed class Polyline(List<Point> points, bool closed)
{
    public List<Point> Points { get; } = points;
    public bool Closed { get; } = closed;
}

/// <summary>
/// Converts curves into line segments whose distance from the true curve stays within a tolerance.
/// Also usable as an <see cref="IPathSink"/> (e.g. for font outlines), with an optional transform.
/// </summary>
public sealed class Flattener : IPathSink
{
    private readonly float _tolerance;
    private readonly Matrix3x2 _transform;
    private readonly List<Polyline> _result = [];
    private List<Point>? _current;
    private Point _last;

    /// <param name="tolerance">Maximum deviation, in output (post-transform) units.</param>
    public Flattener(float tolerance, Matrix3x2 transform)
    {
        _tolerance = MathF.Max(tolerance, 1e-4f);
        _transform = transform;
    }

    public static List<Polyline> Flatten(Path path, Matrix3x2 transform, float tolerance)
    {
        var f = new Flattener(tolerance, transform);
        path.Replay(f);
        return f.Finish();
    }

    public List<Polyline> Finish()
    {
        EndContour(false);
        return _result;
    }

    public void MoveTo(Point p)
    {
        EndContour(false);
        _last = p.Transform(_transform);
        _current = [_last];
    }

    public void LineTo(Point p)
    {
        EnsureContour();
        var t = p.Transform(_transform);
        if (t != _last) _current!.Add(t);
        _last = t;
    }

    public void QuadTo(Point control, Point end)
    {
        EnsureContour();
        var p0 = _last;
        var p1 = control.Transform(_transform);
        var p2 = end.Transform(_transform);
        var n = QuadSegments(p0, p1, p2, _tolerance);
        for (var i = 1; i <= n; i++)
        {
            _current!.Add(EvaluateQuad(p0, p1, p2, (float)i / n));
        }
        _last = p2;
    }

    public void CubicTo(Point control1, Point control2, Point end)
    {
        EnsureContour();
        var p0 = _last;
        var p1 = control1.Transform(_transform);
        var p2 = control2.Transform(_transform);
        var p3 = end.Transform(_transform);
        var n = CubicSegments(p0, p1, p2, p3, _tolerance);
        for (var i = 1; i <= n; i++)
        {
            _current!.Add(EvaluateCubic(p0, p1, p2, p3, (float)i / n));
        }
        _last = p3;
    }

    public void Close() => EndContour(true);

    /// <summary>
    /// The number of equal-parameter line segments that keep a quadratic curve (already in output space) within
    /// <paramref name="tolerance"/>.
    /// </summary>
    internal static int QuadSegments(Point p0, Point p1, Point p2, float tolerance)
    {
        var dd = (p0 - 2 * p1 + p2).Length;
        return Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(dd / (8 * tolerance))), 1, 1000);
    }

    /// <summary>The cubic counterpart of <see cref="QuadSegments"/>.</summary>
    internal static int CubicSegments(Point p0, Point p1, Point p2, Point p3, float tolerance)
    {
        var dd = MathF.Max((p0 - 2 * p1 + p2).Length, (p1 - 2 * p2 + p3).Length);
        return Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(0.75f * dd / tolerance)), 1, 1000);
    }

    internal static Point EvaluateQuad(Point p0, Point p1, Point p2, float t)
    {
        var mt = 1 - t;
        return mt * mt * p0 + 2 * mt * t * p1 + t * t * p2;
    }

    internal static Point EvaluateCubic(Point p0, Point p1, Point p2, Point p3, float t)
    {
        var mt = 1 - t;
        return mt * mt * mt * p0 + 3 * mt * mt * t * p1 + 3 * mt * t * t * p2 + t * t * t * p3;
    }

    private void EnsureContour()
    {
        _current ??= [_last];
    }

    private void EndContour(bool closed)
    {
        if (_current is { Count: > 1 })
        {
            if (closed && _current[^1] == _current[0]) _current.RemoveAt(_current.Count - 1);
            _result.Add(new Polyline(_current, closed));
            _last = closed ? _current[0] : _last;
        }
        _current = null;
    }
}
