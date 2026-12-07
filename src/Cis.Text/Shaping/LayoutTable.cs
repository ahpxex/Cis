namespace Cis.Text;

/// <summary>
/// A GSUB or GPOS table: its scripts and language systems, the features each enables, and the lookups they apply.
/// </summary>
/// <remarks>
/// <para>
/// The script, feature and lookup lists are read when the table is opened; a table whose lists are malformed is
/// treated as absent. Lookups are read the first time they are used and kept: reading checks each subtable, and one
/// that is malformed, of an unknown type, or too costly to read is left out, so applying a lookup never fails.
/// </para>
/// <para>
/// Safe to use from any thread: lookups are read under a lock and published once complete.
/// </para>
/// </remarks>
internal sealed class LayoutTable
{
    /// <summary>A feature or language index that doesn't exist.</summary>
    public const int NotFound = -1;

    private readonly FontBytes _data;
    private readonly LayoutReader _reader;
    private readonly ScriptEntry[] _scripts;
    private readonly FeatureEntry[] _features;
    private readonly int[] _lookupOffsets;
    private readonly Lookup?[] _lookups;
    private readonly bool[] _lookupRead;
    private readonly FeatureVariation[] _variations;
    private readonly LookupVariation[] _lookupVariations;
    private readonly Lock _lock = new();

    private LayoutTable(FontBytes data, bool isPositioning)
    {
        _data = data;
        IsPositioning = isPositioning;
        _reader = new LayoutReader(data);
        var major = data.U16(0);
        var minor = data.U16(2);
        if (major != 1) InvalidFontException.Throw("The layout table has an unknown version.");
        _scripts = ReadScripts(data.U16(4));
        _features = ReadFeatures(data.U16(6));
        var lookupList = data.U16(8);
        if (lookupList == 0)
        {
            _lookupOffsets = [];
        }
        else
        {
            var count = data.U16(lookupList);
            data.CheckArray(lookupList + 2, count, 2, "lookup list");
            _lookupOffsets = new int[count];
            for (var i = 0; i < count; i++) _lookupOffsets[i] = lookupList + data.U16(lookupList + 2 + (2 * i));
        }
        _lookups = new Lookup?[_lookupOffsets.Length];
        _lookupRead = new bool[_lookupOffsets.Length];
        (_variations, _lookupVariations) = minor >= 1 && data.Length >= 14 ? ReadVariations(data.U32(10)) : ([], []);
    }

    /// <summary>Opens a GSUB or GPOS table; null when it is absent or its lists are malformed.</summary>
    public static LayoutTable? Open(FontBytes data, bool isPositioning)
    {
        if (data.Length < 10) return null;
        try
        {
            return new LayoutTable(data, isPositioning);
        }
        catch (InvalidFontException)
        {
            return null;
        }
    }

    /// <summary>Whether this is GPOS rather than GSUB.</summary>
    public bool IsPositioning { get; }

    public int LookupCount => _lookupOffsets.Length;

    public int ScriptCount => _scripts.Length;

    public uint ScriptTag(int script) => _scripts[script].Tag;

    /// <summary>
    /// The index of the script with <paramref name="tag"/>, or <see cref="NotFound"/>. The list should be sorted; it is
    /// searched by halving as HarfBuzz searches it, so a font whose list isn't sorted finds what HarfBuzz finds.
    /// </summary>
    public int FindScript(uint tag) => BinarySearch(_scripts, tag, static s => s.Tag);

    /// <summary>The index of the script's language system with <paramref name="tag"/>, or <see cref="NotFound"/> (searched as <see cref="FindScript"/> is).</summary>
    public int FindLanguage(int script, uint tag) => BinarySearch(_scripts[script].Languages, tag, static l => l.Tag);

    private static int BinarySearch<T>(T[] records, uint tag, Func<T, uint> tagOf)
    {
        int lo = 0, hi = records.Length - 1;
        while (lo <= hi)
        {
            var mid = (int)(((uint)lo + (uint)hi) / 2);
            var at = tagOf(records[mid]);
            if (tag < at) hi = mid - 1;
            else if (tag > at) lo = mid + 1;
            else return mid;
        }
        return NotFound;
    }

    /// <summary>The language system <paramref name="language"/> of the script, or its default one for <see cref="NotFound"/>.</summary>
    public LanguageSystem Language(int script, int language) =>
        language == NotFound ? _scripts[script].Default : _scripts[script].Languages[language].System;

    public int FeatureCount => _features.Length;

    public uint FeatureTag(int feature) => _features[feature].Tag;

    /// <summary>The index of the first feature with <paramref name="tag"/> anywhere in the feature list, or <see cref="NotFound"/>.</summary>
    public int FindFeature(uint tag)
    {
        for (var i = 0; i < _features.Length; i++)
        {
            if (_features[i].Tag == tag) return i;
        }
        return NotFound;
    }

    /// <summary>The lookups a feature applies, with the substitution of the variation <paramref name="variation"/> (or <see cref="NotFound"/>).</summary>
    public ushort[] FeatureLookups(int feature, int variation)
    {
        if ((uint)feature >= (uint)_features.Length) return [];
        if (variation != NotFound)
        {
            foreach (var substitution in _variations[variation].Substitutions)
            {
                if (substitution.Feature == feature) return substitution.Lookups;
            }
        }
        return _features[feature].Lookups;
    }

    /// <summary>
    /// The first feature variation whose conditions hold at <paramref name="coordinates"/> (normalized, in 2.14 units),
    /// or <see cref="NotFound"/>. Conditions on varying values take their deltas from GDEF's <paramref name="store"/>
    /// with its region <paramref name="scalars"/> at the instance.
    /// </summary>
    public int FindVariation(ReadOnlySpan<int> coordinates, ItemVariationStore? store, float[]? scalars)
    {
        for (var i = 0; i < _variations.Length; i++)
        {
            if (_variations[i].Conditions.Holds(coordinates, store, scalars)) return i;
        }
        return NotFound;
    }

    /// <summary>
    /// The lookups that features apply instead of their own at an instance, by the lookup variations of feature
    /// variations version 1.1 (HarfBuzz's <c>resolve_lookup_variations</c>), in HarfBuzz's form: for each record, the
    /// feature's index, the number of lookups and their indices, ascending and each once. A record takes the lookups of
    /// each of its conditions that holds, and first those the feature applies under <paramref name="variation"/> if it
    /// says so; where records name the same feature, the first counts (<see cref="ShapePlanKey.LookupVariation"/>).
    /// Empty without such records.
    /// </summary>
    public int[] ResolveLookupVariations(ReadOnlySpan<int> coordinates, ItemVariationStore? store, float[]? scalars, int variation)
    {
        if (_lookupVariations.Length == 0) return [];
        var state = new List<int>();
        var lookups = new SortedSet<int>();
        foreach (var record in _lookupVariations)
        {
            lookups.Clear();
            if (record.AddsFeatureLookups)
            {
                foreach (var lookup in FeatureLookups(record.Feature, variation)) lookups.Add(lookup);
            }
            foreach (var condition in record.Conditions)
            {
                if (!condition.Condition.Holds(coordinates, store, scalars)) continue;
                foreach (var lookup in condition.Lookups) lookups.Add(lookup);
            }
            state.Add(record.Feature);
            state.Add(lookups.Count);
            state.AddRange(lookups);
        }
        return [.. state];
    }

    /// <summary>The lookup at <paramref name="index"/>; null for one that doesn't exist or can't be read.</summary>
    public Lookup? GetLookup(int index)
    {
        if ((uint)index >= (uint)_lookups.Length) return null;
        if (Volatile.Read(ref _lookupRead[index])) return _lookups[index];
        lock (_lock)
        {
            if (!_lookupRead[index])
            {
                try
                {
                    _lookups[index] = Lookup.Read(_reader, _lookupOffsets[index], IsPositioning);
                }
                catch (InvalidFontException)
                {
                    _lookups[index] = null;
                }
                Volatile.Write(ref _lookupRead[index], true);
            }
            return _lookups[index];
        }
    }

    private ScriptEntry[] ReadScripts(int list)
    {
        if (list == 0) return [];
        var count = _data.U16(list);
        _data.CheckArray(list + 2, count, 6, "script list");
        _reader.Spend(count);
        var scripts = new ScriptEntry[count];
        for (var i = 0; i < count; i++)
        {
            var at = list + 2 + (6 * i);
            var tag = _data.U32(at);
            var script = list + _data.U16(at + 4);
            var defaultOffset = _data.U16(script);
            var languageCount = _data.U16(script + 2);
            _data.CheckArray(script + 4, languageCount, 6, "language system list");
            _reader.Spend(languageCount);
            var languages = new LanguageEntry[languageCount];
            for (var j = 0; j < languageCount; j++)
            {
                var record = script + 4 + (6 * j);
                languages[j] = new LanguageEntry(_data.U32(record), ReadLanguageSystem(script + _data.U16(record + 4)));
            }
            var defaultSystem = defaultOffset == 0 ? LanguageSystem.Empty : ReadLanguageSystem(script + defaultOffset);
            scripts[i] = new ScriptEntry(tag, defaultSystem, languages);
        }
        return scripts;
    }

    private LanguageSystem ReadLanguageSystem(int offset)
    {
        var required = _data.U16(offset + 2);
        var count = _data.U16(offset + 4);
        _data.CheckArray(offset + 6, count, 2, "language system");
        _reader.Spend(count);
        var features = new ushort[count];
        for (var i = 0; i < count; i++) features[i] = _data.U16(offset + 6 + (2 * i));
        return new LanguageSystem(required == 0xFFFF ? NotFound : required, features);
    }

    private FeatureEntry[] ReadFeatures(int list)
    {
        if (list == 0) return [];
        var count = _data.U16(list);
        _data.CheckArray(list + 2, count, 6, "feature list");
        _reader.Spend(count);
        var features = new FeatureEntry[count];
        for (var i = 0; i < count; i++)
        {
            var at = list + 2 + (6 * i);
            features[i] = new FeatureEntry(_data.U32(at), ReadFeatureLookups(list + _data.U16(at + 4)));
        }
        return features;
    }

    private ushort[] ReadFeatureLookups(int feature)
    {
        var count = _data.U16(feature + 2);
        _data.CheckArray(feature + 4, count, 2, "feature");
        _reader.Spend(count);
        var lookups = new ushort[count];
        for (var i = 0; i < count; i++) lookups[i] = _data.U16(feature + 4 + (2 * i));
        return lookups;
    }

    /// <summary>
    /// Reads the feature variations and, from version 1.1, the lookup variations after them; none of either when any
    /// of it is malformed.
    /// </summary>
    private (FeatureVariation[], LookupVariation[]) ReadVariations(uint offset)
    {
        if (offset == 0 || offset >= (uint)_data.Length) return ([], []);
        try
        {
            var at = (int)offset;
            if (_data.U16(at) != 1) return ([], []);
            var count = _data.U32(at + 4);
            _data.CheckArray(at + 8, count, 8, "feature variations");
            _reader.Spend(count);
            var variations = new FeatureVariation[count];
            for (var i = 0; i < count; i++)
            {
                var record = at + 8 + (8 * i);
                var conditions = _data.U32(record) == 0 ? Condition.True : ReadCondition(_reader.Offset32(at, record), set: true, depth: 0);
                var substitutions = _data.U32(record + 4) == 0 ? [] : ReadSubstitutions(_reader.Offset32(at, record + 4));
                variations[i] = new FeatureVariation(conditions, substitutions);
            }
            var lookupVariations = _data.U16(at + 2) >= 1 ? ReadLookupVariations(at, at + 8 + (8 * (int)count)) : [];
            return (variations, lookupVariations);
        }
        catch (InvalidFontException)
        {
            return ([], []);
        }
    }

    /// <summary>
    /// Reads the lookup variation records at <paramref name="at"/>: a feature index and a 32-bit offset from the
    /// feature variations at <paramref name="baseOffset"/> to its table of flags (bit 0: the feature's own lookups
    /// count too) and of conditions, each with its list of lookup indices.
    /// </summary>
    private LookupVariation[] ReadLookupVariations(int baseOffset, int at)
    {
        var count = _data.U32(at);
        _data.CheckArray(at + 4, count, 6, "lookup variations");
        _reader.Spend(count);
        var records = new LookupVariation[count];
        for (var i = 0; i < count; i++)
        {
            var record = at + 4 + (6 * i);
            var feature = _data.U16(record);
            if (_data.U32(record + 2) == 0)
            {
                records[i] = new LookupVariation(feature, false, []);
                continue;
            }
            var table = _reader.Offset32(baseOffset, record + 2);
            if (_data.U16(table) != 1) InvalidFontException.Throw("A feature's lookup variations have an unknown version.");
            var flags = _data.U16(table + 4);
            var conditionCount = _data.U32(table + 6);
            _data.CheckArray(table + 10, conditionCount, 8, "lookup conditions");
            _reader.Spend(conditionCount);
            var conditions = new LookupCondition[conditionCount];
            for (var j = 0; j < conditionCount; j++)
            {
                var entry = table + 10 + (8 * j);
                var condition = _data.U32(entry) == 0 ? Condition.True : ReadCondition(_reader.Offset32(table, entry), set: false, depth: 0);
                var lookups = _data.U32(entry + 4) == 0 ? [] : ReadLookupIndices(_reader.Offset32(table, entry + 4));
                conditions[j] = new LookupCondition(condition, lookups);
            }
            records[i] = new LookupVariation(feature, (flags & 1) != 0, conditions);
        }
        return records;
    }

    private ushort[] ReadLookupIndices(int offset)
    {
        var count = _data.U16(offset);
        _data.CheckArray(offset + 2, count, 2, "lookup indices");
        _reader.Spend(count);
        var lookups = new ushort[count];
        for (var i = 0; i < count; i++) lookups[i] = _data.U16(offset + 2 + (2 * i));
        return lookups;
    }

    private FeatureSubstitution[] ReadSubstitutions(int offset)
    {
        if (_data.U16(offset) != 1) return [];
        var count = _data.U16(offset + 4);
        _data.CheckArray(offset + 6, count, 6, "feature table substitution");
        _reader.Spend(count);
        var substitutions = new FeatureSubstitution[count];
        for (var i = 0; i < count; i++)
        {
            var record = offset + 6 + (6 * i);
            substitutions[i] = new FeatureSubstitution(_data.U16(record), ReadFeatureLookups(_reader.Offset32(offset, record + 2)));
        }
        return substitutions;
    }

    /// <summary>
    /// Reads a condition set (a list of 32-bit offsets, all of which must hold) or a condition. Formats 3 and 4 list
    /// their conditions with an 8-bit count and 24-bit offsets, format 5 negates one; a null offset and the reserved
    /// format 0 are conditions that hold, and an unknown format one that doesn't, as HarfBuzz evaluates them.
    /// </summary>
    private Condition ReadCondition(int offset, bool set, int depth)
    {
        if (depth > 64) InvalidFontException.Throw("Feature variation conditions nest too deeply.");
        _reader.Spend(1);
        if (set)
        {
            var count = _data.U16(offset);
            _data.CheckArray(offset + 2, count, 4, "condition set");
            var conditions = new Condition[count];
            for (var i = 0; i < count; i++)
            {
                var at = offset + 2 + (4 * i);
                conditions[i] = _data.U32(at) == 0 ? Condition.True : ReadCondition(_reader.Offset32(offset, at), set: false, depth + 1);
            }
            return new Condition(Condition.All, 0, 0, 0, 0, conditions);
        }
        switch (_data.U16(offset))
        {
            case 0:
                return Condition.True;
            case 1:
                return new Condition(1, _data.U16(offset + 2), _data.I16(offset + 4), _data.I16(offset + 6), 0, []);
            case 2:
                return new Condition(2, 0, _data.I16(offset + 2), 0, _data.U32(offset + 4), []);
            case 3:
                return new Condition(Condition.All, 0, 0, 0, 0, ReadConditionList(offset, depth));
            case 4:
                return new Condition(Condition.Any, 0, 0, 0, 0, ReadConditionList(offset, depth));
            case 5:
                return new Condition(Condition.Not, 0, 0, 0, 0, [ReadConditionAt(offset, offset + 2, depth)]);
            default:
                return Condition.False;
        }
    }

    private Condition[] ReadConditionList(int offset, int depth)
    {
        var count = _data.U8(offset + 2);
        _data.CheckArray(offset + 3, count, 3, "condition list");
        var conditions = new Condition[count];
        for (var i = 0; i < count; i++) conditions[i] = ReadConditionAt(offset, offset + 3 + (3 * i), depth);
        return conditions;
    }

    private Condition ReadConditionAt(int baseOffset, int at, int depth)
    {
        var relative = (int)_data.U24(at);
        return relative == 0 ? Condition.True : ReadCondition(baseOffset + relative, set: false, depth + 1);
    }

    private readonly record struct ScriptEntry(uint Tag, LanguageSystem Default, LanguageEntry[] Languages);

    private readonly record struct LanguageEntry(uint Tag, LanguageSystem System);

    private readonly record struct FeatureEntry(uint Tag, ushort[] Lookups);

    private readonly record struct FeatureVariation(Condition Conditions, FeatureSubstitution[] Substitutions);

    private readonly record struct FeatureSubstitution(int Feature, ushort[] Lookups);

    private readonly record struct LookupVariation(int Feature, bool AddsFeatureLookups, LookupCondition[] Conditions);

    private readonly record struct LookupCondition(Condition Condition, ushort[] Lookups);

    /// <summary>
    /// A feature variation condition: an axis range (format 1), a value that varies (2), or all, any or none of others.
    /// </summary>
    private sealed record Condition(int Format, int Axis, int Minimum, int Maximum, uint VariationIndex, Condition[] Children)
    {
        public const int All = 3;
        public const int Any = 4;
        public const int Not = 5;
        private const int Constant = 100;
        private const uint NoVariation = 0xFFFFFFFF;

        public static readonly Condition True = new(Constant, 0, 1, 0, 0, []);
        public static readonly Condition False = new(Constant, 0, 0, 0, 0, []);

        public bool Holds(ReadOnlySpan<int> coordinates, ItemVariationStore? store, float[]? scalars)
        {
            switch (Format)
            {
                case 1:
                    var value = Axis < coordinates.Length ? coordinates[Axis] : 0;
                    return Minimum <= value && value <= Maximum;
                case 2:
                    // The value at the default instance plus its delta in GDEF's store.
                    double varied = Minimum;
                    if (VariationIndex != NoVariation && store is not null && scalars is not null)
                        varied += store.GetDelta((int)(VariationIndex >>> 16), (int)(VariationIndex & 0xFFFF), scalars);
                    return varied > 0;
                case All:
                    foreach (var child in Children)
                    {
                        if (!child.Holds(coordinates, store, scalars)) return false;
                    }
                    return true;
                case Any:
                    foreach (var child in Children)
                    {
                        if (child.Holds(coordinates, store, scalars)) return true;
                    }
                    return false;
                case Not:
                    return !Children[0].Holds(coordinates, store, scalars);
                default:
                    return Minimum != 0;
            }
        }
    }
}

/// <summary>A language system: its required feature (or <see cref="LayoutTable.NotFound"/>) and the features it offers.</summary>
internal sealed record LanguageSystem(int RequiredFeature, ushort[] Features)
{
    public static readonly LanguageSystem Empty = new(LayoutTable.NotFound, []);
}
