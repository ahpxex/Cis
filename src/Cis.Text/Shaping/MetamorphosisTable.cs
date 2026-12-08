namespace Cis.Text;

/// <summary>
/// Apple's glyph metamorphosis table, <c>morx</c>, or its older form <c>mort</c>: chains of subtables that each run a
/// state machine over the glyphs to rearrange them (type 0), substitute them in context (1), form ligatures (2) or
/// insert glyphs (5), or substitute glyph for glyph (4). A subtable runs where its chain's flags, set by default and
/// changed by the features a run asks for, have one of its own. Ported from HarfBuzz's <c>AAT::mortmorx</c> and
/// <c>AAT::Chain</c>.
/// </summary>
/// <remarks>
/// <para>
/// The table is checked as HarfBuzz's sanitizer checks it when the face is first shaped: a table with a chain or a
/// subtable that doesn't fit is treated as absent (and the face's <c>mort</c> table, if any, is used instead of a
/// <c>morx</c> one). A subtable may read anywhere in the table, as in HarfBuzz, which stopped holding subtables to their
/// lengths for fonts that get them wrong. Reading is bounded as <c>kerx</c>'s is: following state machines, checking
/// the lookups and values they use, collecting the glyphs that start them, and each chain and subtable count against
/// a budget of eight times the table's size (at least 16384), and a table that runs out of it is rejected.
/// </para>
/// <para>
/// Each subtable is skipped when the run has none of the glyphs that can start it. HarfBuzz collects those glyphs for
/// the subtables of known types only, then looks them up by the subtable's position in the chain, so a subtable of an
/// unknown type leaves each one after it with the next one's glyphs (and the last with none). Here each subtable has
/// its own. Text is laid out horizontally only, so vertical subtables never apply.
/// </para>
/// </remarks>
internal sealed class MetamorphosisTable
{
    /// <summary>What a chain's or subtable's own objects cost the reading budget, in 8-byte words of memory.</summary>
    internal const int ObjectCost = 32;

    private readonly FontBytes _data;

    private MetamorphosisTable(FontBytes data, bool extended, MorphChain[] chains)
    {
        _data = data;
        Extended = extended;
        Chains = chains;
    }

    /// <summary>Whether this is a <c>morx</c> table rather than a <c>mort</c> one.</summary>
    public bool Extended { get; }

    public MorphChain[] Chains { get; }

    /// <summary>Whether a chain has a feature record that turns on for runs in a language of the <c>ltag</c> table.</summary>
    public bool HasLanguageRecords => Array.Exists(Chains, static chain => chain.HasLanguageRecords);

    /// <summary>
    /// Reads a <c>morx</c> table (<paramref name="extended"/>) or a <c>mort</c> one; null when the face has none, its
    /// version is 0 (HarfBuzz's <c>has_data</c> is false), or it is malformed.
    /// </summary>
    public static MetamorphosisTable? Read(FontBytes data, bool extended, int numGlyphs)
    {
        if (data.Length < 8 || data.U16(0) == 0) return null;
        int version = data.U16(0);
        var chainCount = data.U32(4);
        var budget = Math.Max(16384L, data.Length * 8L);
        var whole = new TableRange(0, data.Length);
        var chains = new List<MorphChain>();
        long at = 8;
        for (long i = 0; i < chainCount; i++)
        {
            var chain = MorphChain.Read(data, at, extended, version, numGlyphs, whole, ref budget, out var length);
            if (chain is null) return null;
            chains.Add(chain);
            at += length;
        }
        return new MetamorphosisTable(data, extended, [.. chains]);
    }

    /// <summary>
    /// Applies the chains to the buffer's glyphs, in logical order; each chain's subtables run under the flags
    /// <paramref name="map"/> gives it, or the chain's default flags when there is no map.
    /// </summary>
    public void Apply(AatApplyContext c, AatFeatureMap? map)
    {
        var buffer = c.Buffer;
        if (!buffer.Successful) return;
        c.SetupBufferGlyphSet(available: Extended);
        c.Range = new TableRange(0, _data.Length);
        for (var i = 0; i < Chains.Length; i++)
        {
            var chain = Chains[i];
            if (map is null) c.SetRanges(chain.DefaultRange, 0, 1);
            else c.SetRanges(map.Ranges, i * map.RangesPerChain, map.RangesPerChain);
            chain.Apply(c);
            if (!buffer.Successful) return;
        }
    }

    /// <summary>
    /// HarfBuzz's <c>ObsoleteTypes::offsetToIndex</c>, for <c>mort</c>'s offsets: the index, in an array of
    /// <paramref name="size"/>-byte items <paramref name="arrayOffset"/> bytes into the subtable, of the item
    /// <paramref name="offset"/> bytes into it; an index far past any table when the offset is before the array.
    /// </summary>
    internal static long ObsoleteIndex(long offset, long arrayOffset, int size)
    {
        var bad = int.MaxValue / size;
        if (offset < arrayOffset) return bad;
        var index = (offset - arrayOffset) / size;
        return index > bad ? bad : index;
    }
}

/// <summary>A chain of a metamorphosis table: its default flags, its feature records, and its subtables.</summary>
internal sealed class MorphChain
{
    private const int FeatureSize = 12;

    private readonly FontBytes _data;
    private readonly int _features;
    private readonly int _featureCount;

    private MorphChain(FontBytes data, uint defaultFlags, int features, int featureCount, MorphSubtable[] subtables)
    {
        _data = data;
        DefaultFlags = defaultFlags;
        _features = features;
        _featureCount = featureCount;
        Subtables = subtables;
        DefaultRange = [new AatRangeFlags(defaultFlags, 0, uint.MaxValue)];
        for (var i = 0; i < featureCount; i++)
        {
            var at = features + (i * FeatureSize);
            if (data.U16(at) == AatFeatureTypes.LanguageTag && data.U16(at + 2) != 0) HasLanguageRecords = true;
        }
    }

    /// <summary>Whether a feature record of the chain turns on for runs in a language of the <c>ltag</c> table.</summary>
    public bool HasLanguageRecords { get; }

    /// <summary>The flags the chain's subtables run under when a run asks for no feature the font offers.</summary>
    public uint DefaultFlags { get; }

    /// <summary><see cref="DefaultFlags"/> over all of a run.</summary>
    public AatRangeFlags[] DefaultRange { get; }

    public MorphSubtable[] Subtables { get; }

    public static MorphChain? Read(FontBytes data, long at, bool extended, int version, int numGlyphs, TableRange range, ref long budget, out long length)
    {
        length = 0;
        var headerSize = extended ? 16 : 12;
        if (!range.Contains(at + 4, 4)) return null;
        length = data.U32((int)at + 4);
        if (length < headerSize || !range.Contains(at, length)) return null;
        var start = (int)at;
        long featureCount = extended ? data.U32(start + 8) : data.U16(start + 8);
        long subtableCount = extended ? data.U32(start + 12) : data.U16(start + 10);
        var features = start + headerSize;
        if (!range.Contains(features, featureCount * FeatureSize)) return null;
        budget -= MetamorphosisTable.ObjectCost + featureCount;
        if (budget <= 0) return null;

        // The subtables follow the features, each after the one before by its length.
        var subtables = new List<MorphSubtable>();
        var subtable = features + (featureCount * FeatureSize);
        for (long i = 0; i < subtableCount; i++)
        {
            var read = MorphSubtable.Read(data, subtable, extended, numGlyphs, range, ref budget, out var subtableLength);
            if (read is null) return null;
            budget -= MetamorphosisTable.ObjectCost + read.FirstSet.Cost;
            if (budget <= 0) return null;
            subtables.Add(read);
            subtable += subtableLength;
        }

        // Version 3 adds, after the subtables, an offset per subtable to a bitfield of the glyphs it covers. Nothing
        // uses them, but the offsets must be there, and each must point at a whole bitfield (0xFFFFFFFF passes).
        if (version >= 3)
        {
            if (!range.Contains(subtable, 4 * subtableCount)) return null;
            var bytes = (numGlyphs + 7) / 8;
            for (var i = 0L; i < subtableCount; i++)
            {
                var offset = data.U32((int)(subtable + (4 * i)));
                if (offset != 0 && offset != uint.MaxValue && !range.Contains(subtable + offset, bytes)) return null;
            }
        }
        return new MorphChain(data, data.U32(start), features, (int)featureCount, [.. subtables]);
    }

    /// <summary>
    /// The flags for <paramref name="current"/>, the features on (sorted by type and setting): the default ones, changed
    /// by each feature record they name. A request for small capitals of the lower case type also turns on a record
    /// for the deprecated small capitals of the letter case type. A record of the language tag type with setting n
    /// turns on when the run's <paramref name="language"/> (canonical, see <see cref="LanguageTags.Canonical"/>) is
    /// the language of the <paramref name="languages"/> tag at n - 1 or a more specific form of it.
    /// </summary>
    public uint CompileFlags(ReadOnlySpan<AatFeatureInfo> current, AatLanguageTable? languages, string? language)
    {
        var flags = DefaultFlags;
        for (var i = 0; i < _featureCount; i++)
        {
            var at = _features + (i * FeatureSize);
            int type = _data.U16(at);
            uint setting = _data.U16(at + 2);
            var requested = IsOn(current, type, setting)
                || (type == AatFeatureTypes.LetterCase && setting == AatFeatureTypes.SmallCaps
                    && IsOn(current, AatFeatureTypes.LowerCase, AatFeatureTypes.LowerCaseSmallCaps))
                || (type == AatFeatureTypes.LanguageTag && setting != 0
                    && LanguageTags.Matches(languages?.LanguageAt((int)setting - 1), language));
            if (!requested) continue;
            flags &= _data.U32(at + 8);
            flags |= _data.U32(at + 4);
        }
        return flags;
    }

    private static bool IsOn(ReadOnlySpan<AatFeatureInfo> current, int type, uint setting)
    {
        int lo = 0, hi = current.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            var c = type != current[mid].Type ? type.CompareTo(current[mid].Type) : setting.CompareTo(current[mid].Setting);
            if (c < 0) hi = mid - 1;
            else if (c > 0) lo = mid + 1;
            else return true;
        }
        return false;
    }

    /// <summary>Applies the subtables, under the flags of <see cref="AatApplyContext.Ranges"/>.</summary>
    public void Apply(AatApplyContext c)
    {
        var buffer = c.Buffer;
        var backward = buffer.Direction == TextDirection.RightToLeft;
        foreach (var subtable in Subtables)
        {
            var flags = subtable.Flags;
            var on = false;
            foreach (var range in c.Ranges) on |= (range.Flags & flags) != 0;
            if (!on || (subtable.Vertical && !subtable.AllDirections)) continue;
            c.SubtableFlags = flags;
            c.FirstSet = subtable.FirstSet;
            if (!c.BufferIntersectsMachine()) continue;

            // The glyphs are in logical order. A subtable runs in the order of the glyphs (layout order, left to
            // right) or of the characters (logical order), forward or backward.
            var reverse = subtable.Logical ? subtable.Backwards : subtable.Backwards != backward;
            if (reverse != c.BufferIsReversed) c.ReverseBuffer();
            subtable.Apply(c);
            if (!buffer.Successful) break;
        }
        if (c.BufferIsReversed) c.ReverseBuffer();
    }
}

/// <summary>Where a metamorphosis subtable's body is, and what its header says.</summary>
internal readonly record struct MorphHeader(FontBytes Data, bool Extended, int Body, int Coverage, uint Flags);

/// <summary>A subtable of a metamorphosis chain.</summary>
internal abstract class MorphSubtable(MorphHeader header)
{
    protected readonly MorphHeader Header = header;

    /// <summary>The flags that turn the subtable on.</summary>
    public uint Flags => Header.Flags;

    public bool Vertical => (Header.Coverage & 0x80) != 0;

    public bool Backwards => (Header.Coverage & 0x40) != 0;

    public bool AllDirections => (Header.Coverage & 0x20) != 0;

    public bool Logical => (Header.Coverage & 0x10) != 0;

    /// <summary>The glyphs that can take the subtable's state machine out of its start state or act there (or that it substitutes).</summary>
    public GlyphSet FirstSet { get; } = new();

    public static MorphSubtable? Read(FontBytes data, long at, bool extended, int numGlyphs, TableRange range, ref long budget, out long length)
    {
        length = 0;
        var headerSize = extended ? 12 : 8;
        if (!range.Contains(at, extended ? 4 : 2)) return null;
        var start = (int)at;
        length = extended ? data.U32(start) : data.U16(start);
        if (length < headerSize || !range.Contains(at, length)) return null;
        var coverage = extended ? data.U32(start + 4) : data.U16(start + 2);
        var header = new MorphHeader(data, extended, start + headerSize, (int)(coverage >> (extended ? 24 : 8)), data.U32(start + (extended ? 8 : 4)));
        return (coverage & 0xFF) switch
        {
            0 => MorphRearrangement.Read(header, numGlyphs, range, ref budget),
            1 => MorphContextual.Read(header, numGlyphs, range, ref budget),
            2 => MorphLigature.Read(header, numGlyphs, range, ref budget),
            4 => MorphNoncontextual.Read(header, numGlyphs, range, ref budget),
            5 => MorphInsertion.Read(header, numGlyphs, range, ref budget),
            _ => new MorphUnknown(header),
        };
    }

    public abstract void Apply(AatApplyContext c);

    /// <summary>The size of the offsets after a subtable's state table: 32 bits in <c>morx</c>, 16 in <c>mort</c>.</summary>
    protected static int OffsetSize(in MorphHeader header) => header.Extended ? 4 : 2;

    /// <summary>The offset numbered <paramref name="i"/> after the subtable's state table, counted from the start of the state table.</summary>
    protected static long OffsetAfterMachine(in MorphHeader header, int i)
    {
        var at = header.Body + AatStateTable.HeaderSize(header.Extended) + (i * OffsetSize(header));
        return header.Extended ? header.Data.U32(at) : header.Data.U16(at);
    }
}

/// <summary>A subtable of a type HarfBuzz doesn't apply; it passes the checks and does nothing.</summary>
internal sealed class MorphUnknown(MorphHeader header) : MorphSubtable(header)
{
    public override void Apply(AatApplyContext c)
    {
    }
}

/// <summary>
/// Type 0: a state machine that marks the first and last glyphs of a stretch and moves one or two glyphs at either
/// end of it to the other end, possibly swapping them (a verb of 1 to 15). The stretch's clusters merge.
/// </summary>
internal sealed class MorphRearrangement : MorphSubtable
{
    private const int MarkFirst = 0x8000, MarkLast = 0x2000, Verb = 0x000F;

    /// <summary>The longest stretch rearranged (HarfBuzz's <c>HB_MAX_CONTEXT_LENGTH</c>).</summary>
    private const int MaxLength = 64;

    private MorphRearrangement(MorphHeader header, AatStateTable machine) : base(header)
    {
        Machine = machine;
    }

    public AatStateTable Machine { get; }

    public static MorphRearrangement? Read(MorphHeader header, int numGlyphs, TableRange range, ref long budget)
    {
        var machine = AatStateTable.Read(header.Data, header.Body, header.Extended, 0, numGlyphs, range, ref budget);
        if (machine is null) return null;
        var subtable = new MorphRearrangement(header, machine);
        return machine.CollectInitialGlyphs(subtable.FirstSet, new MachineActions(), ref budget) ? subtable : null;
    }

    public override void Apply(AatApplyContext c)
    {
        var actions = new MachineActions();
        Machine.Drive(c, ref actions);
    }

    private struct MachineActions : IAatMachineActions
    {
        private int _start, _end;

        public readonly bool InPlace => true;

        public readonly bool IsActionInitiable(in AatEntry entry) => (entry.Flags & MarkFirst) != 0;

        public readonly bool IsActionable(in AatEntry entry) => (entry.Flags & Verb) != 0;

        public void Transition(AatApplyContext context, in AatEntry entry)
        {
            var buffer = context.Buffer;
            var flags = entry.Flags;
            if ((flags & MarkFirst) != 0) _start = buffer.Index;
            if ((flags & MarkLast) != 0) _end = Math.Min(buffer.Index + 1, buffer.Length);
            if ((flags & Verb) == 0 || _start >= _end) return;

            // How many glyphs move from the start to the end (high nibble) and from the end to the start (low
            // nibble); 3 means two that swap.
            var m = Verbs[flags & Verb];
            int l = Math.Min(2, m >> 4), r = Math.Min(2, m & 0x0F);
            bool reverseL = m >> 4 == 3, reverseR = (m & 0x0F) == 3;
            int start = _start, end = _end;
            if (end - start < l + r || end - start > MaxLength) return;

            buffer.MergeClusters(start, Math.Min(buffer.Index + 1, buffer.Length));
            buffer.MergeClusters(start, end);
            var info = buffer.Info;
            Span<GlyphInfo> moved = stackalloc GlyphInfo[4];
            info.AsSpan(start, l).CopyTo(moved);
            info.AsSpan(end - r, r).CopyTo(moved[2..]);
            if (l != r) Array.Copy(info, start + l, info, start + r, end - start - l - r);
            moved.Slice(2, r).CopyTo(info.AsSpan(start));
            moved[..l].CopyTo(info.AsSpan(end - l));
            if (reverseL) (info[end - 1], info[end - 2]) = (info[end - 2], info[end - 1]);
            if (reverseR) (info[start], info[start + 1]) = (info[start + 1], info[start]);
        }

        private static ReadOnlySpan<byte> Verbs =>
        [
            0x00, // no change
            0x10, // Ax => xA
            0x01, // xD => Dx
            0x11, // AxD => DxA
            0x20, // ABx => xAB
            0x30, // ABx => xBA
            0x02, // xCD => CDx
            0x03, // xCD => DCx
            0x12, // AxCD => CDxA
            0x13, // AxCD => DCxA
            0x21, // ABxD => DxAB
            0x31, // ABxD => DxBA
            0x22, // ABxCD => CDxAB
            0x32, // ABxCD => CDxBA
            0x23, // ABxCD => DCxAB
            0x33, // ABxCD => DCxBA
        ];
    }
}

/// <summary>
/// Type 1: a state machine that marks a glyph and substitutes the marked glyph and the current one, each through a
/// lookup the entry names (in <c>morx</c>), or an array of glyphs offset by the glyph id (in <c>mort</c>, where glyph
/// 0 there means none).
/// </summary>
internal sealed class MorphContextual : MorphSubtable
{
    private const int SetMark = 0x8000;
    private const int NoLookup = 0xFFFF;

    private MorphContextual(MorphHeader header, AatStateTable machine, long substitutions, int numGlyphs) : base(header)
    {
        Machine = machine;
        Substitutions = substitutions;
        NumGlyphs = numGlyphs;
    }

    public AatStateTable Machine { get; }

    /// <summary>The offset of the substitutions: a list of offsets to lookups (<c>morx</c>), or an array of glyphs (<c>mort</c>).</summary>
    public long Substitutions { get; }

    public int NumGlyphs { get; }

    public static MorphContextual? Read(MorphHeader header, int numGlyphs, TableRange range, ref long budget)
    {
        var data = header.Data;
        var machine = AatStateTable.Read(data, header.Body, header.Extended, 2, numGlyphs, range, ref budget);
        if (machine is null) return null;
        if (!range.Contains(header.Body + AatStateTable.HeaderSize(header.Extended), OffsetSize(header))) return null;
        var list = header.Body + OffsetAfterMachine(header, 0);
        if (header.Extended)
        {
            // The lookups the entries name must be there, up to the highest index any of them names.
            budget -= machine.EntryCount;
            if (budget <= 0) return null;
            var count = 0;
            for (var e = 0; e < machine.EntryCount; e++)
            {
                var entry = machine.EntryAt(e);
                if (entry.Data0 != NoLookup) count = Math.Max(count, entry.Data0 + 1);
                if (entry.Data1 != NoLookup) count = Math.Max(count, entry.Data1 + 1);
            }
            if (count > 0 && !range.Contains(list, 4L * count)) return null;
            for (var i = 0; i < count; i++)
            {
                var lookup = list + data.U32((int)(list + (4 * i)));
                if (lookup > int.MaxValue || !AatLookup.TryRead(data, (int)lookup, 2, numGlyphs, range, ref budget, out _)) return null;
            }
        }
        var subtable = new MorphContextual(header, machine, list, numGlyphs);
        return machine.CollectInitialGlyphs(subtable.FirstSet, new MachineActions(subtable), ref budget) ? subtable : null;
    }

    public override void Apply(AatApplyContext c)
    {
        var actions = new MachineActions(this);
        Machine.Drive(c, ref actions);
    }

    /// <summary>Whether the entry's value <paramref name="index"/> names a substitution.</summary>
    private bool Names(int index) => Header.Extended ? index != NoLookup : index != 0;

    /// <summary>The substitute for <paramref name="glyph"/> that the entry's value <paramref name="index"/> names, if there is one.</summary>
    private bool TryGetSubstitute(AatApplyContext c, int index, int glyph, out int substitute)
    {
        substitute = 0;
        var data = Header.Data;
        if (Header.Extended)
        {
            var at = Substitutions + data.U32((int)(Substitutions + (4 * index)));
            var lookup = AatLookup.ReadChecked(data, (int)at, 2, NumGlyphs, c.Range);
            if (!lookup.TryGetValue(glyph, out var value)) return false;
            substitute = (int)value;
            return true;
        }

        // An offset in 16-bit words from the subtable, signed, plus the glyph id.
        var offset = (long)(short)index + glyph;
        var position = Substitutions + (2 * MetamorphosisTable.ObsoleteIndex(2 * offset, Substitutions - Header.Body, 2));
        if (!c.Range.Contains(position, 2)) return false;
        substitute = data.U16((int)position);
        return substitute != 0;
    }

    private struct MachineActions(MorphContextual table) : IAatMachineActions
    {
        private bool _markSet;
        private int _mark;

        public readonly bool InPlace => true;

        public readonly bool IsActionInitiable(in AatEntry entry) => (entry.Flags & SetMark) != 0;

        public readonly bool IsActionable(in AatEntry entry) => table.Names(entry.Data0) || table.Names(entry.Data1);

        public void Transition(AatApplyContext context, in AatEntry entry)
        {
            var buffer = context.Buffer;
            // At the end of the text, nothing is substituted unless a glyph was marked, as in CoreText.
            if (buffer.Index == buffer.Length && !_markSet) return;

            if (table.Names(entry.Data0) && table.TryGetSubstitute(context, entry.Data0, buffer.Info[_mark].Codepoint, out var substitute))
            {
                buffer.UnsafeToBreak(_mark, Math.Min(buffer.Index + 1, buffer.Length));
                context.ReplaceGlyphInPlace(_mark, substitute);
            }
            var current = Math.Min(buffer.Index, buffer.Length - 1);
            if (table.Names(entry.Data1) && table.TryGetSubstitute(context, entry.Data1, buffer.Info[current].Codepoint, out substitute))
            {
                context.ReplaceGlyphInPlace(current, substitute);
            }
            if ((entry.Flags & SetMark) != 0)
            {
                _markSet = true;
                _mark = buffer.Index;
            }
        }
    }
}

/// <summary>
/// Type 2: a state machine that pushes glyphs on a stack of components and, on its actions, pops them, adding up a
/// value of each component's glyph to find the ligature that replaces the first one popped; the rest are deleted
/// (replaced with glyph 0xFFFF, removed after substitution). Ligatures merge the clusters of their components.
/// </summary>
internal sealed class MorphLigature : MorphSubtable
{
    private const int SetComponent = 0x8000;
    private const int PerformAction = 0x2000;
    private const int ObsoleteOffset = 0x3FFF;
    private const uint ActionLast = 0x80000000, ActionStore = 0x40000000, ActionOffset = 0x3FFFFFFF;

    private MorphLigature(MorphHeader header, AatStateTable machine, long actions, long components, long ligatures) : base(header)
    {
        Machine = machine;
        Actions = actions;
        Components = components;
        Ligatures = ligatures;
    }

    public AatStateTable Machine { get; }

    /// <summary>The offsets of the action, component and ligature arrays, from the start of the state table.</summary>
    public long Actions { get; }

    public long Components { get; }

    public long Ligatures { get; }

    public static MorphLigature? Read(MorphHeader header, int numGlyphs, TableRange range, ref long budget)
    {
        if (!range.Contains(header.Body, AatStateTable.HeaderSize(header.Extended) + (3 * OffsetSize(header)))) return null;
        var machine = AatStateTable.Read(header.Data, header.Body, header.Extended, header.Extended ? 1 : 0, numGlyphs, range, ref budget);
        if (machine is null) return null;
        // The arrays are checked as they are used, but the offsets mustn't be 0.
        var actions = OffsetAfterMachine(header, 0);
        var components = OffsetAfterMachine(header, 1);
        var ligatures = OffsetAfterMachine(header, 2);
        if (actions == 0 || components == 0 || ligatures == 0) return null;
        var subtable = new MorphLigature(header, machine, actions, components, ligatures);
        return machine.CollectInitialGlyphs(subtable.FirstSet, new MachineActions(subtable), ref budget) ? subtable : null;
    }

    public override void Apply(AatApplyContext c)
    {
        var actions = new MachineActions(this);
        Machine.Drive(c, ref actions);
    }

    private bool PerformsAction(in AatEntry entry) => (entry.Flags & (Header.Extended ? PerformAction : ObsoleteOffset)) != 0;

    private struct MachineActions(MorphLigature table) : IAatMachineActions
    {
        private Positions _positions;
        private int _matchLength;

        public readonly bool InPlace => false;

        public readonly bool IsActionInitiable(in AatEntry entry) => (entry.Flags & SetComponent) != 0;

        public readonly bool IsActionable(in AatEntry entry) => table.PerformsAction(entry);

        public void Transition(AatApplyContext context, in AatEntry entry)
        {
            var buffer = context.Buffer;
            if ((entry.Flags & SetComponent) != 0)
            {
                // Never push the same position twice, as a glyph that doesn't advance would.
                if (_matchLength > 0 && _positions[(_matchLength - 1) % Positions.Size] == buffer.OutLength) _matchLength--;
                _positions[_matchLength++ % Positions.Size] = buffer.OutLength;
            }
            if (!table.PerformsAction(entry)) return;

            var end = buffer.OutLength;
            if (_matchLength == 0 || buffer.Index >= buffer.Length) return;
            var data = table.Header.Data;
            var body = table.Header.Body;
            var extended = table.Header.Extended;
            var cursor = _matchLength;
            var action = body + table.Actions + (4 * (extended ? entry.Data0 : MetamorphosisTable.ObsoleteIndex(entry.Flags & ObsoleteOffset, table.Actions, 4)));
            uint ligature = 0;
            uint value;
            do
            {
                if (cursor == 0)
                {
                    // The stack ran out: empty it.
                    _matchLength = 0;
                    break;
                }
                if (!buffer.MoveTo(_positions[--cursor % Positions.Size])) return;
                if (!context.Range.Contains(action, 4) || buffer.Index >= buffer.Length) break;
                value = data.U32((int)action);

                // A signed 30-bit offset added to the glyph id indexes the component values.
                var offset = value & ActionOffset;
                if ((offset & 0x20000000) != 0) offset |= 0xC0000000;
                var component = unchecked((uint)buffer.Current.Codepoint + offset);
                var componentAt = body + table.Components + (2 * (extended ? component : MetamorphosisTable.ObsoleteIndex(2L * component, table.Components, 2)));
                if (!context.Range.Contains(componentAt, 2)) break;
                ligature += data.U16((int)componentAt);

                if ((value & (ActionStore | ActionLast)) != 0)
                {
                    if (!extended) ligature = (uint)MetamorphosisTable.ObsoleteIndex(ligature, table.Ligatures, 2);
                    var ligatureAt = body + table.Ligatures + (2L * ligature);
                    if (!context.Range.Contains(ligatureAt, 2)) break;
                    if (!context.ReplaceGlyph(data.U16((int)ligatureAt))) return;

                    // Delete the components after this one.
                    var ligatureEnd = _positions[(_matchLength - 1) % Positions.Size] + 1;
                    while (_matchLength - 1 > cursor)
                    {
                        if (!buffer.MoveTo(_positions[--_matchLength % Positions.Size])) return;
                        if (!context.DeleteGlyph()) return;
                    }
                    if (!buffer.MoveTo(ligatureEnd)) return;
                    buffer.MergeOutClusters(_positions[cursor % Positions.Size], buffer.OutLength);
                }
                action += 4;
            }
            while ((value & ActionLast) == 0);
            buffer.MoveTo(end);
        }

        /// <summary>The output positions of the components pushed, a ring of HarfBuzz's <c>HB_MAX_CONTEXT_LENGTH</c>.</summary>
        [System.Runtime.CompilerServices.InlineArray(Size)]
        private struct Positions
        {
            public const int Size = 64;
            private int _element;
        }
    }
}

/// <summary>Type 4: substitutes each glyph through a lookup, where the chain's flags turn the subtable on.</summary>
internal sealed class MorphNoncontextual : MorphSubtable
{
    private MorphNoncontextual(MorphHeader header, AatLookup substitutes) : base(header)
    {
        Substitutes = substitutes;
    }

    public AatLookup Substitutes { get; }

    public static MorphNoncontextual? Read(MorphHeader header, int numGlyphs, TableRange range, ref long budget)
    {
        if (!AatLookup.TryRead(header.Data, header.Body, 2, numGlyphs, range, ref budget, out var substitutes)) return null;
        var subtable = new MorphNoncontextual(header, substitutes);
        substitutes.CollectGlyphs(subtable.FirstSet);
        return subtable;
    }

    public override void Apply(AatApplyContext c)
    {
        var buffer = c.Buffer;
        var info = buffer.Info;
        var ranges = c.Ranges;
        var range = ranges.Length > 1 ? 0 : -1;
        for (var i = 0; i < buffer.Length; i++)
        {
            if (range >= 0)
            {
                // As the state machines do: skip glyphs whose cluster's flags don't turn the subtable on.
                var cluster = (uint)info[i].Cluster;
                while (cluster < ranges[range].ClusterFirst) range--;
                while (cluster > ranges[range].ClusterLast) range++;
                if ((ranges[range].Flags & c.SubtableFlags) == 0) continue;
            }
            if (Substitutes.TryGetValue(info[i].Codepoint, out var substitute)) c.ReplaceGlyphInPlace(i, (int)substitute);
        }
    }
}

/// <summary>
/// Type 5: a state machine that marks a glyph and inserts up to 31 glyphs before or after the marked glyph and the
/// current one, from a list of glyphs. (Whether an insertion is "kashida-like" is ignored, as in HarfBuzz.)
/// </summary>
internal sealed class MorphInsertion : MorphSubtable
{
    private const int SetMark = 0x8000;
    private const int CurrentInsertBefore = 0x0800, MarkedInsertBefore = 0x0400;
    private const int CurrentInsertCount = 0x03E0, MarkedInsertCount = 0x001F;
    private const int NoInsertion = 0xFFFF;

    private MorphInsertion(MorphHeader header, AatStateTable machine, long glyphs) : base(header)
    {
        Machine = machine;
        Glyphs = glyphs;
    }

    public AatStateTable Machine { get; }

    /// <summary>The offset of the glyphs to insert, from the start of the state table.</summary>
    public long Glyphs { get; }

    public static MorphInsertion? Read(MorphHeader header, int numGlyphs, TableRange range, ref long budget)
    {
        if (!range.Contains(header.Body, AatStateTable.HeaderSize(header.Extended) + OffsetSize(header))) return null;
        var machine = AatStateTable.Read(header.Data, header.Body, header.Extended, 2, numGlyphs, range, ref budget);
        if (machine is null) return null;
        // The glyphs are checked as they are used, but the offset mustn't be 0.
        var glyphs = OffsetAfterMachine(header, 0);
        if (glyphs == 0) return null;
        var subtable = new MorphInsertion(header, machine, glyphs);
        return machine.CollectInitialGlyphs(subtable.FirstSet, new MachineActions(subtable), ref budget) ? subtable : null;
    }

    public override void Apply(AatApplyContext c)
    {
        var actions = new MachineActions(this);
        Machine.Drive(c, ref actions);
    }

    private struct MachineActions(MorphInsertion table) : IAatMachineActions
    {
        private int _mark;

        public readonly bool InPlace => false;

        public readonly bool IsActionInitiable(in AatEntry entry) => (entry.Flags & SetMark) != 0;

        public readonly bool IsActionable(in AatEntry entry) =>
            (entry.Flags & (CurrentInsertCount | MarkedInsertCount)) != 0 && (entry.Data0 != NoInsertion || entry.Data1 != NoInsertion);

        public void Transition(AatApplyContext context, in AatEntry entry)
        {
            var buffer = context.Buffer;
            var flags = entry.Flags;
            var markLocation = buffer.OutLength;

            if (entry.Data1 != NoInsertion)
            {
                // After (or before) the marked glyph.
                var count = flags & MarkedInsertCount;
                if ((buffer.MaxOperations -= count) <= 0) return;
                var glyphs = GlyphsAt(context, entry.Data1, ref count);
                var before = (flags & MarkedInsertBefore) != 0;
                var end = buffer.OutLength;
                if (!buffer.MoveTo(_mark)) return;
                if (buffer.Index < buffer.Length && !before && !buffer.CopyGlyph()) return;
                if (!context.OutputGlyphs(table.Header.Data, glyphs, count)) return;
                if (buffer.Index < buffer.Length && !before) buffer.SkipGlyph();
                if (!buffer.MoveTo(end + count)) return;
                buffer.UnsafeToBreakFromOutBuffer(_mark, Math.Min(buffer.Index + 1, buffer.Length));
            }

            if ((flags & SetMark) != 0) _mark = markLocation;

            if (entry.Data0 != NoInsertion)
            {
                // After (or before) the current glyph. Not advancing means going on with the first glyph inserted
                // after it.
                var count = (flags & CurrentInsertCount) >> 5;
                if ((buffer.MaxOperations -= count) <= 0) return;
                var glyphs = GlyphsAt(context, entry.Data0, ref count);
                var before = (flags & CurrentInsertBefore) != 0;
                var end = buffer.OutLength;
                if (buffer.Index < buffer.Length && !before && !buffer.CopyGlyph()) return;
                if (!context.OutputGlyphs(table.Header.Data, glyphs, count)) return;
                if (buffer.Index < buffer.Length && !before) buffer.SkipGlyph();
                buffer.MoveTo((flags & AatStateTable.DontAdvance) != 0 ? end : end + count);
            }
        }

        /// <summary>Where the glyphs to insert from <paramref name="index"/> are; none are inserted when they don't fit in the table.</summary>
        private readonly long GlyphsAt(AatApplyContext context, int index, ref int count)
        {
            var at = table.Header.Body + table.Glyphs + (2L * index);
            if (!context.Range.Contains(at, 2L * count)) count = 0;
            return at;
        }
    }
}
