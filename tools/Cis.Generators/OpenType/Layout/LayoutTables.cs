namespace Cis.Generators.OpenType.Layout;

/// <summary>The glyph order of the font a layout is compiled for: glyph names to ids.</summary>
internal sealed class GlyphMap
{
    private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);

    public GlyphMap(IReadOnlyList<string> order)
    {
        Order = order;
        for (var i = 0; i < order.Count; i++) _ids[order[i]] = i;
    }

    public IReadOnlyList<string> Order { get; }

    public int this[string name] => _ids.TryGetValue(name, out var id) ? id : throw new GeneratorException($"no glyph '{name}' in the font");

    public bool Contains(string name) => _ids.ContainsKey(name);

    /// <summary>The glyphs once each, by id (fontTools' <c>buildCoverage</c> order).</summary>
    public List<string> Sorted(IEnumerable<string> glyphs) => [.. glyphs.Distinct().OrderBy(g => this[g])];
}

/// <summary>
/// A table of the OpenType layout, written field by field in the order and with the chunks of fontTools 4.63's
/// <c>otData.py</c> and the <c>preWrite</c> of its <c>otTables.py</c>, so that <see cref="TableWriter"/> shares and lays
/// it out as fontTools does.
/// </summary>
internal abstract class LayoutTable
{
    public abstract void Write(TableWriter writer, GlyphMap glyphs);

    /// <summary>The table compiled on its own, as fontTools compiles a table it measures.</summary>
    public byte[] Compile(GlyphMap glyphs)
    {
        var writer = new TableWriter();
        Write(writer, glyphs);
        return writer.GetAllData();
    }
}

internal static class LayoutWriting
{
    /// <summary>An offset to <paramref name="table"/> named <paramref name="name"/>, or a null offset.</summary>
    public static void Table(this TableWriter writer, string name, LayoutTable? table, GlyphMap glyphs, int size = 2)
    {
        if (table is null) writer.NullOffset(size);
        else table.Write(writer.Offset(name, size), glyphs);
    }

    public static void Tables(this TableWriter writer, string name, IEnumerable<LayoutTable?> tables, GlyphMap glyphs, int size = 2)
    {
        foreach (var table in tables) writer.Table(name, table, glyphs, size);
    }

    public static void Glyph(this TableWriter writer, string glyph, GlyphMap glyphs) => writer.U16(glyphs[glyph]);

    public static void GlyphArray(this TableWriter writer, IEnumerable<string> glyph, GlyphMap glyphs) =>
        writer.U16Array(glyph.Select(g => glyphs[g]));
}

/// <summary>A coverage table: format 2 when its ranges take fewer words than the glyphs, or the glyphs are out of order.</summary>
internal sealed class Coverage(IReadOnlyList<string> glyphs) : LayoutTable
{
    public IReadOnlyList<string> Glyphs { get; } = glyphs;

    /// <summary>A coverage of the glyphs once each, by id, as <c>buildCoverage</c> makes one.</summary>
    public static Coverage Of(IEnumerable<string> glyphs, GlyphMap map) => new(map.Sorted(glyphs));

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        var ids = Glyphs.Select(g => glyphs[g]).ToList();
        if (ids.Count > 0)
        {
            var broken = !ids.SequenceEqual(ids.Order());
            List<(int Start, int End)> ranges = [];
            var start = ids[0];
            var last = ids[0];
            foreach (var id in ids.Skip(1))
            {
                if (id != last + 1)
                {
                    ranges.Add((start, last));
                    start = id;
                }
                last = id;
            }
            ranges.Add((start, last));
            if (broken || ranges.Count * 3 < ids.Count)
            {
                List<(int Start, int End, int Index)> records = [];
                var index = 0;
                foreach (var (s, e) in ranges)
                {
                    records.Add((s, e, index));
                    index += e - s + 1;
                }
                if (broken) records = [.. records.OrderBy(r => r.Start)];
                writer.U16(2);
                writer.U16(records.Count);
                foreach (var (s, e, i) in records)
                {
                    writer.U16(s);
                    writer.U16(e);
                    writer.U16(i);
                }
                return;
            }
        }
        writer.U16(1);
        writer.U16(ids.Count);
        writer.U16Array(ids);
    }
}

/// <summary>A class definition (class 0 left out): format 1 when an array of classes is no bigger than the ranges.</summary>
internal sealed class ClassDef(IReadOnlyDictionary<string, int> classes) : LayoutTable
{
    public IReadOnlyDictionary<string, int> Classes { get; } = classes;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        var items = Classes.Where(c => c.Value != 0).Select(c => (Id: glyphs[c.Key], Class: c.Value)).OrderBy(i => i.Id).ThenBy(i => i.Class).ToList();
        List<(int Class, int Start, int End)> ranges = [];
        if (items.Count > 0)
        {
            var (start, cls) = items[0];
            var last = start;
            foreach (var (id, c) in items.Skip(1))
            {
                if (id != last + 1 || c != cls)
                {
                    ranges.Add((cls, start, last));
                    (start, cls) = (id, c);
                }
                last = id;
            }
            ranges.Add((cls, start, last));
        }
        if (ranges.Count > 0)
        {
            var first = ranges[0].Start;
            var count = ranges[^1].End - first + 1;
            if (ranges.Count * 3 >= count + 1)
            {
                var values = new int[count];
                foreach (var (c, s, e) in ranges)
                {
                    for (var g = s; g <= e; g++) values[g - first] = c;
                }
                writer.U16(1);
                writer.U16(first);
                writer.U16(count);
                writer.U16Array(values);
                return;
            }
        }
        writer.U16(2);
        writer.U16(ranges.Count);
        foreach (var (c, s, e) in ranges)
        {
            writer.U16(s);
            writer.U16(e);
            writer.U16(c);
        }
    }
}

/// <summary>A positioning anchor, format 1.</summary>
internal sealed record Anchor(int X, int Y)
{
    public void Write(TableWriter writer)
    {
        writer.U16(1);
        writer.I16(X);
        writer.I16(Y);
    }
}

internal sealed class AnchorTable(Anchor anchor) : LayoutTable
{
    public override void Write(TableWriter writer, GlyphMap glyphs) => anchor.Write(writer);

    public static AnchorTable? Of(Anchor? anchor) => anchor is null ? null : new(anchor);
}

/// <summary>
/// A value record: the fields it has (devices aren't supported), each written as a chunk of its own; its format is
/// the fields it has, set or zero.
/// </summary>
internal sealed record ValueRecord(int? XPlacement = null, int? YPlacement = null, int? XAdvance = null, int? YAdvance = null)
{
    public int Format => (XPlacement is null ? 0 : 1) | (YPlacement is null ? 0 : 2) | (XAdvance is null ? 0 : 4) | (YAdvance is null ? 0 : 8);

    /// <summary>The fields of <paramref name="format"/>, with what this record has of them and zero for the rest.</summary>
    public ValueRecord WithFormat(int format) => new(
        (format & 1) != 0 ? XPlacement ?? 0 : null,
        (format & 2) != 0 ? YPlacement ?? 0 : null,
        (format & 4) != 0 ? XAdvance ?? 0 : null,
        (format & 8) != 0 ? YAdvance ?? 0 : null);

    public static void Write(TableWriter writer, ValueRecord? record, int format)
    {
        if ((format & ~0xF) != 0) throw new GeneratorException($"value format {format:X} has devices");
        if ((format & 1) != 0) writer.I16(record?.XPlacement ?? 0);
        if ((format & 2) != 0) writer.I16(record?.YPlacement ?? 0);
        if ((format & 4) != 0) writer.I16(record?.XAdvance ?? 0);
        if ((format & 8) != 0) writer.I16(record?.YAdvance ?? 0);
    }
}

/// <summary>A lookup's subtable, of a type of GSUB or GPOS.</summary>
internal abstract class Subtable : LayoutTable
{
    public abstract int LookupType { get; }

    /// <summary>The most glyphs the subtable looks at, as fontTools' <c>maxCtxSubtable</c> counts them.</summary>
    public abstract int MaxContext { get; }
}

internal sealed class Lookup(int lookupType, int lookupFlag, IReadOnlyList<Subtable> subtables, int? markFilteringSet) : LayoutTable
{
    public int LookupType { get; } = lookupType;

    public int LookupFlag { get; } = lookupFlag;

    public IReadOnlyList<Subtable> Subtables { get; } = subtables;

    public int? MarkFilteringSet { get; } = markFilteringSet;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(LookupType);
        writer.U16(LookupFlag);
        writer.U16(Subtables.Count);
        writer.Tables("SubTable", Subtables, glyphs);
        if ((LookupFlag & 0x10) != 0) writer.U16(MarkFilteringSet ?? throw new GeneratorException("no mark filtering set"));
    }
}

/// <summary>An extension subtable (GSUB 7, GPOS 9) holding a subtable of another type.</summary>
internal sealed class ExtensionSubtable(bool gpos, Subtable inner) : Subtable
{
    public Subtable Inner { get; } = inner;

    public override int LookupType => gpos ? 9 : 7;

    public override int MaxContext => Inner.MaxContext;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(1);
        writer.U16(Inner.LookupType);
        writer.IsExtension = true;
        writer.Table("ExtSubTable", Inner, glyphs, 4);
    }
}

internal sealed class SingleSubst(IReadOnlyList<(string In, string Out)> mapping) : Subtable
{
    public override int LookupType => 1;

    public override int MaxContext => 1;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        var ids = mapping.Select(m => (In: glyphs[m.In], Out: glyphs[m.Out])).ToList();
        int? delta = null;
        var format = 1;
        foreach (var (i, o) in ids)
        {
            delta ??= ((o - i) % 65536 + 65536) % 65536;
            if ((i + delta.Value) % 65536 != o)
            {
                format = 2;
                break;
            }
        }
        if (delta is null) format = 2;
        var sorted = ids.Zip(mapping).OrderBy(p => p.First.In).ThenBy(p => p.First.Out)
            .ThenBy(p => p.Second.In, StringComparer.Ordinal).ThenBy(p => p.Second.Out, StringComparer.Ordinal).ToList();
        writer.U16(format);
        writer.Table("Coverage", new Coverage([.. sorted.Select(p => p.Second.In)]), glyphs);
        if (format == 1)
        {
            writer.U16(delta!.Value);
        }
        else
        {
            writer.U16(sorted.Count);
            writer.GlyphArray(sorted.Select(p => p.Second.Out), glyphs);
        }
    }
}

internal sealed class MultipleSubst(IReadOnlyDictionary<string, IReadOnlyList<string>> mapping) : Subtable
{
    public override int LookupType => 2;

    public override int MaxContext => 1;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        var covered = mapping.Keys.OrderBy(g => glyphs[g]).ToList();
        writer.U16(1);
        writer.Table("Coverage", new Coverage(covered), glyphs);
        writer.U16(covered.Count);
        writer.Tables("Sequence", covered.Select(g => new GlyphList(mapping[g])), glyphs);
    }
}

/// <summary>A count and its glyphs: a Sequence, or an AlternateSet.</summary>
internal sealed class GlyphList(IReadOnlyList<string> glyphList) : LayoutTable
{
    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(glyphList.Count);
        writer.GlyphArray(glyphList, glyphs);
    }
}

internal sealed class AlternateSubst(IReadOnlyDictionary<string, IReadOnlyList<string>> alternates) : Subtable
{
    public override int LookupType => 3;

    public override int MaxContext => 1;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        var covered = alternates.Keys.OrderBy(g => glyphs[g]).ThenBy(g => g, StringComparer.Ordinal).ToList();
        writer.SortCoverageLast = true;
        writer.U16(1);
        writer.Table("Coverage", new Coverage(covered), glyphs);
        writer.U16(covered.Count);
        writer.Tables("AlternateSet", covered.Select(g => new GlyphList(alternates[g])), glyphs);
    }
}

/// <summary>A ligature: the components after the first, and the glyph they make.</summary>
internal sealed record Ligature(IReadOnlyList<string> Components, string Glyph);

internal sealed class LigatureSubst(IReadOnlyDictionary<string, List<Ligature>> ligatures) : Subtable
{
    public override int LookupType => 4;

    public override int MaxContext => ligatures.Values.SelectMany(l => l).Select(l => l.Components.Count + 1).DefaultIfEmpty(0).Max();

    /// <summary>Ligatures by their components (first one included), longest first, the rest in the order given.</summary>
    public static LigatureSubst Of(IEnumerable<(IReadOnlyList<string> Components, string Glyph)> ligatures)
    {
        var sets = new Dictionary<string, List<Ligature>>(StringComparer.Ordinal);
        foreach (var (components, glyph) in ligatures.OrderBy(l => -l.Components.Count))
        {
            if (!sets.TryGetValue(components[0], out var set)) sets[components[0]] = set = [];
            set.Add(new Ligature([.. components.Skip(1)], glyph));
        }
        return new LigatureSubst(sets);
    }

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        var covered = ligatures.Keys.OrderBy(g => glyphs[g]).ToList();
        writer.SortCoverageLast = true;
        writer.U16(1);
        writer.Table("Coverage", new Coverage(covered), glyphs);
        writer.U16(covered.Count);
        writer.Tables("LigatureSet", covered.Select(g => new LigatureSet(ligatures[g])), glyphs);
    }

    private sealed class LigatureSet(List<Ligature> set) : LayoutTable
    {
        public override void Write(TableWriter writer, GlyphMap glyphs)
        {
            writer.U16(set.Count);
            writer.Tables("Ligature", set.Select(l => new LigatureTable(l)), glyphs);
        }
    }

    private sealed class LigatureTable(Ligature ligature) : LayoutTable
    {
        public override void Write(TableWriter writer, GlyphMap glyphs)
        {
            writer.Glyph(ligature.Glyph, glyphs);
            writer.U16(ligature.Components.Count + 1);
            writer.GlyphArray(ligature.Components, glyphs);
        }
    }
}

internal sealed class ReverseChainSingleSubst(
    IReadOnlyList<string> covered, IReadOnlyList<Coverage> backtrack, IReadOnlyList<Coverage> lookAhead, IReadOnlyList<string> substitutes) : Subtable
{
    public override int LookupType => 8;

    public override int MaxContext => 1 + lookAhead.Count;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(1);
        writer.Table("Coverage", new Coverage(covered), glyphs);
        writer.U16(backtrack.Count);
        writer.Tables("BacktrackCoverage", backtrack, glyphs);
        writer.U16(lookAhead.Count);
        writer.Tables("LookAheadCoverage", lookAhead, glyphs);
        writer.U16(substitutes.Count);
        writer.GlyphArray(substitutes, glyphs);
    }
}

/// <summary>A nested lookup of a contextual rule: at which glyph of the input, which lookup.</summary>
internal readonly record struct LookupRecord(int SequenceIndex, int LookupIndex);

/// <summary>
/// A rule of a contextual subtable of format 1 (glyphs) or 2 (classes): backtrack, input after the first and look
/// ahead, as glyph ids or classes; the backtrack and look ahead only when chaining.
/// </summary>
internal sealed record ContextRule(IReadOnlyList<int> Backtrack, int InputCount, IReadOnlyList<int> Input, IReadOnlyList<int> LookAhead, IReadOnlyList<LookupRecord> Lookups);

/// <summary>
/// The contextual subtables, GSUB 5 and 6 and GPOS 7 and 8, in each of their three formats; the field names differ
/// between substitution and positioning, and with chaining.
/// </summary>
internal abstract class ContextSubtable(bool gpos, bool chaining) : Subtable
{
    protected bool Gpos { get; } = gpos;

    protected bool Chaining { get; } = chaining;

    public override int LookupType => (Gpos ? 7 : 5) + (Chaining ? 1 : 0);

    protected string Chain => Chaining ? "Chain" : "";

    /// <summary>"Sub" or "Pos", as fontTools names the rule tables.</summary>
    protected string Kind => Gpos ? "Pos" : "Sub";

    private void WriteRule(TableWriter writer, ContextRule rule)
    {
        if (Chaining)
        {
            writer.U16(rule.Backtrack.Count);
            writer.U16Array(rule.Backtrack);
            writer.U16(rule.InputCount);
            writer.U16Array(rule.Input);
            writer.U16(rule.LookAhead.Count);
            writer.U16Array(rule.LookAhead);
            writer.U16(rule.Lookups.Count);
        }
        else
        {
            writer.U16(rule.InputCount);
            writer.U16(rule.Lookups.Count);
            writer.U16Array(rule.Input);
        }
        WriteLookups(writer, rule.Lookups);
    }

    protected static void WriteLookups(TableWriter writer, IReadOnlyList<LookupRecord> lookups)
    {
        foreach (var record in lookups)
        {
            writer.U16(record.SequenceIndex);
            writer.U16(record.LookupIndex);
        }
    }

    protected static int RuleContext(ContextRule rule, bool chaining) => chaining ? rule.InputCount + rule.LookAhead.Count : rule.InputCount;

    protected sealed class RuleSet(ContextSubtable owner, IReadOnlyList<ContextRule> rules, bool classes) : LayoutTable
    {
        public IReadOnlyList<ContextRule> Rules { get; } = rules;

        public override void Write(TableWriter writer, GlyphMap glyphs)
        {
            writer.U16(Rules.Count);
            var name = $"{owner.Chain}{owner.Kind}{(classes ? "Class" : "")}Rule";
            writer.Tables(name, Rules.Select(r => new RuleTable(owner, r)), glyphs);
        }
    }

    private sealed class RuleTable(ContextSubtable owner, ContextRule rule) : LayoutTable
    {
        public override void Write(TableWriter writer, GlyphMap glyphs) => owner.WriteRule(writer, rule);
    }
}

/// <summary>Format 1: rules of glyphs, in sets by their first glyph, in the order of the coverage.</summary>
internal sealed class ContextFormat1(bool gpos, bool chaining, Coverage coverage, IReadOnlyList<IReadOnlyList<ContextRule>> ruleSets) : ContextSubtable(gpos, chaining)
{
    public override int MaxContext => ruleSets.SelectMany(s => s).Select(r => RuleContext(r, Chaining)).DefaultIfEmpty(0).Max();

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(1);
        writer.Table("Coverage", coverage, glyphs);
        writer.U16(ruleSets.Count);
        writer.Tables($"{Chain}{Kind}RuleSet", ruleSets.Select(s => new RuleSet(this, s, false)), glyphs);
    }
}

/// <summary>Format 2: rules of classes, in sets by their first class (a set with no rules is a null offset).</summary>
internal sealed class ContextFormat2(
    bool gpos, bool chaining, Coverage coverage, ClassDef? backtrackClasses, ClassDef inputClasses, ClassDef? lookAheadClasses,
    IReadOnlyList<IReadOnlyList<ContextRule>?> classSets) : ContextSubtable(gpos, chaining)
{
    public override int MaxContext => classSets.Where(s => s is not null).SelectMany(s => s!).Select(r => RuleContext(r, Chaining)).DefaultIfEmpty(0).Max();

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(2);
        writer.Table("Coverage", coverage, glyphs);
        if (Chaining)
        {
            writer.Table("BacktrackClassDef", backtrackClasses, glyphs);
            writer.Table("InputClassDef", inputClasses, glyphs);
            writer.Table("LookAheadClassDef", lookAheadClasses, glyphs);
        }
        else
        {
            writer.Table("ClassDef", inputClasses, glyphs);
        }
        writer.U16(classSets.Count);
        writer.Tables($"{Chain}{Kind}ClassSet", classSets.Select(s => s is null ? null : new RuleSet(this, s, true)), glyphs);
    }
}

/// <summary>Format 3: one rule of coverages.</summary>
internal sealed class ContextFormat3(
    bool gpos, bool chaining, IReadOnlyList<Coverage> backtrack, IReadOnlyList<Coverage> input, IReadOnlyList<Coverage> lookAhead,
    IReadOnlyList<LookupRecord> lookups) : ContextSubtable(gpos, chaining)
{
    public override int MaxContext => Chaining ? input.Count + lookAhead.Count : input.Count;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(3);
        if (Chaining)
        {
            writer.U16(backtrack.Count);
            writer.Tables("BacktrackCoverage", backtrack, glyphs);
            writer.U16(input.Count);
            writer.Tables("InputCoverage", input, glyphs);
            writer.U16(lookAhead.Count);
            writer.Tables("LookAheadCoverage", lookAhead, glyphs);
            writer.U16(lookups.Count);
        }
        else
        {
            writer.U16(input.Count);
            writer.U16(lookups.Count);
            writer.Tables("Coverage", input, glyphs);
        }
        WriteLookups(writer, lookups);
    }
}

internal sealed class SinglePos(Coverage coverage, int valueFormat, IReadOnlyList<ValueRecord> values, bool format1) : Subtable
{
    public Coverage Coverage { get; } = coverage;

    public override int LookupType => 1;

    public override int MaxContext => 1;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(format1 ? 1 : 2);
        writer.Table("Coverage", Coverage, glyphs);
        writer.U16(valueFormat);
        if (format1)
        {
            ValueRecord.Write(writer, valueFormat != 0 ? values[0] : null, valueFormat);
            return;
        }
        writer.U16(values.Count);
        foreach (var value in values) ValueRecord.Write(writer, value, valueFormat);
    }
}

/// <summary>A pair of a PairPos format 1: the second glyph and the two values.</summary>
internal sealed record PairValue(string Second, ValueRecord? Value1, ValueRecord? Value2);

internal sealed class PairPosFormat1(Coverage coverage, int valueFormat1, int valueFormat2, IReadOnlyList<IReadOnlyList<PairValue>> pairSets) : Subtable
{
    public override int LookupType => 2;

    public override int MaxContext => 2;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(1);
        writer.Table("Coverage", coverage, glyphs);
        writer.U16(valueFormat1);
        writer.U16(valueFormat2);
        writer.U16(pairSets.Count);
        writer.Tables("PairSet", pairSets.Select(s => new PairSet(s, valueFormat1, valueFormat2)), glyphs);
    }

    private sealed class PairSet(IReadOnlyList<PairValue> pairs, int valueFormat1, int valueFormat2) : LayoutTable
    {
        public override void Write(TableWriter writer, GlyphMap glyphs)
        {
            writer.U16(pairs.Count);
            foreach (var pair in pairs)
            {
                writer.Glyph(pair.Second, glyphs);
                ValueRecord.Write(writer, pair.Value1, valueFormat1);
                ValueRecord.Write(writer, pair.Value2, valueFormat2);
            }
        }
    }
}

internal sealed class PairPosFormat2(
    Coverage coverage, int valueFormat1, int valueFormat2, ClassDef classes1, ClassDef classes2,
    IReadOnlyList<IReadOnlyList<(ValueRecord? Value1, ValueRecord? Value2)>> records) : Subtable
{
    public override int LookupType => 2;

    public override int MaxContext => 2;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(2);
        writer.Table("Coverage", coverage, glyphs);
        writer.U16(valueFormat1);
        writer.U16(valueFormat2);
        writer.Table("ClassDef1", classes1, glyphs);
        writer.Table("ClassDef2", classes2, glyphs);
        writer.U16(records.Count);
        writer.U16(records.Count > 0 ? records[0].Count : 0);
        foreach (var row in records)
        {
            foreach (var (value1, value2) in row)
            {
                ValueRecord.Write(writer, value1, valueFormat1);
                ValueRecord.Write(writer, value2, valueFormat2);
            }
        }
    }
}

internal sealed class CursivePos(Coverage coverage, IReadOnlyList<(Anchor? Entry, Anchor? Exit)> records) : Subtable
{
    public override int LookupType => 3;

    public override int MaxContext => 0;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(1);
        writer.Table("Coverage", coverage, glyphs);
        writer.U16(records.Count);
        foreach (var (entry, exit) in records)
        {
            writer.Table("EntryAnchor", AnchorTable.Of(entry), glyphs);
            writer.Table("ExitAnchor", AnchorTable.Of(exit), glyphs);
        }
    }
}

/// <summary>A MarkArray: each mark's class and anchor, by the mark coverage.</summary>
internal sealed class MarkArray(IReadOnlyList<(int Class, Anchor Anchor)> marks) : LayoutTable
{
    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(marks.Count);
        foreach (var (cls, anchor) in marks)
        {
            writer.U16(cls);
            writer.Table("MarkAnchor", new AnchorTable(anchor), glyphs);
        }
    }
}

/// <summary>An array of records, each an anchor (or none) per mark class: a BaseArray or a Mark2Array.</summary>
internal sealed class AnchorRecords(string anchorName, IReadOnlyList<IReadOnlyList<Anchor?>> records) : LayoutTable
{
    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(records.Count);
        foreach (var record in records) writer.Tables(anchorName, record.Select(AnchorTable.Of), glyphs);
    }
}

/// <summary>Mark to base (GPOS 4) or mark to mark (GPOS 6), which have the same fields.</summary>
internal sealed class MarkAttachPos(
    bool markToMark, Coverage markCoverage, Coverage baseCoverage, int classCount, MarkArray marks, IReadOnlyList<IReadOnlyList<Anchor?>> bases) : Subtable
{
    public override int LookupType => markToMark ? 6 : 4;

    public override int MaxContext => 0;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(1);
        writer.Table(markToMark ? "Mark1Coverage" : "MarkCoverage", markCoverage, glyphs);
        writer.Table(markToMark ? "Mark2Coverage" : "BaseCoverage", baseCoverage, glyphs);
        // A count fontTools fills in from the records that repeat it, so zero when there are none.
        writer.U16(bases.Count > 0 ? classCount : 0);
        writer.Table(markToMark ? "Mark1Array" : "MarkArray", marks, glyphs);
        writer.Table(markToMark ? "Mark2Array" : "BaseArray", new AnchorRecords(markToMark ? "Mark2Anchor" : "BaseAnchor", bases), glyphs);
    }
}

internal sealed class MarkLigPos(
    Coverage markCoverage, Coverage ligatureCoverage, int classCount, MarkArray marks, IReadOnlyList<IReadOnlyList<IReadOnlyList<Anchor?>>> ligatures) : Subtable
{
    public override int LookupType => 5;

    public override int MaxContext => 0;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(1);
        writer.Table("MarkCoverage", markCoverage, glyphs);
        writer.Table("LigatureCoverage", ligatureCoverage, glyphs);
        writer.U16(ligatures.Any(l => l.Count > 0) ? classCount : 0);
        writer.Table("MarkArray", marks, glyphs);
        writer.Table("LigatureArray", new LigatureArray(ligatures), glyphs);
    }

    private sealed class LigatureArray(IReadOnlyList<IReadOnlyList<IReadOnlyList<Anchor?>>> ligatures) : LayoutTable
    {
        public override void Write(TableWriter writer, GlyphMap glyphs)
        {
            writer.U16(ligatures.Count);
            writer.Tables("LigatureAttach", ligatures.Select(l => new AnchorRecords("LigatureAnchor", l)), glyphs);
        }
    }
}

/// <summary>A language system: the required feature (0xFFFF for none) and the others, by index.</summary>
internal sealed class LangSys(int requiredFeature, IReadOnlyList<int> features) : LayoutTable
{
    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.NullOffset();
        writer.U16(requiredFeature);
        writer.U16(features.Count);
        writer.U16Array(features);
    }
}

internal sealed record ScriptRecord(string Tag, LangSys? DefaultLangSys, IReadOnlyList<(string Tag, LangSys LangSys)> LangSys);

internal sealed record FeatureRecord(string Tag, IReadOnlyList<int> Lookups);

/// <summary>GSUB or GPOS, version 1.0.</summary>
internal sealed class LayoutHeader(IReadOnlyList<ScriptRecord> scripts, IReadOnlyList<FeatureRecord> features, IReadOnlyList<Lookup> lookups) : LayoutTable
{
    public IReadOnlyList<ScriptRecord> Scripts { get; } = scripts;

    public IReadOnlyList<FeatureRecord> Features { get; } = features;

    public IReadOnlyList<Lookup> Lookups { get; } = lookups;

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.DontShare = true;
        writer.U32(0x00010000);
        writer.Table("ScriptList", new Records(w =>
        {
            w.U16(Scripts.Count);
            foreach (var script in Scripts)
            {
                w.Tag(script.Tag);
                w.Table("Script", new Records(s =>
                {
                    s.Table("DefaultLangSys", script.DefaultLangSys, glyphs);
                    s.U16(script.LangSys.Count);
                    foreach (var (tag, langSys) in script.LangSys)
                    {
                        s.Tag(tag);
                        s.Table("LangSys", langSys, glyphs);
                    }
                }), glyphs);
            }
        }), glyphs);
        writer.Table("FeatureList", new Records(w =>
        {
            w.U16(Features.Count);
            foreach (var feature in Features)
            {
                w.Tag(feature.Tag);
                w.Table("Feature", new Records(f =>
                {
                    f.NullOffset();
                    f.U16(feature.Lookups.Count);
                    f.U16Array(feature.Lookups);
                }), glyphs);
            }
        }), glyphs);
        writer.Table("LookupList", new Records(w =>
        {
            w.U16(Lookups.Count);
            w.Tables("Lookup", Lookups, glyphs);
        }), glyphs);
    }

    /// <summary>A table written by a function.</summary>
    private sealed class Records(Action<TableWriter> write) : LayoutTable
    {
        public override void Write(TableWriter writer, GlyphMap glyphs) => write(writer);
    }
}

/// <summary>GDEF with glyph classes, mark attachment classes and mark glyph sets (attachment points and carets aren't supported).</summary>
internal sealed class Gdef(ClassDef? glyphClasses, ClassDef? markAttachClasses, IReadOnlyList<Coverage> markGlyphSets) : LayoutTable
{
    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U32(markGlyphSets.Count > 0 ? 0x00010002 : 0x00010000);
        writer.Table("GlyphClassDef", glyphClasses, glyphs);
        writer.NullOffset();
        writer.NullOffset();
        writer.Table("MarkAttachClassDef", markAttachClasses, glyphs);
        if (markGlyphSets.Count > 0) writer.Table("MarkGlyphSetsDef", new MarkGlyphSets(markGlyphSets), glyphs);
    }

    private sealed class MarkGlyphSets(IReadOnlyList<Coverage> sets) : LayoutTable
    {
        public override void Write(TableWriter writer, GlyphMap glyphs)
        {
            writer.U16(1);
            writer.U16(sets.Count);
            writer.Tables("Coverage", sets, glyphs, 4);
        }
    }
}
