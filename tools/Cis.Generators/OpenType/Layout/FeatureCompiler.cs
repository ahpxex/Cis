namespace Cis.Generators.OpenType.Layout;

/// <summary>
/// Compiles a <see cref="FeatureFile"/> into GSUB, GPOS and GDEF as fontTools 4.63's <c>feaLib.builder.Builder</c> does:
/// the statements in file order drive the same state (language systems, the current feature, lookup and flags), the
/// rules go into the same lookup builders, and the tables come out with the same lookups, features and scripts in the
/// same order, so that they compile to the same bytes.
/// </summary>
internal sealed class FeatureCompiler
{
    private static readonly (string Script, string Language)[] s_defaultLanguageSystem = [("DFLT", "dflt")];

    private readonly GlyphMap _glyphs;
    private readonly FeatureFile _file;
    private readonly bool _writeGpos7;

    private readonly List<(string Script, string Language)> _defaultLanguageSystems = [];
    private bool _seenNonDefaultScript;
    private IReadOnlyList<(string Script, string Language)>? _languageSystems;
    private string _script = "DFLT";
    private int _lookupFlag;
    private int? _markFilterSet;
    private bool _useExtension;
    private LookupBuilder? _currentLookup;
    private string? _currentLookupName;
    private string? _currentFeature;

    private readonly List<LookupBuilder> _lookups = [];
    private readonly Dictionary<string, LookupBuilder?> _namedLookups = new(StringComparer.Ordinal);
    private Dictionary<(string Script, string Language, string Feature), List<LookupBuilder>> _features = [];
    private readonly Dictionary<(string Script, string Language), string> _requiredFeatures = [];
    private readonly Dictionary<string, int> _glyphClassDefs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Id, List<string> Glyphs)> _markFilterSets = new(StringComparer.Ordinal);

    private FeatureCompiler(GlyphMap glyphs, FeatureFile file, bool writeGpos7)
    {
        _glyphs = glyphs;
        _file = file;
        _writeGpos7 = writeGpos7;
    }

    /// <summary>
    /// The tables of <paramref name="tables"/> (of GSUB, GPOS and GDEF) the feature file makes, each null when it makes
    /// nothing for it, so that the font drops the table (as <c>addOpenTypeFeaturesFromString</c> deletes it). With
    /// <paramref name="writeGpos7"/>, contextual positioning without backtrack or look ahead is GPOS 7, as with
    /// fontTools' <c>WRITE_GPOS7</c>.
    /// </summary>
    public static Dictionary<string, LayoutTable?> Compile(string text, GlyphMap glyphs, IReadOnlyCollection<string> tables, bool writeGpos7 = false)
    {
        if (tables.Except(["GSUB", "GPOS", "GDEF"]).FirstOrDefault() is { } unsupported) throw new GeneratorException($"table {unsupported} isn't compiled from feature files here");
        var file = FeatureFile.Parse(text, glyphs.Contains);
        var compiler = new FeatureCompiler(glyphs, file, writeGpos7);
        foreach (var statement in file.Statements) compiler.Build(statement);
        var result = new Dictionary<string, LayoutTable?>(StringComparer.Ordinal);
        foreach (var tag in new[] { "GPOS", "GSUB" })
        {
            if (!tables.Contains(tag)) continue;
            var table = compiler.MakeTable(tag);
            result[tag] = table.Scripts.Count > 0 || table.Features.Count > 0 || table.Lookups.Count > 0 ? table : null;
        }
        if (tables.Contains("GDEF")) result["GDEF"] = compiler.BuildGdef();
        return result;
    }

    /// <summary>The usMaxContext of a font with these layout tables (<c>maxCtxFont</c>).</summary>
    public static int MaxContext(IEnumerable<LayoutHeader> tables) =>
        tables.SelectMany(t => t.Lookups).SelectMany(l => l.Subtables).Select(s => s.MaxContext).DefaultIfEmpty(0).Max();

    private void Build(FeaStatement statement)
    {
        switch (statement)
        {
            case LanguageSystemStatement s:
                AddLanguageSystem(s);
                break;
            case FeatureBlock block:
                BuildFeature(block);
                break;
            case LookupBlock block:
                BuildLookupBlock(block);
                break;
            case LookupReferenceStatement s:
                _currentLookup = null;
                if (_namedLookups[s.Name] is { } lookup) AddLookupToFeature(lookup, _currentFeature!);
                break;
            case GlyphClassDefStatement s:
                AddGlyphClassDef(s);
                break;
            case ScriptStatement s:
                SetScript(s);
                break;
            case LanguageStatement s:
                SetLanguage(s.Line, s.Language, s.IncludeDefault, s.Required);
                break;
            case LookupFlagStatement s:
                SetLookupFlag(s);
                break;
            case SingleSubstStatement s:
                AddSingleSubst(s);
                break;
            case MultipleSubstStatement s:
                AddMultipleSubst(s);
                break;
            case AlternateSubstStatement s:
                AddAlternateSubst(s);
                break;
            case LigatureSubstStatement s:
                AddLigatureSubst(s);
                break;
            case ChainContextStatement s:
                AddChainContext(s.Line, s.Gpos, Sets(s.Prefix), Sets(s.Glyphs), Sets(s.Suffix), [.. s.Lookups.Names.Select(ResolveLookups)]);
                break;
            case IgnoreStatement s:
                foreach (var (prefix, glyphs, suffix) in s.Contexts) AddChainContext(s.Line, s.Gpos, Sets(prefix), Sets(glyphs), Sets(suffix), []);
                break;
            case ReverseSubstStatement s:
                AddReverseSubst(s);
                break;
            case SinglePosStatement s:
                AddSinglePos(s);
                break;
            case PairPosStatement s:
                AddPairPos(s);
                break;
            case CursivePosStatement s:
                AddCursivePos(s);
                break;
            case MarkPosStatement s:
                AddMarkPos(s);
                break;
            default:
                throw new GeneratorException($"feature file, line {statement.Line}: a statement this compiler doesn't build");
        }
    }

    private static List<IReadOnlyList<string>> Sets(IReadOnlyList<GlyphExpr> expressions) => [.. expressions.Select(e => e.GlyphSet())];

    private static GeneratorException Error(int line, string message) => new($"feature file, line {line}: {message}");

    // Language systems, features and lookup blocks.

    private void AddLanguageSystem(LanguageSystemStatement s)
    {
        if (s.Script == "DFLT" && s.Language == "dflt" && _defaultLanguageSystems.Count > 0)
            throw Error(s.Line, "\"languagesystem DFLT dflt\" must be the first languagesystem statement");
        if (s.Script == "DFLT")
        {
            if (_seenNonDefaultScript) throw Error(s.Line, "languagesystems of the DFLT script must come before the others");
        }
        else
        {
            _seenNonDefaultScript = true;
        }
        if (_defaultLanguageSystems.Contains((s.Script, s.Language))) throw Error(s.Line, $"languagesystem {s.Script} {s.Language} twice");
        _defaultLanguageSystems.Add((s.Script, s.Language));
    }

    private IReadOnlyList<(string Script, string Language)> DefaultLanguageSystems =>
        _defaultLanguageSystems.Count > 0 ? [.. _defaultLanguageSystems] : s_defaultLanguageSystem;

    /// <summary>
    /// A feature block (<c>FeatureBlock.build</c>): its rules go into a dictionary of its own, as <c>exclude_dflt</c>
    /// changes only what the block added, merged into the features after it.
    /// </summary>
    private void BuildFeature(FeatureBlock block)
    {
        _languageSystems = DefaultLanguageSystems;
        _script = "DFLT";
        _currentLookup = null;
        _currentFeature = block.Tag;
        _lookupFlag = 0;
        _markFilterSet = null;
        _useExtension = false;
        var features = _features;
        _features = [];
        foreach (var statement in block.Statements) Build(statement);
        foreach (var (key, lookups) in _features)
        {
            if (!features.TryGetValue(key, out var list)) features[key] = list = [];
            list.AddRange(lookups);
        }
        _features = features;
        _currentFeature = null;
        _languageSystems = null;
        _currentLookup = null;
        _lookupFlag = 0;
        _markFilterSet = null;
        _useExtension = false;
    }

    private void BuildLookupBlock(LookupBlock block)
    {
        if (_namedLookups.ContainsKey(block.Name)) throw Error(block.Line, $"lookup {block.Name} has already been defined");
        _currentLookupName = block.Name;
        _namedLookups[block.Name] = null;
        _currentLookup = null;
        _useExtension = block.UseExtension;
        if (_currentFeature is null)
        {
            _lookupFlag = 0;
            _markFilterSet = null;
        }
        foreach (var statement in block.Statements) Build(statement);
        _currentLookupName = null;
        _currentLookup = null;
        _useExtension = false;
        if (_currentFeature is null)
        {
            _lookupFlag = 0;
            _markFilterSet = null;
        }
    }

    private void AddLookupToFeature(LookupBuilder lookup, string feature)
    {
        foreach (var (script, language) in _languageSystems!)
        {
            if (!_features.TryGetValue((script, language, feature), out var list)) _features[(script, language, feature)] = list = [];
            list.Add(lookup);
        }
    }

    private void SetScript(ScriptStatement s)
    {
        if (_currentFeature is null) throw Error(s.Line, "a script statement outside a feature");
        if (_languageSystems is [var only] && only == (s.Script, "dflt")) return;
        _currentLookup = null;
        _script = s.Script;
        _lookupFlag = 0;
        _markFilterSet = null;
        SetLanguage(s.Line, "dflt", includeDefault: true, required: false);
    }

    private void SetLanguage(int line, string language, bool includeDefault, bool required)
    {
        if (_currentFeature is null) throw Error(line, "a language statement outside a feature");
        _currentLookup = null;
        var key = (_script, language, _currentFeature);
        var defaults = _features.GetValueOrDefault((_script, "dflt", _currentFeature));
        if ((language == "dflt" || includeDefault) && defaults is { Count: > 0 })
        {
            _features[key] = [.. defaults];
        }
        else
        {
            var current = _features.GetValueOrDefault(key) ?? [];
            if (current.Count > 0 && defaults is null) throw Error(line, "exclude_dflt with no default lookups (fontTools fails here)");
            _features[key] = [.. current.Where(l => !defaults!.Contains(l))];
        }
        _languageSystems = [(_script, language)];
        if (required)
        {
            if (!_requiredFeatures.TryAdd((_script, language), _currentFeature)) throw Error(line, $"language {language} of {_script} has a required feature already");
        }
    }

    private void SetLookupFlag(LookupFlagStatement s)
    {
        var value = s.Value & 0xFF;
        if (s.MarkFilteringSet is { } filter)
        {
            var glyphs = filter.GlyphSet().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var key = string.Join(' ', glyphs);
            if (!_markFilterSets.TryGetValue(key, out var set)) _markFilterSets[key] = set = (_markFilterSets.Count, glyphs);
            value |= 0x10;
            _markFilterSet = set.Id;
        }
        else
        {
            _markFilterSet = null;
        }
        _lookupFlag = value;
    }

    /// <summary>
    /// The lookup a rule goes into (<c>get_lookup_</c>): the current one while it is of the same kind, with the same
    /// flags and room for the rule, else a new one, which joins the named lookup or the feature being built.
    /// </summary>
    private T GetLookup<T>(int line, Func<T> create, Func<T, bool>? sameKind = null, Func<T, bool>? canAdd = null) where T : LookupBuilder
    {
        if (_currentLookup is T current && current.GetType() == typeof(T) && (sameKind?.Invoke(current) ?? true)
            && current.LookupFlag == _lookupFlag && current.MarkFilterSet == _markFilterSet && (canAdd?.Invoke(current) ?? true))
        {
            return current;
        }
        if (_currentLookupName is not null && _currentLookup is not null)
            throw Error(line, "within a named lookup block, all rules must be of the same lookup type and flag");
        var lookup = create();
        lookup.LookupFlag = _lookupFlag;
        lookup.MarkFilterSet = _markFilterSet;
        lookup.Extension = _useExtension;
        _currentLookup = lookup;
        _lookups.Add(lookup);
        if (_currentLookupName is not null) _namedLookups[_currentLookupName] = lookup;
        if (_currentFeature is not null) AddLookupToFeature(lookup, _currentFeature);
        return lookup;
    }

    /// <summary>A lookup a contextual rule applies, which joins no feature (<c>get_chained_lookup_</c>).</summary>
    private T GetChainedLookup<T>(Func<T> create) where T : LookupBuilder
    {
        var lookup = create();
        lookup.LookupFlag = _lookupFlag;
        lookup.MarkFilterSet = _markFilterSet;
        lookup.Extension = _useExtension;
        _lookups.Add(lookup);
        return lookup;
    }

    private IReadOnlyList<LookupBuilder>? ResolveLookups(IReadOnlyList<string>? names) =>
        names?.Select(n => _namedLookups.GetValueOrDefault(n) ?? throw new GeneratorException($"lookup {n} is empty or not defined yet (fontTools fails here)")).ToList();

    // Substitution.

    private void AddAnySubst(int line, List<(IReadOnlyList<string> Input, IReadOnlyList<string> Output)> mapping)
    {
        var lookup = GetLookup(line, () => new AnySubstBuilder(_glyphs), canAdd: b => b.CanAdd(mapping));
        foreach (var (input, output) in mapping)
        {
            var key = AnySubstBuilder.Key(input);
            if (lookup.Mapping.TryGetValue(key, out var existing) && !existing.Output.SequenceEqual(output, StringComparer.Ordinal))
                throw Error(line, $"a substitution for {key} already");
            lookup.Mapping[key] = (input, output);
        }
    }

    private void AddSingleSubst(SingleSubstStatement s)
    {
        if (_currentFeature == "aalt") throw Error(s.Line, "feature aalt isn't supported");
        var prefix = Sets(s.Prefix);
        var suffix = Sets(s.Suffix);
        var originals = s.Glyphs.GlyphSet();
        var replacements = s.Replacement.GlyphSet();
        // OrderedDict(zip(originals, replaces)): a repeated glyph keeps its first place and its last replacement.
        var mapping = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < originals.Count; i++) mapping[originals[i]] = replacements.Count == 1 ? replacements[0] : replacements[i];
        if (prefix.Count > 0 || suffix.Count > 0 || s.ForceChain)
        {
            if (mapping.Count == 0 || prefix.Any(p => p.Count == 0) || suffix.Any(p => p.Count == 0)) throw Error(s.Line, "an empty glyph class in a contextual substitution");
            var chain = GetLookup(s.Line, () => new ChainContextBuilder(_glyphs, false, _writeGpos7), b => !b.Gpos);
            var sub = FindChainableSubst<SingleSubstBuilder>(chain, (b, glyph) => !mapping.TryGetValue(glyph, out var to) || to == b.Mapping[glyph], b => b.Mapping.Keys)
                ?? GetChainedLookup(() => new SingleSubstBuilder(_glyphs));
            foreach (var (from, to) in mapping) sub.Mapping[from] = to;
            AddContextualRule(chain, prefix, [[.. mapping.Keys]], suffix, [sub]);
            return;
        }
        AddAnySubst(s.Line, [.. mapping.Select(m => ((IReadOnlyList<string>)[m.Key], (IReadOnlyList<string>)[m.Value]))]);
    }

    private void AddMultipleSubst(MultipleSubstStatement s)
    {
        var prefix = Sets(s.Prefix);
        var suffix = Sets(s.Suffix);
        var originals = s.Glyph.GlyphSet();
        var replaces = s.Replacement.Select(r =>
        {
            var set = r.GlyphSet();
            return set.Count == 1 && originals.Count != 1 ? [.. Enumerable.Repeat(set[0], originals.Count)] : set;
        }).ToList();
        HashSet<string> seen = new(StringComparer.Ordinal);
        for (var i = 0; i < originals.Count; i++)
        {
            if (!seen.Add(originals[i])) continue;
            // list(zip(*replaces)): as long as the shortest replacement.
            IReadOnlyList<string> output = replaces.Count > 0 && i < replaces.Min(r => r.Count) ? [.. replaces.Select(r => r[i])] : [];
            if (prefix.Count > 0 || suffix.Count > 0 || s.ForceChain)
            {
                if (prefix.Any(p => p.Count == 0) || suffix.Any(p => p.Count == 0)) throw Error(s.Line, "an empty glyph class in a contextual substitution");
                var glyph = originals[i];
                var chain = GetLookup(s.Line, () => new ChainContextBuilder(_glyphs, false, _writeGpos7), b => !b.Gpos);
                var sub = FindChainableSubst<MultipleSubstBuilder>(chain, (b, g) => g != glyph || b.Mapping[g].SequenceEqual(output, StringComparer.Ordinal), b => b.Mapping.Keys)
                    ?? GetChainedLookup(() => new MultipleSubstBuilder(_glyphs));
                sub.Mapping[glyph] = output;
                AddContextualRule(chain, prefix, [[glyph]], suffix, [sub]);
            }
            else
            {
                AddAnySubst(s.Line, [([originals[i]], output)]);
            }
        }
    }

    private void AddAlternateSubst(AlternateSubstStatement s)
    {
        if (_currentFeature == "aalt") throw Error(s.Line, "feature aalt isn't supported");
        var glyph = s.Glyph.GlyphSet()[0];
        var prefix = Sets(s.Prefix);
        var suffix = Sets(s.Suffix);
        AlternateSubstBuilder lookup;
        if (prefix.Count > 0 || suffix.Count > 0)
        {
            var chain = GetLookup(s.Line, () => new ChainContextBuilder(_glyphs, false, _writeGpos7), b => !b.Gpos);
            lookup = FindChainable<AlternateSubstBuilder>(chain, b => !b.Alternates.ContainsKey(glyph)) ?? GetChainedLookup(() => new AlternateSubstBuilder(_glyphs));
            AddContextualRule(chain, prefix, [[glyph]], suffix, [lookup]);
        }
        else
        {
            lookup = GetLookup(s.Line, () => new AlternateSubstBuilder(_glyphs));
        }
        if (!lookup.Alternates.TryAdd(glyph, [.. s.Replacement.GlyphSet()])) throw Error(s.Line, $"alternates for {glyph} already");
    }

    private void AddLigatureSubst(LigatureSubstStatement s)
    {
        var prefix = Sets(s.Prefix);
        var glyphs = Sets(s.Glyphs);
        var suffix = Sets(s.Suffix);
        var sequences = Product(glyphs);
        if (prefix.Count > 0 || suffix.Count > 0 || s.ForceChain)
        {
            if (prefix.Any(p => p.Count == 0) || suffix.Any(p => p.Count == 0)) throw Error(s.Line, "an empty glyph class in a contextual substitution");
            var chain = GetLookup(s.Line, () => new ChainContextBuilder(_glyphs, false, _writeGpos7), b => !b.Gpos);
            var sub = FindChainable<LigatureSubstBuilder>(chain, b => sequences.All(q => (b.Get(q) ?? s.Replacement) == s.Replacement))
                ?? GetChainedLookup(() => new LigatureSubstBuilder(_glyphs));
            foreach (var sequence in sequences)
            {
                if ((sub.Get(sequence) ?? s.Replacement) != s.Replacement) throw Error(s.Line, $"conflicting ligatures for {string.Join(' ', sequence)}");
                sub.Add(sequence, s.Replacement);
            }
            // Appended as it is, not merged with the rule before (add_ligature_subst_chained_).
            chain.Rules.Add(new ContextualRule(prefix, glyphs, suffix, [sub]));
            return;
        }
        if (glyphs.Any(g => g.Count == 0)) throw Error(s.Line, "an empty glyph class in a substitution");
        AddAnySubst(s.Line, [.. sequences.Select(q => (q, (IReadOnlyList<string>)[s.Replacement]))]);
    }

    private void AddReverseSubst(ReverseSubstStatement s)
    {
        var originals = s.Glyphs.GlyphSet();
        var replacements = s.Replacement.GlyphSet();
        if (originals.Count == 0) throw Error(s.Line, "an empty glyph class in a substitution");
        var mapping = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < originals.Count; i++) mapping[originals[i]] = replacements.Count == 1 ? replacements[0] : replacements[i];
        var lookup = GetLookup(s.Line, () => new ReverseChainSingleSubstBuilder(_glyphs));
        lookup.Rules.Add((Sets(s.Prefix), Sets(s.Suffix), [.. mapping.Select(m => (m.Key, m.Value))]));
    }

    private void AddChainContext(int line, bool gpos, List<IReadOnlyList<string>> prefix, List<IReadOnlyList<string>> glyphs, List<IReadOnlyList<string>> suffix, IReadOnlyList<object?> lookups)
    {
        if (glyphs.Any(g => g.Count == 0) || prefix.Any(p => p.Count == 0) || suffix.Any(p => p.Count == 0)) throw Error(line, "an empty glyph class in a contextual rule");
        var chain = GetLookup(line, () => new ChainContextBuilder(_glyphs, gpos, _writeGpos7), b => b.Gpos == gpos);
        AddContextualRule(chain, prefix, glyphs, suffix, lookups);
    }

    /// <summary>
    /// Adds a rule, or widens the last one when both have one input position and the same context and lookups
    /// (<c>_add_contextual_rule</c>).
    /// </summary>
    private static void AddContextualRule(ChainContextBuilder chain, IReadOnlyList<IReadOnlyList<string>> prefix, List<IReadOnlyList<string>> glyphs, IReadOnlyList<IReadOnlyList<string>> suffix, IReadOnlyList<object?> lookups)
    {
        if (glyphs.Count == 1 && chain.Rules.Count > 0)
        {
            var last = chain.Rules[^1];
            if (last.Glyphs.Count == 1 && ContextualRule.SameSets(last.Prefix, prefix) && ContextualRule.SameSets(last.Suffix, suffix) && ContextualRule.SameLookups(last.Lookups, lookups))
            {
                last.Glyphs[0] = [.. last.Glyphs[0].Union(glyphs[0], StringComparer.Ordinal).Order(StringComparer.Ordinal)];
                return;
            }
        }
        chain.Rules.Add(new ContextualRule(prefix, glyphs, suffix, lookups));
    }

    /// <summary>
    /// The earliest lookup of type <typeparamref name="T"/> the chain's rules apply that <paramref name="fits"/>
    /// (<c>find_chainable_*</c>: the rules are searched from the last, and the last match found is kept).
    /// </summary>
    private static T? FindChainable<T>(ChainContextBuilder chain, Func<T, bool> fits) where T : LookupBuilder
    {
        T? result = null;
        for (var r = chain.Rules.Count - 1; r >= 0; r--)
        {
            foreach (var slot in chain.Rules[r].Lookups)
            {
                if (slot is T sub && fits(sub)) result = sub;
            }
        }
        return result;
    }

    /// <summary><c>find_chainable_subst</c>: a lookup none of whose glyphs the new mapping maps elsewhere.</summary>
    private static T? FindChainableSubst<T>(ChainContextBuilder chain, Func<T, string, bool> agrees, Func<T, IEnumerable<string>> keys) where T : LookupBuilder =>
        FindChainable<T>(chain, b => keys(b).All(g => agrees(b, g)));

    private static List<IReadOnlyList<string>> Product(IReadOnlyList<IReadOnlyList<string>> sets)
    {
        List<IReadOnlyList<string>> result = [[]];
        foreach (var set in sets) result = [.. result.SelectMany(prefix => set.Select(g => (IReadOnlyList<string>)[.. prefix, g]))];
        return result;
    }

    // Positioning.

    /// <summary>
    /// The value record of a value as written (<c>makeOpenTypeValueRecord</c>): the fields given and not zero; none
    /// for no value; in a pair, a zero advance when no field is left.
    /// </summary>
    private static ValueRecord? ValueOf(FeaValue? value, bool pair)
    {
        if (value is not { IsSet: true }) return null;
        static int? NonZero(int? v) => v is null or 0 ? null : v;
        var record = new ValueRecord(NonZero(value.XPlacement), NonZero(value.YPlacement), NonZero(value.XAdvance), NonZero(value.YAdvance));
        return pair && record.Format == 0 ? new ValueRecord(XAdvance: 0) : record;
    }

    private void AddSinglePos(SinglePosStatement s)
    {
        var prefix = Sets(s.Prefix);
        var suffix = Sets(s.Suffix);
        if (prefix.Count > 0 || suffix.Count > 0 || s.ForceChain)
        {
            if (s.Positions.Count == 0 || prefix.Any(p => p.Count == 0) || suffix.Any(p => p.Count == 0)) throw Error(s.Line, "an empty glyph class in contextual positioning");
            var chain = GetLookup(s.Line, () => new ChainContextBuilder(_glyphs, true, _writeGpos7), b => b.Gpos);
            List<object?> targets = [.. chain.Rules.SelectMany(r => r.Lookups)];
            List<object?> subs = [];
            foreach (var (glyphExpr, value) in s.Positions)
            {
                if (value is null)
                {
                    subs.Add(null);
                    continue;
                }
                var glyphs = glyphExpr.GlyphSet();
                var record = ValueOf(value, pair: false) ?? throw Error(s.Line, "a <NULL> value in contextual positioning (fontTools fails here)");
                SinglePosBuilder? sub = null;
                for (var i = targets.Count - 1; i >= 0; i--)
                {
                    if (targets[i] is SinglePosBuilder candidate && glyphs.All(g => candidate.CanAdd(g, record))) sub = candidate;
                }
                if (sub is null)
                {
                    sub = GetChainedLookup(() => new SinglePosBuilder(_glyphs));
                    targets.Add(sub);
                }
                foreach (var glyph in glyphs) sub.Add(glyph, record);
                subs.Add(sub);
            }
            AddContextualRule(chain, prefix, [.. s.Positions.Select(p => p.Glyphs.GlyphSet())], suffix, subs);
            return;
        }
        var lookup = GetLookup(s.Line, () => new SinglePosBuilder(_glyphs));
        foreach (var (glyphExpr, value) in s.Positions)
        {
            var glyphs = glyphExpr.GlyphSet();
            if (glyphs.Count == 0) throw Error(s.Line, "an empty glyph class in positioning");
            var record = ValueOf(value, pair: false) ?? new ValueRecord();
            foreach (var glyph in glyphs)
            {
                if (!lookup.CanAdd(glyph, record)) throw Error(s.Line, $"a different position for {glyph} already");
                lookup.Add(glyph, record);
            }
        }
    }

    private void AddPairPos(PairPosStatement s)
    {
        var value1 = ValueOf(s.Value1, pair: true);
        var value2 = ValueOf(s.Value2, pair: true);
        if (s.Enumerated)
        {
            var any = false;
            foreach (var glyph1 in s.Glyphs1.GlyphSet())
            {
                foreach (var glyph2 in s.Glyphs2.GlyphSet())
                {
                    any = true;
                    GetLookup(s.Line, () => new PairPosBuilder(_glyphs)).AddGlyphPair(glyph1, value1, glyph2, value2);
                }
            }
            if (!any) throw Error(s.Line, "an empty glyph class in positioning");
            return;
        }
        if (s.Glyphs1 is GlyphNameExpr first && s.Glyphs2 is GlyphNameExpr second)
        {
            GetLookup(s.Line, () => new PairPosBuilder(_glyphs)).AddGlyphPair(first.Glyph, value1, second.Glyph, value2);
            return;
        }
        var class1 = s.Glyphs1.GlyphSet();
        var class2 = s.Glyphs2.GlyphSet();
        if (class1.Count == 0 || class2.Count == 0) throw Error(s.Line, "an empty glyph class in positioning");
        GetLookup(s.Line, () => new PairPosBuilder(_glyphs)).AddClassPair(
            [.. class1.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], value1,
            [.. class2.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], value2);
    }

    private void AddCursivePos(CursivePosStatement s)
    {
        var glyphs = s.Glyphs.GlyphSet();
        if (glyphs.Count == 0) throw Error(s.Line, "an empty glyph class in positioning");
        var lookup = GetLookup(s.Line, () => new CursivePosBuilder(_glyphs));
        foreach (var glyph in glyphs) lookup.Attachments[glyph] = (s.Entry, s.Exit);
    }

    private void AddMarkPos(MarkPosStatement s)
    {
        var builder = GetLookup(s.Line, () => new MarkPosBuilder(_glyphs, s.LookupType), b => b.Type == s.LookupType);
        var bases = s.Bases.GlyphSet();
        if (s.LookupType == 5)
        {
            if (bases.Count == 0) throw Error(s.Line, "an empty glyph class in positioning");
            List<Dictionary<string, Anchor?>> components = [];
            foreach (var marks in s.Components)
            {
                AddMarks(s.Line, builder, marks);
                var anchors = new Dictionary<string, Anchor?>(StringComparer.Ordinal);
                foreach (var (anchor, markClass) in marks) anchors[markClass.Name] = anchor;
                components.Add(anchors);
            }
            foreach (var glyph in bases) builder.Ligatures[glyph] = components;
            return;
        }
        var only = s.Components[0];
        AddMarks(s.Line, builder, only);
        if (bases.Count == 0) throw Error(s.Line, "an empty glyph class in positioning");
        foreach (var (anchor, markClass) in only)
        {
            foreach (var glyph in bases)
            {
                if (!builder.Bases.TryGetValue(glyph, out var anchors)) builder.Bases[glyph] = anchors = new(StringComparer.Ordinal);
                anchors[markClass.Name] = anchor;
            }
        }
    }

    /// <summary>Every mark of the classes, each with the anchor of its class's definition (<c>add_marks_</c>).</summary>
    private static void AddMarks(int line, MarkPosBuilder builder, IReadOnlyList<(Anchor? Anchor, MarkClass MarkClass)> marks)
    {
        foreach (var (_, markClass) in marks)
        {
            foreach (var definition in markClass.Definitions)
            {
                foreach (var mark in definition.Glyphs.GlyphSet())
                {
                    if (!builder.Marks.TryGetValue(mark, out var existing)) builder.Marks[mark] = (markClass.Name, definition.Anchor);
                    else if (existing.Class != markClass.Name) throw Error(line, $"glyph {mark} can't be in both @{existing.Class} and @{markClass.Name}");
                }
            }
        }
    }

    // GDEF.

    private void AddGlyphClassDef(GlyphClassDefStatement s)
    {
        void Set(GlyphExpr? glyphs, int glyphClass)
        {
            foreach (var glyph in glyphs?.GlyphSet() ?? [])
            {
                if (_glyphClassDefs.TryGetValue(glyph, out var old) && old != glyphClass) throw Error(s.Line, $"glyph {glyph} is in another class already");
                _glyphClassDefs[glyph] = glyphClass;
            }
        }
        Set(s.Bases, 1);
        Set(s.Ligatures, 2);
        Set(s.Marks, 3);
        Set(s.Components, 4);
    }

    /// <summary>
    /// GDEF (<c>buildGDEF</c>): glyph classes as <c>table GDEF</c> gives them, or else as the mark lookups and mark
    /// classes imply them; and the mark filtering sets. Nothing when there's neither.
    /// </summary>
    private Gdef? BuildGdef()
    {
        var classes = new Dictionary<string, int>(StringComparer.Ordinal);
        if (_glyphClassDefs.Count > 0)
        {
            foreach (var (glyph, glyphClass) in _glyphClassDefs) classes[glyph] = glyphClass;
        }
        else
        {
            foreach (var lookup in _lookups)
            {
                foreach (var (glyph, glyphClass) in lookup.InferGlyphClasses()) classes[glyph] = glyphClass;
            }
            foreach (var markClass in _file.MarkClasses.Values)
            {
                foreach (var definition in markClass.Definitions)
                {
                    foreach (var glyph in definition.Glyphs.GlyphSet()) classes[glyph] = 3;
                }
            }
        }
        List<Coverage> sets = [.. _markFilterSets.Values.OrderBy(s => s.Id).Select(s => Coverage.Of(s.Glyphs, _glyphs))];
        return classes.Count == 0 && sets.Count == 0 ? null : new Gdef(classes.Count > 0 ? new ClassDef(classes) : null, null, sets);
    }

    // The tables.

    /// <summary>
    /// The lookups of the table (<c>buildLookups_</c>), each builder of any substitution split by type; a builder's index
    /// is that of the last lookup it became.
    /// </summary>
    private List<Lookup> BuildLookups(bool gpos)
    {
        foreach (var lookup in _lookups) lookup.LookupIndex = null;
        var names = _namedLookups.Where(n => n.Value is not null).ToDictionary(n => n.Value!, n => n.Key);
        List<LookupBuilder> resolved = [];
        foreach (var lookup in _lookups)
        {
            if (lookup.Gpos != gpos) continue;
            var promoted = lookup.Promote(names.ContainsKey(lookup))
                ?? throw new GeneratorException($"lookup {names[lookup]}: within a named lookup block, all rules must be of the same lookup type and flag");
            foreach (var builder in promoted)
            {
                lookup.LookupIndex = resolved.Count;
                resolved.Add(builder);
            }
        }
        return [.. resolved.Select(b => b.Build())];
    }

    /// <summary>
    /// GSUB or GPOS (<c>makeTable</c>): features sorted by tag, language and script, one record for each tag and set of
    /// lookups; scripts and their languages sorted by tag, with <c>dflt</c> as the default language system.
    /// </summary>
    private LayoutHeader MakeTable(string tag)
    {
        var lookups = BuildLookups(tag == "GPOS");
        List<FeatureRecord> features = [];
        var featureIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        var requiredIndices = new Dictionary<(string, string), int>();
        var scripts = new Dictionary<string, Dictionary<string, List<int>>>(StringComparer.Ordinal);
        var ordered = _features
            .OrderBy(f => f.Key.Feature, StringComparer.Ordinal)
            .ThenBy(f => f.Key.Language, StringComparer.Ordinal)
            .ThenBy(f => f.Key.Script, StringComparer.Ordinal);
        foreach (var ((script, language, featureTag), builders) in ordered)
        {
            List<int> indices = [.. builders.Where(b => b.LookupIndex is not null).Select(b => b.LookupIndex!.Value).Distinct()];
            if (indices.Count == 0) continue;
            var key = featureTag + " " + string.Join(',', indices.Order());
            if (!featureIndices.TryGetValue(key, out var featureIndex))
            {
                featureIndex = features.Count;
                features.Add(new FeatureRecord(featureTag, indices));
                featureIndices[key] = featureIndex;
            }
            if (!scripts.TryGetValue(script, out var languages)) scripts[script] = languages = new(StringComparer.Ordinal);
            if (!languages.TryGetValue(language, out var list)) languages[language] = list = [];
            list.Add(featureIndex);
            if (_requiredFeatures.GetValueOrDefault((script, language)) == featureTag) requiredIndices[(script, language)] = featureIndex;
        }
        List<ScriptRecord> scriptRecords = [];
        foreach (var (script, languages) in scripts.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            LangSys? defaultLangSys = null;
            List<(string, LangSys)> langSys = [];
            foreach (var (language, indices) in languages.OrderBy(l => l.Key, StringComparer.Ordinal))
            {
                int? required = requiredIndices.TryGetValue((script, language), out var r) ? r : null;
                var system = new LangSys(required ?? 0xFFFF, [.. indices.Where(i => i != required)]);
                if (language == "dflt") defaultLangSys = system;
                else langSys.Add((language, system));
            }
            scriptRecords.Add(new ScriptRecord(script, defaultLangSys, langSys));
        }
        return new LayoutHeader(scriptRecords, features, lookups);
    }
}
