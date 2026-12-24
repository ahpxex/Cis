using System.Numerics;

namespace Cis.Graphics;

/// <summary>
/// Converts curves into line segments whose distance from the true curve stays within a tolerance, writing the
/// contours into a <see cref="Contours"/>. Also usable as an <see cref="IPathSink"/> (e.g. for font outlines), with a
/// transform. Reuse one instance and one <see cref="Contours"/> for every shape: flattening then allocates nothing.
/// </summary>
public sealed class Flattener : IPathSink
{
    private Contours? _target;
    private float _tolerance;
    private Matrix3x2 _transform;
    private Point _last;

    /// <summary>Flattens <paramref name="path"/> into a new <see cref="Contours"/>.</summary>
    public static Contours Flatten(Path path, Matrix3x2 transform, float tolerance)
    {
        ArgumentNullException.ThrowIfNull(path);
        var contours = new Contours();
        var flattener = new Flattener();
        flattener.Begin(contours, transform, tolerance);
        path.Replay(flattener);
        flattener.End();
        return contours;
    }

    /// <summary>
    /// Directs the following outline into <paramref name="target"/>, after what it holds. <paramref name="transform"/>
    /// maps outline coordinates to the output's; <paramref name="tolerance"/> is the most deviation, in output units.
    /// </summary>
    public void Begin(Contours target, Matrix3x2 transform, float tolerance)
    {
        ArgumentNullException.ThrowIfNull(target);
        _target = target;
        _tolerance = MathF.Max(tolerance, 1e-4f);
        _transform = transform;
        _last = default;
    }

    /// <summary>Ends the last contour, open, and detaches from the target.</summary>
    public void End()
    {
        EndContour(false);
        _target = null;
    }

    public void MoveTo(Point p)
    {
        EndContour(false);
        _last = p.Transform(_transform);
        Target.Begin();
        Target.Add(_last);
    }

    public void LineTo(Point p)
    {
        EnsureContour();
        var t = p.Transform(_transform);
        // A contour that goes nowhere keeps both its points: stroked with round or square caps it is a dot.
        if (t != _last || Target.OpenCount == 1) Target.Add(t);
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
            Target.Add(EvaluateQuad(p0, p1, p2, (float)i / n));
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
            Target.Add(EvaluateCubic(p0, p1, p2, p3, (float)i / n));
        }
        _last = p3;
    }

    public void Close() => EndContour(true);

    private Contours Target => _target ?? throw new InvalidOperationException("Begin the flattener with a target first.");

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
        if (Target.OpenCount > 0) return;
        Target.Begin();
        Target.Add(_last);
    }

    /// <summary>Ends the contour being built, if it has a segment (a lone point is dropped).</summary>
    private void EndContour(bool closed)
    {
        var target = Target;
        var open = target.Open;
        if (open.Length > 1)
        {
            if (closed && open[^1] == open[0]) target.RemoveLast();
            var first = open[0];
            target.End(closed);
            if (closed) _last = first;
        }
        else
        {
            target.End(closed, least: 2);
        }
    }
}
