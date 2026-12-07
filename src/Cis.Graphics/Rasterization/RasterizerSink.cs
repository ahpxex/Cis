using System.Numerics;

namespace Cis.Graphics.Rasterization;

/// <summary>
/// Feeds outlines straight into a <see cref="CoverageRasterizer"/>, transforming points and flattening curves as they
/// arrive. Unlike <see cref="Flattener"/> it keeps no polylines, so rasterizing a shape allocates nothing; reuse one
/// instance for every shape.
/// </summary>
/// <remarks>
/// Every contour is closed, as fill semantics require. The flattening matches <see cref="Flattener"/> exactly, so a
/// shape rasterized either way yields the same coverage.
/// </remarks>
public sealed class RasterizerSink : IPathSink
{
    private CoverageRasterizer? _target;
    private Matrix3x2 _transform;
    private float _tolerance;
    private Point _start;
    private Point _current;
    private bool _open;

    /// <summary>
    /// Directs the following outline to <paramref name="target"/>. <paramref name="transform"/> maps outline
    /// coordinates to the rasterizer's pixels; <paramref name="tolerance"/> is the flattening error in pixels.
    /// </summary>
    public void Begin(CoverageRasterizer target, Matrix3x2 transform, float tolerance)
    {
        ArgumentNullException.ThrowIfNull(target);
        _target = target;
        _transform = transform;
        _tolerance = MathF.Max(tolerance, 1e-4f);
        _start = _current = default;
        _open = false;
    }

    /// <summary>Closes the last contour and detaches from the rasterizer.</summary>
    public void End()
    {
        CloseContour();
        _target = null;
    }

    public void MoveTo(Point p)
    {
        CloseContour();
        _start = _current = p.Transform(_transform);
        _open = true;
    }

    public void LineTo(Point p) => LineToDevice(p.Transform(_transform));

    public void QuadTo(Point control, Point end)
    {
        EnsureContour();
        var p0 = _current;
        var p1 = control.Transform(_transform);
        var p2 = end.Transform(_transform);
        var n = Flattener.QuadSegments(p0, p1, p2, _tolerance);
        for (var i = 1; i < n; i++) LineToDevice(Flattener.EvaluateQuad(p0, p1, p2, (float)i / n));
        LineToDevice(p2);
    }

    public void CubicTo(Point control1, Point control2, Point end)
    {
        EnsureContour();
        var p0 = _current;
        var p1 = control1.Transform(_transform);
        var p2 = control2.Transform(_transform);
        var p3 = end.Transform(_transform);
        var n = Flattener.CubicSegments(p0, p1, p2, p3, _tolerance);
        for (var i = 1; i < n; i++) LineToDevice(Flattener.EvaluateCubic(p0, p1, p2, p3, (float)i / n));
        LineToDevice(p3);
    }

    /// <summary>Closes the contour; a following segment without a move starts from the contour's start.</summary>
    public void Close()
    {
        CloseContour();
        _current = _start;
    }

    private void LineToDevice(Point p)
    {
        EnsureContour();
        Target.AddLine(_current, p);
        _current = p;
    }

    private void EnsureContour()
    {
        if (_open) return;
        _start = _current;
        _open = true;
    }

    private void CloseContour()
    {
        if (!_open) return;
        if (_current != _start) Target.AddLine(_current, _start);
        _open = false;
    }

    private CoverageRasterizer Target =>
        _target ?? throw new InvalidOperationException("Call Begin before writing an outline to the sink.");
}
