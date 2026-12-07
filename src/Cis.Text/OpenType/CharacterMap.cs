namespace Cis.Text;

/// <summary>
/// The <c>cmap</c> table: maps Unicode code points to glyphs through the subtable HarfBuzz picks (formats 0, 4, 6, 10,
/// 12 and 13), and code point plus variation selector pairs through format 14.
/// </summary>
/// <remarks>
/// <para>
/// The subtable is HarfBuzz's choice (<c>find_best_subtable</c>), by platform and encoding whatever its format: a
/// Windows symbol subtable first, then full-repertoire Unicode, then BMP Unicode, then Mac OS Roman, then any other Mac
/// subtable. A symbol font is tried with the code point itself and then, as its OS/2 code page says, with the code
/// point moved to U+F000 or with the private-use code legacy Arabic fonts put the character at; Mac OS Roman is read
/// through its encoding, and other Mac subtables for ASCII only.
/// </para>
/// <para>
/// Structure is checked when the face loads, and a table with any subtable that doesn't hold together maps nothing, as
/// HarfBuzz's sanitizer drops it whole. Lookups read the data directly (no allocation) and treat anything that still
/// points outside it, or past the glyph count, as unmapped.
/// </para>
/// </remarks>
internal sealed partial class CharacterMap
{
    /// <summary>The OS/2 code pages (Windows 3.1 font pages) that change how a symbol subtable maps text.</summary>
    private const int SimplifiedArabicPage = 0xB200;
    private const int TraditionalArabicPage = 0xB300;

    /// <summary>HarfBuzz's order of preference: (platform, encoding), with encoding 0xFFFF matching any.</summary>
    private static readonly (ushort Platform, ushort Encoding)[] s_preference =
        [(3, 0), (3, 10), (0, 6), (0, 4), (3, 1), (0, 3), (0, 2), (0, 1), (0, 0), (1, 0), (1, 0xFFFF)];

    private readonly FontBytes _subtable;
    /// <summary>The chosen subtable's format, or -1 when the face has none (it then maps nothing).</summary>
    private readonly int _format = -1;
    private readonly Encoding _encoding;
    private readonly FontBytes _variations;
    private readonly int _glyphCount;

    /// <summary>How text reaches the subtable's codes.</summary>
    private enum Encoding
    {
        Unicode,
        /// <summary>The code point, then the code point plus U+F000 for those up to U+00FF.</summary>
        Symbol,
        /// <summary>The code point, then the private-use code a Simplified Arabic font has for it.</summary>
        SimplifiedArabic,
        /// <summary>The code point, then the private-use code a Traditional Arabic font has for it.</summary>
        TraditionalArabic,
        /// <summary>ASCII as is, and the rest by its Mac OS Roman byte.</summary>
        MacRoman,
        /// <summary>ASCII only.</summary>
        Ascii,
    }

    public CharacterMap(FontBytes cmap, int glyphCount, FontBytes os2)
    {
        _glyphCount = glyphCount;
        if (!IsSound(cmap)) return;
        var count = cmap.U16(2);

        for (var i = 0; i < count; i++)
        {
            var record = 4 + (8L * i);
            var offset = cmap.U32(record + 4);
            if (cmap.U16(record) == 0 && cmap.U16(record + 2) == 5 && offset != 0 && cmap.U16(offset) == 14)
            {
                _variations = cmap.Slice(offset);
                break;
            }
        }

        foreach (var (platform, encoding) in s_preference)
        {
            var record = Find(cmap, count, platform, encoding);
            // A record with no subtable (offset 0) is as good as none, and the search moves on.
            if (record < 0 || cmap.U32(record + 4) == 0) continue;
            _subtable = cmap.Slice(cmap.U32(record + 4));
            _format = _subtable.U16(0);
            _encoding = platform == 1 ? (cmap.U16(record + 2) == 0 ? Encoding.MacRoman : Encoding.Ascii)
                : platform == 3 && encoding == 0 ? SymbolEncoding(os2)
                : Encoding.Unicode;
            break;
        }
    }

    public ushort Map(int codePoint)
    {
        if (codePoint is < 0 or > 0x10FFFF) return 0;
        switch (_encoding)
        {
            case Encoding.Unicode:
                return Lookup(codePoint);
            case Encoding.Ascii:
                return codePoint < 0x80 ? Lookup(codePoint) : (ushort)0;
            case Encoding.MacRoman:
                if (codePoint < 0x80) return Lookup(codePoint);
                var mac = Find(s_macRoman, codePoint, 8);
                return mac < 0 ? (ushort)0 : Lookup(mac);
            default:
                var glyph = Lookup(codePoint);
                if (glyph != 0) return glyph;
                var code = _encoding switch
                {
                    Encoding.Symbol => codePoint <= 0xFF ? 0xF000 + codePoint : -1,
                    Encoding.SimplifiedArabic => Find(s_simplifiedArabicPua, codePoint, 16),
                    _ => Find(s_traditionalArabicPua, codePoint, 16),
                };
                return code <= 0 ? (ushort)0 : Lookup(code);
        }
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
        10 => LookupTrimmed32(c),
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
        // The offset is in bytes from its own place in the idRangeOffset array; as an index into the glyph array after
        // it (unsigned, as HarfBuzz takes it), it must land in the rest of the table.
        var glyphIds = 16 + (8L * segCount);
        var index = (uint)((rangeOffset / 2) + (c - start) + lo - segCount);
        if (index >= (ulong)Math.Max(0, (_subtable.Length - glyphIds) / 2)) return 0;
        var glyph = _subtable.U16(glyphIds + (2L * index));
        return glyph == 0 ? (ushort)0 : Checked((ushort)(glyph + delta));
    }

    private ushort LookupTrimmed(int c)
    {
        var first = _subtable.U16(6);
        var count = _subtable.U16(8);
        return c >= first && c - first < count ? Checked(_subtable.U16(10 + (2L * (c - first)))) : (ushort)0;
    }

    private ushort LookupTrimmed32(int c)
    {
        var index = (uint)c - _subtable.U32(12);
        return index < _subtable.U32(16) ? Checked(_subtable.U16(20 + (2L * index))) : (ushort)0;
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

    /// <summary>
    /// The encoding of a Windows symbol subtable, by the code page an OS/2 table of version 0 names (HarfBuzz's
    /// <c>get_font_page</c>): none, the usual case, moves single bytes to U+F000; legacy Arabic code pages have their
    /// own private-use codes; any other is read as it is.
    /// </summary>
    private static Encoding SymbolEncoding(FontBytes os2)
    {
        // HarfBuzz's sanitizer drops an OS/2 table shorter than version 0's 78 bytes.
        var page = os2.Length >= 78 && os2.U16(0) == 0 ? os2.U16(62) & 0xFF00 : 0;
        return page switch
        {
            0 => Encoding.Symbol,
            SimplifiedArabicPage => Encoding.SimplifiedArabic,
            TraditionalArabicPage => Encoding.TraditionalArabic,
            _ => Encoding.Unicode,
        };
    }

    /// <summary>
    /// The offset of the encoding record for a platform and encoding (any encoding for 0xFFFF), or -1, found by
    /// halving as HarfBuzz does, so that records out of order find the same one.
    /// </summary>
    private static long Find(FontBytes cmap, int count, int platform, int encoding)
    {
        var (lo, hi) = (0, count - 1);
        while (lo <= hi)
        {
            var mid = (int)(((uint)lo + (uint)hi) / 2);
            var record = 4 + (8L * mid);
            var c = platform.CompareTo(cmap.U16(record));
            if (c == 0 && encoding != 0xFFFF) c = encoding.CompareTo(cmap.U16(record + 2));
            if (c < 0) hi = mid - 1;
            else if (c > 0) lo = mid + 1;
            else return record;
        }
        return -1;
    }

    /// <summary>The value a sorted table of packed pairs holds for a key in its high bits, or -1.</summary>
    private static int Find(uint[] table, int key, int shift)
    {
        var (lo, hi) = (0, table.Length - 1);
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var k = (int)(table[mid] >> shift);
            if (k < key) lo = mid + 1;
            else if (k > key) hi = mid - 1;
            else return (int)(table[mid] & ((1u << shift) - 1));
        }
        return -1;
    }

    /// <summary>
    /// Whether the table holds together as HarfBuzz's sanitizer checks it, which otherwise drops all of it: version 0,
    /// and every subtable's fixed fields and arrays inside the table (whatever length it declares), with format 14's
    /// lists of default and non-default variants; any data at all for a format HarfBuzz doesn't read.
    /// </summary>
    /// <remarks>
    /// Records may share a subtable and subtables overlap, so the work is bounded by a budget proportional to the
    /// table, one step per subtable and per variation selector record, as HarfBuzz's sanitizer bounds its own; a table
    /// that runs out of it maps nothing.
    /// </remarks>
    private static bool IsSound(FontBytes cmap)
    {
        if (cmap.Length < 4 || cmap.U16(0) != 0) return false;
        var count = cmap.U16(2);
        if (!cmap.Contains(4, 8L * count)) return false;
        var budget = Math.Max(16384L, cmap.Length * 8L);
        for (var i = 0; i < count; i++)
        {
            var offset = cmap.U32(4 + (8L * i) + 4);
            if (offset != 0 && !IsSound(cmap, offset, ref budget)) return false;
        }
        return true;
    }

    private static bool IsSound(FontBytes cmap, uint offset, ref long budget)
    {
        if (--budget < 0 || !cmap.Contains(offset, 2)) return false;
        var subtable = cmap.Slice(offset);
        switch (subtable.U16(0))
        {
            case 0:
                return subtable.Length >= 6 + 256;
            case 4:
                return subtable.Length >= 14 && subtable.Contains(14, 2 + (4L * subtable.U16(6)));
            case 6:
                return subtable.Length >= 10 && subtable.Contains(10, 2L * subtable.U16(8));
            case 10:
                return subtable.Length >= 20 && subtable.Contains(20, 2L * subtable.U32(16));
            case 12 or 13:
                return subtable.Length >= 16 && subtable.Contains(16, 12L * subtable.U32(12));
            case 14:
                var records = subtable.Length >= 10 ? subtable.U32(6) : 0;
                if (subtable.Length < 10 || !subtable.Contains(10, 11L * records) || (budget -= records) < 0) return false;
                for (var i = 0L; i < records; i++)
                {
                    var record = 10 + (11 * i);
                    if (!IsSoundList(subtable, subtable.U32(record + 3), 4) || !IsSoundList(subtable, subtable.U32(record + 7), 5)) return false;
                }
                return true;
            default:
                return true;
        }
    }

    /// <summary>Whether a list of records of a size, counted by 32 bits, lies inside the data (or is absent).</summary>
    private static bool IsSoundList(FontBytes data, uint offset, int size) =>
        offset == 0 || (data.Contains(offset, 4) && data.Contains(offset + 4L, (long)data.U32(offset) * size));
}
