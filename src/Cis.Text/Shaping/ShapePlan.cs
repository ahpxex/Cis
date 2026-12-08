namespace Cis.Text;

/// <summary>
/// A feature to turn on, off or to a value (an alternate's number) for the text from <see cref="Start"/> to
/// <see cref="End"/> (UTF-16 offsets; the defaults cover all of it).
/// </summary>
internal readonly record struct FeatureSetting(uint Tag, int Value, int Start = 0, int End = int.MaxValue)
{
    public bool IsGlobal => Start == 0 && End == int.MaxValue;

    public static FeatureSetting Parse(string tag, int value = 1) => new(Tags.Make(tag), value);
}

/// <summary>How a feature is added to a plan.</summary>
[Flags]
internal enum FeatureFlags
{
    None = 0,
    /// <summary>On for all of the text unless the text turns it off.</summary>
    Global = 0x01,
    /// <summary>Has a fallback implementation when the font lacks it.</summary>
    HasFallback = 0x02,
    /// <summary>Don't skip ZWNJ when matching input.</summary>
    ManualZwnj = 0x04,
    /// <summary>Don't skip ZWJ when matching input.</summary>
    ManualZwj = 0x08,
    ManualJoiners = ManualZwnj | ManualZwj,
    GlobalManualJoiners = Global | ManualJoiners,
    GlobalHasFallback = Global | HasFallback,
    /// <summary>Look the feature up in the whole feature list when the language system lacks it.</summary>
    GlobalSearch = 0x10,
    /// <summary>The random feature: an alternate picked at random.</summary>
    Random = 0x20,
    /// <summary>Don't match across syllables.</summary>
    PerSyllable = 0x40,
}

/// <summary>
/// A step between lookup stages: a script shaper's work on the buffer (<see cref="ApplyContext.Buffer"/>), which may
/// apply lookups of its own through <paramref name="context"/>; true when it changed the glyphs.
/// </summary>
internal delegate bool PauseFunction(ShapePlan plan, Typeface typeface, ApplyContext context);

/// <summary>
/// What shaping a run in one script, language and direction with one font and set of features does: which lookups
/// apply in which order, under which mask bits, and which fallbacks run. Compiled once and kept by the font (see
/// <see cref="FontLayout"/>); immutable afterwards. Ported from HarfBuzz's <c>hb_ot_map_t</c> and
/// <c>hb_ot_shape_plan_t</c>.
/// </summary>
internal sealed class ShapePlan
{
    /// <summary>The bit every glyph has, used by global features that are simply on.</summary>
    public const uint GlobalBit = 1u << GlobalBitShift;
    private const int GlobalBitShift = 31;
    private readonly FeatureMap[] _features; // sorted by tag

    private ShapePlan(ShapePlanKey key, ShapePlanBuilder builder, FontLayout layout)
    {
        Key = key;
        Layout = layout;
        Script = key.Script;
        Direction = key.Direction;
        Shaper = builder.Shaper;
        ChosenScript = builder.ChosenScript;
        FoundScript = builder.FoundScript;

        var (features, lookups, stages, globalMask) = builder.Compile(layout, key);
        _features = features;
        Lookups = lookups;
        Stages = stages;
        GlobalMask = globalMask;

        FracMask = GetOneMask(Tags.Make("frac"));
        NumrMask = GetOneMask(Tags.Make("numr"));
        DnomMask = GetOneMask(Tags.Make("dnom"));
        HasFrac = FracMask != 0 || (NumrMask != 0 && DnomMask != 0);
        RtlmMask = GetOneMask(Tags.Make("rtlm"));
        var kern = Tags.Make("kern");
        KernMask = GetMask(kern, out _);
        RequestedKerning = KernMask != 0;
        var hasGposKern = FeatureIndex(1, kern) != LayoutTable.NotFound;
        var disableGpos = Shaper.GposTag != 0 && Shaper.GposTag != ChosenScript[1];

        FallbackGlyphClasses = !layout.Definitions.HasGlyphClasses;

        // Who substitutes: morx (or mort) instead of GSUB, since text is laid out horizontally.
        ApplyMorx = layout.Metamorphosis is not null;

        // Who positions: kerx unless the font has both GSUB and GPOS, else GPOS; and where GPOS doesn't kern, kerx or
        // the legacy kern table (HarfBuzz's planner, whose order matters). What the script's shaper asks for counts,
        // not what a shaper it is replaced by does.
        var scriptZeroMarks = builder.ScriptShaper.ZeroWidthMarks != ZeroWidthMarks.None;
        var scriptFallbackPosition = builder.ScriptShaper.FallbackPosition;
        var hasKerx = layout.ExtendedKerning is not null;
        var hasGsub = !ApplyMorx && layout.Substitution is not null;
        var hasGpos = !disableGpos && layout.Positioning is not null;
        if (hasKerx && !(hasGsub && hasGpos)) ApplyKerx = true;
        else if (hasGpos) ApplyGpos = true;
        if (!ApplyKerx && (!hasGposKern || !ApplyGpos))
        {
            if (hasKerx) ApplyKerx = true;
            else if (layout.Kerning is not null) ApplyKern = scriptFallbackPosition;
        }

        // kerx and a kern state machine place marks themselves, and kerning across the line moves them where they are.
        ZeroMarks = scriptZeroMarks && !ApplyKerx && (!ApplyKern || !layout.Kerning!.HasStateMachine);
        HasGposMark = GetOneMask(Tags.Make("mark")) != 0;
        var adjustMarks = !ApplyGpos && !ApplyKerx && (!ApplyKern || !layout.Kerning!.HasCrossStream);
        FallbackMarkPositioning = adjustMarks && scriptFallbackPosition;
        // Not under morx: Apple Color Emoji places the marks of its sequences expecting them not to move
        // (harfbuzz/harfbuzz#2967).
        AdjustMarkPositioningWhenZeroing = adjustMarks && !ApplyMorx;

        Data = Shaper.CreatePlanData(this);
    }

    public ShapePlanKey Key { get; }

    /// <summary>The layout tables of the face the plan is for.</summary>
    public FontLayout Layout { get; }

    public Script Script { get; }

    public TextDirection Direction { get; }

    public ScriptShaper Shaper { get; }

    /// <summary>Data the script's shaper derives from the plan (its feature masks).</summary>
    public object? Data { get; }

    /// <summary>The script tag found in GSUB (0) and GPOS (1).</summary>
    public uint[] ChosenScript { get; }

    /// <summary>Whether the script was found, rather than a default one taken.</summary>
    public bool[] FoundScript { get; }

    /// <summary>The mask bits every glyph starts with.</summary>
    public uint GlobalMask { get; }

    /// <summary>The lookups of GSUB (0) and GPOS (1), in order of application.</summary>
    public LookupMap[][] Lookups { get; }

    /// <summary>The stages of GSUB (0) and GPOS (1): where each ends in <see cref="Lookups"/>, and the pause after it.</summary>
    public StageMap[][] Stages { get; }

    public uint FracMask { get; }

    public uint NumrMask { get; }

    public uint DnomMask { get; }

    public bool HasFrac { get; }

    public uint RtlmMask { get; }

    public uint KernMask { get; }

    public bool RequestedKerning { get; }

    /// <summary>The font has no glyph classes: they are guessed from the characters.</summary>
    public bool FallbackGlyphClasses { get; }

    /// <summary>Apple's <c>morx</c> (or <c>mort</c>) substitutes instead of GSUB: the font has one.</summary>
    public bool ApplyMorx { get; }

    /// <summary>GPOS positions: the font has it, and no <c>kerx</c> or GSUB too.</summary>
    public bool ApplyGpos { get; }

    /// <summary>Apple's <c>kerx</c> positions, unless GPOS does: the font has one, and not both GSUB and GPOS, or GPOS doesn't kern.</summary>
    public bool ApplyKerx { get; }

    /// <summary>The legacy <c>kern</c> table kerns: the font has one, GPOS doesn't kern, and the script's shaper falls back to it.</summary>
    public bool ApplyKern { get; }

    public bool ZeroMarks { get; }

    public bool HasGposMark { get; }

    /// <summary>Without GPOS, marks whose advance is zeroed move back over their base.</summary>
    public bool AdjustMarkPositioningWhenZeroing { get; }

    /// <summary>Without GPOS, marks are placed by their combining class.</summary>
    public bool FallbackMarkPositioning { get; }

    /// <summary>Compiles the plan for a run with the properties of <paramref name="key"/>.</summary>
    public static ShapePlan Create(FontLayout layout, ShapePlanKey key)
    {
        var builder = new ShapePlanBuilder(layout, key);
        CollectFeatures(builder, key);
        return new ShapePlan(key, builder, layout);
    }

    /// <summary>The features every run gets, in HarfBuzz's order (<c>hb_ot_shape_collect_features</c>), then the script's and the requested ones.</summary>
    private static void CollectFeatures(ShapePlanBuilder builder, ShapePlanKey key)
    {
        builder.EnableFeature("rvrn");
        builder.AddSubstitutionPause(null);

        if (key.Direction == TextDirection.LeftToRight)
        {
            builder.EnableFeature("ltra");
            builder.EnableFeature("ltrm");
        }
        else
        {
            builder.EnableFeature("rtla");
            builder.AddFeature("rtlm");
        }

        // Automatic fractions.
        builder.AddFeature("frac");
        builder.AddFeature("numr");
        builder.AddFeature("dnom");

        builder.EnableFeature("rand", FeatureFlags.Random, ApplyContext.MaxFeatureValue);

        // HarfBuzz's private tags, which fonts use to target it; kept so fonts shape alike.
        builder.EnableFeature("Harf");
        builder.EnableFeature("HARF");
        builder.Shaper.CollectFeatures(builder);
        builder.EnableFeature("Buzz");
        builder.EnableFeature("BUZZ");

        builder.AddFeature("abvm", FeatureFlags.Global);
        builder.AddFeature("blwm", FeatureFlags.Global);
        builder.AddFeature("ccmp", FeatureFlags.Global);
        builder.AddFeature("locl", FeatureFlags.Global);
        builder.AddFeature("mark", FeatureFlags.GlobalManualJoiners);
        builder.AddFeature("mkmk", FeatureFlags.GlobalManualJoiners);
        builder.AddFeature("rlig", FeatureFlags.Global);

        builder.AddFeature("calt", FeatureFlags.Global);
        builder.AddFeature("clig", FeatureFlags.Global);
        builder.AddFeature("curs", FeatureFlags.Global);
        builder.AddFeature("dist", FeatureFlags.Global);
        builder.AddFeature("kern", FeatureFlags.GlobalHasFallback);
        builder.AddFeature("liga", FeatureFlags.Global);
        builder.AddFeature("rclt", FeatureFlags.Global);

        foreach (var feature in key.Features) builder.AddFeature(feature.Tag, feature.IsGlobal ? FeatureFlags.Global : FeatureFlags.None, feature.Value);

        builder.Shaper.OverrideFeatures(builder);
    }

    /// <summary>The mask of a feature and the shift of its value, or 0.</summary>
    public uint GetMask(uint tag, out int shift)
    {
        var i = Find(tag);
        if (i < 0)
        {
            shift = 0;
            return 0;
        }
        shift = _features[i].Shift;
        return _features[i].Mask;
    }

    /// <summary>The mask bit that turns a feature on with value 1, or 0.</summary>
    public uint GetOneMask(uint tag)
    {
        var i = Find(tag);
        return i < 0 ? 0 : _features[i].OneMask;
    }

    /// <summary>The index in GSUB (0) or GPOS (1) of the feature the plan found for <paramref name="tag"/>.</summary>
    public int FeatureIndex(int table, uint tag)
    {
        var i = Find(tag);
        return i < 0 ? LayoutTable.NotFound : table == 0 ? _features[i].SubstitutionIndex : _features[i].PositioningIndex;
    }

    /// <summary>Whether the feature was enabled without the font having it, so its fallback runs.</summary>
    public bool NeedsFallback(uint tag)
    {
        var i = Find(tag);
        return i >= 0 && _features[i].NeedsFallback;
    }

    /// <summary>
    /// The lookups of the GSUB (0) or GPOS (1) stage the feature <paramref name="tag"/> applies in, all of them and not
    /// only the feature's (HarfBuzz's <c>get_stage_lookups</c> of <c>get_feature_stage</c>); empty if the plan doesn't
    /// have the feature.
    /// </summary>
    public ReadOnlySpan<LookupMap> StageLookups(int table, uint tag)
    {
        var i = Find(tag);
        if (i < 0) return default;
        var stage = table == 0 ? _features[i].SubstitutionStage : _features[i].PositioningStage;
        var stages = Stages[table];
        var lookups = Lookups[table];
        if (stage > stages.Length) return default;
        var start = stage > 0 ? stages[stage - 1].LastLookup : 0;
        var end = stage < stages.Length ? stages[stage].LastLookup : lookups.Length;
        return lookups.AsSpan(start, end - start);
    }

    /// <summary>
    /// Whether a lookup of the stage of the GSUB feature <paramref name="tag"/> would substitute
    /// <paramref name="glyphs"/> (HarfBuzz's <c>would_substitute_feature_t</c>; see <see cref="Lookup.WouldApply"/>).
    /// Shapers ask it to learn how a font treats a pair of glyphs, such as a consonant with a virama, whatever the text.
    /// </summary>
    public bool WouldSubstitute(uint tag, ReadOnlySpan<int> glyphs, bool zeroContext)
    {
        var table = Layout.Substitution;
        if (table is null) return false;
        foreach (var lookup in StageLookups(0, tag))
        {
            if (table.GetLookup(lookup.Index)?.WouldApply(glyphs, zeroContext) == true) return true;
        }
        return false;
    }

    private int Find(uint tag)
    {
        int lo = 0, hi = _features.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            var at = _features[mid].Tag;
            if (tag < at) hi = mid - 1;
            else if (tag > at) lo = mid + 1;
            else return mid;
        }
        return -1;
    }

    /// <summary>A feature the plan enables: its mask bits, and the feature indices it found.</summary>
    internal readonly record struct FeatureMap(uint Tag, int SubstitutionIndex, int PositioningIndex, int SubstitutionStage, int PositioningStage,
        bool AutoZwnj, bool AutoZwj, bool Random, bool PerSyllable, int Shift, uint Mask, uint OneMask, bool NeedsFallback);

    /// <summary>A lookup to apply, under <see cref="Mask"/>.</summary>
    internal readonly record struct LookupMap(int Index, uint Mask, bool AutoZwnj, bool AutoZwj, bool Random, bool PerSyllable, uint FeatureTag);

    /// <summary>The end of a stage in the lookup list, and the pause after it.</summary>
    internal readonly record struct StageMap(int LastLookup, PauseFunction? Pause);

    internal static int BitStorage(int value) => value <= 0 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)value);
}

/// <summary>
/// What a plan is for. Two runs with equal keys shape the same way: user features count by tag, value and whether
/// they cover the whole text, not by their ranges.
/// </summary>
internal sealed class ShapePlanKey
{
    public ShapePlanKey(Script script, TextDirection direction, OpenTypeLanguage language, ReadOnlySpan<FeatureSetting> features, TypefaceLayout instance)
    {
        Script = script;
        Direction = direction;
        Language = language;
        Features = features.ToArray();
        SubstitutionVariation = instance.SubstitutionVariation;
        PositioningVariation = instance.PositioningVariation;
        SubstitutionLookupVariations = instance.SubstitutionLookupVariations;
        PositioningLookupVariations = instance.PositioningLookupVariations;
    }

    public Script Script { get; }

    public TextDirection Direction { get; }

    /// <summary>The OpenType language systems to look for.</summary>
    public OpenTypeLanguage Language { get; }

    public FeatureSetting[] Features { get; }

    /// <summary>The feature variation of GSUB in effect at the typeface's instance, or <see cref="LayoutTable.NotFound"/>.</summary>
    public int SubstitutionVariation { get; }

    public int PositioningVariation { get; }

    public int Variation(int table) => table == 0 ? SubstitutionVariation : PositioningVariation;

    /// <summary>GSUB's lookup variations in effect at the typeface's instance (<see cref="LayoutTable.ResolveLookupVariations"/>).</summary>
    public int[] SubstitutionLookupVariations { get; }

    public int[] PositioningLookupVariations { get; }

    /// <summary>
    /// The lookups a feature of GSUB (0) or GPOS (1) applies instead of its own, if a lookup variation names it: the
    /// first that does (HarfBuzz's <c>get_lookup_variations</c>).
    /// </summary>
    public bool LookupVariation(int table, int feature, out ReadOnlySpan<int> lookups)
    {
        ReadOnlySpan<int> state = table == 0 ? SubstitutionLookupVariations : PositioningLookupVariations;
        for (var i = 0; i + 2 <= state.Length;)
        {
            var index = state[i++];
            var count = state[i++];
            if (count > state.Length - i) break;
            if (index == feature)
            {
                lookups = state.Slice(i, count);
                return true;
            }
            i += count;
        }
        lookups = default;
        return false;
    }

    /// <summary>Whether a run with these properties shapes as this key's plan does; doesn't allocate.</summary>
    public bool Matches(Script script, TextDirection direction, OpenTypeLanguage language, ReadOnlySpan<FeatureSetting> features, TypefaceLayout instance)
    {
        if (script != Script || direction != Direction || !language.Equals(Language) || features.Length != Features.Length) return false;
        if (instance.SubstitutionVariation != SubstitutionVariation || instance.PositioningVariation != PositioningVariation) return false;
        if (!instance.SubstitutionLookupVariations.AsSpan().SequenceEqual(SubstitutionLookupVariations)) return false;
        if (!instance.PositioningLookupVariations.AsSpan().SequenceEqual(PositioningLookupVariations)) return false;
        for (var i = 0; i < features.Length; i++)
        {
            if (features[i].Tag != Features[i].Tag || features[i].Value != Features[i].Value || features[i].IsGlobal != Features[i].IsGlobal) return false;
        }
        return true;
    }
}

/// <summary>Collects the features and pauses of a plan, then allocates their mask bits and gathers their lookups.</summary>
internal sealed class ShapePlanBuilder
{
    private readonly List<FeatureInfo> _features = [];
    private readonly List<StageInfo>[] _stages = [[], []];
    private readonly int[] _currentStage = new int[2];
    private readonly int[] _scriptIndex = new int[2];
    private readonly int[] _languageIndex = new int[2];
    private readonly FontLayout _layout;

    public ShapePlanBuilder(FontLayout layout, ShapePlanKey key)
    {
        Key = key;
        _layout = layout;
        for (var table = 0; table < 2; table++)
        {
            var t = layout.Table(table);
            _scriptIndex[table] = LayoutTable.NotFound;
            _languageIndex[table] = LayoutTable.NotFound;
            if (t is null) continue;
            FoundScript[table] = SelectScript(t, key.Script, out _scriptIndex[table], out ChosenScript[table]);
            if (_scriptIndex[table] != LayoutTable.NotFound) _languageIndex[table] = SelectLanguage(t, _scriptIndex[table], key.Language);
        }
        ScriptShaper = ScriptShaper.For(key.Script, key.Direction, ChosenScript[0]);
        // The font's morx does a script's own shaping (harfbuzz/harfbuzz#1528).
        Shaper = layout.Metamorphosis is not null && ScriptShaper != DefaultShaper.Instance ? DumberShaper.Instance : ScriptShaper;
    }

    public ShapePlanKey Key { get; }

    /// <summary>The shaper the script calls for, whose wishes about marks and fallback positioning the plan follows.</summary>
    public ScriptShaper ScriptShaper { get; }

    /// <summary>The shaper that runs.</summary>
    public ScriptShaper Shaper { get; }

    public uint[] ChosenScript { get; } = new uint[2];

    public bool[] FoundScript { get; } = new bool[2];

    /// <summary>Adds a feature that is on (with <paramref name="value"/>) for all the text.</summary>
    public void EnableFeature(uint tag, FeatureFlags flags = FeatureFlags.None, int value = 1) => AddFeature(tag, flags | FeatureFlags.Global, value);

    public void EnableFeature(string tag, FeatureFlags flags = FeatureFlags.None, int value = 1) => EnableFeature(Tags.Make(tag), flags, value);

    /// <summary>Adds a feature that the text (or a shaper's masks) turns on where it applies.</summary>
    public void AddFeature(uint tag, FeatureFlags flags = FeatureFlags.None, int value = 1)
    {
        if (tag == 0) return;
        _features.Add(new FeatureInfo(tag, _features.Count + 1, value, flags, (flags & FeatureFlags.Global) != 0 ? value : 0, _currentStage[0], _currentStage[1]));
    }

    public void AddFeature(string tag, FeatureFlags flags = FeatureFlags.None, int value = 1) => AddFeature(Tags.Make(tag), flags, value);

    /// <summary>Turns a feature off, whatever added it.</summary>
    public void DisableFeature(string tag) => AddFeature(Tags.Make(tag), FeatureFlags.Global, 0);

    /// <summary>
    /// Whether the chosen language system of GSUB or GPOS offers <paramref name="tag"/> (HarfBuzz's
    /// <c>hb_ot_map_builder_t::has_feature</c>); the required feature doesn't count.
    /// </summary>
    public bool HasFeature(uint tag)
    {
        for (var table = 0; table < 2; table++)
        {
            var t = _layout.Table(table);
            if (t is null || _scriptIndex[table] == LayoutTable.NotFound) continue;
            foreach (var index in t.Language(_scriptIndex[table], _languageIndex[table]).Features)
            {
                if (index < t.FeatureCount && t.FeatureTag(index) == tag) return true;
            }
        }
        return false;
    }

    /// <summary>Ends the current GSUB stage, running <paramref name="pause"/> after it.</summary>
    public void AddSubstitutionPause(PauseFunction? pause) => AddPause(0, pause);

    public void AddPositioningPause(PauseFunction? pause) => AddPause(1, pause);

    private void AddPause(int table, PauseFunction? pause)
    {
        _stages[table].Add(new StageInfo(_currentStage[table], pause));
        _currentStage[table]++;
    }

    /// <summary>Allocates mask bits to the features found in the font and lists the lookups of each stage.</summary>
    internal (ShapePlan.FeatureMap[] Features, ShapePlan.LookupMap[][] Lookups, ShapePlan.StageMap[][] Stages, uint GlobalMask) Compile(FontLayout layout, ShapePlanKey key)
    {
        var globalMask = ShapePlan.GlobalBit;
        var requiredIndex = new int[2];
        var requiredTag = new uint[2];
        var requiredStage = new int[2];
        for (var table = 0; table < 2; table++)
        {
            requiredIndex[table] = LayoutTable.NotFound;
            var t = layout.Table(table);
            if (t is null || _scriptIndex[table] == LayoutTable.NotFound) continue;
            var required = t.Language(_scriptIndex[table], _languageIndex[table]).RequiredFeature;
            if (required != LayoutTable.NotFound && required < t.FeatureCount)
            {
                requiredIndex[table] = required;
                requiredTag[table] = t.FeatureTag(required);
            }
            else if (required != LayoutTable.NotFound)
            {
                // An index past the feature list names no feature and finds no lookups.
                requiredIndex[table] = required;
            }
        }

        // Sort the features and merge duplicates: a later global setting overrides, a later ranged one widens.
        var infos = _features.ToArray();
        Array.Sort(infos, (a, b) => a.Tag != b.Tag ? a.Tag.CompareTo(b.Tag) : a.Sequence.CompareTo(b.Sequence));
        var count = 0;
        for (var i = 0; i < infos.Length; i++)
        {
            if (count == 0 || infos[i].Tag != infos[count - 1].Tag)
            {
                infos[count++] = infos[i];
                continue;
            }
            ref var merged = ref infos[count - 1];
            var next = infos[i];
            if ((next.Flags & FeatureFlags.Global) != 0)
            {
                merged.Flags |= FeatureFlags.Global;
                merged.MaxValue = next.MaxValue;
                merged.DefaultValue = next.DefaultValue;
            }
            else
            {
                merged.Flags &= ~FeatureFlags.Global;
                merged.MaxValue = Math.Max(merged.MaxValue, next.MaxValue);
            }
            merged.Flags |= next.Flags & FeatureFlags.HasFallback;
            merged.Stage0 = Math.Min(merged.Stage0, next.Stage0);
            merged.Stage1 = Math.Min(merged.Stage1, next.Stage1);
        }

        // The features the language systems offer, the first of each tag winning.
        var featureIndices = new Dictionary<uint, int>[2];
        for (var table = 0; table < 2; table++)
        {
            featureIndices[table] = new Dictionary<uint, int>();
            var t = layout.Table(table);
            if (t is null || _scriptIndex[table] == LayoutTable.NotFound) continue;
            var features = t.Language(_scriptIndex[table], _languageIndex[table]).Features;
            for (var i = features.Length - 1; i >= 0; i--)
            {
                if (features[i] < t.FeatureCount) featureIndices[table][t.FeatureTag(features[i])] = features[i];
            }
        }

        // Allocate bits: the global bit for a global feature with value 1, otherwise enough bits for its values.
        var maps = new List<ShapePlan.FeatureMap>();
        var nextBit = System.Numerics.BitOperations.PopCount(GlyphFlags.Defined) + 1;
        for (var i = 0; i < count; i++)
        {
            var info = infos[i];
            var usesGlobalBit = (info.Flags & FeatureFlags.Global) != 0 && info.MaxValue == 1;
            var bitsNeeded = usesGlobalBit ? 0 : Math.Min(8, ShapePlan.BitStorage(info.MaxValue));
            if (info.MaxValue == 0 || nextBit + bitsNeeded >= 31) continue; // disabled, or out of bits

            var found = false;
            var index = new int[2];
            for (var table = 0; table < 2; table++)
            {
                if (requiredTag[table] == info.Tag) requiredStage[table] = table == 0 ? info.Stage0 : info.Stage1;
                if (featureIndices[table].TryGetValue(info.Tag, out var featureIndex))
                {
                    index[table] = featureIndex;
                    found = true;
                }
                else
                {
                    index[table] = LayoutTable.NotFound;
                }
            }
            if (!found && (info.Flags & FeatureFlags.GlobalSearch) != 0)
            {
                for (var table = 0; table < 2; table++)
                {
                    var t = layout.Table(table);
                    if (t is null) continue;
                    var featureIndex = t.FindFeature(info.Tag);
                    if (featureIndex != LayoutTable.NotFound)
                    {
                        index[table] = featureIndex;
                        found = true;
                    }
                }
            }
            if (!found && (info.Flags & FeatureFlags.HasFallback) == 0) continue;

            int shift;
            uint mask;
            if (usesGlobalBit)
            {
                shift = 31;
                mask = ShapePlan.GlobalBit;
            }
            else
            {
                shift = nextBit;
                mask = (uint)((1L << (nextBit + bitsNeeded)) - (1L << nextBit));
                nextBit += bitsNeeded;
                globalMask |= ((uint)info.DefaultValue << shift) & mask;
            }
            maps.Add(new ShapePlan.FeatureMap(info.Tag, index[0], index[1], info.Stage0, info.Stage1,
                (info.Flags & FeatureFlags.ManualZwnj) == 0, (info.Flags & FeatureFlags.ManualZwj) == 0,
                (info.Flags & FeatureFlags.Random) != 0, (info.Flags & FeatureFlags.PerSyllable) != 0,
                shift, mask, (1u << shift) & mask, !found));
        }

        AddSubstitutionPause(null);
        AddPositioningPause(null);

        var lookups = new ShapePlan.LookupMap[2][];
        var stages = new ShapePlan.StageMap[2][];
        for (var table = 0; table < 2; table++)
        {
            var t = layout.Table(table);
            var tableLookups = new List<ShapePlan.LookupMap>();
            var tableStages = new List<ShapePlan.StageMap>();
            var stageIndex = 0;
            var lastCount = 0;
            for (var stage = 0; stage < _currentStage[table]; stage++)
            {
                if (t is not null)
                {
                    if (requiredIndex[table] != LayoutTable.NotFound && requiredStage[table] == stage)
                        AddLookups(t, table, requiredIndex[table], key, ShapePlan.GlobalBit, true, true, false, false, 0, tableLookups);
                    foreach (var feature in maps)
                    {
                        var featureStage = table == 0 ? feature.SubstitutionStage : feature.PositioningStage;
                        var featureIndex = table == 0 ? feature.SubstitutionIndex : feature.PositioningIndex;
                        if (featureStage == stage)
                            AddLookups(t, table, featureIndex, key, feature.Mask, feature.AutoZwnj, feature.AutoZwj, feature.Random, feature.PerSyllable, feature.Tag, tableLookups);
                    }
                }

                // Sort the stage's lookups by index and merge duplicates.
                if (lastCount + 1 < tableLookups.Count)
                {
                    var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tableLookups)[lastCount..];
                    SortStable(span);
                    var j = lastCount;
                    for (var i = j + 1; i < tableLookups.Count; i++)
                    {
                        if (tableLookups[i].Index != tableLookups[j].Index)
                        {
                            tableLookups[++j] = tableLookups[i];
                        }
                        else
                        {
                            var merged = tableLookups[j];
                            tableLookups[j] = merged with
                            {
                                Mask = merged.Mask | tableLookups[i].Mask,
                                AutoZwnj = merged.AutoZwnj && tableLookups[i].AutoZwnj,
                                AutoZwj = merged.AutoZwj && tableLookups[i].AutoZwj,
                            };
                        }
                    }
                    tableLookups.RemoveRange(j + 1, tableLookups.Count - j - 1);
                }
                lastCount = tableLookups.Count;
                if (stageIndex < _stages[table].Count && _stages[table][stageIndex].Index == stage)
                {
                    tableStages.Add(new ShapePlan.StageMap(lastCount, _stages[table][stageIndex].Pause));
                    stageIndex++;
                }
            }
            lookups[table] = [.. tableLookups];
            stages[table] = [.. tableStages];
        }

        var sorted = maps.ToArray();
        Array.Sort(sorted, (a, b) => a.Tag.CompareTo(b.Tag));
        return (sorted, lookups, stages, globalMask);
    }

    private static void AddLookups(LayoutTable table, int tableIndex, int featureIndex, ShapePlanKey key, uint mask, bool autoZwnj, bool autoZwj, bool random, bool perSyllable, uint tag, List<ShapePlan.LookupMap> lookups)
    {
        if (featureIndex == LayoutTable.NotFound || featureIndex >= table.FeatureCount) return;
        if (key.LookupVariation(tableIndex, featureIndex, out var varied))
        {
            foreach (var lookup in varied)
            {
                if (lookup >= table.LookupCount) continue;
                lookups.Add(new ShapePlan.LookupMap((ushort)lookup, mask, autoZwnj, autoZwj, random, perSyllable, tag));
            }
            return;
        }
        foreach (var lookup in table.FeatureLookups(featureIndex, key.Variation(tableIndex)))
        {
            if (lookup >= table.LookupCount) continue;
            lookups.Add(new ShapePlan.LookupMap(lookup, mask, autoZwnj, autoZwj, random, perSyllable, tag));
        }
    }

    /// <summary>Sorts lookups by index; equal indices keep their order (an insertion sort, as stages are short).</summary>
    private static void SortStable(Span<ShapePlan.LookupMap> lookups)
    {
        for (var i = 1; i < lookups.Length; i++)
        {
            var item = lookups[i];
            var j = i - 1;
            while (j >= 0 && lookups[j].Index > item.Index)
            {
                lookups[j + 1] = lookups[j];
                j--;
            }
            lookups[j + 1] = item;
        }
    }

    /// <summary>Picks the script of the table to use: the run's own, else DFLT, dflt or latn. True when the run's own was found.</summary>
    private static bool SelectScript(LayoutTable table, Script script, out int index, out uint chosen)
    {
        Span<uint> tags = stackalloc uint[3];
        var count = ScriptTags.ForScript(script, tags);
        for (var i = 0; i < count; i++)
        {
            index = table.FindScript(tags[i]);
            if (index != LayoutTable.NotFound)
            {
                chosen = tags[i];
                return true;
            }
        }
        foreach (var fallback in (ReadOnlySpan<uint>)[ScriptTags.DefaultScript, ScriptTags.DefaultLanguage, ScriptTags.Latin])
        {
            index = table.FindScript(fallback);
            if (index != LayoutTable.NotFound)
            {
                chosen = fallback;
                return false;
            }
        }
        index = LayoutTable.NotFound;
        chosen = 0;
        return false;
    }

    /// <summary>
    /// Picks the language system: the first of the requested ones the script has, else dflt, else the script's
    /// default (HarfBuzz's <c>hb_ot_layout_script_select_language2</c>).
    /// </summary>
    private static int SelectLanguage(LayoutTable table, int script, in OpenTypeLanguage language)
    {
        for (var i = 0; i < language.Count; i++)
        {
            var index = table.FindLanguage(script, language[i]);
            if (index != LayoutTable.NotFound) return index;
        }
        return table.FindLanguage(script, ScriptTags.DefaultLanguage);
    }

    private record struct FeatureInfo(uint Tag, int Sequence, int MaxValue, FeatureFlags Flags, int DefaultValue, int Stage0, int Stage1);

    private readonly record struct StageInfo(int Index, PauseFunction? Pause);
}
