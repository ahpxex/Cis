namespace Cis.Graphics.Tests;

/// <summary>
/// A typeface for color glyph tests, in a 1000-unit em: glyph 1 is the lower half of the em, glyph 2 a color glyph
/// painted by a callback, and glyph 3 a cubic whose control points reach past its curve.
/// </summary>
internal sealed class FakeColorTypeface(Action<IColorGlyphSink> paint) : IGlyphTypeface
{
    public const ushort LowerHalf = 1;
    public const ushort Color = 2;
    public const ushort Curve = 3;

    public int CacheId => 99;

    public float UnitsPerEm => 1000;

    public bool TryGetGlyphOutline(ushort glyphId, IPathSink sink)
    {
        switch (glyphId)
        {
            case LowerHalf:
                sink.MoveTo(new Point(0, 0));
                sink.LineTo(new Point(1000, 0));
                sink.LineTo(new Point(1000, 500));
                sink.LineTo(new Point(0, 500));
                sink.Close();
                return true;
            case Curve:
                // An arch from (100, 0) to (900, 0) whose control points stand at y = 800; the curve peaks at 600.
                sink.MoveTo(new Point(100, 0));
                sink.CubicTo(new Point(100, 800), new Point(900, 800), new Point(900, 0));
                sink.Close();
                return true;
            default:
                return false;
        }
    }

    public bool IsColorGlyph(ushort glyphId) => glyphId == Color;

    public bool TryGetColorGlyph(ushort glyphId, float pixelsPerEm, IColorGlyphSink sink)
    {
        if (glyphId != Color) return false;
        paint(sink);
        return true;
    }

    public Rect GetGlyphBounds(ushort glyphId) => glyphId switch
    {
        LowerHalf => Rect.FromLTRB(0, 0, 1000, 500),
        Curve => Rect.FromLTRB(100, 0, 900, 600),
        _ => Rect.FromLTRB(0, 0, 1000, 1000),
    };
}
