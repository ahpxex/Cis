using System.Numerics;

namespace Cis.Graphics.Svg;

internal static class SvgGeometry
{
    public static bool IsFinite(in Matrix3x2 m) => float.IsFinite(m.M11 + m.M12 + m.M21 + m.M22 + m.M31 + m.M32);

    /// <summary>Whether a transform keeps upright rectangles upright.</summary>
    public static bool KeepsAxes(in Matrix3x2 m) => (m.M12 == 0 && m.M21 == 0) || (m.M11 == 0 && m.M22 == 0);

    /// <summary>Whether a transform only moves, turns, mirrors and scales alike both ways: whether circles stay circles.</summary>
    public static bool KeepsCircles(in Matrix3x2 m, out float scale)
    {
        float x = (m.M11 * m.M11) + (m.M12 * m.M12), y = (m.M21 * m.M21) + (m.M22 * m.M22), dot = (m.M11 * m.M21) + (m.M12 * m.M22);
        scale = MathF.Sqrt(x);
        return MathF.Abs(x - y) <= x * 1e-4f && MathF.Abs(dot) <= x * 1e-4f;
    }

    public static Path Transform(Path path, Matrix3x2 transform)
    {
        var builder = new PathBuilder().SetFillRule(path.FillRule);
        path.Replay(new TransformSink(builder, transform));
        return builder.Build();
    }

    private sealed class TransformSink(PathBuilder builder, Matrix3x2 transform) : IPathSink
    {
        public void MoveTo(Point p) => builder.MoveTo(p.Transform(transform));

        public void LineTo(Point p) => builder.LineTo(p.Transform(transform));

        public void QuadTo(Point control, Point end) => builder.QuadTo(control.Transform(transform), end.Transform(transform));

        public void CubicTo(Point control1, Point control2, Point end) => builder.CubicTo(control1.Transform(transform), control2.Transform(transform), end.Transform(transform));

        public void Close() => builder.Close();
    }

    /// <summary>
    /// The smallest rectangle holding the path itself, as gradients in units of a shape's box need it
    /// (<see cref="Path.Bounds"/> holds the points curves are pulled towards too); null for a path of no points.
    /// </summary>
    public static Rect? TightBounds(Path path)
    {
        var sink = new BoundsSink();
        path.Replay(sink);
        return sink.Bounds;
    }

    private sealed class BoundsSink : IPathSink
    {
        private float _left = float.MaxValue;
        private float _top = float.MaxValue;
        private float _right = float.MinValue;
        private float _bottom = float.MinValue;
        private Point _start;
        private Point _current;

        public Rect? Bounds => _left > _right ? null : Rect.FromLTRB(_left, _top, _right, _bottom);

        public void MoveTo(Point p) => _start = _current = p;

        public void LineTo(Point p)
        {
            Add(_current);
            Add(p);
            _current = p;
        }

        public void QuadTo(Point control, Point end) => CubicTo(_current + ((control - _current) * (2f / 3)), end + ((control - end) * (2f / 3)), end);

        public void CubicTo(Point control1, Point control2, Point end)
        {
            Add(_current);
            Add(end);
            Turns(_current.X, control1.X, control2.X, end.X, control1, control2, end);
            Turns(_current.Y, control1.Y, control2.Y, end.Y, control1, control2, end);
            _current = end;
        }

        public void Close() => _current = _start;

        private void Add(Point p)
        {
            _left = MathF.Min(_left, p.X);
            _top = MathF.Min(_top, p.Y);
            _right = MathF.Max(_right, p.X);
            _bottom = MathF.Max(_bottom, p.Y);
        }

        /// <summary>Adds the points where the curve turns back along one axis.</summary>
        private void Turns(float p0, float p1, float p2, float p3, Point control1, Point control2, Point end)
        {
            double a = -p0 + (3.0 * p1) - (3.0 * p2) + p3, b = 2 * (p0 - (2.0 * p1) + p2), c = (double)p1 - p0;
            if (Math.Abs(a) < 1e-9)
            {
                if (b != 0) At(-c / b);
                return;
            }
            var root = (b * b) - (4 * a * c);
            if (root < 0) return;
            root = Math.Sqrt(root);
            At((-b + root) / (2 * a));
            At((-b - root) / (2 * a));

            void At(double t)
            {
                if (t is > 0 and < 1) Add(Flattener.EvaluateCubic(_current, control1, control2, end, (float)t));
            }
        }
    }
}
