namespace Cis.Text;

/// <summary>Apple feature types and selectors the <c>morx</c> feature map treats specially.</summary>
internal static class AatFeatureTypes
{
    public const int LetterCase = 3;
    public const int CharacterAlternatives = 17;
    public const int LowerCase = 37;

    /// <summary>The type whose settings name languages of the <c>ltag</c> table, a setting of n the tag at n - 1.</summary>
    public const int LanguageTag = 39;

    /// <summary>The selector of <see cref="LetterCase"/> for small capitals, deprecated for <see cref="LowerCaseSmallCaps"/>.</summary>
    public const uint SmallCaps = 3;

    /// <summary>The selector of <see cref="LowerCase"/> for small capitals.</summary>
    public const uint LowerCaseSmallCaps = 1;
}

/// <summary>The Apple feature types and selectors that stand for OpenType feature tags (HarfBuzz's <c>feature_mappings</c>).</summary>
internal static partial class AatFeatureMappings
{
    /// <summary>The feature type of <paramref name="tag"/> and the selectors that turn it on and off; false for a tag without one.</summary>
    public static bool TryFind(uint tag, out (ushort Type, ushort Enable, ushort Disable) setting)
    {
        int lo = 0, hi = s_tags.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            if (tag == s_tags[mid])
            {
                setting = s_settings[mid];
                return true;
            }
            if (tag < s_tags[mid]) hi = mid - 1;
            else lo = mid + 1;
        }
        setting = default;
        return false;
    }
}

/// <summary>
/// Apple's feature name table (<c>feat</c>): the feature types a font offers, and whether each one's settings exclude
/// one another. Ported from HarfBuzz's <c>AAT::feat</c>; the feature map consults it before turning a feature on.
/// </summary>
internal sealed class FeatureNameTable
{
    private const int HeaderSize = 12, NameSize = 12;
    private const int Exclusive = 0x8000;

    private readonly FontBytes _data;
    private readonly int _count;

    private FeatureNameTable(FontBytes data, int count)
    {
        _data = data;
        _count = count;
    }

    /// <summary>Reads the table; null when the face has none, or HarfBuzz's sanitizer rejects it (a major version other than 1, an array that doesn't fit).</summary>
    public static FeatureNameTable? Read(FontBytes data)
    {
        if (data.Length < HeaderSize || data.U16(0) != 1) return null;
        var count = data.U16(4);
        var whole = new TableRange(0, data.Length);
        if (!whole.Contains(HeaderSize, (long)count * NameSize)) return null;
        for (var i = 0; i < count; i++)
        {
            var name = HeaderSize + (i * NameSize);
            if (!whole.Contains(data.U32(name + 4), 4L * data.U16(name + 2))) return null;
        }
        return new FeatureNameTable(data, count);
    }

    /// <summary>
    /// Whether the font offers feature type <paramref name="type"/> with settings, found by halving as HarfBuzz finds
    /// it (the names are sorted by type), and whether its settings exclude one another.
    /// </summary>
    public bool TryGetFeature(int type, out bool exclusive)
    {
        int lo = 0, hi = _count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            var name = HeaderSize + (mid * NameSize);
            var c = type - _data.U16(name);
            if (c == 0)
            {
                exclusive = (_data.U16(name + 8) & Exclusive) != 0;
                return _data.U16(name + 2) != 0;
            }
            if (c < 0) hi = mid - 1;
            else lo = mid + 1;
        }
        exclusive = false;
        return false;
    }
}

/// <summary>An Apple feature setting a run asks for: its type and selector, whether its type's settings exclude one another, and the order it was asked for in.</summary>
internal readonly record struct AatFeatureInfo(int Type, uint Setting, bool Exclusive, int Sequence)
{
    /// <summary>
    /// HarfBuzz's order of features: by type, then (for a type whose settings don't exclude one another) by the pair
    /// of selectors that turn a setting on and off, then in the order they were asked for.
    /// </summary>
    public static int Compare(AatFeatureInfo a, AatFeatureInfo b)
    {
        if (a.Type != b.Type) return a.Type < b.Type ? -1 : 1;
        if (!a.Exclusive && (a.Setting & ~1u) != (b.Setting & ~1u)) return a.Setting < b.Setting ? -1 : 1;
        return a.Sequence.CompareTo(b.Sequence);
    }
}

/// <summary>
/// The flags each <c>morx</c> chain's subtables run under, over the clusters of a run, for the OpenType features the
/// run asks for: HarfBuzz's <c>hb_aat_map_builder_t</c>. A feature counts when the font's <c>feat</c> table offers its
/// Apple equivalent (<see cref="AatFeatureMappings"/>); <c>aalt</c> picks a character alternative by its value. Over
/// each stretch of clusters where the same features are on, a chain's flags are its default ones, changed by those of
/// its feature records the features name. One per shaper, reused from run to run.
/// </summary>
/// <remarks>
/// A chain's records of the language tag feature type turn on throughout a run in the language the <c>ltag</c> table
/// names for them, or a more specific form of it, whatever features the run asks for and whether or not the font has
/// a <c>feat</c> table, as in HarfBuzz.
/// </remarks>
internal sealed class AatFeatureMap
{
    private static readonly Comparison<AatFeatureInfo> s_compareFeatures = AatFeatureInfo.Compare;
    private static readonly Comparison<FeatureEvent> s_compareEvents = static (a, b) =>
        a.Index != b.Index ? a.Index.CompareTo(b.Index) : a.Start != b.Start ? a.Start.CompareTo(b.Start) : AatFeatureInfo.Compare(a.Feature, b.Feature);

    private readonly List<FeatureRange> _features = [];
    private readonly List<FeatureEvent> _events = [];
    private readonly List<AatFeatureInfo> _active = [];
    private readonly List<AatFeatureInfo> _current = [];
    private readonly List<(uint First, uint Last)> _stretches = [];
    private readonly List<uint> _flags = [];
    private AatRangeFlags[] _ranges = [];

    /// <summary>The ranges of every chain: chain i's are the <see cref="RangesPerChain"/> from i × <see cref="RangesPerChain"/>.</summary>
    public AatRangeFlags[] Ranges => _ranges;

    public int RangesPerChain { get; private set; }

    /// <summary>
    /// Works out the flags for <paramref name="features"/>, which count only with the font's feature names
    /// (<paramref name="names"/>), in <paramref name="language"/> (canonical, see <see cref="LanguageTags.Canonical"/>;
    /// null for none, HarfBuzz's invalid language) against the <c>ltag</c> table's <paramref name="languages"/>; false
    /// when no feature counts and no chain has language records, so that the chains' default flags apply throughout.
    /// </summary>
    /// <remarks>
    /// As in HarfBuzz, a record whose tag isn't there (past the tags, or without an <c>ltag</c> table) names the invalid
    /// language, which matches a run without a language.
    /// </remarks>
    public bool Compile(MetamorphosisTable table, FeatureNameTable? names, ReadOnlySpan<FeatureSetting> features,
        AatLanguageTable? languages, string? language)
    {
        _features.Clear();
        if (names is not null)
        {
            foreach (var feature in features) Add(names, feature);
        }
        if (_features.Count == 0 && !table.HasLanguageRecords) return false;

        // Where each feature starts and ends, in order, then one past every cluster.
        _events.Clear();
        foreach (var feature in _features)
        {
            if (feature.Start == feature.End) continue;
            _events.Add(new FeatureEvent(feature.Start, true, feature.Info));
            _events.Add(new FeatureEvent(feature.End, false, feature.Info));
        }
        _events.Sort(s_compareEvents);
        _events.Add(new FeatureEvent(uint.MaxValue, false, new AatFeatureInfo(0, 0, false, _features.Count + 1)));

        // Between one event and the next, the same features are on: each chain's flags for them.
        _active.Clear();
        _stretches.Clear();
        _flags.Clear();
        var chains = table.Chains;
        uint last = 0;
        foreach (var e in _events)
        {
            if (e.Index != last)
            {
                SortAndMergeActive();
                var current = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_current);
                _stretches.Add((last, e.Index - 1));
                foreach (var chain in chains) _flags.Add(chain.CompileFlags(current, languages, language));
                last = e.Index;
            }
            if (e.Start)
            {
                _active.Add(e.Feature);
            }
            else
            {
                // The first active feature of the same type and setting ends, whichever was asked for.
                for (var i = 0; i < _active.Count; i++)
                {
                    if (_active[i].Type != e.Feature.Type || _active[i].Setting != e.Feature.Setting) continue;
                    _active.RemoveAt(i);
                    break;
                }
            }
        }

        var perChain = _stretches.Count;
        if (_ranges.Length < chains.Length * perChain) _ranges = new AatRangeFlags[chains.Length * perChain];
        for (var c = 0; c < chains.Length; c++)
        {
            for (var s = 0; s < perChain; s++)
            {
                var (first, lastCluster) = _stretches[s];
                // The last stretch ends one before the last event, at the last cluster there is.
                if (s == perChain - 1) lastCluster = uint.MaxValue;
                _ranges[(c * perChain) + s] = new AatRangeFlags(_flags[(s * chains.Length) + c], first, lastCluster);
            }
        }
        RangesPerChain = perChain;
        return true;
    }

    private void Add(FeatureNameTable names, FeatureSetting feature)
    {
        var start = (uint)Math.Max(0, feature.Start);
        var end = feature.End == int.MaxValue ? uint.MaxValue : (uint)Math.Max(0, feature.End);
        var sequence = _features.Count + 1;
        if (feature.Tag == Tags.Make("aalt"))
        {
            if (!names.TryGetFeature(AatFeatureTypes.CharacterAlternatives, out _)) return;
            _features.Add(new FeatureRange(start, end, new AatFeatureInfo(AatFeatureTypes.CharacterAlternatives, (uint)feature.Value, true, sequence)));
            return;
        }
        if (!AatFeatureMappings.TryFind(feature.Tag, out var mapping)) return;
        if (!names.TryGetFeature(mapping.Type, out var exclusive))
        {
            // Small capitals have a deprecated type of their own, which a chain may name instead.
            if (mapping.Type != AatFeatureTypes.LowerCase || mapping.Enable != AatFeatureTypes.LowerCaseSmallCaps) return;
            if (!names.TryGetFeature(AatFeatureTypes.LetterCase, out exclusive)) return;
        }
        var setting = feature.Value != 0 ? mapping.Enable : mapping.Disable;
        _features.Add(new FeatureRange(start, end, new AatFeatureInfo(mapping.Type, setting, exclusive, sequence)));
    }

    /// <summary>
    /// Copies the active features to <see cref="_current"/>, sorted, keeping the first asked for of each type whose
    /// settings exclude one another and of each setting's on and off pair.
    /// </summary>
    private void SortAndMergeActive()
    {
        _current.Clear();
        _current.AddRange(_active);
        if (_current.Count == 0) return;
        _current.Sort(s_compareFeatures);
        var current = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_current);
        var j = 0;
        for (var i = 1; i < current.Length; i++)
        {
            if (current[i].Type != current[j].Type || (!current[i].Exclusive && (current[i].Setting & ~1u) != (current[j].Setting & ~1u)))
            {
                current[++j] = current[i];
            }
        }
        _current.RemoveRange(j + 1, current.Length - j - 1);
    }

    private readonly record struct FeatureRange(uint Start, uint End, AatFeatureInfo Info);

    private readonly record struct FeatureEvent(uint Index, bool Start, AatFeatureInfo Feature);
}
