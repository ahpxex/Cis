namespace Cis.Generators.OpenType.Layout;

/// <summary>
/// Gathers the rules of one lookup and builds it, as the lookup builders of fontTools 4.63's <c>otlLib/builder.py</c>
/// do: which subtables, in which formats and order, with which records first.
/// </summary>
internal abstract class LookupBuilder(GlyphMap glyphs, bool gpos)
{
    protected GlyphMap Glyphs { get; } = glyphs;

    public bool Gpos { get; } = gpos;

    public int LookupFlag { get; set; }

    public int? MarkFilterSet { get; set; }

    public bool Extension { get; set; }

    /// <summary>The lookup's index in its table, once the table is made.</summary>
    public int? LookupIndex { get; set; }

    /// <summary>The builders that build this one's rules: itself, or for substitutions of any type, one by type.</summary>
    public virtual IReadOnlyList<LookupBuilder>? Promote(bool named) => [this];

    /// <summary>GDEF classes the rules imply, for a font that doesn't say: 1 base, 2 ligature, 3 mark.</summary>
    public virtual IEnumerable<(string Glyph, int Class)> InferGlyphClasses() => [];

    public abstract Lookup Build();

    /// <summary>
    /// The lookup of <paramref name="subtables"/> with this builder's flags, each subtable in an extension one when the
    /// builder says so (<c>buildLookup</c>).
    /// </summary>
    protected Lookup BuildLookup(IReadOnlyList<Subtable> subtables)
    {
        if (subtables.Count == 0) throw new GeneratorException("a lookup without subtables");
        var type = subtables[0].LookupType;
        if (subtables.Any(s => s.LookupType != type)) throw new GeneratorException("subtables of different types in a lookup");
        if (Extension)
        {
            subtables = [.. subtables.Select(s => new ExtensionSubtable(Gpos, s))];
            type = Gpos ? 9 : 7;
        }
        var flag = LookupFlag;
        if (MarkFilterSet is not null) flag |= 0x10;
        else if ((flag & 0x10) != 0) throw new GeneratorException("UseMarkFilteringSet without a set");
        return new Lookup(type, flag, subtables, MarkFilterSet);
    }

    /// <summary>
    /// The ids of the mark classes of <paramref name="marks"/>, in the order the marks first use them, the marks by id
    /// (<c>buildMarkClasses_</c>).
    /// </summary>
    protected Dictionary<string, int> MarkClasses(IReadOnlyDictionary<string, (string Class, Anchor Anchor)> marks)
    {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var mark in marks.Keys.OrderBy(m => Glyphs[m]))
        {
            ids.TryAdd(marks[mark].Class, ids.Count);
        }
        return ids;
    }

    protected MarkArray MarkArray(IReadOnlyDictionary<string, (int Class, Anchor Anchor)> marks) =>
        new([.. marks.Keys.OrderBy(m => Glyphs[m]).Select(m => marks[m])]);
}

internal sealed class SingleSubstBuilder(GlyphMap glyphs) : LookupBuilder(glyphs, false)
{
    public OrderedDictionary<string, string> Mapping { get; } = new(StringComparer.Ordinal);

    public override Lookup Build() => BuildLookup([new SingleSubst([.. Mapping.Select(m => (m.Key, m.Value))])]);
}

internal sealed class MultipleSubstBuilder(GlyphMap glyphs) : LookupBuilder(glyphs, false)
{
    public OrderedDictionary<string, IReadOnlyList<string>> Mapping { get; } = new(StringComparer.Ordinal);

    public override Lookup Build() => BuildLookup([new MultipleSubst(Mapping.ToDictionary(StringComparer.Ordinal))]);
}

internal sealed class AlternateSubstBuilder(GlyphMap glyphs) : LookupBuilder(glyphs, false)
{
    public OrderedDictionary<string, IReadOnlyList<string>> Alternates { get; } = new(StringComparer.Ordinal);

    public override Lookup Build() => BuildLookup([new AlternateSubst(Alternates.ToDictionary(StringComparer.Ordinal))]);
}

internal sealed class LigatureSubstBuilder(GlyphMap glyphs) : LookupBuilder(glyphs, false)
{
    /// <summary>Ligatures by their components joined with spaces.</summary>
    public OrderedDictionary<string, (IReadOnlyList<string> Components, string Glyph)> Ligatures { get; } = new(StringComparer.Ordinal);

    public void Add(IReadOnlyList<string> components, string glyph) => Ligatures[string.Join(' ', components)] = (components, glyph);

    public string? Get(IReadOnlyList<string> components) => Ligatures.TryGetValue(string.Join(' ', components), out var l) ? l.Glyph : null;

    public override Lookup Build() => BuildLookup([LigatureSubst.Of(Ligatures.Values)]);
}

/// <summary>
/// Substitutions of single glyphs and sequences, whose lookup type is settled when the table is made: single,
/// multiple or ligature, and of more than one only outside a named lookup (<c>AnySubstBuilder</c>).
/// </summary>
internal sealed class AnySubstBuilder(GlyphMap glyphs) : LookupBuilder(glyphs, false)
{
    public OrderedDictionary<string, (IReadOnlyList<string> Input, IReadOnlyList<string> Output)> Mapping { get; } = new(StringComparer.Ordinal);

    public static string Key(IReadOnlyList<string> input) => string.Join(' ', input);

    public bool CanAdd(IEnumerable<(IReadOnlyList<string> Input, IReadOnlyList<string> Output)> mapping)
    {
        var list = mapping.ToList();
        var isMulti = list.Any(m => m.Output.Count > 1);
        var isLiga = list.Any(m => m.Input.Count > 1);
        var hasMulti = Mapping.Values.Any(m => m.Output.Count > 1);
        var hasLiga = Mapping.Values.Any(m => m.Input.Count > 1);
        return !(hasMulti && isLiga) && !(hasLiga && isMulti);
    }

    public override IReadOnlyList<LookupBuilder>? Promote(bool named)
    {
        var kinds = Mapping.Values.Select(m => m.Input.Count == 1 ? m.Output.Count == 1 ? 1 : 2 : m.Output.Count == 1 ? 4 : throw new GeneratorException("a substitution of a sequence by a sequence")).ToList();
        var hasMultiple = kinds.Contains(2);
        var hasLigature = kinds.Contains(4);
        List<LookupBuilder> result = [];
        if (hasMultiple && hasLigature)
        {
            if (named) return null;
            LookupBuilder? current = null;
            var currentKind = 0;
            foreach (var (kind, entry) in kinds.Zip(Mapping.Values))
            {
                if (current is null || currentKind != kind)
                {
                    current = Create(kind);
                    currentKind = kind;
                    result.Add(current);
                }
                AddTo(current, entry);
            }
        }
        else
        {
            var kind = hasMultiple ? 2 : hasLigature ? 4 : 1;
            var builder = Create(kind);
            foreach (var entry in Mapping.Values) AddTo(builder, entry);
            result.Add(builder);
        }
        foreach (var builder in result)
        {
            builder.Extension = Extension;
            builder.LookupFlag = LookupFlag;
            builder.MarkFilterSet = MarkFilterSet;
        }
        return result;
    }

    public override Lookup Build() => throw new GeneratorException("an any-substitution lookup is built by type");

    private LookupBuilder Create(int kind) => kind switch
    {
        1 => new SingleSubstBuilder(Glyphs),
        2 => new MultipleSubstBuilder(Glyphs),
        _ => new LigatureSubstBuilder(Glyphs),
    };

    private static void AddTo(LookupBuilder builder, (IReadOnlyList<string> Input, IReadOnlyList<string> Output) entry)
    {
        switch (builder)
        {
            case SingleSubstBuilder single:
                single.Mapping[entry.Input[0]] = entry.Output[0];
                break;
            case MultipleSubstBuilder multiple:
                multiple.Mapping[entry.Input[0]] = entry.Output;
                break;
            case LigatureSubstBuilder ligature:
                ligature.Add(entry.Input, entry.Output[0]);
                break;
        }
    }
}

/// <summary>
/// A rule of a contextual lookup: backtrack (in text order), input and look ahead, each position a set of glyphs; and
/// per input position the lookups to apply, either one builder or a list of them (or none).
/// </summary>
internal sealed class ContextualRule(IReadOnlyList<IReadOnlyList<string>> prefix, List<IReadOnlyList<string>> glyphs, IReadOnlyList<IReadOnlyList<string>> suffix, IReadOnlyList<object?> lookups)
{
    public IReadOnlyList<IReadOnlyList<string>> Prefix { get; } = prefix;

    public List<IReadOnlyList<string>> Glyphs { get; } = glyphs;

    public IReadOnlyList<IReadOnlyList<string>> Suffix { get; } = suffix;

    public IReadOnlyList<object?> Lookups { get; } = lookups;

    /// <summary>The builders the rule applies at each position, as a list, from one builder or a list of them.</summary>
    public static IReadOnlyList<LookupBuilder> At(object? slot) => slot switch
    {
        null => [],
        LookupBuilder builder => [builder],
        IReadOnlyList<LookupBuilder> builders => builders,
        _ => throw new GeneratorException("a lookup slot of an unknown kind"),
    };

    /// <summary>Equal sequences of glyph sets, each set compared as Python compares tuples (in order).</summary>
    public static bool SameSets(IReadOnlyList<IReadOnlyList<string>> a, IReadOnlyList<IReadOnlyList<string>> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.SequenceEqual(p.Second, StringComparer.Ordinal));

    /// <summary>Equal lookups as Python compares the lists: builders by identity, lists element for element.</summary>
    public static bool SameLookups(IReadOnlyList<object?> a, IReadOnlyList<object?> b) =>
        a.Count == b.Count && a.Zip(b).All(p => (p.First, p.Second) switch
        {
            (null, null) => true,
            (LookupBuilder x, LookupBuilder y) => ReferenceEquals(x, y),
            (IReadOnlyList<LookupBuilder> x, IReadOnlyList<LookupBuilder> y) => x.Count == y.Count && x.Zip(y).All(q => ReferenceEquals(q.First, q.Second)),
            _ => false,
        });
}

/// <summary>
/// A contextual lookup, GSUB 6 or GPOS 8 (5 or 7 when no rule has backtrack or look ahead, for positioning only with
/// fontTools' <c>WRITE_GPOS7</c>): each set of rules in the format of the three that compiles smallest
/// (<c>ChainContextualBuilder</c>).
/// </summary>
internal sealed class ChainContextBuilder(GlyphMap glyphs, bool gpos, bool writeGpos7) : LookupBuilder(glyphs, gpos)
{
    public List<ContextualRule> Rules { get; } = [];

    public override Lookup Build()
    {
        List<Subtable> subtables = [];
        var chaining = Rules.Any(r => r.Prefix.Count > 0 || r.Suffix.Count > 0);
        if (Gpos && !writeGpos7) chaining = true;
        if (Rules.Count > 0)
        {
            List<List<Subtable>> candidates = [];
            if (!Rules.Any(r => r.Prefix.Concat(r.Glyphs).Concat(r.Suffix).Any(set => set.Count > 1)))
                candidates.Add([Format1(chaining)]);
            if (Format2(chaining) is { } format2) candidates.Add([format2]);
            candidates.Add([.. Rules.Select(r => Format3(r, chaining))]);
            List<Subtable>? winner = null;
            var smallest = int.MaxValue;
            foreach (var candidate in candidates)
            {
                var size = BuildLookup(candidate).Compile(Glyphs).Length;
                if (size < smallest)
                {
                    smallest = size;
                    winner = candidate;
                }
            }
            subtables.AddRange(winner!);
        }
        return BuildLookup(subtables);
    }

    private ContextFormat1 Format1(bool chaining)
    {
        var byFirst = new Dictionary<string, List<ContextRule>>(StringComparer.Ordinal);
        foreach (var rule in Rules)
        {
            var record = new ContextRule(
                chaining ? [.. rule.Prefix.Reverse().Select(p => Glyphs[p[0]])] : [],
                rule.Glyphs.Count,
                [.. rule.Glyphs.Skip(1).Select(g => Glyphs[g[0]])],
                chaining ? [.. rule.Suffix.Select(s => Glyphs[s[0]])] : [],
                LookupRecords(rule));
            var first = rule.Glyphs[0][0];
            if (!byFirst.TryGetValue(first, out var set)) byFirst[first] = set = [];
            set.Add(record);
        }
        var coverage = Coverage.Of(byFirst.Keys, Glyphs);
        return new ContextFormat1(Gpos, chaining, coverage, [.. coverage.Glyphs.Select(g => byFirst[g])]);
    }

    private ContextFormat2? Format2(bool chaining)
    {
        var backtrack = ClassesOf(Rules.Select(r => r.Prefix));
        var input = ClassesOf(Rules.Select(r => (IReadOnlyList<IReadOnlyList<string>>)r.Glyphs));
        var lookAhead = ClassesOf(Rules.Select(r => r.Suffix));
        if (backtrack is null || input is null || lookAhead is null) return null;
        var backtrackClasses = backtrack.Build();
        var inputClasses = input.Build();
        var lookAheadClasses = lookAhead.Build();
        var classSets = input.Classes().Select(_ => new List<ContextRule>()).ToList();
        HashSet<string> covered = new(StringComparer.Ordinal);
        foreach (var rule in Rules)
        {
            var record = new ContextRule(
                chaining ? [.. rule.Prefix.Reverse().Select(p => backtrackClasses.Classes.GetValueOrDefault(p[0]))] : [],
                rule.Glyphs.Count,
                [.. rule.Glyphs.Skip(1).Select(g => inputClasses.Classes.GetValueOrDefault(g[0]))],
                chaining ? [.. rule.Suffix.Select(s => lookAheadClasses.Classes.GetValueOrDefault(s[0]))] : [],
                LookupRecords(rule));
            classSets[inputClasses.Classes.GetValueOrDefault(rule.Glyphs[0][0])].Add(record);
            covered.UnionWith(rule.Glyphs[0]);
        }
        return new ContextFormat2(
            Gpos, chaining, Coverage.Of(covered, Glyphs),
            chaining ? backtrackClasses : null, inputClasses, chaining ? lookAheadClasses : null,
            [.. classSets.Select(s => s.Count == 0 ? null : (IReadOnlyList<ContextRule>)s)]);
    }

    private ContextFormat3 Format3(ContextualRule rule, bool chaining) => new(
        Gpos, chaining,
        chaining ? [.. rule.Prefix.Reverse().Select(p => Coverage.Of(p, Glyphs))] : [],
        [.. rule.Glyphs.Select(g => Coverage.Of(g, Glyphs))],
        chaining ? [.. rule.Suffix.Select(s => Coverage.Of(s, Glyphs))] : [],
        LookupRecords(rule));

    /// <summary>One class definition for a position of all the rules, unless a glyph would be in two classes.</summary>
    private static ClassDefBuilder? ClassesOf(IEnumerable<IReadOnlyList<IReadOnlyList<string>>> context)
    {
        var builder = new ClassDefBuilder(useClass0: false);
        foreach (var position in context)
        {
            foreach (var set in position)
            {
                if (!builder.CanAdd(set)) return null;
                builder.Add(set);
            }
        }
        return builder;
    }

    private static List<LookupRecord> LookupRecords(ContextualRule rule)
    {
        List<LookupRecord> records = [];
        for (var i = 0; i < rule.Lookups.Count; i++)
        {
            foreach (var lookup in ContextualRule.At(rule.Lookups[i]))
                records.Add(new LookupRecord(i, lookup.LookupIndex ?? throw new GeneratorException("a nested lookup of the other table")));
        }
        return records;
    }
}

internal sealed class ReverseChainSingleSubstBuilder(GlyphMap glyphs) : LookupBuilder(glyphs, false)
{
    public List<(IReadOnlyList<IReadOnlyList<string>> Prefix, IReadOnlyList<IReadOnlyList<string>> Suffix, IReadOnlyList<(string In, string Out)> Mapping)> Rules { get; } = [];

    public override Lookup Build() => BuildLookup([.. Rules.Select(rule =>
    {
        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (i, o) in rule.Mapping) mapping[i] = o;
        var covered = Glyphs.Sorted(mapping.Keys);
        return (Subtable)new ReverseChainSingleSubst(
            covered,
            [.. rule.Prefix.Reverse().Select(p => Coverage.Of(p, Glyphs))],
            [.. rule.Suffix.Select(s => Coverage.Of(s, Glyphs))],
            [.. covered.Select(g => mapping[g])]);
    })]);
}

internal sealed class SinglePosBuilder(GlyphMap glyphs) : LookupBuilder(glyphs, true)
{
    public OrderedDictionary<string, ValueRecord> Mapping { get; } = new(StringComparer.Ordinal);

    public bool CanAdd(string glyph, ValueRecord value) => !Mapping.TryGetValue(glyph, out var current) || current == value;

    public void Add(string glyph, ValueRecord value)
    {
        if (!CanAdd(glyph, value)) throw new GeneratorException($"a different position for {glyph} already");
        Mapping[glyph] = value;
    }

    /// <summary>
    /// The subtables, as <c>buildSinglePos</c> makes them: format 1 for a value many glyphs share, format 2 for values
    /// of the same fields, format 1 for each of the rest; the biggest first.
    /// </summary>
    public override Lookup Build()
    {
        var coverages = new OrderedDictionary<ValueRecord, List<string>>();
        // The keys of each format, once per glyph, as fontTools appends them: two glyphs sharing a value count twice.
        var masks = new OrderedDictionary<int, List<ValueRecord>>();
        foreach (var (glyph, value) in Mapping)
        {
            if (!coverages.TryGetValue(value, out var list)) coverages[value] = list = [];
            list.Add(glyph);
            if (!masks.TryGetValue(value.Format, out var keys)) masks[value.Format] = keys = [];
            keys.Add(value);
        }
        List<SinglePos> result = [];
        HashSet<ValueRecord> handled = [];
        foreach (var (key, glyphList) in coverages)
        {
            if (glyphList.Count * FieldCount(key) > 5)
            {
                result.Add(Subtable([.. glyphList.Select(g => (g, key))]));
                handled.Add(key);
            }
        }
        foreach (var (_, keys) in masks)
        {
            var format2 = keys.Where(k => !handled.Contains(k)).ToList();
            if (format2.Count > 1)
            {
                var mapping = new OrderedDictionary<string, ValueRecord>(StringComparer.Ordinal);
                foreach (var key in format2)
                {
                    foreach (var glyph in coverages[key]) mapping[glyph] = key;
                }
                result.Add(Subtable([.. mapping.Select(m => (m.Key, m.Value))]));
                handled.UnionWith(format2);
            }
        }
        foreach (var (key, glyphList) in coverages)
        {
            // As fontTools: of a value left with more than one glyph, only the last glyph's subtable is kept.
            if (!handled.Contains(key)) result.Add(Subtable([(glyphList[^1], key)]));
        }
        return BuildLookup([.. result.OrderBy(s => -s.Coverage.Glyphs.Count).ThenBy(s => Glyphs[s.Coverage.Glyphs[0]])]);
    }

    private static int FieldCount(ValueRecord value) => int.PopCount(value.Format);

    private SinglePos Subtable(IReadOnlyList<(string Glyph, ValueRecord Value)> values)
    {
        var byGlyph = values.ToDictionary(v => v.Glyph, v => v.Value, StringComparer.Ordinal);
        var coverage = Coverage.Of(byGlyph.Keys, Glyphs);
        var format = values.Aggregate(0, (f, v) => f | v.Value.Format);
        var records = coverage.Glyphs.Select(g => byGlyph[g].WithFormat(format)).ToList();
        return records.All(r => r == records[0])
            ? new SinglePos(coverage, format, format != 0 ? [records[0]] : [], format1: true)
            : new SinglePos(coverage, format, records, format1: false);
    }
}

internal sealed class PairPosBuilder(GlyphMap glyphs) : LookupBuilder(glyphs, true)
{
    private readonly List<(IReadOnlyList<string> Class1, ValueRecord? Value1, IReadOnlyList<string> Class2, ValueRecord? Value2)> _classPairs = [];
    private readonly OrderedDictionary<(string, string), (ValueRecord? Value1, ValueRecord? Value2)> _glyphPairs = new();

    public void AddClassPair(IReadOnlyList<string> class1, ValueRecord? value1, IReadOnlyList<string> class2, ValueRecord? value2) =>
        _classPairs.Add((class1, value1, class2, value2));

    /// <summary>A pair of glyphs; the first value given for a pair stays.</summary>
    public void AddGlyphPair(string glyph1, ValueRecord? value1, string glyph2, ValueRecord? value2) =>
        _glyphPairs.TryAdd((glyph1, glyph2), (value1, value2));

    public override Lookup Build()
    {
        List<Subtable> subtables = [];
        var byFormats = new Dictionary<(int, int), OrderedDictionary<(string, string), (ValueRecord? Value1, ValueRecord? Value2)>>();
        foreach (var (pair, pairValues) in _glyphPairs)
        {
            var formats = (pairValues.Value1?.Format ?? 0, pairValues.Value2?.Format ?? 0);
            if (!byFormats.TryGetValue(formats, out var pairs)) byFormats[formats] = pairs = new();
            pairs[pair] = pairValues;
        }
        foreach (var ((format1, format2), pairs) in byFormats.OrderBy(p => p.Key.Item1).ThenBy(p => p.Key.Item2))
            subtables.Add(GlyphPairs(pairs, format1, format2));

        // ClassPairPosSubtableBuilder: pairs go into one subtable while their classes fit its class definitions.
        ClassDefBuilder? classes1 = null;
        ClassDefBuilder? classes2 = null;
        var values = new OrderedDictionary<(string, string), (IReadOnlyList<string> Class1, IReadOnlyList<string> Class2, ValueRecord? Value1, ValueRecord? Value2)>();
        foreach (var (class1, value1, class2, value2) in _classPairs)
        {
            if (classes1 is null || classes2 is null || !classes1.CanAdd(class1) || !classes2.CanAdd(class2))
            {
                if (values.Count > 0) subtables.Add(ClassPairs(values));
                classes1 = new ClassDefBuilder(useClass0: true);
                classes2 = new ClassDefBuilder(useClass0: false);
                values = new();
            }
            classes1.Add(class1);
            classes2.Add(class2);
            values[(ClassDefBuilder.Key(class1), ClassDefBuilder.Key(class2))] = (class1, class2, value1, value2);
        }
        if (classes1 is not null) subtables.Add(ClassPairs(values));
        return BuildLookup(subtables);
    }

    private PairPosFormat1 GlyphPairs(OrderedDictionary<(string, string), (ValueRecord? Value1, ValueRecord? Value2)> pairs, int format1, int format2)
    {
        var byFirst = new Dictionary<string, List<(string Second, ValueRecord? Value1, ValueRecord? Value2)>>(StringComparer.Ordinal);
        foreach (var ((first, second), (value1, value2)) in pairs)
        {
            if (!byFirst.TryGetValue(first, out var list)) byFirst[first] = list = [];
            list.Add((second, value1, value2));
        }
        var coverage = Coverage.Of(byFirst.Keys, Glyphs);
        return new PairPosFormat1(coverage, format1, format2, [.. coverage.Glyphs.Select(g => (IReadOnlyList<PairValue>)[.. byFirst[g]
            .OrderBy(p => Glyphs[p.Second])
            .Select(p => new PairValue(p.Second, format1 != 0 ? (p.Value1 ?? new()).WithFormat(format1) : null, format2 != 0 ? (p.Value2 ?? new()).WithFormat(format2) : null))])]);
    }

    /// <summary>A format 2 subtable of pairs of classes (<c>buildPairPosClassesSubtable</c>).</summary>
    private PairPosFormat2 ClassPairs(OrderedDictionary<(string, string), (IReadOnlyList<string> Class1, IReadOnlyList<string> Class2, ValueRecord? Value1, ValueRecord? Value2)> pairs)
    {
        HashSet<string> covered = new(StringComparer.Ordinal);
        var classes1 = new ClassDefBuilder(useClass0: true);
        var classes2 = new ClassDefBuilder(useClass0: false);
        foreach (var pair in pairs.Values.OrderBy(p => p.Class1, ClassDefBuilder.TupleOrder).ThenBy(p => p.Class2, ClassDefBuilder.TupleOrder))
        {
            covered.UnionWith(pair.Class1);
            classes1.Add(pair.Class1);
            classes2.Add(pair.Class2);
        }
        var format1 = pairs.Values.Aggregate(0, (f, p) => f | (p.Value1?.Format ?? 0));
        var format2 = pairs.Values.Aggregate(0, (f, p) => f | (p.Value2?.Format ?? 0));
        var rows = classes1.Classes().Select(c1 => (IReadOnlyList<(ValueRecord?, ValueRecord?)>)[.. classes2.Classes().Select(c2 =>
        {
            var found = pairs.TryGetValue((ClassDefBuilder.Key(c1), ClassDefBuilder.Key(c2)), out var p);
            var value1 = found ? p.Value1 : null;
            var value2 = found ? p.Value2 : null;
            return (format1 != 0 ? (value1 ?? new()).WithFormat(format1) : null, format2 != 0 ? (value2 ?? new()).WithFormat(format2) : null);
        })]).ToList();
        return new PairPosFormat2(Coverage.Of(covered, Glyphs), format1, format2, classes1.Build(), classes2.Build(), rows);
    }
}

internal sealed class CursivePosBuilder(GlyphMap glyphs) : LookupBuilder(glyphs, true)
{
    public OrderedDictionary<string, (Anchor? Entry, Anchor? Exit)> Attachments { get; } = new(StringComparer.Ordinal);

    public override Lookup Build()
    {
        var coverage = Coverage.Of(Attachments.Keys, Glyphs);
        return BuildLookup([new CursivePos(coverage, [.. coverage.Glyphs.Select(g => Attachments[g])])]);
    }
}

/// <summary>Mark to base, mark to ligature or mark to mark: the marks with their classes and anchors, and what they attach to.</summary>
internal sealed class MarkPosBuilder(GlyphMap glyphs, int lookupType) : LookupBuilder(glyphs, true)
{
    public int Type { get; } = lookupType;

    public OrderedDictionary<string, (string Class, Anchor Anchor)> Marks { get; } = new(StringComparer.Ordinal);

    /// <summary>Bases or base marks: each one's anchor by mark class.</summary>
    public OrderedDictionary<string, Dictionary<string, Anchor?>> Bases { get; } = new(StringComparer.Ordinal);

    /// <summary>Ligatures: per component, its anchors by mark class.</summary>
    public OrderedDictionary<string, IReadOnlyList<Dictionary<string, Anchor?>>> Ligatures { get; } = new(StringComparer.Ordinal);

    public override IEnumerable<(string Glyph, int Class)> InferGlyphClasses() =>
        (Type switch
        {
            4 => Bases.Keys.Select(g => (g, 1)),
            5 => Ligatures.Keys.Select(g => (g, 2)),
            _ => Bases.Keys.Select(g => (g, 3)),
        }).Concat(Marks.Keys.Select(g => (g, 3)));

    public override Lookup Build()
    {
        var classes = MarkClasses(Marks);
        var marks = Marks.ToDictionary(m => m.Key, m => (classes[m.Value.Class], m.Value.Anchor), StringComparer.Ordinal);
        var classCount = Type == 6 ? classes.Count : marks.Values.Max(m => m.Item1) + 1;
        var markCoverage = Coverage.Of(marks.Keys, Glyphs);
        if (Type == 5)
        {
            var ligatureCoverage = Coverage.Of(Ligatures.Keys, Glyphs);
            return BuildLookup([new MarkLigPos(markCoverage, ligatureCoverage, classCount, MarkArray(marks), [.. ligatureCoverage.Glyphs.Select(l =>
                (IReadOnlyList<IReadOnlyList<Anchor?>>)[.. Ligatures[l].Select(component => ByClass(component, classes, classCount))])])]);
        }
        var baseCoverage = Coverage.Of(Bases.Keys, Glyphs);
        return BuildLookup([new MarkAttachPos(Type == 6, markCoverage, baseCoverage, classCount, MarkArray(marks), [.. baseCoverage.Glyphs.Select(b => ByClass(Bases[b], classes, classCount))])]);
    }

    private static Anchor?[] ByClass(Dictionary<string, Anchor?> anchors, Dictionary<string, int> classes, int classCount)
    {
        var result = new Anchor?[classCount];
        foreach (var (cls, anchor) in anchors)
            result[classes.TryGetValue(cls, out var id) ? id : throw new GeneratorException($"mark class {cls} has no marks in the lookup")] = anchor;
        return result;
    }
}

/// <summary>
/// Glyph classes for a class definition: classes of glyphs (as sorted tuples), no glyph in two (<c>ClassDefBuilder</c>).
/// The classes are numbered biggest first, then in tuple order; class 0 is the first of them, or with
/// <c>useClass0</c> false an empty class of its own.
/// </summary>
internal sealed class ClassDefBuilder(bool useClass0)
{
    /// <summary>Tuples of glyph names compared as Python compares them, by code point.</summary>
    public static readonly IComparer<IReadOnlyList<string>> TupleOrder = Comparer<IReadOnlyList<string>>.Create((a, b) =>
    {
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            var c = string.CompareOrdinal(a[i], b[i]);
            if (c != 0) return c;
        }
        return a.Count.CompareTo(b.Count);
    });

    private readonly Dictionary<string, IReadOnlyList<string>> _classes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _glyphs = new(StringComparer.Ordinal);

    public static string Key(IEnumerable<string> glyphs) => string.Join(' ', glyphs);

    public bool CanAdd(IReadOnlyList<string> glyphs)
    {
        var sorted = Sorted(glyphs);
        return _classes.ContainsKey(Key(sorted)) || sorted.All(g => !_glyphs.ContainsKey(g));
    }

    public void Add(IReadOnlyList<string> glyphs)
    {
        var sorted = Sorted(glyphs);
        var key = Key(sorted);
        if (_classes.ContainsKey(key)) return;
        _classes[key] = sorted;
        foreach (var glyph in sorted)
        {
            if (!_glyphs.TryAdd(glyph, key)) throw new GeneratorException($"glyph {glyph} is already in a class");
        }
    }

    public List<IReadOnlyList<string>> Classes()
    {
        var result = _classes.Values.OrderBy(c => -c.Count).ThenBy(c => c, TupleOrder).ToList();
        if (!useClass0) result.Insert(0, []);
        return result;
    }

    public ClassDef Build()
    {
        var classes = new Dictionary<string, int>(StringComparer.Ordinal);
        var list = Classes();
        for (var id = 1; id < list.Count; id++)
        {
            foreach (var glyph in list[id]) classes[glyph] = id;
        }
        return new ClassDef(classes);
    }

    /// <summary>
    /// The glyphs as fontTools keeps a class: sorted when they come as a set (every class here does: the rules' glyph
    /// sets and feaLib's pair classes are sorted sets).
    /// </summary>
    private static List<string> Sorted(IReadOnlyList<string> glyphs) => [.. glyphs.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}
