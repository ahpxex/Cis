namespace Cis.Graphics;

public enum PathVerb : byte
{
    MoveTo,
    LineTo,
    QuadTo,
    CubicTo,
    Close,
}

public enum FillRule : byte
{
    NonZero,
    EvenOdd,
}

/// <summary>
/// An immutable vector path made of lines and quadratic/cubic Bézier curves. Build one with <see cref="PathBuilder"/>.
/// Paths are reference types with identity so renderers can cache their rasterized masks. Fully immutable
/// (bounds are computed up front), so they are safe to read from a render thread.
/// </summary>
public sealed class Path
{
    private readonly PathVerb[] _verbs;
    private readonly Point[] _points;

    internal Path(PathVerb[] verbs, Point[] points, FillRule fillRule)
    {
        _verbs = verbs;
        _points = points;
        FillRule = fillRule;
        Bounds = ComputeBounds(points);
    }

    public FillRule FillRule { get; }
    public ReadOnlySpan<PathVerb> Verbs => _verbs;
    public ReadOnlySpan<Point> Points => _points;
    public bool IsEmpty => _verbs.Length == 0;

    /// <summary>Conservative bounds (includes control points).</summary>
    public Rect Bounds { get; }

    private static Rect ComputeBounds(Point[] points)
    {
        if (points.Length == 0) return Rect.Empty;
        float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
        foreach (var p in points)
        {
            l = MathF.Min(l, p.X);
            t = MathF.Min(t, p.Y);
            r = MathF.Max(r, p.X);
            b = MathF.Max(b, p.Y);
        }
        return Rect.FromLTRB(l, t, r, b);
    }

    /// <summary>Iterates segments, calling <paramref name="sink"/> for each verb.</summary>
    public void Replay(IPathSink sink)
    {
        var pi = 0;
        foreach (var verb in _verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo: sink.MoveTo(_points[pi++]); break;
                case PathVerb.LineTo: sink.LineTo(_points[pi++]); break;
                case PathVerb.QuadTo: sink.QuadTo(_points[pi], _points[pi + 1]); pi += 2; break;
                case PathVerb.CubicTo: sink.CubicTo(_points[pi], _points[pi + 1], _points[pi + 2]); pi += 3; break;
                case PathVerb.Close: sink.Close(); break;
            }
        }
    }

    /// <summary>
    /// The path cut into dashes, to be stroked: <paramref name="pattern"/> gives the lengths of a dash, a gap, a dash
    /// and so on in turn, over and over (twice over, if they are an odd number, so dashes and gaps change places), and
    /// <paramref name="offset"/> how far into it each contour starts. Curves stay curves, so the dashes can be drawn
    /// at any scale; a dash of no length is a dot with round or square caps. A pattern with no length, or so short that
    /// the path would have a hundred thousand dashes, gives the path itself.
    /// </summary>
    /// <remarks>Make it once and keep it: renderers cache what they draw by the path's identity.</remarks>
    public Path Dash(ReadOnlySpan<float> pattern, float offset = 0) => Dasher.Dash(this, pattern, offset);

    /// <summary>
    /// The path SVG path data describes (the <c>d</c> attribute of an SVG <c>&lt;path&gt;</c>), as
    /// <see cref="PathBuilder.AddPathData"/> reads it.
    /// </summary>
    /// <exception cref="FormatException">The data isn't valid path data; the message says where.</exception>
    public static Path Parse(string data) => new PathBuilder().AddPathData(data).Build();

    public static Path Rectangle(Rect r) => new PathBuilder().AddRect(r).Build();
    public static Path RoundedRectangle(Rect r, CornerRadius radius) => new PathBuilder().AddRoundedRect(r, radius).Build();
    public static Path Ellipse(Rect r) => new PathBuilder().AddEllipse(r).Build();
    public static Path Circle(Point center, float radius) =>
        new PathBuilder().AddEllipse(new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2)).Build();
}

/// <summary>Receives path segments (from a <see cref="Path"/>, a font outline, a transform stage...).</summary>
public interface IPathSink
{
    void MoveTo(Point p);
    void LineTo(Point p);
    void QuadTo(Point control, Point end);
    void CubicTo(Point control1, Point control2, Point end);
    void Close();
}
