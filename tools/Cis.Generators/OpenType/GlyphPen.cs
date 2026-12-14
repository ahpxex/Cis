namespace Cis.Generators.OpenType;

/// <summary>
/// Draws a simple TrueType glyph as fontTools 4.63's <c>TTGlyphPen</c> draws one: each move, line and quadratic curve
/// adds its points in order (a curve whose last point is null has no point on it), and closing a contour drops a last
/// point that repeats the first one, or the contour itself when it is a lone point.
/// </summary>
internal sealed class GlyphPen
{
    private readonly List<List<GlyphPoint>> _contours = [];
    private List<GlyphPoint> _current = [];

    public GlyphPen MoveTo(int x, int y)
    {
        if (_current.Count != 0) throw new GeneratorException("a move begins a new contour");
        _current.Add(new(x, y));
        return this;
    }

    public GlyphPen LineTo(int x, int y)
    {
        _current.Add(new(x, y));
        return this;
    }

    /// <summary>Off-curve points, then the point on the curve that ends it, or none (null) for a contour with none on it.</summary>
    public GlyphPen QCurveTo((int X, int Y)[] offCurve, (int X, int Y)? end)
    {
        foreach (var (x, y) in offCurve) _current.Add(new(x, y, OnCurve: false));
        if (end is var (ex, ey)) _current.Add(new(ex, ey));
        return this;
    }

    public GlyphPen ClosePath()
    {
        if (_current.Count <= 1)
        {
            _current = [];
            return this;
        }
        if ((_current[0].X, _current[0].Y) == (_current[^1].X, _current[^1].Y)) _current.RemoveAt(_current.Count - 1);
        _contours.Add(_current);
        _current = [];
        return this;
    }

    public TrueTypeGlyph Glyph()
    {
        if (_current.Count != 0) throw new GeneratorException("a contour left open");
        return new TrueTypeGlyph([.. _contours]);
    }
}
