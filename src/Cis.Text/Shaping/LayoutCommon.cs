namespace Cis.Text;

/// <summary>
/// A coverage table of GSUB, GPOS or GDEF: a set of glyphs, each with an index into the arrays of the subtable that
/// owns it.
/// </summary>
internal sealed class Coverage
{
    /// <summary>A coverage that covers nothing, for a null offset.</summary>
    public static readonly Coverage Empty = new([], []);

    private readonly ushort[] _glyphs; // format 1: sorted glyph ids, the index is the position
    private readonly GlyphRange[] _ranges; // format 2

    private Coverage(ushort[] glyphs, GlyphRange[] ranges)
    {
        _glyphs = glyphs;
        _ranges = ranges;
    }

    /// <summary>The coverage index of <paramref name="glyph"/>, or -1 when the glyph is not covered.</summary>
    public int IndexOf(int glyph)
    {
        if ((uint)glyph > ushort.MaxValue) return -1;
        if (_ranges.Length == 0) return BinarySearch(_glyphs, (ushort)glyph);
        int lo = 0, hi = _ranges.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            ref readonly var range = ref _ranges[mid];
            if (glyph < range.Start) hi = mid - 1;
            else if (glyph > range.End) lo = mid + 1;
            else return range.Value + (glyph - range.Start);
        }
        return -1;
    }

    public bool Covers(int glyph) => IndexOf(glyph) >= 0;

    /// <summary>Adds the covered glyphs to a digest.</summary>
    public void AddTo(ref GlyphDigest digest)
    {
        foreach (var glyph in _glyphs) digest.Add(glyph);
        foreach (var range in _ranges) digest.AddRange(range.Start, range.End);
    }

    /// <summary>Reads a coverage table; an unknown format covers nothing.</summary>
    public static Coverage Read(LayoutReader reader, int offset)
    {
        var data = reader.Data;
        switch (data.U16(offset))
        {
            case 1:
                {
                    var count = data.U16(offset + 2);
                    data.CheckArray(offset + 4, count, 2, "coverage table");
                    reader.Spend(count);
                    var glyphs = new ushort[count];
                    for (var i = 0; i < count; i++) glyphs[i] = data.U16(offset + 4 + (2 * i));
                    return new Coverage(glyphs, []);
                }
            case 2:
                {
                    var count = data.U16(offset + 2);
                    data.CheckArray(offset + 4, count, 6, "coverage table");
                    reader.Spend(count);
                    var ranges = new GlyphRange[count];
                    for (var i = 0; i < count; i++)
                    {
                        var at = offset + 4 + (6 * i);
                        ranges[i] = new GlyphRange(data.U16(at), data.U16(at + 2), data.U16(at + 4));
                    }
                    return new Coverage([], ranges);
                }
            default:
                return Empty;
        }
    }

    internal static int BinarySearch(ushort[] sorted, ushort value)
    {
        int lo = 0, hi = sorted.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            var at = sorted[mid];
            if (value < at) hi = mid - 1;
            else if (value > at) lo = mid + 1;
            else return mid;
        }
        return -1;
    }
}

/// <summary>A class definition table: a class for each glyph, 0 for glyphs it doesn't list.</summary>
internal sealed class ClassDefinition
{
    public static readonly ClassDefinition Empty = new(0, [], []);

    private readonly int _startGlyph; // format 1
    private readonly ushort[] _classes; // format 1
    private readonly GlyphRange[] _ranges; // format 2

    private ClassDefinition(int startGlyph, ushort[] classes, GlyphRange[] ranges)
    {
        _startGlyph = startGlyph;
        _classes = classes;
        _ranges = ranges;
    }

    public bool IsEmpty => _classes.Length == 0 && _ranges.Length == 0;

    public int ClassOf(int glyph)
    {
        if (_ranges.Length == 0)
        {
            var i = (uint)(glyph - _startGlyph);
            return i < (uint)_classes.Length ? _classes[i] : 0;
        }
        int lo = 0, hi = _ranges.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            ref readonly var range = ref _ranges[mid];
            if (glyph < range.Start) hi = mid - 1;
            else if (glyph > range.End) lo = mid + 1;
            else return range.Value;
        }
        return 0;
    }

    /// <summary>Reads a class definition table; an unknown format assigns every glyph class 0.</summary>
    public static ClassDefinition Read(LayoutReader reader, int offset)
    {
        var data = reader.Data;
        switch (data.U16(offset))
        {
            case 1:
                {
                    var start = data.U16(offset + 2);
                    var count = data.U16(offset + 4);
                    data.CheckArray(offset + 6, count, 2, "class definition table");
                    reader.Spend(count);
                    var classes = new ushort[count];
                    for (var i = 0; i < count; i++) classes[i] = data.U16(offset + 6 + (2 * i));
                    return new ClassDefinition(start, classes, []);
                }
            case 2:
                {
                    var count = data.U16(offset + 2);
                    data.CheckArray(offset + 4, count, 6, "class definition table");
                    reader.Spend(count);
                    var ranges = new GlyphRange[count];
                    for (var i = 0; i < count; i++)
                    {
                        var at = offset + 4 + (6 * i);
                        ranges[i] = new GlyphRange(data.U16(at), data.U16(at + 2), data.U16(at + 4));
                    }
                    return new ClassDefinition(0, [], ranges);
                }
            default:
                return Empty;
        }
    }
}

/// <summary>A range of glyphs and the value of its first glyph (a coverage index or a class).</summary>
internal readonly record struct GlyphRange(ushort Start, ushort End, ushort Value);

/// <summary>
/// A small, conservative summary of a set of glyphs: <see cref="MayHave"/> is never false for a glyph in the set. It
/// lets shaping skip lookups and glyphs that cannot match without searching coverage tables. It is HarfBuzz's
/// <c>hb_set_digest_t</c> bit for bit: three 64-bit masks of the glyph ids shifted right by 4, 0 and 6. That matters
/// beyond speed where HarfBuzz lets the digest decide: whether a lookup would substitute a sequence
/// (<see cref="Lookup.WouldApply"/>) asks the subtables of contextual formats 2 and 3 only after the lookup's digest
/// lets the first glyph through, and they don't check its coverage themselves.
/// </summary>
internal struct GlyphDigest
{
    private const int Shift0 = 4, Shift1 = 0, Shift2 = 6;

    private ulong _mask0;
    private ulong _mask1;
    private ulong _mask2;

    public static GlyphDigest Full => new() { _mask0 = ulong.MaxValue, _mask1 = ulong.MaxValue, _mask2 = ulong.MaxValue };

    public void Add(int glyph)
    {
        _mask0 |= Bit(glyph, Shift0);
        _mask1 |= Bit(glyph, Shift1);
        _mask2 |= Bit(glyph, Shift2);
    }

    /// <summary>Adds the glyphs from <paramref name="first"/> to <paramref name="last"/>; a range that ends before it starts floods the masks.</summary>
    public void AddRange(int first, int last)
    {
        _mask0 |= RangeBits(first, last, Shift0);
        _mask1 |= RangeBits(first, last, Shift1);
        _mask2 |= RangeBits(first, last, Shift2);
    }

    public void Union(GlyphDigest other)
    {
        _mask0 |= other._mask0;
        _mask1 |= other._mask1;
        _mask2 |= other._mask2;
    }

    public readonly bool MayHave(int glyph) =>
        (_mask0 & Bit(glyph, Shift0)) != 0 && (_mask1 & Bit(glyph, Shift1)) != 0 && (_mask2 & Bit(glyph, Shift2)) != 0;

    public readonly bool MayIntersect(GlyphDigest other) => (_mask0 & other._mask0) != 0 && (_mask1 & other._mask1) != 0 && (_mask2 & other._mask2) != 0;

    private static ulong Bit(int glyph, int shift) => 1UL << (int)(((uint)glyph >> shift) & 63);

    /// <summary>The bits of a range: those from its first glyph's around to its last's, or all when it spans the mask.</summary>
    private static ulong RangeBits(int first, int last, int shift)
    {
        // Unsigned, so that a range ending before it starts spans everything.
        if (((uint)last >> shift) - ((uint)first >> shift) >= 63) return ulong.MaxValue;
        var a = Bit(first, shift);
        var b = Bit(last, shift);
        return b + (b - a) - (b < a ? 1UL : 0UL);
    }
}

/// <summary>
/// Reads GSUB, GPOS or GDEF data into the structures shaping uses. Each coverage and class definition is read once
/// however many subtables share it, and the total work is budgeted in proportion to the table's size, so a hostile
/// table can't make reading it slow or large.
/// </summary>
internal sealed class LayoutReader
{
    private readonly Dictionary<int, Coverage> _coverages = new();
    private readonly Dictionary<int, ClassDefinition> _classes = new();
    private long _budget;

    public LayoutReader(FontBytes data)
    {
        Data = data;
        _budget = Math.Max(16384L, data.Length * 8L);
    }

    public FontBytes Data { get; }

    /// <summary>Charges <paramref name="work"/> units against the budget; throws <see cref="InvalidFontException"/> when it runs out.</summary>
    public void Spend(long work)
    {
        _budget -= work + 1;
        if (_budget < 0) InvalidFontException.Throw("The layout table takes too much work to read.");
    }

    /// <summary>The coverage whose 16-bit offset from <paramref name="baseOffset"/> is at <paramref name="at"/>; a null offset covers nothing.</summary>
    public Coverage Coverage(int baseOffset, int at) => CoverageAt(Data.U16(at) == 0 ? -1 : baseOffset + Data.U16(at));

    /// <summary>The coverage at <paramref name="offset"/>, or an empty one for -1.</summary>
    public Coverage CoverageAt(int offset)
    {
        if (offset < 0) return Text.Coverage.Empty;
        if (_coverages.TryGetValue(offset, out var coverage)) return coverage;
        Spend(1);
        return _coverages[offset] = Text.Coverage.Read(this, offset);
    }

    /// <summary>The class definition whose 16-bit offset from <paramref name="baseOffset"/> is at <paramref name="at"/>; a null offset gives every glyph class 0.</summary>
    public ClassDefinition Classes(int baseOffset, int at)
    {
        var relative = Data.U16(at);
        if (relative == 0) return ClassDefinition.Empty;
        var offset = baseOffset + relative;
        if (_classes.TryGetValue(offset, out var classes)) return classes;
        Spend(1);
        return _classes[offset] = ClassDefinition.Read(this, offset);
    }

    /// <summary>Reads a 16-bit offset at <paramref name="at"/> and resolves it against <paramref name="baseOffset"/>.</summary>
    public int Offset16(int baseOffset, int at) => baseOffset + Data.U16(at);

    public int Offset32(int baseOffset, int at)
    {
        var offset = Data.U32(at);
        if (offset > int.MaxValue - baseOffset) InvalidFontException.Throw("A layout table offset is out of range.");
        return baseOffset + (int)offset;
    }
}
