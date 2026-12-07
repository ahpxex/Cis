namespace Cis.Text;

/// <summary>
/// The <c>cmap</c> table: maps Unicode code points to glyphs through the best Unicode subtable (formats 0, 4, 6, 12
/// and 13), and code point plus variation selector pairs through format 14.
/// </summary>
/// <remarks>
/// Subtable structure is checked when the face loads; lookups read the data directly (no allocation) and treat
/// anything that still points outside it, or past the glyph count, as unmapped.
/// </remarks>
internal sealed class CharacterMap
{
    private readonly FontBytes _subtable;
    /// <summary>The chosen subtable's format, or -1 when the face has no subtable this reads (it then maps nothing).</summary>
    private readonly int _format = -1;
    private readonly FontBytes _variations;
    private readonly int _glyphCount;
    private readonly bool _symbol;

    public CharacterMap(FontBytes cmap, int glyphCount)
    {
        _glyphCount = glyphCount;
        var count = cmap.U16(2);
        cmap.CheckArray(4, count, 8, "cmap's subtable list");
        var bestRank = 0;
        for (var i = 0; i < count; i++)
        {
            var record = 4 + (8L * i);
            var platform = cmap.U16(record);
            var encoding = cmap.U16(record + 2);
            var offset = cmap.U32(record + 4);
            if (!cmap.Contains(offset, 2)) InvalidFontException.Throw("A cmap subtable starts outside the table.");
            var format = cmap.U16(offset);
            if (platform == 0 && encoding == 5 && format == 14)
            {
                _variations = Subtable(cmap, offset, format);
                ValidateVariations(_variations);
                continue;
            }
            var rank = Rank(platform, encoding, format);
            if (rank <= bestRank) continue;
            var subtable = Subtable(cmap, offset, format);
            Validate(subtable, format);
            bestRank = rank;
            _subtable = subtable;
            _format = format;
            _symbol = platform == 3 && encoding == 0;
        }
    }

    public ushort Map(int codePoint)
    {
        if (codePoint is < 0 or > 0x10FFFF) return 0;
        var glyph = Lookup(codePoint);
        // Symbol fonts map their characters into the private use area at U+F000; text may use either.
        if (glyph == 0 && _symbol && codePoint <= 0xFF) glyph = Lookup(codePoint + 0xF000);
        return glyph;
    }

    public ushort Map(int codePoint, int variationSelector)
    {
        if (_variations.IsEmpty || codePoint is < 0 or > 0x10FFFF) return Map(codePoint);
        var records = _variations.U32(6);
        var (lo, hi) = (0L, (long)records - 1);
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var record = 10 + (11 * mid);
            var selector = (int)_variations.U24(record);
            if (selector < variationSelector)
            {
                lo = mid + 1;
            }
            else if (selector > variationSelector)
            {
                hi = mid - 1;
            }
            else
            {
                var nonDefault = _variations.U32(record + 7);
                if (nonDefault != 0)
                {
                    var glyph = NonDefaultVariant(nonDefault, codePoint);
                    if (glyph != 0) return glyph;
                }
                break;
            }
        }
        // A default variant, a selector the face does not know, or none at all: the base mapping.
        return Map(codePoint);
    }

    /// <summary>
    /// Maps a code point and variation selector as shaping does (HarfBuzz's <c>get_variation_glyph</c>): the base
    /// mapping when the selector's default table lists the code point, the variant when its non-default table lists the
    /// pair, and nothing otherwise, including for a selector the face doesn't know or a face without format 14.
    /// </summary>
    public bool TryMapVariation(int codePoint, int variationSelector, out ushort glyph)
    {
        glyph = 0;
        if (_variations.IsEmpty || codePoint is < 0 or > 0x10FFFF) return false;
        var records = _variations.U32(6);
        var (lo, hi) = (0L, (long)records - 1);
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var record = 10 + (11 * mid);
            var selector = (int)_variations.U24(record);
            if (selector < variationSelector)
            {
                lo = mid + 1;
            }
            else if (selector > variationSelector)
            {
                hi = mid - 1;
            }
            else
            {
                var defaults = _variations.U32(record + 3);
                if (defaults != 0 && InDefaultRanges(defaults, codePoint))
                {
                    glyph = Map(codePoint);
                    return glyph != 0;
                }
                var nonDefault = _variations.U32(record + 7);
                if (nonDefault != 0 && TryNonDefaultVariant(nonDefault, codePoint, out glyph)) return true;
                return false;
            }
        }
        return false;
    }

    private bool InDefaultRanges(uint offset, int codePoint)
    {
        if (!_variations.Contains(offset, 4)) return false;
        var count = _variations.U32(offset);
        if (!_variations.Contains(offset + 4, count * 4L)) return false;
        var (lo, hi) = (0L, (long)count - 1);
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var record = offset + 4 + (4 * mid);
            var start = (int)_variations.U24(record);
            if (codePoint < start) hi = mid - 1;
            else if (codePoint > start + _variations.U8(record + 3)) lo = mid + 1;
            else return true;
        }
        return false;
    }

    private ushort NonDefaultVariant(uint offset, int codePoint) => TryNonDefaultVariant(offset, codePoint, out var glyph) ? glyph : (ushort)0;

    private bool TryNonDefaultVariant(uint offset, int codePoint, out ushort glyph)
    {
        glyph = 0;
        if (!_variations.Contains(offset, 4)) return false;
        var count = _variations.U32(offset);
        if (!_variations.Contains(offset + 4, count * 5L)) return false;
        var (lo, hi) = (0L, (long)count - 1);
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var record = offset + 4 + (5 * mid);
            var unicode = (int)_variations.U24(record);
            if (unicode < codePoint)
            {
                lo = mid + 1;
            }
            else if (unicode > codePoint)
            {
                hi = mid - 1;
            }
            else
            {
                glyph = Checked(_variations.U16(record + 3));
                return true;
            }
        }
        return false;
    }

    private ushort Lookup(int c) => _format switch
    {
        0 => c < 256 ? Checked(_subtable.U8(6 + c)) : (ushort)0,
        4 => LookupSegments(c),
        6 => LookupTrimmed(c),
        12 or 13 => LookupGroups(c),
        _ => 0,
    };

    private ushort LookupSegments(int c)
    {
        if (c > 0xFFFF) return 0;
        var segCount = _subtable.U16(6) / 2;
        // Binary search the end codes for the first segment ending at or after c.
        var (lo, hi) = (0, segCount - 1);
        while (lo < hi)
        {
            var mid = (lo + hi) >> 1;
            if (_subtable.U16(14 + (2 * mid)) < c) lo = mid + 1;
            else hi = mid;
        }
        if (segCount == 0 || _subtable.U16(14 + (2 * lo)) < c) return 0;
        var starts = 16 + (2L * segCount);
        var start = _subtable.U16(starts + (2 * lo));
        if (c < start) return 0;
        var delta = _subtable.U16(starts + (2L * segCount) + (2 * lo));
        var rangeOffsetAt = starts + (4L * segCount) + (2 * lo);
        var rangeOffset = _subtable.U16(rangeOffsetAt);
        if (rangeOffset == 0) return Checked((ushort)(c + delta));
        // The offset is relative to its own position in the idRangeOffset array.
        var at = rangeOffsetAt + rangeOffset + (2L * (c - start));
        if (!_subtable.Contains(at, 2)) return 0;
        var glyph = _subtable.U16(at);
        return glyph == 0 ? (ushort)0 : Checked((ushort)(glyph + delta));
    }

    private ushort LookupTrimmed(int c)
    {
        var first = _subtable.U16(6);
        var count = _subtable.U16(8);
        return c >= first && c - first < count ? Checked(_subtable.U16(10 + (2L * (c - first)))) : (ushort)0;
    }

    private ushort LookupGroups(int c)
    {
        var (lo, hi) = (0L, (long)_subtable.U32(12) - 1);
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var group = 16 + (12 * mid);
            var start = _subtable.U32(group);
            var end = _subtable.U32(group + 4);
            if (c < start)
            {
                hi = mid - 1;
            }
            else if (c > end)
            {
                lo = mid + 1;
            }
            else
            {
                var glyph = _subtable.U32(group + 8);
                if (_format == 12) glyph += (uint)c - start;
                return glyph < (uint)_glyphCount ? (ushort)glyph : (ushort)0;
            }
        }
        return 0;
    }

    private ushort Checked(ushort glyph) => glyph < _glyphCount ? glyph : (ushort)0;

    /// <summary>How suitable a subtable is: full-repertoire Unicode over BMP Unicode over symbol; 0 is unusable.</summary>
    private static int Rank(int platform, int encoding, int format)
    {
        var supported = format is 0 or 4 or 6 or 12 or 13;
        if (!supported) return 0;
        var unicode = platform == 0 || (platform == 3 && encoding is 1 or 10);
        if (unicode) return format is 12 or 13 ? 4 : 3;
        // Windows symbol encoding: the font's own code points, usually at U+F000.
        return platform == 3 && encoding == 0 ? 2 : 0;
    }

    private static FontBytes Subtable(FontBytes cmap, long offset, int format)
    {
        long length = format switch
        {
            0 or 4 or 6 => cmap.U16(offset + 2),
            _ => cmap.U32(offset + (format == 14 ? 2 : 4)),
        };
        // Some fonts understate a format 4 length whose real data fits; clamp it to the table.
        if (format == 4 && !cmap.Contains(offset, length)) length = cmap.Length - offset;
        return cmap.Slice(offset, length);
    }

    private static void Validate(FontBytes table, int format)
    {
        switch (format)
        {
            case 0:
                table.CheckArray(6, 256, 1, "cmap format 0 glyph array");
                break;
            case 4:
                var segCountX2 = table.U16(6);
                if (segCountX2 % 2 != 0) InvalidFontException.Throw("A cmap format 4 subtable has an odd segment count.");
                // End codes, a reserved word, start codes, deltas and range offsets.
                table.CheckArray(14, (4L * segCountX2) + 2, 1, "cmap format 4 segment arrays");
                break;
            case 6:
                table.CheckArray(10, table.U16(8), 2, "cmap format 6 glyph array");
                break;
            default:
                table.CheckArray(16, table.U32(12), 12, "cmap group list");
                break;
        }
    }

    private static void ValidateVariations(FontBytes table) => table.CheckArray(10, table.U32(6), 11, "cmap format 14 selector list");
}
