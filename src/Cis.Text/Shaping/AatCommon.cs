namespace Cis.Text;

/// <summary>
/// A set of glyph ids (0 to 65535), stored in pages of 256 allocated as glyphs are added: what an Apple table's
/// subtable can act on, collected when the table is read so a subtable no glyph of a run can start is skipped.
/// </summary>
/// <remarks>
/// The page directory is allocated with the first glyph, and pages a range covers whole share one read-only full
/// page (adding a glyph already in the set writes nothing), so a set's memory follows the font data that filled it.
/// <see cref="Cost"/> reports that memory, for the table reader to charge against its budget.
/// </remarks>
internal sealed class GlyphSet
{
    private const int PageBits = 8;
    private const int PageSize = 1 << PageBits;
    private const int PageWords = PageSize / 64;

    /// <summary>The size of an array's object header and length, in 8-byte words.</summary>
    private const int ArrayOverhead = 3;

    private static readonly ulong[] s_fullPage = [ulong.MaxValue, ulong.MaxValue, ulong.MaxValue, ulong.MaxValue];

    private ulong[]?[]? _pages;

    public bool IsEmpty => _pages is null;

    /// <summary>The memory the set has allocated, in 8-byte words.</summary>
    public int Cost { get; private set; }

    public void Add(int glyph)
    {
        if ((uint)glyph > ushort.MaxValue || Contains(glyph)) return;
        ref var page = ref Directory()[glyph >> PageBits];
        if (page is null)
        {
            page = new ulong[PageWords];
            Cost += PageWords + ArrayOverhead;
        }
        page[(glyph & (PageSize - 1)) >> 6] |= 1UL << (glyph & 63);
    }

    /// <summary>Adds the glyphs from <paramref name="first"/> to <paramref name="last"/>, both included (those past 65535 are left out).</summary>
    public void AddRange(int first, int last)
    {
        last = Math.Min(last, ushort.MaxValue);
        for (var glyph = Math.Max(first, 0); glyph <= last;)
        {
            if ((glyph & (PageSize - 1)) == 0 && last - glyph >= PageSize - 1)
            {
                Directory()[glyph >> PageBits] = s_fullPage;
                glyph += PageSize;
            }
            else
            {
                Add(glyph++);
            }
        }
    }

    public bool Contains(int glyph)
    {
        if ((uint)glyph > ushort.MaxValue || _pages is null) return false;
        var page = _pages[glyph >> PageBits];
        return page is not null && (page[(glyph & (PageSize - 1)) >> 6] & (1UL << (glyph & 63))) != 0;
    }

    private ulong[]?[] Directory()
    {
        if (_pages is null)
        {
            _pages = new ulong[]?[(ushort.MaxValue + 1) / PageSize];
            Cost += _pages.Length + ArrayOverhead;
        }
        return _pages;
    }
}

/// <summary>
/// The classes of a state machine that can leave its start state, as HarfBuzz keeps them in one 512-bit page: a class
/// is looked up modulo 512, as HarfBuzz's page does.
/// </summary>
internal struct ClassFilter
{
    public const int Size = 512;
    private ClassBits _bits;

    public void Add(int klass) => _bits[(klass & (Size - 1)) >> 6] |= 1UL << (klass & 63);

    public readonly bool Contains(uint klass) => (_bits[(int)(klass & (Size - 1)) >> 6] & (1UL << (int)(klass & 63))) != 0;

    [System.Runtime.CompilerServices.InlineArray(Size / 64)]
    private struct ClassBits
    {
        private ulong _element;
    }
}

/// <summary>
/// The part of a table a subtable may read at run time, HarfBuzz's sanitizer range while the subtable applies: the
/// subtable itself, or the whole table for the last subtable (whose length some fonts get wrong).
/// </summary>
internal readonly record struct TableRange(int Start, int End)
{
    public bool Contains(long offset, long length) => offset >= Start && length >= 0 && offset <= End - length;
}

/// <summary>
/// An AAT lookup table (formats 0, 2, 4, 6, 8 and 10): a value for each glyph it covers, of
/// <see cref="ValueSize"/> bytes. Ported from HarfBuzz's <c>AAT::Lookup</c>; read with <see cref="TryRead"/>, which
/// checks it as HarfBuzz's sanitizer does, then looked up straight from the font's bytes.
/// </summary>
internal readonly struct AatLookup
{
    private const int DeletedGlyph = 0xFFFF;
    private readonly FontBytes _data;
    private readonly int _offset;
    private readonly int _format;
    private readonly int _unitSize;
    private readonly int _units;
    private readonly int _first;
    private readonly int _count;
    private readonly int _numGlyphs;

    private AatLookup(FontBytes data, int offset, int format, int valueSize, int unitSize, int units, int first, int count, int numGlyphs)
    {
        _data = data;
        _offset = offset;
        _format = format;
        ValueSize = valueSize;
        _unitSize = unitSize;
        _units = units;
        _first = first;
        _count = count;
        _numGlyphs = numGlyphs;
    }

    /// <summary>The size of a value in bytes: 2 or 4.</summary>
    public int ValueSize { get; }

    /// <summary>
    /// Reads the lookup at <paramref name="offset"/>; false where HarfBuzz's sanitizer rejects it. Format 10 is rejected
    /// when <paramref name="allowFormat10"/> is false, as it is for lookups whose values are offsets.
    /// </summary>
    public static bool TryRead(FontBytes data, int offset, int valueSize, int numGlyphs, TableRange range, out AatLookup lookup, bool allowFormat10 = true)
    {
        lookup = default;
        if (!range.Contains(offset, 2)) return false;
        var format = data.U16(offset);
        int unitSize = 0, units = 0, first = 0, count = 0;
        switch (format)
        {
            case 0:
                if (!range.Contains(offset + 2, (long)numGlyphs * valueSize)) return false;
                break;
            case 2:
            case 4:
            case 6:
                {
                    // A binary search header, then the units; a last unit of 0xFFFF words ends the search early.
                    if (!range.Contains(offset + 2, 10)) return false;
                    unitSize = data.U16(offset + 2);
                    units = data.U16(offset + 4);
                    var minUnit = format == 6 ? 2 + valueSize : format == 2 ? 4 + valueSize : 6;
                    if (unitSize < minUnit || !range.Contains(offset + 12, (long)units * unitSize)) return false;
                    var terminationWords = format == 6 ? 1 : 2;
                    if (units > 0)
                    {
                        var last = offset + 12 + ((units - 1) * unitSize);
                        var terminator = true;
                        for (var i = 0; i < terminationWords; i++) terminator &= data.U16(last + (2 * i)) == 0xFFFF;
                        if (terminator) units--;
                    }
                    if (format == 4)
                    {
                        // Each segment's values are an array at a 16-bit offset from the lookup.
                        for (var i = 0; i < units; i++)
                        {
                            var unit = offset + 12 + (i * unitSize);
                            int segmentLast = data.U16(unit), segmentFirst = data.U16(unit + 2);
                            if (segmentFirst > segmentLast) return false;
                            if (!range.Contains(offset + data.U16(unit + 4), (long)(segmentLast - segmentFirst + 1) * valueSize)) return false;
                        }
                    }
                    break;
                }
            case 8:
                if (!range.Contains(offset + 2, 4)) return false;
                first = data.U16(offset + 2);
                count = data.U16(offset + 4);
                if (!range.Contains(offset + 6, (long)count * valueSize)) return false;
                break;
            case 10:
                if (!allowFormat10 || !range.Contains(offset + 2, 6)) return false;
                unitSize = data.U16(offset + 2);
                first = data.U16(offset + 4);
                count = data.U16(offset + 6);
                if (unitSize > 4 || !range.Contains(offset + 8, (long)count * unitSize)) return false;
                break;
            default:
                // An unknown format passes, and has no values.
                break;
        }
        lookup = new AatLookup(data, offset, format, valueSize, unitSize, units, first, count, numGlyphs);
        return true;
    }

    /// <summary>The value for <paramref name="glyph"/>, if the lookup has one (format 10 has none this way, as in HarfBuzz).</summary>
    public bool TryGetValue(int glyph, out uint value)
    {
        value = 0;
        var at = ValueOffset(glyph);
        if (at < 0) return false;
        value = ValueSize == 2 ? _data.U16(at) : _data.U32(at);
        return true;
    }

    /// <summary>
    /// The value for <paramref name="glyph"/>, or 0; format 10 has values this way, cut to <see cref="ValueSize"/>
    /// bytes as HarfBuzz's value type cuts them.
    /// </summary>
    public uint GetValueOrZero(int glyph)
    {
        if (_format != 10) return TryGetValue(glyph, out var value) ? value : 0;
        var index = glyph - _first;
        if (glyph < _first || index >= _count) return 0;
        uint v = 0;
        var p = _offset + 8 + (index * _unitSize);
        for (var i = 0; i < _unitSize; i++) v = (v << 8) | _data.U8(p + i);
        return ValueSize == 2 ? v & 0xFFFF : v;
    }

    /// <summary>
    /// Whether <paramref name="check"/> holds for every value the lookup has (format 10's aren't checked); false too
    /// when checking them runs out of <paramref name="budget"/>, which each value costs (format 4's segments may all
    /// share one array of values for every glyph).
    /// </summary>
    public bool AllValues(Func<uint, bool> check, ref long budget)
    {
        switch (_format)
        {
            case 0:
                budget -= _numGlyphs;
                if (budget <= 0) return false;
                for (var i = 0; i < _numGlyphs; i++)
                {
                    if (!check(Value(_offset + 2 + (i * ValueSize)))) return false;
                }
                return true;
            case 2:
            case 6:
                for (var i = 0; i < _units; i++)
                {
                    if (!check(Value(_offset + 12 + (i * _unitSize) + (_format == 2 ? 4 : 2)))) return false;
                }
                return true;
            case 4:
                for (var i = 0; i < _units; i++)
                {
                    var unit = _offset + 12 + (i * _unitSize);
                    int last = _data.U16(unit), first = _data.U16(unit + 2);
                    budget -= last - first + 1;
                    if (budget <= 0) return false;
                    var values = _offset + _data.U16(unit + 4);
                    for (var g = first; g <= last; g++)
                    {
                        if (!check(Value(values + ((g - first) * ValueSize)))) return false;
                    }
                }
                return true;
            case 8:
                budget -= _count;
                if (budget <= 0) return false;
                for (var i = 0; i < _count; i++)
                {
                    if (!check(Value(_offset + 6 + (i * ValueSize)))) return false;
                }
                return true;
            default:
                return true;
        }
    }

    /// <summary>The class of <paramref name="glyph"/> when the lookup is a class table, <paramref name="outOfRange"/> where it has none.</summary>
    public uint GetClass(int glyph, uint outOfRange) => TryGetValue(glyph, out var value) ? value : outOfRange;

    private int ValueOffset(int glyph)
    {
        switch (_format)
        {
            case 0:
                return (uint)glyph < (uint)_numGlyphs ? _offset + 2 + (glyph * ValueSize) : -1;
            case 2:
                {
                    var unit = Search(glyph, segments: true);
                    return unit < 0 ? -1 : unit + 4;
                }
            case 4:
                {
                    var unit = Search(glyph, segments: true);
                    return unit < 0 ? -1 : _offset + _data.U16(unit + 4) + ((glyph - _data.U16(unit + 2)) * ValueSize);
                }
            case 6:
                {
                    var unit = Search(glyph, segments: false);
                    return unit < 0 ? -1 : unit + 2;
                }
            case 8:
                return glyph >= _first && glyph - _first < _count ? _offset + 6 + ((glyph - _first) * ValueSize) : -1;
            default:
                return -1;
        }
    }

    /// <summary>The unit covering <paramref name="glyph"/>, found by halving as HarfBuzz finds it; -1 when none does.</summary>
    private int Search(int glyph, bool segments)
    {
        int lo = 0, hi = _units - 1;
        while (lo <= hi)
        {
            var mid = (int)(((uint)lo + (uint)hi) / 2);
            var unit = _offset + 12 + (mid * _unitSize);
            int c;
            if (segments)
            {
                int last = _data.U16(unit), first = _data.U16(unit + 2);
                c = glyph < first ? -1 : glyph <= last ? 0 : 1;
            }
            else
            {
                int g = _data.U16(unit);
                c = glyph < g ? -1 : glyph == g ? 0 : 1;
            }
            if (c < 0) hi = mid - 1;
            else if (c > 0) lo = mid + 1;
            else return unit;
        }
        return -1;
    }

    /// <summary>Adds the glyphs the lookup has a value for.</summary>
    public void CollectGlyphs(GlyphSet glyphs)
    {
        switch (_format)
        {
            case 0:
                glyphs.AddRange(0, _numGlyphs - 1);
                break;
            case 2:
            case 4:
                for (var i = 0; i < _units; i++)
                {
                    var unit = _offset + 12 + (i * _unitSize);
                    var first = _data.U16(unit + 2);
                    if (first != DeletedGlyph) glyphs.AddRange(first, _data.U16(unit));
                }
                break;
            case 6:
                for (var i = 0; i < _units; i++)
                {
                    var glyph = _data.U16(_offset + 12 + (i * _unitSize));
                    if (glyph != DeletedGlyph) glyphs.Add(glyph);
                }
                break;
            case 8:
            case 10:
                if (_count != 0 && _first != DeletedGlyph) glyphs.AddRange(_first, _first + _count - 1);
                break;
        }
    }

    /// <summary>
    /// Adds the glyphs whose value <paramref name="filter"/> contains; false when checking them runs out of
    /// <paramref name="budget"/>, which each value checked costs (format 4's segments may all share one array of values
    /// for every glyph).
    /// </summary>
    public bool CollectGlyphs(GlyphSet glyphs, in ClassFilter filter, ref long budget)
    {
        switch (_format)
        {
            case 0:
                budget -= _numGlyphs;
                if (budget <= 0) return false;
                for (var i = 0; i < _numGlyphs; i++)
                {
                    if (filter.Contains(Value(_offset + 2 + (i * ValueSize)))) glyphs.Add(i);
                }
                break;
            case 2:
                for (var i = 0; i < _units; i++)
                {
                    var unit = _offset + 12 + (i * _unitSize);
                    var first = _data.U16(unit + 2);
                    if (first != DeletedGlyph && filter.Contains(Value(unit + 4))) glyphs.AddRange(first, _data.U16(unit));
                }
                break;
            case 4:
                for (var i = 0; i < _units; i++)
                {
                    var unit = _offset + 12 + (i * _unitSize);
                    int last = _data.U16(unit), first = _data.U16(unit + 2);
                    if (first == DeletedGlyph) continue;
                    budget -= last - first + 1;
                    if (budget <= 0) return false;
                    var values = _offset + _data.U16(unit + 4);
                    for (var g = first; g <= last; g++)
                    {
                        if (filter.Contains(Value(values + ((g - first) * ValueSize)))) glyphs.Add(g);
                    }
                }
                break;
            case 6:
                for (var i = 0; i < _units; i++)
                {
                    var unit = _offset + 12 + (i * _unitSize);
                    var glyph = _data.U16(unit);
                    if (glyph != DeletedGlyph && filter.Contains(Value(unit + 2))) glyphs.Add(glyph);
                }
                break;
            case 8:
                if (_count == 0 || _first == DeletedGlyph) break;
                budget -= _count;
                if (budget <= 0) return false;
                for (var i = 0; i < _count; i++)
                {
                    if (filter.Contains(Value(_offset + 6 + (i * ValueSize)))) glyphs.Add(_first + i);
                }
                break;
            case 10:
                if (_count == 0 || _first == DeletedGlyph) break;
                for (var i = 0; i < _count; i++)
                {
                    uint v = 0;
                    var p = _offset + 8 + (i * _unitSize);
                    for (var j = 0; j < _unitSize; j++) v = (v << 8) | _data.U8(p + j);
                    if (filter.Contains(v)) glyphs.Add(_first + i);
                }
                break;
        }
        return true;
    }

    private uint Value(int at) => ValueSize == 2 ? _data.U16(at) : _data.U32(at);
}

/// <summary>
/// The class table of the old (<c>kern</c> and <c>mort</c>) state tables and of <c>kern</c> format 2: a first glyph
/// and an array of 8- or 16-bit values for the glyphs from it. Ported from HarfBuzz's <c>AAT::ClassTable</c>.
/// </summary>
internal readonly struct AatClassTable
{
    private readonly FontBytes _data;
    private readonly int _array;
    private readonly int _first;
    private readonly int _count;
    private readonly bool _wide;

    private AatClassTable(FontBytes data, int array, int first, int count, bool wide)
    {
        _data = data;
        _array = array;
        _first = first;
        _count = count;
        _wide = wide;
    }

    public static bool TryRead(FontBytes data, int offset, bool wide, TableRange range, out AatClassTable table)
    {
        table = default;
        if (!range.Contains(offset, 4)) return false;
        var count = data.U16(offset + 2);
        if (!range.Contains(offset + 4, (long)count * (wide ? 2 : 1))) return false;
        table = new AatClassTable(data, offset + 4, data.U16(offset), count, wide);
        return true;
    }

    public uint GetClass(int glyph, uint outOfRange)
    {
        var i = (uint)(glyph - _first);
        if (i >= (uint)_count) return outOfRange;
        return _wide ? _data.U16(_array + (2 * (int)i)) : _data.U8(_array + (int)i);
    }

    /// <summary>Adds the glyphs whose class isn't <see cref="AatStateTable.ClassOutOfBounds"/>.</summary>
    public void CollectGlyphs(GlyphSet glyphs)
    {
        for (var i = 0; i < _count; i++)
        {
            if (GetClass(_first + i, AatStateTable.ClassOutOfBounds) != AatStateTable.ClassOutOfBounds) glyphs.Add(_first + i);
        }
    }

    public void CollectGlyphs(GlyphSet glyphs, in ClassFilter filter)
    {
        for (var i = 0; i < _count; i++)
        {
            if (filter.Contains(GetClass(_first + i, 0))) glyphs.Add(_first + i);
        }
    }
}

/// <summary>An entry of a state table: the state to go to, its flags, and up to two values a subtable gives it.</summary>
internal readonly record struct AatEntry(int NewState, int Flags, int Data0, int Data1);

/// <summary>What a subtable does on each transition of its state machine; implemented by structs for each subtable kind.</summary>
internal interface IAatMachineActions
{
    /// <summary>Whether the transition does something (HarfBuzz's <c>is_actionable</c>).</summary>
    bool IsActionable(in AatEntry entry);

    /// <summary>Whether the transition starts something a later one acts on (HarfBuzz's <c>is_action_initiable</c>).</summary>
    bool IsActionInitiable(in AatEntry entry);

    /// <summary>Whether the subtable changes the buffer as it goes rather than through an output buffer.</summary>
    bool InPlace { get; }

    void Transition(AatApplyContext context, in AatEntry entry);
}

/// <summary>
/// A finite state machine of an Apple table (<c>kern</c> format 1, <c>kerx</c>, <c>morx</c>): glyph classes, a state
/// array of entry indices per class, and entries. Ported from HarfBuzz's <c>AAT::StateTable</c> (the extended form
/// of <c>kerx</c> and <c>morx</c>, and the old one of <c>kern</c>) and <c>StateTableDriver</c>.
/// </summary>
/// <remarks>
/// The number of states and entries isn't stored: reading follows the entries from the start state, as HarfBuzz's
/// sanitizer does, and rejects the machine if a state or entry they reach lies outside the subtable. Old state
/// tables address states by byte offset; one that goes to a state before the state array (a negative state) is
/// rejected, as HarfBuzz's overflow check rejects it.
/// </remarks>
internal sealed class AatStateTable
{
    public const int StartOfText = 0;
    public const uint ClassEndOfText = 0, ClassOutOfBounds = 1, ClassDeletedGlyph = 2, ClassEndOfLine = 3;
    public const int DeletedGlyph = 0xFFFF;

    /// <summary>The flag that keeps the machine on the current glyph, the same bit in every kind of subtable.</summary>
    public const int DontAdvance = 0x4000;

    private readonly FontBytes _data;
    private readonly bool _extended;
    private readonly int _classCount;
    private readonly int _stateArrayOffset;
    private readonly int _states;
    private readonly int _entries;
    private readonly int _entrySize;
    private readonly int _entryDataCount;
    private readonly AatLookup _classLookup;
    private readonly AatClassTable _classTable;

    private AatStateTable(FontBytes data, bool extended, int classCount, int stateArrayOffset, int states, int entries, int entryDataCount,
        AatLookup classLookup, AatClassTable classTable)
    {
        _data = data;
        _extended = extended;
        _classCount = classCount;
        _stateArrayOffset = stateArrayOffset;
        _states = states;
        _entries = entries;
        _entryDataCount = entryDataCount;
        _entrySize = 4 + (2 * entryDataCount);
        _classLookup = classLookup;
        _classTable = classTable;
    }

    /// <summary>The size of the header: four 16-bit fields in the old form, four 32-bit ones in the extended.</summary>
    public static int HeaderSize(bool extended) => extended ? 16 : 8;

    /// <summary>
    /// Reads the state table at <paramref name="offset"/>, whose entries carry <paramref name="entryDataCount"/> 16-bit
    /// values; null where HarfBuzz's sanitizer rejects it. <paramref name="budget"/> bounds the work of following
    /// the states, as the sanitizer's operation count does.
    /// </summary>
    public static AatStateTable? Read(FontBytes data, int offset, bool extended, int entryDataCount, int numGlyphs, TableRange range, ref long budget)
    {
        if (!range.Contains(offset, HeaderSize(extended))) return null;
        int classCount, classOffset, stateArrayOffset, entryOffset;
        if (extended)
        {
            var n = data.U32(offset);
            uint c = data.U32(offset + 4), s = data.U32(offset + 8), e = data.U32(offset + 12);
            if (n > int.MaxValue || c > int.MaxValue || s > int.MaxValue || e > int.MaxValue) return null;
            (classCount, classOffset, stateArrayOffset, entryOffset) = ((int)n, (int)c, (int)s, (int)e);
        }
        else
        {
            (classCount, classOffset, stateArrayOffset, entryOffset) = (data.U16(offset), data.U16(offset + 2), data.U16(offset + 4), data.U16(offset + 6));
        }
        if (classCount < 4) return null;

        AatLookup classLookup = default;
        AatClassTable classTable = default;
        if (extended ? !AatLookup.TryRead(data, offset + classOffset, 2, numGlyphs, range, out classLookup)
                     : !AatClassTable.TryRead(data, offset + classOffset, wide: false, range, out classTable))
        {
            return null;
        }

        var table = new AatStateTable(data, extended, classCount, stateArrayOffset, offset + (long)stateArrayOffset > int.MaxValue ? -1 : offset + stateArrayOffset,
            offset + (long)entryOffset > int.MaxValue ? -1 : offset + entryOffset, entryDataCount, classLookup, classTable);
        if (table._states < 0 || table._entries < 0) return null;
        return table.CheckStates(range, ref budget) ? table : null;
    }

    /// <summary>
    /// Follows the states the entries reach from the start state, growing the range of states and entries until it
    /// covers every one reached; false when that range doesn't fit the subtable or runs out of budget.
    /// </summary>
    private bool CheckStates(TableRange range, ref long budget)
    {
        var stateSize = _extended ? 2 : 1;
        var rowStride = (long)_classCount * stateSize;
        int minState = 0, maxState = 0, statePosition = 0, entry = 0;
        long entryCount = 0;
        while (statePosition <= maxState)
        {
            if (!range.Contains(_states, (maxState + 1L) * rowStride)) return false;
            budget -= maxState - statePosition + 1;
            if (budget <= 0) return false;
            for (var p = statePosition * (long)_classCount; p < (maxState + 1L) * _classCount; p++)
            {
                entryCount = Math.Max(entryCount, StateAt(p) + 1L);
            }
            statePosition = maxState + 1;

            if (!range.Contains(_entries, entryCount * _entrySize)) return false;
            budget -= entryCount - entry;
            if (budget <= 0) return false;
            for (var e = entry; e < entryCount; e++)
            {
                var newState = NewState(_data.U16(_entries + (e * _entrySize)));
                minState = Math.Min(minState, newState);
                maxState = Math.Max(maxState, newState);
            }
            entry = (int)entryCount;
            // HarfBuzz checks negative states for overflow as unsigned numbers, which always overflows.
            if (minState < 0) return false;
        }
        return true;
    }

    private int StateAt(long index) => _extended ? _data.U16(_states + (2 * index)) : _data.U8(_states + index);

    public int ClassCount => _classCount;

    /// <summary>The state an entry's new-state field names: an index in the extended form, a byte offset in the old.</summary>
    public int NewState(int newState) => _extended ? newState : (newState - _stateArrayOffset) / _classCount;

    public uint GetClass(int glyph)
    {
        if (glyph == DeletedGlyph) return ClassDeletedGlyph;
        return _extended ? _classLookup.GetClass(glyph, ClassOutOfBounds) : _classTable.GetClass(glyph, ClassOutOfBounds);
    }

    public AatEntry GetEntry(int state, uint klass)
    {
        if (klass >= (uint)_classCount) klass = ClassOutOfBounds;
        var index = StateAt((state * (long)_classCount) + klass);
        var at = _entries + (index * _entrySize);
        return new AatEntry(NewState(_data.U16(at)), _data.U16(at + 2),
            _entryDataCount > 0 ? _data.U16(at + 4) : 0, _entryDataCount > 1 ? _data.U16(at + 6) : 0);
    }

    /// <summary>
    /// Adds the glyphs that can take the machine out of its start state or act there; false when checking a lookup's
    /// values for them runs out of <paramref name="budget"/>.
    /// </summary>
    public bool CollectInitialGlyphs<T>(GlyphSet glyphs, in T actions, ref long budget) where T : struct, IAatMachineActions
    {
        if (_classCount > ClassFilter.Size)
        {
            if (_extended) _classLookup.CollectGlyphs(glyphs);
            else _classTable.CollectGlyphs(glyphs);
            return true;
        }
        var filter = default(ClassFilter);
        for (var i = 0; i < _classCount; i++)
        {
            var entry = GetEntry(StartOfText, (uint)i);
            if (entry.NewState == StartOfText && !actions.IsActionInitiable(entry) && !actions.IsActionable(entry)) continue;
            filter.Add(i);
        }
        if (filter.Contains(ClassDeletedGlyph)) glyphs.Add(DeletedGlyph);
        if (_extended) return _classLookup.CollectGlyphs(glyphs, filter, ref budget);
        _classTable.CollectGlyphs(glyphs, filter);
        return true;
    }

    /// <summary>
    /// Runs the machine over the buffer, calling <paramref name="actions"/> on each transition, and marks where breaking
    /// the text would change what the machine does as unsafe to break.
    /// </summary>
    /// <remarks>
    /// A run of glyphs of one class that keeps the machine in its start state without acting is passed over as
    /// HarfBuzz passes over it, and so is how that ends: when the run reaches the end of the text, the transition for
    /// the end of the text isn't taken. (Nothing that transition could do is an action, but it may set a mark.)
    /// </remarks>
    public void Drive<T>(AatApplyContext context, ref T actions) where T : struct, IAatMachineActions
    {
        var buffer = context.Buffer;
        if (!actions.InPlace) buffer.ClearOutput();
        var state = StartOfText;
        var startSafeToBreakAtEnd = !actions.IsActionable(GetEntry(StartOfText, ClassEndOfText));
        buffer.Index = 0;
        while (buffer.Successful)
        {
            var klass = ClassAt(buffer);
        Resume:
            var entry = GetEntry(state, klass);
            var nextState = entry.NewState;
            var advances = (entry.Flags & DontAdvance) == 0;

            if (state == StartOfText && nextState == StartOfText && startSafeToBreakAtEnd && advances && !actions.IsActionable(entry))
            {
                // Going from the start state back to it without acting: carry on while the class stays the same.
                var runClass = klass;
                do
                {
                    actions.Transition(context, entry);
                    if (buffer.Index == buffer.Length || !buffer.Successful) break;
                    buffer.NextGlyph();
                    klass = ClassAt(buffer);
                }
                while (klass == runClass);
                if (buffer.Index == buffer.Length || !buffer.Successful) break;
                goto Resume;
            }

            // It's safe to break before the current glyph when this transition does nothing and starting over here
            // would end up the same (HarfBuzz's conditions 1 to 3).
            var safeToBreak = !actions.IsActionable(entry)
                && (state == StartOfText
                    || (!advances && nextState == StartOfText)
                    || StartsTheSame(actions, klass, nextState, entry.Flags))
                && (state == StartOfText ? startSafeToBreakAtEnd : !actions.IsActionable(GetEntry(state, ClassEndOfText)));
            if (!safeToBreak && buffer.BacktrackLength > 0 && buffer.Index < buffer.Length)
                buffer.UnsafeToBreakFromOutBuffer(buffer.BacktrackLength - 1, buffer.Index + 1);

            actions.Transition(context, entry);
            state = nextState;
            if (buffer.Index == buffer.Length) break;
            if (advances || buffer.MaxOperations-- <= 0) buffer.NextGlyph();
        }
        if (!actions.InPlace) buffer.Sync();
    }

    private uint ClassAt(GlyphBuffer buffer) => buffer.Index < buffer.Length ? GetClass(buffer.Current.Codepoint) : ClassEndOfText;

    /// <summary>Whether the start state, seeing a glyph of <paramref name="klass"/>, would do nothing and go where this transition goes.</summary>
    private bool StartsTheSame<T>(in T actions, uint klass, int nextState, int flags) where T : struct, IAatMachineActions
    {
        var wouldBe = GetEntry(StartOfText, klass);
        return !actions.IsActionable(wouldBe) && nextState == wouldBe.NewState && (flags & DontAdvance) == (wouldBe.Flags & DontAdvance);
    }
}

/// <summary>
/// The state of applying an Apple table (<c>kern</c>, <c>kerx</c>, <c>morx</c>) to a buffer: HarfBuzz's
/// <c>hb_aat_apply_context_t</c>. One per shaper, reused from run to run.
/// </summary>
internal sealed class AatApplyContext
{
    public GlyphBuffer Buffer { get; private set; } = null!;

    public ShapePlan Plan { get; private set; } = null!;

    public Typeface Typeface { get; private set; } = null!;

    /// <summary>A lookup context, for skipping glyphs as GPOS does when kerning pairs.</summary>
    public ApplyContext Layout { get; private set; } = null!;

    /// <summary>Whether the buffer is in the opposite of its direction's order, for a subtable that runs backward.</summary>
    public bool BufferIsReversed { get; private set; }

    /// <summary>The part of the table the current subtable may read.</summary>
    public TableRange Range;

    /// <summary>The glyphs the current subtable can kern first and second in a pair.</summary>
    public GlyphSet? FirstSet, SecondSet;

    /// <summary>The face's anchor points (<c>ankr</c>), for <c>kerx</c> attachments.</summary>
    public AnchorTable? Anchors { get; private set; }

    public void Start(ShapePlan plan, Typeface typeface, GlyphBuffer buffer, ApplyContext layout)
    {
        Plan = plan;
        Typeface = typeface;
        Buffer = buffer;
        Layout = layout;
        BufferIsReversed = false;
        Range = default;
        FirstSet = SecondSet = null;
        Anchors = plan.Layout.Anchors;
    }

    public void ReverseBuffer()
    {
        Buffer.Reverse();
        BufferIsReversed = !BufferIsReversed;
    }

    /// <summary>Whether any glyph of the buffer is in <paramref name="glyphs"/>.</summary>
    public bool BufferIntersects(GlyphSet glyphs)
    {
        var info = Buffer.Info;
        for (var i = 0; i < Buffer.Length; i++)
        {
            if (glyphs.Contains(info[i].Codepoint)) return true;
        }
        return false;
    }
}
