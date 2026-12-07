namespace Cis.Text;

/// <summary>
/// A <c>kern</c> table, in its OpenType form (version 0) or Apple's (version 1.0), with subtables of formats 0
/// (pairs), 1 (a state machine), 2 (a class array) and 3 (an index array); or a <c>kerx</c> table, Apple's extended
/// form, with formats 0, 1, 2, 4 (attachment by anchor points) and 6 (an array indexed by lookups). Ported from
/// HarfBuzz's <c>OT::kern</c>, <c>AAT::kerx</c> and <c>AAT::KerxTable</c>.
/// </summary>
/// <remarks>
/// <para>
/// The table is checked as HarfBuzz's sanitizer checks it when the face is first shaped: a table with any subtable
/// that doesn't fit is treated as absent. Each subtable's length is trusted except the last one's, which may run on
/// to the end of the table (OpenType's 16-bit lengths can't hold a large one). Reading is bounded: following state
/// machines, checking the lookup values of the glyphs that start them, each subtable, and the memory of the glyph sets
/// collected for it count against a budget of eight times the table's size (at least 16384), and a table that runs
/// out of it is rejected. (HarfBuzz checks those lookup values without a bound.)
/// </para>
/// <para>
/// Only horizontal subtables apply, since text is laid out horizontally only. Variation subtables apply in
/// <c>kerx</c> only (with the first value of each tuple: the default instance's). HarfBuzz's legacy <c>kern</c> of
/// font functions (fallback kerning) does nothing with its own OpenType font functions, so it isn't ported.
/// </para>
/// </remarks>
internal sealed class KerningTable
{
    private const int OpenTypeHeaderSize = 6, AppleHeaderSize = 8, ExtendedHeaderSize = 12;

    /// <summary>What a subtable's own objects cost the reading budget, in 8-byte words of memory.</summary>
    private const int SubtableCost = 32;

    private readonly KerningSubtable[] _subtables;
    private readonly bool _extended;

    private KerningTable(KerningSubtable[] subtables, bool extended)
    {
        _subtables = subtables;
        _extended = extended;
        foreach (var subtable in subtables)
        {
            HasStateMachine |= subtable.Format == 1;
            HasCrossStream |= subtable.CrossStream;
        }
    }

    /// <summary>Whether a subtable is a state machine (format 1), which keeps marks from being zeroed.</summary>
    public bool HasStateMachine { get; }

    /// <summary>Whether a subtable moves glyphs across the line, which keeps marks from moving back over their bases.</summary>
    public bool HasCrossStream { get; }

    /// <summary>
    /// Reads a <c>kern</c> table; null when the face has none, it is empty (HarfBuzz's <c>has_data</c> is false), or a
    /// subtable is malformed. A table of an unknown version has data but no subtables, as in HarfBuzz.
    /// </summary>
    public static KerningTable? Read(FontBytes data, int numGlyphs)
    {
        if (data.Length < 4) return null;
        var budget = Math.Max(16384L, data.Length * 8L);
        switch (data.U16(0))
        {
            case 0:
                if (data.U16(2) == 0) return null;
                return ReadSubtables(data, 4, data.U16(2), Form.OpenType, numGlyphs, ref budget, out _);
            case 1:
                if (data.Length < 8) return null;
                return ReadSubtables(data, 8, data.U32(4), Form.Apple, numGlyphs, ref budget, out _);
            default:
                return data.U32(0) != 0 ? new KerningTable([], extended: false) : null;
        }
    }

    /// <summary>
    /// Reads a <c>kerx</c> table; null when the face has none, its version is before 2, or it is malformed. A table
    /// without subtables still counts: it keeps GPOS from kerning, as in HarfBuzz.
    /// </summary>
    public static KerningTable? ReadExtended(FontBytes data, int numGlyphs)
    {
        if (data.Length < 8) return null;
        var version = data.U16(0);
        if (version < 2) return null;
        var budget = Math.Max(16384L, data.Length * 8L);
        var count = data.U32(4);
        var table = ReadSubtables(data, 8, count, Form.Extended, numGlyphs, ref budget, out var end);
        if (table is null || version < 3) return table;

        // Version 3 adds, after the subtables, an offset per subtable to a bitfield of the glyphs it covers. Nothing
        // uses them, but the offsets must be there, and each must point at a whole bitfield; SFNS has 0xFFFFFFFF.
        var whole = new TableRange(0, data.Length);
        if (!whole.Contains(end, 4L * count)) return null;
        var bytes = (numGlyphs + 7) / 8;
        for (var i = 0L; i < count; i++)
        {
            var offset = data.U32((int)(end + (4 * i)));
            if (offset != 0 && offset != uint.MaxValue && !whole.Contains(end + offset, bytes)) return null;
        }
        return table;
    }

    private enum Form
    {
        OpenType,
        Apple,
        Extended,
    }

    private static KerningTable? ReadSubtables(FontBytes data, int first, long count, Form form, int numGlyphs, ref long budget, out long end)
    {
        end = 0;
        var extended = form == Form.Extended;
        var headerSize = form switch
        {
            Form.OpenType => OpenTypeHeaderSize,
            Form.Apple => AppleHeaderSize,
            _ => ExtendedHeaderSize,
        };
        var whole = new TableRange(0, data.Length);
        var subtables = new List<KerningSubtable>();
        long at = first;
        for (long i = 0; i < count; i++)
        {
            if (!whole.Contains(at, headerSize)) return null;
            var start = (int)at;
            long length = form == Form.OpenType ? data.U16(start + 2) : data.U32(start);
            // A subtable reads within itself, but the last one within the whole table.
            var range = i < count - 1 ? new TableRange(start, (int)Math.Min(data.Length, at + length)) : whole;
            if (length < headerSize || !range.Contains(start, length)) return null;

            int format, coverage;
            var header = new KerningHeader();
            if (extended)
            {
                var bits = data.U32(start + 4);
                format = (int)(bits & 0xFF);
                header.Horizontal = (bits & 0x80000000) == 0;
                header.CrossStream = (bits & 0x40000000) != 0;
                header.Variation = (bits & 0x20000000) != 0;
                header.Backwards = (bits & 0x10000000) != 0;
                header.TupleCount = data.U32(start + 8);
            }
            else if (form == Form.Apple)
            {
                coverage = data.U8(start + 4);
                format = data.U8(start + 5);
                header.Horizontal = (coverage & 0x80) == 0;
                header.CrossStream = (coverage & 0x40) != 0;
                header.Variation = (coverage & 0x20) != 0;
            }
            else
            {
                format = data.U8(start + 4);
                coverage = data.U8(start + 5);
                header.Horizontal = (coverage & 0x01) != 0;
                header.CrossStream = (coverage & 0x04) != 0;
            }
            header.Format = format;
            header.Start = start;
            header.HeaderSize = headerSize;
            header.Range = range;

            KerningSubtable? subtable = (format, extended) switch
            {
                (0, _) => KerningPairs.Read(data, header, extended),
                (1, _) => KerningStateMachine.Read(data, header, extended, numGlyphs, ref budget),
                (2, _) => KerningClasses.Read(data, header, extended, numGlyphs),
                (3, false) => KerningIndices.Read(data, header, numGlyphs),
                (4, true) => KerningAnchors.Read(data, header, numGlyphs, ref budget),
                (6, true) => KerningArray.Read(data, header, numGlyphs),
                _ => new UnknownKerning(header),
            };
            if (subtable is null) return null;
            // What reading the subtable allocated counts against the budget too, so a table of many small subtables
            // can't make the reader allocate far more than the table's own size.
            budget -= SubtableCost + subtable.FirstSet.Cost + subtable.SecondSet.Cost;
            if (budget <= 0) return null;
            subtables.Add(subtable);
            at += length;
        }
        end = at;
        return new KerningTable([.. subtables], extended);
    }

    /// <summary>
    /// Applies the subtables to the buffer's glyphs, in visual order (HarfBuzz's <c>KerxTable::apply</c>); a
    /// <c>kerx</c> table attaches glyphs by the anchor points of <see cref="AatApplyContext.Anchors"/>.
    /// </summary>
    public void Apply(AatApplyContext c)
    {
        var buffer = c.Buffer;
        var backward = buffer.Direction == TextDirection.RightToLeft;
        var seenCrossStream = false;
        c.SetupBufferGlyphSet(available: _extended);
        foreach (var subtable in _subtables)
        {
            if ((!_extended && subtable.Variation) || !subtable.Horizontal) continue;
            c.FirstSet = subtable.FirstSet;
            c.SecondSet = subtable.SecondSet;
            if (!c.BufferIntersectsMachine()) continue;
            var reverse = subtable.Backwards != backward;
            if (!seenCrossStream && subtable.CrossStream)
            {
                // Chain all glyphs together, so moving one across the line moves those after it.
                seenCrossStream = true;
                var positions = buffer.Positions;
                for (var i = 0; i < buffer.Length; i++)
                {
                    positions[i].AttachType = CursivePositioning.AttachCursive;
                    positions[i].AttachChain = (short)(backward ? 1 : -1);
                }
            }
            if (reverse != c.BufferIsReversed) c.ReverseBuffer();
            c.Range = subtable.Range;
            subtable.Apply(c);
        }
        if (c.BufferIsReversed) c.ReverseBuffer();
    }
}

/// <summary>What a kerning subtable's header says, normalized across the <c>kern</c> and <c>kerx</c> forms.</summary>
internal struct KerningHeader
{
    public int Format;
    public bool Horizontal;
    public bool CrossStream;
    public bool Variation;

    /// <summary>The glyphs are processed from last to first (<c>kerx</c> state machines only).</summary>
    public bool Backwards;

    /// <summary>The number of variation tuples of each value (<c>kerx</c> only); values are offsets to them when nonzero.</summary>
    public long TupleCount;

    /// <summary>The subtable's offset in the table.</summary>
    public int Start;

    public int HeaderSize;
    public TableRange Range;
}

/// <summary>A subtable of a <c>kern</c> or <c>kerx</c> table.</summary>
internal abstract class KerningSubtable(KerningHeader header)
{
    protected readonly KerningHeader Header = header;

    public int Format => Header.Format;

    public bool Horizontal => Header.Horizontal;

    public bool CrossStream => Header.CrossStream;

    public bool Variation => Header.Variation;

    public bool Backwards => Header.Backwards;

    public TableRange Range => Header.Range;

    /// <summary>The glyphs that can start a pair or move the state machine out of its start state.</summary>
    public GlyphSet FirstSet { get; } = new();

    /// <summary>The glyphs that can end a pair.</summary>
    public GlyphSet SecondSet { get; } = new();

    public abstract void Apply(AatApplyContext c);
}

/// <summary>A subtable of a format HarfBuzz doesn't apply; it passes the checks and does nothing.</summary>
internal sealed class UnknownKerning(KerningHeader header) : KerningSubtable(header)
{
    public override void Apply(AatApplyContext c)
    {
    }
}

/// <summary>
/// A subtable that kerns pairs of glyphs, skipping marks as GPOS would: HarfBuzz's <c>hb_kern_machine_t</c>. The
/// value is split between the pair's advances, or, across the line, moves the second glyph.
/// </summary>
internal abstract class PairKerningSubtable(KerningHeader header) : KerningSubtable(header)
{
    /// <summary>The kerning between two glyphs, in font units.</summary>
    protected abstract int GetKerning(AatApplyContext c, int left, int right);

    public override void Apply(AatApplyContext c)
    {
        if (!c.Plan.RequestedKerning || Backwards) return;
        var buffer = c.Buffer;
        var kernMask = c.Plan.KernMask;
        var layout = c.Layout;
        layout.Start(buffer, null, isPositioning: true, c.Plan.Layout.Definitions, null);
        layout.SetLookupMask(kernMask);
        layout.SetLookupProps(LookupFlags.IgnoreMarks);
        var iterator = layout.InputIterator;
        var info = buffer.Info;
        var positions = buffer.Positions;
        var count = buffer.Length;
        for (var index = 0; index < count;)
        {
            if ((info[index].Mask & kernMask) == 0)
            {
                index++;
                continue;
            }
            iterator.ResetFast(index);
            if (!iterator.Next(out var unsafeTo))
            {
                index = unsafeTo;
                continue;
            }
            int i = index, j = iterator.Index;
            var kern = GetKerning(c, info[i].Codepoint, info[j].Codepoint);
            if (kern != 0)
            {
                if (CrossStream)
                {
                    positions[j].YOffset = kern;
                    buffer.Scratch |= ScratchFlags.HasGposAttachment;
                }
                else
                {
                    var first = kern >> 1;
                    var second = kern - first;
                    positions[i].XAdvance = Saturating.Add(positions[i].XAdvance, first);
                    positions[j].XAdvance = Saturating.Add(positions[j].XAdvance, second);
                    positions[j].XOffset = Saturating.Add(positions[j].XOffset, second);
                }
                buffer.UnsafeToBreak(i, j + 1);
            }
            index = iterator.Index;
        }
    }

    /// <summary>
    /// A value of a subtable with variation tuples is an offset (from <paramref name="tupleBase"/>) to the first
    /// tuple's value; 0 when that lies outside the subtable. Without tuples it is the value.
    /// </summary>
    protected static int TupleKerning(AatApplyContext c, FontBytes data, int value, long tupleCount, long tupleBase)
    {
        if (tupleCount == 0) return value;
        var at = tupleBase + (uint)value;
        return c.Range.Contains(at, 2L * tupleCount) ? data.I16(at) : 0;
    }
}

/// <summary>Format 0: a sorted list of glyph pairs and their kerning.</summary>
internal sealed class KerningPairs : PairKerningSubtable
{
    private readonly FontBytes _data;
    private readonly int _pairs;
    private readonly int _count;

    private KerningPairs(KerningHeader header, FontBytes data, int pairs, int count) : base(header)
    {
        _data = data;
        _pairs = pairs;
        _count = count;
        for (var i = 0; i < count; i++)
        {
            FirstSet.Add(data.U16(pairs + (6 * i)));
            SecondSet.Add(data.U16(pairs + (6 * i) + 2));
        }
    }

    public static KerningPairs? Read(FontBytes data, KerningHeader header, bool extended)
    {
        var at = header.Start + header.HeaderSize;
        var searchHeader = extended ? 16 : 8;
        if (!header.Range.Contains(at, searchHeader)) return null;
        long count = extended ? data.U32(at) : data.U16(at);
        if (!header.Range.Contains(at + searchHeader, count * 6)) return null;
        return new KerningPairs(header, data, at + searchHeader, (int)count);
    }

    protected override int GetKerning(AatApplyContext c, int left, int right)
    {
        if (!FirstSet.Contains(left) || !SecondSet.Contains(right)) return 0;
        int lo = 0, hi = _count - 1;
        while (lo <= hi)
        {
            var mid = (int)(((uint)lo + (uint)hi) / 2);
            var pair = _pairs + (6 * mid);
            int l = _data.U16(pair), r = _data.U16(pair + 2);
            var cmp = left != l ? left.CompareTo(l) : right.CompareTo(r);
            if (cmp < 0) hi = mid - 1;
            else if (cmp > 0) lo = mid + 1;
            else return TupleKerning(c, _data, _data.I16(pair + 4), Header.TupleCount, Header.Start);
        }
        return 0;
    }
}

/// <summary>
/// Format 2: a two-dimensional array of kerning values, indexed by the sum of the left glyph's class (a row's offset)
/// and the right glyph's (a column's).
/// </summary>
internal sealed class KerningClasses : PairKerningSubtable
{
    private readonly FontBytes _data;
    private readonly bool _extended;
    private readonly AatClassTable _left, _right;
    private readonly AatLookup _leftLookup, _rightLookup;
    private readonly int _arrayOffset;

    private KerningClasses(KerningHeader header, FontBytes data, bool extended, AatClassTable left, AatClassTable right, AatLookup leftLookup,
        AatLookup rightLookup, int arrayOffset) : base(header)
    {
        _data = data;
        _extended = extended;
        _left = left;
        _right = right;
        _leftLookup = leftLookup;
        _rightLookup = rightLookup;
        _arrayOffset = arrayOffset;
        if (extended)
        {
            leftLookup.CollectGlyphs(FirstSet);
            rightLookup.CollectGlyphs(SecondSet);
        }
        else
        {
            left.CollectGlyphs(FirstSet);
            right.CollectGlyphs(SecondSet);
        }
    }

    public static KerningClasses? Read(FontBytes data, KerningHeader header, bool extended, int numGlyphs)
    {
        var start = header.Start;
        var at = start + header.HeaderSize;
        var field = extended ? 4 : 2;
        if (!header.Range.Contains(start, header.HeaderSize + (4 * field))) return null;
        long Field(int i) => extended ? data.U32(at + (4 * i)) : data.U16(at + (2 * i));
        long leftOffset = Field(1), rightOffset = Field(2), arrayOffset = Field(3);
        if (start + leftOffset > int.MaxValue || start + rightOffset > int.MaxValue || !header.Range.Contains(start, arrayOffset)) return null;
        AatClassTable left = default, right = default;
        AatLookup leftLookup = default, rightLookup = default;
        if (extended)
        {
            if (!AatLookup.TryRead(data, (int)(start + leftOffset), 2, numGlyphs, header.Range, out leftLookup)) return null;
            if (!AatLookup.TryRead(data, (int)(start + rightOffset), 2, numGlyphs, header.Range, out rightLookup)) return null;
        }
        else
        {
            if (!AatClassTable.TryRead(data, (int)(start + leftOffset), wide: true, header.Range, out left)) return null;
            if (!AatClassTable.TryRead(data, (int)(start + rightOffset), wide: true, header.Range, out right)) return null;
        }
        return new KerningClasses(header, data, extended, left, right, leftLookup, rightLookup, (int)arrayOffset);
    }

    protected override int GetKerning(AatApplyContext c, int left, int right)
    {
        if (!FirstSet.Contains(left) || !SecondSet.Contains(right)) return 0;
        long at;
        if (_extended)
        {
            // The classes sum to an index in the array.
            var index = _leftLookup.GetClass(left, 0) + _rightLookup.GetClass(right, 0);
            at = Header.Start + _arrayOffset + (2L * index);
        }
        else
        {
            // The classes sum to an offset from the subtable; one before the array is out of range.
            var offset = _left.GetClass(left, 0) + _right.GetClass(right, 0);
            if (offset < _arrayOffset) return 0;
            at = Header.Start + _arrayOffset + (2L * ((offset - _arrayOffset) / 2));
        }
        if (!c.Range.Contains(at, 2)) return 0;
        return TupleKerning(c, _data, _data.I16(at), Header.TupleCount, Header.Start);
    }
}

/// <summary>
/// Format 3 (<c>kern</c> only): 8-bit classes for every glyph and an array of indices into a short list of kerning
/// values.
/// </summary>
internal sealed class KerningIndices : PairKerningSubtable
{
    private readonly FontBytes _data;
    private readonly int _glyphCount, _valueCount, _leftClassCount, _rightClassCount;
    private readonly int _values, _leftClasses, _rightClasses, _indices;

    private KerningIndices(KerningHeader header, FontBytes data, int numGlyphs) : base(header)
    {
        _data = data;
        var at = header.Start + header.HeaderSize;
        _glyphCount = data.U16(at);
        _valueCount = data.U8(at + 2);
        _leftClassCount = data.U8(at + 3);
        _rightClassCount = data.U8(at + 4);
        _values = at + 6;
        _leftClasses = _values + (2 * _valueCount);
        _rightClasses = _leftClasses + _glyphCount;
        _indices = _rightClasses + _glyphCount;
        if (_glyphCount != 0)
        {
            FirstSet.AddRange(0, numGlyphs - 1);
            SecondSet.AddRange(0, numGlyphs - 1);
        }
    }

    public static KerningIndices? Read(FontBytes data, KerningHeader header, int numGlyphs)
    {
        var at = header.Start + header.HeaderSize;
        if (!header.Range.Contains(at, 6)) return null;
        var size = (2L * data.U8(at + 2)) + (2L * data.U16(at)) + (data.U8(at + 3) * data.U8(at + 4));
        if (!header.Range.Contains(at + 6, size)) return null;
        return new KerningIndices(header, data, numGlyphs);
    }

    protected override int GetKerning(AatApplyContext c, int left, int right)
    {
        // A glyph past the class arrays is in class 0, and a value past the list is 0, as HarfBuzz's arrays read.
        var leftClass = (uint)left < (uint)_glyphCount ? _data.U8(_leftClasses + left) : 0;
        var rightClass = (uint)right < (uint)_glyphCount ? _data.U8(_rightClasses + right) : 0;
        if (leftClass >= _leftClassCount || rightClass >= _rightClassCount) return 0;
        var index = _data.U8(_indices + (leftClass * _rightClassCount) + rightClass);
        return index < _valueCount ? _data.I16(_values + (2 * index)) : 0;
    }
}

/// <summary>
/// Format 1: a state machine that pushes glyphs on a stack of up to eight and, on its actions, pops them and kerns
/// each by the next value of a list (whose last value is odd). Across the line it moves glyphs already chained to
/// the ones before them; -32768 there detaches a glyph.
/// </summary>
internal sealed class KerningStateMachine : KerningSubtable
{
    private const int Push = 0x8000;
    private const int Reset = 0x2000;
    private const int OffsetMask = 0x3FFF;

    private KerningStateMachine(KerningHeader header, FontBytes data, bool extended, AatStateTable machine, int machineStart, long actions) : base(header)
    {
        Data = data;
        Extended = extended;
        Machine = machine;
        MachineStart = machineStart;
        ActionList = actions;
    }

    public FontBytes Data { get; }

    public bool Extended { get; }

    public AatStateTable Machine { get; }

    /// <summary>The offset of the state table, from which action offsets count.</summary>
    public int MachineStart { get; }

    /// <summary>The offset of the list of kerning values.</summary>
    public long ActionList { get; }

    public static KerningStateMachine? Read(FontBytes data, KerningHeader header, bool extended, int numGlyphs, ref long budget)
    {
        var machineStart = header.Start + header.HeaderSize;
        var stateHeader = AatStateTable.HeaderSize(extended);
        if (!header.Range.Contains(header.Start, header.HeaderSize + stateHeader + (extended ? 4 : 2))) return null;
        long actions = extended ? data.U32(machineStart + stateHeader) : data.U16(machineStart + stateHeader);
        var machine = AatStateTable.Read(data, machineStart, extended, extended ? 1 : 0, numGlyphs, header.Range, ref budget);
        if (machine is null) return null;
        var subtable = new KerningStateMachine(header, data, extended, machine, machineStart, machineStart + actions);
        return machine.CollectInitialGlyphs(subtable.FirstSet, new MachineActions(subtable), ref budget) ? subtable : null;
    }

    public override void Apply(AatApplyContext c)
    {
        if (!c.Plan.RequestedKerning && !CrossStream) return;
        var actions = new MachineActions(this);
        Machine.Drive(c, ref actions);
    }

    private struct MachineActions(KerningStateMachine table) : IAatMachineActions
    {
        private Stack _stack;
        private int _depth;

        public readonly bool InPlace => true;

        public readonly bool IsActionInitiable(in AatEntry entry) => (entry.Flags & Push) != 0;

        public readonly bool IsActionable(in AatEntry entry) => table.Extended ? entry.Data0 != 0xFFFF : (entry.Flags & OffsetMask) != 0;

        public void Transition(AatApplyContext context, in AatEntry entry)
        {
            var buffer = context.Buffer;
            if (table.Extended && (entry.Flags & Reset) != 0) _depth = 0;
            if ((entry.Flags & Push) != 0)
            {
                if (_depth < Stack.Size) _stack[_depth++] = buffer.Index;
                else _depth = 0;
            }
            if (!IsActionable(entry) || _depth == 0) return;

            var tupleCount = Math.Max(1, table.Header.TupleCount);
            long at;
            if (table.Extended)
            {
                at = table.ActionList + (2L * (entry.Data0 / 2));
            }
            else
            {
                // The action is a byte offset from the state table; one before the list is out of range.
                var offset = entry.Flags & OffsetMask;
                var listOffset = table.ActionList - table.MachineStart;
                at = offset < listOffset ? long.MaxValue / 4 : table.ActionList + (2L * ((offset - listOffset) / 2));
            }
            if (!context.Range.Contains(at, 2L * _depth * tupleCount))
            {
                _depth = 0;
                return;
            }

            var kernMask = context.Plan.KernMask;
            var info = buffer.Info;
            var positions = buffer.Positions;
            var last = false;
            while (!last && _depth > 0)
            {
                var index = _stack[--_depth];
                int v = table.Data.I16(at);
                at += 2L * tupleCount;
                if (index >= buffer.Length) continue;
                last = (v & 1) != 0;
                v &= ~1;
                ref var position = ref positions[index];
                if (table.CrossStream)
                {
                    if (v == -0x8000)
                    {
                        position.AttachType = 0;
                        position.AttachChain = 0;
                        position.YOffset = 0;
                    }
                    else if (position.AttachType != 0)
                    {
                        position.YOffset = Saturating.Add(position.YOffset, v);
                        buffer.Scratch |= ScratchFlags.HasGposAttachment;
                    }
                }
                else if ((info[index].Mask & kernMask) != 0)
                {
                    position.XAdvance = Saturating.Add(position.XAdvance, v);
                    position.XOffset = Saturating.Add(position.XOffset, v);
                }
            }
        }

        [System.Runtime.CompilerServices.InlineArray(Size)]
        private struct Stack
        {
            public const int Size = 8;
            private int _element;
        }
    }
}

/// <summary>
/// Format 4 (<c>kerx</c> only): a state machine that attaches glyphs to the last marked one, by anchor points of the
/// <c>ankr</c> table (action type 1) or by coordinates in the subtable (type 2). Type 0 attaches by outline points,
/// which HarfBuzz's own font functions don't provide, so it does nothing, as there.
/// </summary>
internal sealed class KerningAnchors : KerningSubtable
{
    private const int Mark = 0x8000;
    private const int NoAction = 0xFFFF;

    private KerningAnchors(KerningHeader header, FontBytes data, AatStateTable machine, int actionType, long actions) : base(header)
    {
        Data = data;
        Machine = machine;
        ActionType = actionType;
        Actions = actions;
    }

    public FontBytes Data { get; }

    public AatStateTable Machine { get; }

    /// <summary>0 for outline points, 1 for anchor points, 2 for coordinates (3 does nothing but attach).</summary>
    public int ActionType { get; }

    /// <summary>The offset of the actions: pairs of point indices, or four coordinates.</summary>
    public long Actions { get; }

    public static KerningAnchors? Read(FontBytes data, KerningHeader header, int numGlyphs, ref long budget)
    {
        var machineStart = header.Start + header.HeaderSize;
        var stateHeader = AatStateTable.HeaderSize(extended: true);
        if (!header.Range.Contains(header.Start, header.HeaderSize + stateHeader + 4)) return null;
        var flags = data.U32(machineStart + stateHeader);
        var machine = AatStateTable.Read(data, machineStart, extended: true, entryDataCount: 1, numGlyphs, header.Range, ref budget);
        if (machine is null) return null;
        var subtable = new KerningAnchors(header, data, machine, (int)(flags >> 30), machineStart + (flags & 0xFFFFFF));
        return machine.CollectInitialGlyphs(subtable.FirstSet, new MachineActions(subtable), ref budget) ? subtable : null;
    }

    public override void Apply(AatApplyContext c)
    {
        var actions = new MachineActions(this);
        Machine.Drive(c, ref actions);
    }

    private struct MachineActions(KerningAnchors table) : IAatMachineActions
    {
        private bool _markSet;
        private int _mark;

        public readonly bool InPlace => true;

        public readonly bool IsActionInitiable(in AatEntry entry) => (entry.Flags & Mark) != 0;

        public readonly bool IsActionable(in AatEntry entry) => entry.Data0 != NoAction;

        public void Transition(AatApplyContext context, in AatEntry entry)
        {
            var buffer = context.Buffer;
            if (_markSet && entry.Data0 != NoAction && buffer.Index < buffer.Length)
            {
                ref var position = ref buffer.Positions[buffer.Index];
                var data = table.Data;
                switch (table.ActionType)
                {
                    case 0:
                        // Outline points: there are none to be had, so neither this glyph nor the mark changes.
                        return;
                    case 1:
                        {
                            var at = table.Actions + (4L * entry.Data0);
                            if (!context.Range.Contains(at, 4)) return;
                            var anchors = context.Anchors;
                            var (markX, markY) = anchors?.GetAnchor(buffer.Info[_mark].Codepoint, data.U16(at)) ?? default;
                            var (currentX, currentY) = anchors?.GetAnchor(buffer.Info[buffer.Index].Codepoint, data.U16(at + 2)) ?? default;
                            position.XOffset = Saturating.Subtract(markX, currentX);
                            position.YOffset = Saturating.Subtract(markY, currentY);
                            break;
                        }
                    case 2:
                        {
                            var at = table.Actions + (8L * entry.Data0);
                            if (!context.Range.Contains(at, 8)) return;
                            position.XOffset = Saturating.Subtract(data.I16(at), data.I16(at + 4));
                            position.YOffset = Saturating.Subtract(data.I16(at + 2), data.I16(at + 6));
                            break;
                        }
                }
                position.AttachType = CursivePositioning.AttachMark;
                var chain = (short)(_mark - buffer.Index);
                position.AttachChain = context.BufferIsReversed ? (short)-chain : chain;
                buffer.Scratch |= ScratchFlags.HasGposAttachment;
            }
            if ((entry.Flags & Mark) != 0)
            {
                _markSet = true;
                _mark = buffer.Index;
            }
        }
    }
}

/// <summary>
/// Format 6 (<c>kerx</c> only): a two-dimensional array of kerning values, indexed by the sum of the values two
/// lookups give the left glyph (a row) and the right one (a column); the values are 16 or 32 bits.
/// </summary>
internal sealed class KerningArray : PairKerningSubtable
{
    private const int Size = 36;
    private const uint ValuesAreLong = 1;

    private readonly FontBytes _data;
    private readonly bool _long;
    private readonly AatLookup _rows, _columns;
    private readonly long _array, _vector;

    private KerningArray(KerningHeader header, FontBytes data, bool isLong, AatLookup rows, AatLookup columns, long array, long vector) : base(header)
    {
        _data = data;
        _long = isLong;
        _rows = rows;
        _columns = columns;
        _array = array;
        _vector = vector;
        rows.CollectGlyphs(FirstSet);
        columns.CollectGlyphs(SecondSet);
    }

    public static KerningArray? Read(FontBytes data, KerningHeader header, int numGlyphs)
    {
        var start = header.Start;
        if (!header.Range.Contains(start, Size)) return null;
        var isLong = (data.U32(start + 12) & ValuesAreLong) != 0;
        long rowOffset = data.U32(start + 20), columnOffset = data.U32(start + 24), arrayOffset = data.U32(start + 28), vectorOffset = data.U32(start + 32);
        if (start + rowOffset > int.MaxValue || start + columnOffset > int.MaxValue) return null;
        var valueSize = isLong ? 4 : 2;
        if (!AatLookup.TryRead(data, (int)(start + rowOffset), valueSize, numGlyphs, header.Range, out var rows)) return null;
        if (!AatLookup.TryRead(data, (int)(start + columnOffset), valueSize, numGlyphs, header.Range, out var columns)) return null;
        if (!header.Range.Contains(start, arrayOffset)) return null;
        if (header.TupleCount != 0 && !header.Range.Contains(start, vectorOffset)) return null;
        return new KerningArray(header, data, isLong, rows, columns, start + arrayOffset, start + vectorOffset);
    }

    protected override int GetKerning(AatApplyContext c, int left, int right)
    {
        if (!FirstSet.Contains(left) || !SecondSet.Contains(right)) return 0;
        uint row = _rows.GetValueOrZero(left), column = _columns.GetValueOrZero(right);
        var index = row + column;
        int value;
        if (_long)
        {
            // An index that overflows, or whose byte offset does, kerns nothing.
            if (index < row || index > uint.MaxValue / 4) return 0;
            var at = _array + (4L * index);
            if (!c.Range.Contains(at, 4)) return 0;
            value = _data.I32(at);
        }
        else
        {
            var at = _array + (2L * index);
            if (!c.Range.Contains(at, 2)) return 0;
            value = _data.I16(at);
        }
        return TupleKerning(c, _data, value, Header.TupleCount, _vector);
    }
}
