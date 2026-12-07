namespace Cis.Text;

/// <summary>
/// An <c>ankr</c> table: numbered anchor points of glyphs, which <c>kerx</c> format 4 attaches glyphs by. Ported from
/// HarfBuzz's <c>AAT::ankr</c>.
/// </summary>
/// <remarks>
/// Checked as HarfBuzz's sanitizer checks it: when anything is out of place, the table is treated as absent, and
/// every anchor is at the origin.
/// </remarks>
internal sealed class AnchorTable
{
    private readonly FontBytes _data;
    private readonly AatLookup _lookup;
    private readonly bool _hasLookup;
    private readonly int _anchorData;

    private AnchorTable(FontBytes data, AatLookup lookup, bool hasLookup, int anchorData)
    {
        _data = data;
        _lookup = lookup;
        _hasLookup = hasLookup;
        _anchorData = anchorData;
    }

    /// <summary>Reads an <c>ankr</c> table; null when the face has none or it is malformed.</summary>
    public static AnchorTable? Read(FontBytes data, int numGlyphs)
    {
        var whole = new TableRange(0, data.Length);
        if (data.Length < 12 || data.U16(0) != 0) return null;
        var lookupOffset = data.U32(4);
        var anchorData = data.U32(8);
        if (!whole.Contains(0, anchorData)) return null;
        if (lookupOffset == 0) return new AnchorTable(data, default, false, (int)anchorData);
        if (lookupOffset > int.MaxValue || !AatLookup.TryRead(data, (int)lookupOffset, 2, numGlyphs, whole, out var lookup, allowFormat10: false)) return null;
        // Each value is a 16-bit offset from the anchor data to a glyph's anchors: a 32-bit count, then the points.
        // Checking them is bounded, as reading the other tables is, by a budget of eight times the table's size.
        var budget = Math.Max(16384L, data.Length * 8L);
        var valid = lookup.AllValues(offset =>
        {
            var at = anchorData + offset;
            return whole.Contains(at, 4) && whole.Contains(at + 4, 4L * data.U32((int)at));
        }, ref budget);
        return valid ? new AnchorTable(data, lookup, true, (int)anchorData) : null;
    }

    /// <summary>Anchor point <paramref name="index"/> of <paramref name="glyph"/>, in font units; the origin where it has none.</summary>
    public (int X, int Y) GetAnchor(int glyph, int index)
    {
        if (!_hasLookup || !_lookup.TryGetValue(glyph, out var offset)) return (0, 0);
        var at = _anchorData + (int)offset;
        if ((uint)index >= _data.U32(at)) return (0, 0);
        var point = at + 4 + (4 * index);
        return (_data.I16(point), _data.I16(point + 2));
    }
}
