namespace Cis.Text;

/// <summary>The <c>hhea</c> and <c>hmtx</c> tables: each glyph's advance width and left side bearing.</summary>
internal sealed class HorizontalMetrics
{
    private readonly FontBytes _hmtx;
    private readonly int _longCount;
    private readonly int _glyphCount;

    public HorizontalMetrics(FontBytes hhea, FontBytes hmtx, int glyphCount)
    {
        if (hhea.Length < 36) InvalidFontException.Throw("The hhea table is too short.");
        _longCount = hhea.U16(34);
        if (_longCount == 0) InvalidFontException.Throw("The hmtx table has no metrics.");
        // Glyphs past the long records repeat the last advance; fonts may declare more long records than glyphs.
        _longCount = Math.Min(_longCount, glyphCount);
        _glyphCount = glyphCount;
        hmtx.CheckArray(0, _longCount, 4, "hmtx table");
        _hmtx = hmtx;
    }

    public ushort Advance(int glyph) => glyph >= _glyphCount ? (ushort)0 : _hmtx.U16(4L * Math.Min(glyph, _longCount - 1));

    public short LeftSideBearing(int glyph)
    {
        if (glyph < _longCount) return _hmtx.I16((4L * glyph) + 2);
        // The short records that follow are optional in practice: a missing one reads as zero.
        var at = (4L * _longCount) + (2L * (glyph - _longCount));
        return glyph < _glyphCount && _hmtx.Contains(at, 2) ? _hmtx.I16(at) : (short)0;
    }
}
