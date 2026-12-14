using System.Numerics;
using Cis.Graphics;

namespace Cis.Pdf;

/// <summary>
/// Writes outlines as PDF path construction operators (<c>m</c>, <c>l</c>, <c>c</c>, <c>h</c>), optionally through a
/// transform: <see cref="Outlines"/>, <see cref="Graphics.Path.Replay"/> and glyph outlines all reach a PDF this way, so its
/// shapes are the ones the renderers fill. Quadratic curves become the cubics that trace them exactly.
/// </summary>
internal sealed class PathEmitter : IPathSink
{
    private PdfBytes _target = new();
    private Matrix3x2 _transform = Matrix3x2.Identity;
    private Point _current;
    private Point _start;

    private float _left, _top, _right, _bottom;

    /// <summary>Whether a segment was written since <see cref="Begin"/>.</summary>
    public bool Wrote { get; private set; }

    /// <summary>The bounds of the points written since <see cref="Begin"/> (control points included), mapped; empty when none were.</summary>
    public Rect Bounds => _left > _right ? Rect.Empty : new Rect(_left, _top, _right - _left, _bottom - _top);

    /// <summary>Directs the following outline to <paramref name="target"/>, its points mapped by <paramref name="transform"/>.</summary>
    public PathEmitter Begin(PdfBytes target, Matrix3x2 transform)
    {
        _target = target;
        _transform = transform;
        _current = _start = default;
        Wrote = false;
        _left = _top = float.PositiveInfinity;
        _right = _bottom = float.NegativeInfinity;
        return this;
    }

    public void MoveTo(Point p)
    {
        _current = _start = p;
        var d = Map(p);
        _target.Real(d.X).Real(d.Y).Op("m");
        Wrote = true;
    }

    public void LineTo(Point p)
    {
        _current = p;
        var d = Map(p);
        _target.Real(d.X).Real(d.Y).Op("l");
        Wrote = true;
    }

    public void QuadTo(Point control, Point end)
    {
        var start = _current;
        CubicTo(start + ((control - start) * (2f / 3)), end + ((control - end) * (2f / 3)), end);
    }

    public void CubicTo(Point control1, Point control2, Point end)
    {
        _current = end;
        Point a = Map(control1), b = Map(control2), c = Map(end);
        _target.Real(a.X).Real(a.Y).Real(b.X).Real(b.Y).Real(c.X).Real(c.Y).Op("c");
        Wrote = true;
    }

    public void Close()
    {
        _current = _start;
        _target.Op("h");
    }

    private Point Map(Point p)
    {
        var d = p.Transform(_transform);
        _left = MathF.Min(_left, d.X);
        _right = MathF.Max(_right, d.X);
        _top = MathF.Min(_top, d.Y);
        _bottom = MathF.Max(_bottom, d.Y);
        return d;
    }

    /// <summary>A rectangle as a closed contour, through the transform.</summary>
    public void Rectangle(Rect r)
    {
        MoveTo(r.TopLeft);
        LineTo(new Point(r.Right, r.Top));
        LineTo(new Point(r.Right, r.Bottom));
        LineTo(new Point(r.Left, r.Bottom));
        Close();
    }
}
