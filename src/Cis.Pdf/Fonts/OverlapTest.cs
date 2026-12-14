using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;

namespace Cis.Pdf;

/// <summary>
/// Finds the glyphs whose contours overlap, so they go to a <see cref="Type3Font"/>: fonts fill with the nonzero
/// winding rule (as the renderers do), but CoreGraphics fills the glyphs of an embedded CFF font program with the
/// even-odd rule, and where two contours cross (a stroke through a bar, common in variable fonts, whose contours are
/// not merged) it leaves a hole.
/// </summary>
/// <remarks>
/// A glyph overlaps where its outline covers some area twice: there the two rules differ. So the outline is
/// rasterized once, at <see cref="PixelsPerEm"/>, and resolved with each rule; any pixel more than a level apart
/// means overlap. Contours that only touch, or nest in opposite directions (a counter), cover nothing twice and agree.
/// An overlap too small to show at this resolution is too small to show as a hole.
/// </remarks>
internal sealed class OverlapTest
{
    public const float PixelsPerEm = 128;

    private const int MaxSide = 1024;

    private readonly CoverageRasterizer _rasterizer = new();
    private readonly RasterizerSink _sink = new();
    private byte[] _nonZero = [];
    private byte[] _evenOdd = [];

    public bool Overlaps(IGlyphTypeface typeface, ushort glyph)
    {
        var bounds = typeface.GetGlyphBounds(glyph);
        if (bounds.IsEmpty) return false;
        var scale = PixelsPerEm / typeface.UnitsPerEm;
        scale = MathF.Min(scale, (MaxSide - 2) / MathF.Max(bounds.Width, bounds.Height));
        var width = (int)MathF.Ceiling(bounds.Width * scale) + 2;
        var height = (int)MathF.Ceiling(bounds.Height * scale) + 2;
        _rasterizer.Reset(width, height);
        _sink.Begin(_rasterizer, Matrix3x2.CreateTranslation(-bounds.X, -bounds.Y) * Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(1, 1), 0.1f);
        var drew = typeface.TryGetGlyphOutline(glyph, _sink);
        _sink.End();
        if (!drew) return false;
        var size = width * height;
        if (_nonZero.Length < size)
        {
            _nonZero = new byte[size];
            _evenOdd = new byte[size];
        }
        _rasterizer.Resolve(_nonZero, width, FillRule.NonZero);
        _rasterizer.Resolve(_evenOdd, width, FillRule.EvenOdd);
        for (var i = 0; i < size; i++)
        {
            if (Math.Abs(_nonZero[i] - _evenOdd[i]) > 1) return true;
        }
        return false;
    }
}
