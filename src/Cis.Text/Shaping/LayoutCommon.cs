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
/// lets shaping skip lookups and glyphs that cannot match without searching coverage tables.
/// </summary>
internal struct GlyphDigest
{
    private ulong _a; // bit (glyph >> 0) & 63
    private ulong _b; // bit (glyph >> 4) & 63
    private ulong _c; // bit (glyph >> 9) & 63

    public static GlyphDigest Full => new() { _a = ulong.MaxValue, _b = ulong.MaxValue, _c = ulong.MaxValue };

    public void Add(int glyph)
    {
        _a |= 1UL << (glyph & 63);
        _b |= 1UL << ((glyph >> 4) & 63);
        _c |= 1UL << ((glyph >> 9) & 63);
    }

    public void AddRange(int first, int last)
    {
        _a |= RangeBits(first, last, 0);
        _b |= RangeBits(first, last, 4);
        _c |= RangeBits(first, last, 9);
    }

    public void Union(GlyphDigest other)
    {
        _a |= other._a;
        _b |= other._b;
        _c |= other._c;
    }

    public readonly bool MayHave(int glyph) =>
        (_a & (1UL << (glyph & 63))) != 0 && (_b & (1UL << ((glyph >> 4) & 63))) != 0 && (_c & (1UL << ((glyph >> 9) & 63))) != 0;

    public readonly bool MayIntersect(GlyphDigest other) => (_a & other._a) != 0 && (_b & other._b) != 0 && (_c & other._c) != 0;

    private static ulong RangeBits(int first, int last, int shift)
    {
        int a = first >> shift, b = last >> shift;
        if (b - a >= 63) return ulong.MaxValue;
        ulong bits = 0;
        for (var i = a; i <= b; i++) bits |= 1UL << (i & 63);
        return bits;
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
