using System.Globalization;
using System.Text;

namespace Cis.Generators.OpenType.Layout;

/// <summary>
/// A feature file (the OpenType Feature File syntax), parsed as fontTools 4.63's <c>feaLib</c> parses one into
/// statements, for the part of the syntax the test fonts use; anything else is an error.
/// </summary>
/// <remarks>
/// Supported: <c>languagesystem</c>; glyph classes (named and in brackets, without ranges) and mark classes;
/// <c>feature</c> and <c>lookup</c> blocks (with <c>useExtension</c>), lookup references, <c>script</c>,
/// <c>language</c> (with <c>exclude_dflt</c>, <c>include_dflt</c>, <c>required</c>), <c>lookupflag</c> (the four
/// flags by name or a number, and <c>UseMarkFilteringSet</c>); every substitution (single, multiple and deletion,
/// alternate, ligature, contextual with lookups, <c>ignore</c>, reverse); positioning of single glyphs, pairs (with
/// <c>enum</c>), cursive attachment, mark to base, ligature and mark, and in context; <c>table GDEF</c> with
/// <c>GlyphClassDef</c>. Values are numbers or four numbers; anchors are two numbers or <c>NULL</c>.
/// </remarks>
internal sealed class FeatureFile
{
    public List<FeaStatement> Statements { get; } = [];

    /// <summary>The mark classes by name, with every definition in the file.</summary>
    public Dictionary<string, MarkClass> MarkClasses { get; } = new(StringComparer.Ordinal);

    public static FeatureFile Parse(string text, Func<string, bool> isGlyph) => new FeaParser(text, isGlyph).Parse();
}

/// <summary>An expression that names glyphs: a glyph, a class in brackets, a named class, a mark class, or NULL.</summary>
internal abstract record GlyphExpr
{
    public abstract IReadOnlyList<string> GlyphSet();
}

internal sealed record GlyphNameExpr(string Glyph) : GlyphExpr
{
    public override IReadOnlyList<string> GlyphSet() => [Glyph];
}

internal sealed record GlyphClassExpr(List<string> Glyphs) : GlyphExpr
{
    public override IReadOnlyList<string> GlyphSet() => Glyphs;
}

internal sealed record ClassNameExpr(GlyphClassDefinition Definition) : GlyphExpr
{
    public override IReadOnlyList<string> GlyphSet() => Definition.Glyphs.GlyphSet();
}

internal sealed record MarkClassNameExpr(MarkClass MarkClass) : GlyphExpr
{
    public override IReadOnlyList<string> GlyphSet() => MarkClass.GlyphSet();
}

internal sealed record NullGlyphExpr : GlyphExpr
{
    public override IReadOnlyList<string> GlyphSet() => [];
}

internal sealed record GlyphClassDefinition(string Name, GlyphExpr Glyphs);

/// <summary>A mark class: its definitions (glyphs and their anchor), in the order of the file.</summary>
internal sealed class MarkClass(string name)
{
    private readonly OrderedDictionary<string, MarkClassDefinition> _glyphs = new(StringComparer.Ordinal);

    public string Name { get; } = name;

    public List<MarkClassDefinition> Definitions { get; } = [];

    public void Add(MarkClassDefinition definition)
    {
        Definitions.Add(definition);
        foreach (var glyph in definition.Glyphs.GlyphSet())
        {
            if (!_glyphs.TryAdd(glyph, definition)) throw new GeneratorException($"glyph {glyph} is already in mark class @{Name}");
        }
    }

    public IReadOnlyList<string> GlyphSet() => [.. _glyphs.Keys];
}

internal sealed record MarkClassDefinition(MarkClass MarkClass, Anchor Anchor, GlyphExpr Glyphs);

/// <summary>
/// A value record as written: the numbers given (a single number is the advance); <c>&lt;NULL&gt;</c> gives none, and a
/// record without numbers counts as no value, as feaLib's <c>ValueRecord.__bool__</c> says.
/// </summary>
internal sealed record FeaValue(int? XPlacement, int? YPlacement, int? XAdvance, int? YAdvance)
{
    public bool IsSet => XPlacement is not null || YPlacement is not null || XAdvance is not null || YAdvance is not null;
}

internal abstract record FeaStatement(int Line);

internal sealed record LanguageSystemStatement(int Line, string Script, string Language) : FeaStatement(Line);

internal sealed record FeatureBlock(int Line, string Tag, List<FeaStatement> Statements) : FeaStatement(Line);

internal sealed record LookupBlock(int Line, string Name, bool UseExtension, List<FeaStatement> Statements) : FeaStatement(Line);

internal sealed record LookupReferenceStatement(int Line, string Name) : FeaStatement(Line);

internal sealed record GlyphClassDefStatement(int Line, GlyphExpr? Bases, GlyphExpr? Ligatures, GlyphExpr? Marks, GlyphExpr? Components) : FeaStatement(Line);

internal sealed record ScriptStatement(int Line, string Script) : FeaStatement(Line);

internal sealed record LanguageStatement(int Line, string Language, bool IncludeDefault, bool Required) : FeaStatement(Line);

internal sealed record LookupFlagStatement(int Line, int Value, GlyphExpr? MarkFilteringSet) : FeaStatement(Line);

/// <summary>Per marked glyph, the lookups named after it (or none).</summary>
internal sealed record ContextLookups(IReadOnlyList<IReadOnlyList<string>?> Names);

internal sealed record SingleSubstStatement(int Line, IReadOnlyList<GlyphExpr> Prefix, GlyphExpr Glyphs, IReadOnlyList<GlyphExpr> Suffix, GlyphExpr Replacement, bool ForceChain) : FeaStatement(Line);

internal sealed record MultipleSubstStatement(int Line, IReadOnlyList<GlyphExpr> Prefix, GlyphExpr Glyph, IReadOnlyList<GlyphExpr> Suffix, IReadOnlyList<GlyphExpr> Replacement, bool ForceChain) : FeaStatement(Line);

internal sealed record AlternateSubstStatement(int Line, IReadOnlyList<GlyphExpr> Prefix, GlyphExpr Glyph, IReadOnlyList<GlyphExpr> Suffix, GlyphExpr Replacement) : FeaStatement(Line);

internal sealed record LigatureSubstStatement(int Line, IReadOnlyList<GlyphExpr> Prefix, IReadOnlyList<GlyphExpr> Glyphs, IReadOnlyList<GlyphExpr> Suffix, string Replacement, bool ForceChain) : FeaStatement(Line);

internal sealed record ChainContextStatement(int Line, bool Gpos, IReadOnlyList<GlyphExpr> Prefix, IReadOnlyList<GlyphExpr> Glyphs, IReadOnlyList<GlyphExpr> Suffix, ContextLookups Lookups) : FeaStatement(Line);

internal sealed record IgnoreStatement(int Line, bool Gpos, IReadOnlyList<(IReadOnlyList<GlyphExpr> Prefix, IReadOnlyList<GlyphExpr> Glyphs, IReadOnlyList<GlyphExpr> Suffix)> Contexts) : FeaStatement(Line);

internal sealed record ReverseSubstStatement(int Line, IReadOnlyList<GlyphExpr> Prefix, IReadOnlyList<GlyphExpr> Suffix, GlyphExpr Glyphs, GlyphExpr Replacement) : FeaStatement(Line);

internal sealed record SinglePosStatement(int Line, IReadOnlyList<(GlyphExpr Glyphs, FeaValue? Value)> Positions, IReadOnlyList<GlyphExpr> Prefix, IReadOnlyList<GlyphExpr> Suffix, bool ForceChain) : FeaStatement(Line);

internal sealed record PairPosStatement(int Line, GlyphExpr Glyphs1, FeaValue? Value1, GlyphExpr Glyphs2, FeaValue? Value2, bool Enumerated) : FeaStatement(Line);

internal sealed record CursivePosStatement(int Line, GlyphExpr Glyphs, Anchor? Entry, Anchor? Exit) : FeaStatement(Line);

/// <summary>Mark to base (4), to ligature (5, a list of anchored marks per component) or to mark (6).</summary>
internal sealed record MarkPosStatement(int Line, int LookupType, GlyphExpr Bases, IReadOnlyList<IReadOnlyList<(Anchor? Anchor, MarkClass MarkClass)>> Components) : FeaStatement(Line);

internal sealed class FeaParser
{
    private readonly List<(string Kind, string Text, int Line)> _tokens;
    private readonly Func<string, bool> _isGlyph;
    private readonly FeatureFile _document = new();
    private readonly List<Dictionary<string, object>> _classes = [new(StringComparer.Ordinal)];
    private readonly List<Dictionary<string, LookupBlock>> _lookups = [new(StringComparer.Ordinal)];
    private int _next;

    public FeaParser(string text, Func<string, bool> isGlyph)
    {
        _tokens = Lex(text);
        _isGlyph = isGlyph;
    }

    private (string Kind, string Text, int Line) Next => _next < _tokens.Count ? _tokens[_next] : ("END", "", _tokens.Count > 0 ? _tokens[^1].Line : 1);

    public FeatureFile Parse()
    {
        while (Next.Kind != "END")
        {
            var token = Advance();
            if (token.Kind == "CLASS") _document.Statements.AddRange(ClassDefinition(token));
            else if (Is(token, "languagesystem")) _document.Statements.Add(new LanguageSystemStatement(token.Line, ScriptTag(), LanguageTag(semicolon: true)));
            else if (Is(token, "lookup")) _document.Statements.Add(Lookup(token));
            else if (Is(token, "markClass")) MarkClassDefinition();
            else if (Is(token, "feature")) _document.Statements.Add(Feature(token));
            else if (Is(token, "table")) _document.Statements.Add(Table(token));
            else if (token.Text == ";") continue;
            else throw Error(token, "expected feature, languagesystem, lookup, markClass, table, or glyph class definition");
        }
        return _document;
    }

    private FeatureBlock Feature((string Kind, string Text, int Line) start)
    {
        var tag = Tag();
        if (Next.Text == "useExtension") throw Error(Next, "useExtension on a feature is not supported");
        var block = new FeatureBlock(start.Line, tag, []);
        Block(block.Statements, tag);
        return block;
    }

    private LookupBlock Lookup((string Kind, string Text, int Line) start)
    {
        var name = Name();
        if (Next.Text == ";")
        {
            Advance();
            _ = ResolveLookup(name, start);
            throw Error(start, "a lookup reference outside a feature");
        }
        var useExtension = false;
        if (Next.Text == "useExtension")
        {
            Advance();
            useExtension = true;
        }
        var block = new LookupBlock(start.Line, name, useExtension, []);
        Block(block.Statements, name);
        _lookups[^1][name] = block;
        return block;
    }

    private void Block(List<FeaStatement> statements, string name)
    {
        Expect("{");
        _classes.Add(new(StringComparer.Ordinal));
        _lookups.Add(new(StringComparer.Ordinal));
        while (Next.Text != "}")
        {
            var token = Advance();
            if (token.Kind == "END") throw Error(token, "unterminated block");
            if (token.Kind == "CLASS")
            {
                statements.AddRange(ClassDefinition(token));
            }
            else if (Is(token, "enum") || Is(token, "enumerate"))
            {
                var pos = Advance();
                if (!Is(pos, "pos") && !Is(pos, "position")) throw Error(pos, "expected pos after enum");
                statements.Add(Position(pos, enumerated: true));
            }
            else if (Is(token, "ignore"))
            {
                statements.Add(Ignore(token));
            }
            else if (Is(token, "language"))
            {
                statements.Add(Language(token));
            }
            else if (Is(token, "lookup"))
            {
                var lookupName = Name();
                if (Next.Text == ";")
                {
                    Advance();
                    _ = ResolveLookup(lookupName, token);
                    statements.Add(new LookupReferenceStatement(token.Line, lookupName));
                }
                else
                {
                    _next--;
                    statements.Add(Lookup(token));
                }
            }
            else if (Is(token, "lookupflag"))
            {
                statements.Add(LookupFlag(token));
            }
            else if (Is(token, "markClass"))
            {
                MarkClassDefinition();
            }
            else if (Is(token, "pos") || Is(token, "position"))
            {
                statements.Add(Position(token, enumerated: false));
            }
            else if (Is(token, "script"))
            {
                statements.Add(new ScriptStatement(token.Line, ScriptTag()));
                Expect(";");
            }
            else if (Is(token, "sub") || Is(token, "substitute") || Is(token, "rsub") || Is(token, "reversesub"))
            {
                statements.Add(Substitute(token));
            }
            else if (token.Text == ";")
            {
                continue;
            }
            else
            {
                throw Error(token, $"unsupported statement '{token.Text}'");
            }
        }
        Expect("}");
        _classes.RemoveAt(_classes.Count - 1);
        _lookups.RemoveAt(_lookups.Count - 1);
        var end = Name();
        if (end != name.TrimEnd()) throw Error(_tokens[_next - 1], $"expected \"{name.TrimEnd()}\"");
        Expect(";");
    }

    private IEnumerable<FeaStatement> ClassDefinition((string Kind, string Text, int Line) token)
    {
        Expect("=");
        var glyphs = GlyphClass(acceptGlyphName: false);
        Expect(";");
        _classes[^1][token.Text] = new GlyphClassDefinition(token.Text, glyphs);
        return [];
    }

    private void MarkClassDefinition()
    {
        var glyphs = GlyphClass(acceptGlyphName: true);
        if (glyphs.GlyphSet().Count == 0) throw Error(Next, "empty glyph class in mark class definition");
        var anchor = AnchorValue() ?? throw Error(Next, "a mark class needs an anchor");
        var name = Advance();
        if (name.Kind != "CLASS") throw Error(name, "expected a mark class name");
        Expect(";");
        if (!_document.MarkClasses.TryGetValue(name.Text, out var markClass))
        {
            markClass = new MarkClass(name.Text);
            _document.MarkClasses[name.Text] = markClass;
            _classes[^1][name.Text] = markClass;
        }
        markClass.Add(new MarkClassDefinition(markClass, anchor, glyphs));
    }

    private GlyphClassDefStatement Table((string Kind, string Text, int Line) start)
    {
        var tag = Tag();
        if (tag != "GDEF") throw Error(start, $"table {tag} is not supported");
        Expect("{");
        GlyphClassDefStatement? statement = null;
        while (Next.Text != "}")
        {
            var token = Advance();
            if (token.Text == ";") continue;
            if (!Is(token, "GlyphClassDef") || statement is not null) throw Error(token, "only one GlyphClassDef is supported in table GDEF");
            var bases = Next.Text != "," ? GlyphClass(acceptGlyphName: false) : null;
            Expect(",");
            var ligatures = Next.Text != "," ? GlyphClass(acceptGlyphName: false) : null;
            Expect(",");
            var marks = Next.Text != "," ? GlyphClass(acceptGlyphName: false) : null;
            Expect(",");
            var components = Next.Text != ";" ? GlyphClass(acceptGlyphName: false) : null;
            Expect(";");
            statement = new GlyphClassDefStatement(token.Line, bases, ligatures, marks, components);
        }
        Expect("}");
        if (Tag() != tag) throw Error(_tokens[_next - 1], $"expected \"{tag}\"");
        Expect(";");
        return statement ?? throw Error(start, "an empty table GDEF");
    }

    private LanguageStatement Language((string Kind, string Text, int Line) token)
    {
        var language = LanguageTag(semicolon: false);
        var includeDefault = true;
        var required = false;
        if (Next.Text is "exclude_dflt" or "include_dflt") includeDefault = Advance().Text == "include_dflt";
        if (Next.Text == "required")
        {
            Advance();
            required = true;
        }
        Expect(";");
        return new LanguageStatement(token.Line, language, includeDefault, required);
    }

    private LookupFlagStatement LookupFlag((string Kind, string Text, int Line) token)
    {
        if (Next.Kind == "NUMBER")
        {
            var number = Number();
            Expect(";");
            return new LookupFlagStatement(token.Line, number, null);
        }
        var flags = new Dictionary<string, int> { ["RightToLeft"] = 1, ["IgnoreBaseGlyphs"] = 2, ["IgnoreLigatures"] = 4, ["IgnoreMarks"] = 8 };
        var value = 0;
        GlyphExpr? filter = null;
        HashSet<string> seen = [];
        while (Next.Text != ";")
        {
            var flag = Advance();
            if (!seen.Add(flag.Text)) throw Error(flag, $"{flag.Text} can be specified only once");
            if (flag.Text == "UseMarkFilteringSet") filter = GlyphClass(acceptGlyphName: false);
            else if (flags.TryGetValue(flag.Text, out var bit)) value |= bit;
            else throw Error(flag, $"lookupflag {flag.Text} is not supported");
        }
        Expect(";");
        if (seen.Count == 0) throw Error(token, "lookupflag must have a value");
        return new LookupFlagStatement(token.Line, value, filter);
    }

    private IgnoreStatement Ignore((string Kind, string Text, int Line) token)
    {
        var kind = Advance();
        var gpos = Is(kind, "pos") || Is(kind, "position");
        if (!gpos && !Is(kind, "sub") && !Is(kind, "substitute")) throw Error(kind, "expected \"substitute\" or \"position\"");
        List<(IReadOnlyList<GlyphExpr>, IReadOnlyList<GlyphExpr>, IReadOnlyList<GlyphExpr>)> contexts = [];
        while (true)
        {
            var pattern = GlyphPattern();
            if (pattern.Lookups.Names.Any(l => l is not null)) throw Error(token, "no lookups can be specified for ignore");
            if (!pattern.HasMarks) throw Error(token, "an ignore without a marked glyph is not supported");
            contexts.Add((pattern.Prefix, pattern.Glyphs, pattern.Suffix));
            if (Next.Text != ",") break;
            Advance();
        }
        Expect(";");
        return new IgnoreStatement(token.Line, gpos, contexts);
    }

    private FeaStatement Position((string Kind, string Text, int Line) token, bool enumerated)
    {
        if (Next.Text is "cursive" or "base" or "ligature" or "mark")
        {
            if (enumerated) throw Error(token, "enumerate is only allowed with pair positionings");
            var kind = Advance().Text;
            var glyphs = GlyphClass(acceptGlyphName: true);
            if (kind == "cursive")
            {
                var entry = AnchorValue();
                var exit = AnchorValue();
                Expect(";");
                return new CursivePosStatement(token.Line, glyphs, entry, exit);
            }
            List<IReadOnlyList<(Anchor?, MarkClass)>> components = [AnchorMarks()];
            while (kind == "ligature" && Next.Text == "ligComponent")
            {
                Advance();
                components.Add(AnchorMarks());
            }
            Expect(";");
            return new MarkPosStatement(token.Line, kind switch { "base" => 4, "ligature" => 5, _ => 6 }, glyphs, components);
        }

        var pattern = GlyphPattern(values: true);
        Expect(";");
        if (pattern.Lookups.Names.Any(l => l is not null))
        {
            if (pattern.Values.Any(v => v is { IsSet: true })) throw Error(token, "if \"lookup\" is present, no values must be specified");
            return new ChainContextStatement(token.Line, true, pattern.Prefix, pattern.Glyphs, pattern.Suffix, pattern.Lookups);
        }
        var values = pattern.Values;
        if (pattern.Prefix.Count == 0 && pattern.Suffix.Count == 0 && pattern.Glyphs.Count == 2 && !pattern.HasMarks)
        {
            if (values[0] is null) values = [.. Enumerable.Reverse(values)];
            return new PairPosStatement(token.Line, pattern.Glyphs[0], values[0], pattern.Glyphs[1], values[1], enumerated);
        }
        if (enumerated) throw Error(token, "enumerate is only allowed with pair positionings");
        return new SinglePosStatement(token.Line, [.. pattern.Glyphs.Zip(values)], pattern.Prefix, pattern.Suffix, pattern.HasMarks);
    }

    private FeaStatement Substitute((string Kind, string Text, int Line) token)
    {
        var reverse = Is(token, "rsub") || Is(token, "reversesub");
        var pattern = GlyphPattern();
        var old = pattern.Glyphs;
        List<GlyphExpr> replacement = [];
        string? keyword = null;
        if (Next.Text == "by")
        {
            keyword = Advance().Text;
            while (Next.Text != ";") replacement.Add(GlyphClass(acceptGlyphName: true, acceptNull: true));
        }
        else if (Next.Text == "from")
        {
            keyword = Advance().Text;
            replacement.Add(GlyphClass(acceptGlyphName: false));
        }
        Expect(";");
        var lookupCount = pattern.Lookups.Names.Count(l => l is not null);
        if (replacement.Count == 0 && lookupCount == 0) throw Error(token, "expected \"by\", \"from\" or explicit lookup references");

        if (keyword == "from")
        {
            if (reverse || old.Count != 1 || old[0].GlyphSet().Count != 1) throw Error(token, "expected a single glyph before \"from\"");
            return new AlternateSubstStatement(token.Line, pattern.Prefix, old[0], pattern.Suffix, replacement[0]);
        }
        var deletion = false;
        if (replacement.Count == 1 && replacement[0] is NullGlyphExpr)
        {
            if (reverse) throw Error(token, "reverse chaining substitutions do not support glyph deletion");
            replacement = [];
            deletion = true;
        }
        if (!reverse && old.Count == 1 && replacement.Count == 1 && lookupCount == 0)
        {
            var count = old[0].GlyphSet().Count;
            var replacements = replacement[0].GlyphSet().Count;
            if (replacements != 1 && replacements != count) throw Error(token, $"expected a glyph class with {count} elements after \"by\"");
            return new SingleSubstStatement(token.Line, pattern.Prefix, old[0], pattern.Suffix, replacement[0], pattern.HasMarks);
        }
        if (deletion && old.Count == 1 && lookupCount == 0)
            return new MultipleSubstStatement(token.Line, pattern.Prefix, old[0], pattern.Suffix, [], pattern.HasMarks);
        if (!reverse && old.Count == 1 && replacement.Count > 1 && lookupCount == 0)
        {
            var count = old[0].GlyphSet().Count;
            if (replacement.Any(r => r.GlyphSet().Count != 1 && r.GlyphSet().Count != count)) throw Error(token, "a replacement class of the wrong size");
            return new MultipleSubstStatement(token.Line, pattern.Prefix, old[0], pattern.Suffix, replacement, pattern.HasMarks);
        }
        if (!reverse && old.Count > 1 && replacement.Count == 1 && replacement[0].GlyphSet().Count == 1 && lookupCount == 0)
            return new LigatureSubstStatement(token.Line, pattern.Prefix, old, pattern.Suffix, replacement[0].GlyphSet()[0], pattern.HasMarks);
        if (reverse)
        {
            if (old.Count != 1 || replacement.Count != 1 || lookupCount != 0) throw Error(token, "a reverse chaining substitution replaces one glyph or class by one");
            var count = old[0].GlyphSet().Count;
            var replacements = replacement[0].GlyphSet().Count;
            if (replacements != 1 && replacements != count) throw Error(token, $"expected a glyph class with {count} elements after \"by\"");
            return new ReverseSubstStatement(token.Line, pattern.Prefix, pattern.Suffix, old[0], replacement[0]);
        }
        if (replacement.Count != 0 || deletion) throw Error(token, "invalid substitution statement");
        return new ChainContextStatement(token.Line, false, pattern.Prefix, old, pattern.Suffix, pattern.Lookups);
    }

    /// <summary>
    /// A glyph pattern (<c>parse_glyph_pattern_</c>): backtrack, marked input with lookups, look ahead; with no marked
    /// glyph, all of it is input. Values, for positioning, go with the marked glyphs, or the last glyph.
    /// </summary>
    private (List<GlyphExpr> Prefix, List<GlyphExpr> Glyphs, ContextLookups Lookups, List<FeaValue?> Values, List<GlyphExpr> Suffix, bool HasMarks) GlyphPattern(bool values = false)
    {
        List<GlyphExpr> prefix = [], glyphs = [], suffix = [];
        List<IReadOnlyList<string>?> lookups = [];
        List<FeaValue?> valueList = [];
        var hasMarks = false;
        while (Next.Text is not ("by" or "from" or ";" or ","))
        {
            if (Next.Kind == "END") throw Error(Next, "unterminated rule");
            var glyphClass = GlyphClass(acceptGlyphName: true);
            var marked = false;
            if (Next.Text == "'")
            {
                Advance();
                hasMarks = marked = true;
            }
            if (marked)
            {
                if (suffix.Count > 0) throw Error(Next, "at most one run of marked glyphs is allowed");
                glyphs.Add(glyphClass);
            }
            else if (glyphs.Count > 0)
            {
                suffix.Add(glyphClass);
            }
            else
            {
                prefix.Add(glyphClass);
            }

            if (Next.Kind == "NUMBER" || Next.Text == "<")
            {
                if (!values) throw Error(Next, "substitution statements cannot contain values");
                valueList.Add(Value());
            }
            else
            {
                valueList.Add(null);
            }

            List<string>? lookupList = null;
            while (Next.Text == "lookup")
            {
                var at = Advance();
                if (!marked) throw Error(at, "lookups can only follow marked glyphs");
                var name = Name();
                _ = ResolveLookup(name, at);
                (lookupList ??= []).Add(name);
            }
            if (marked) lookups.Add(lookupList);
        }
        if (glyphs.Count == 0 && suffix.Count == 0)
            return ([], prefix, new ContextLookups([.. prefix.Select(_ => (IReadOnlyList<string>?)null)]), valueList, [], hasMarks);
        if (valueList.Take(prefix.Count).Any(v => v is { IsSet: true })) throw Error(Next, "positioning cannot be applied in the backtrack glyph sequence");
        var markedValues = valueList.Skip(prefix.Count).Take(glyphs.Count).ToList();
        if (markedValues.Any(v => v is { IsSet: true }))
        {
            if (valueList.Skip(prefix.Count + glyphs.Count).Any(v => v is { IsSet: true })) throw Error(Next, "positioning values are allowed only in the marked glyph sequence");
            valueList = markedValues;
        }
        else if (valueList.Count > 0 && valueList[^1] is { IsSet: true })
        {
            if (glyphs.Count > 1 || valueList.Take(valueList.Count - 1).Any(v => v is { IsSet: true })) throw Error(Next, "positioning values are allowed only in the marked glyph sequence");
            valueList = [valueList[^1]];
        }
        else if (valueList.Any(v => v is { IsSet: true }))
        {
            throw Error(Next, "positioning values are allowed only in the marked glyph sequence");
        }

        return (prefix, glyphs, new ContextLookups(lookups), valueList, suffix, hasMarks);
    }

    private List<(Anchor?, MarkClass)> AnchorMarks()
    {
        List<(Anchor?, MarkClass)> marks = [];
        while (Next.Text == "<")
        {
            var anchor = AnchorValue();
            if (anchor is null && Next.Text != "mark") continue;
            if (Advance().Text != "mark") throw Error(_tokens[_next - 1], "expected mark");
            var name = Advance();
            if (name.Kind != "CLASS" || !_document.MarkClasses.TryGetValue(name.Text, out var markClass)) throw Error(name, "expected a mark class");
            marks.Add((anchor, markClass));
        }
        return marks;
    }

    private Anchor? AnchorValue()
    {
        Expect("<");
        if (Advance().Text != "anchor") throw Error(_tokens[_next - 1], "expected anchor");
        if (Next.Text == "NULL")
        {
            Advance();
            Expect(">");
            return null;
        }
        var x = Number();
        var y = Number();
        if (Next.Text != ">") throw Error(Next, "only anchors of two numbers are supported");
        Expect(">");
        return new Anchor(x, y);
    }

    private FeaValue Value()
    {
        if (Next.Kind == "NUMBER") return new FeaValue(null, null, Number(), null);
        Expect("<");
        if (Next.Text == "NULL")
        {
            Advance();
            Expect(">");
            return new FeaValue(null, null, null, null);
        }
        var value = new FeaValue(Number(), Number(), Number(), Number());
        if (Next.Text != ">") throw Error(Next, "device tables are not supported");
        Expect(">");
        return value;
    }

    private GlyphExpr GlyphClass(bool acceptGlyphName, bool acceptNull = false)
    {
        var token = Next;
        if (acceptGlyphName && token.Kind == "NAME")
        {
            Advance();
            if (acceptNull && token.Text == "NULL") return new NullGlyphExpr();
            return new GlyphNameExpr(CheckGlyph(token));
        }
        if (token.Kind == "CLASS")
        {
            Advance();
            return ResolveClass(token);
        }
        Expect("[");
        List<string> glyphs = [];
        while (Next.Text != "]")
        {
            var item = Advance();
            if (item.Kind == "NAME")
            {
                if (Next.Text == "-") throw Error(item, "glyph ranges are not supported");
                glyphs.Add(CheckGlyph(item));
            }
            else if (item.Kind == "CLASS")
            {
                glyphs.AddRange(ResolveClass(item).GlyphSet());
            }
            else
            {
                throw Error(item, $"expected a glyph name or class reference, found '{item.Text}'");
            }
        }
        Expect("]");
        return new GlyphClassExpr(glyphs);
    }

    private GlyphExpr ResolveClass((string Kind, string Text, int Line) token)
    {
        for (var i = _classes.Count - 1; i >= 0; i--)
        {
            if (_classes[i].TryGetValue(token.Text, out var item))
                return item is MarkClass markClass ? new MarkClassNameExpr(markClass) : new ClassNameExpr((GlyphClassDefinition)item);
        }
        throw Error(token, $"unknown glyph class @{token.Text}");
    }

    private LookupBlock ResolveLookup(string name, (string Kind, string Text, int Line) at)
    {
        for (var i = _lookups.Count - 1; i >= 0; i--)
        {
            if (_lookups[i].TryGetValue(name, out var block)) return block;
        }
        throw Error(at, $"unknown lookup \"{name}\"");
    }

    private string CheckGlyph((string Kind, string Text, int Line) token)
    {
        var glyph = token.Text.TrimStart('\\');
        if (!_isGlyph(glyph)) throw Error(token, $"glyph {glyph} is not in the font");
        return glyph;
    }

    private string Tag()
    {
        var token = Advance();
        if (token.Kind != "NAME" || token.Text.Length > 4) throw Error(token, "expected a tag");
        return token.Text.PadRight(4);
    }

    private string ScriptTag()
    {
        var tag = Tag();
        return tag == "dflt" ? throw Error(_tokens[_next - 1], "\"dflt\" is not a valid script tag") : tag;
    }

    private string LanguageTag(bool semicolon)
    {
        var tag = Tag();
        if (tag == "DFLT") throw Error(_tokens[_next - 1], "\"DFLT\" is not a valid language tag");
        if (semicolon) Expect(";");
        return tag;
    }

    private string Name()
    {
        var token = Advance();
        return token.Kind == "NAME" ? token.Text : throw Error(token, "expected a name");
    }

    private int Number()
    {
        var token = Advance();
        return token.Kind == "NUMBER" ? int.Parse(token.Text, CultureInfo.InvariantCulture) : throw Error(token, "expected a number");
    }

    private void Expect(string symbol)
    {
        var token = Advance();
        if (token.Text != symbol || token.Kind is "NAME" or "CLASS") throw Error(token, $"expected \"{symbol}\"");
    }

    private (string Kind, string Text, int Line) Advance()
    {
        var token = Next;
        _next++;
        return token;
    }

    private static bool Is((string Kind, string Text, int Line) token, string keyword) => token.Kind == "NAME" && token.Text == keyword;

    private static GeneratorException Error((string Kind, string Text, int Line) token, string message) =>
        new($"feature file, line {token.Line}: {message}");

    /// <summary>The tokens, as feaLib's lexer reads them: names, glyph classes (@name), numbers and symbols; comments dropped.</summary>
    private static List<(string Kind, string Text, int Line)> Lex(string text)
    {
        const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        const string NameStart = Letters + "_+*:.^~!\\";
        const string NameContinuation = Letters + "0123456789_.+*:^~!/-";
        const string Symbols = ",;:-+'{}[]<>()=";
        List<(string, string, int)> tokens = [];
        var line = 1;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\n')
            {
                line++;
                i++;
            }
            else if (c is ' ' or '\t' or '\r')
            {
                i++;
            }
            else if (c == '#')
            {
                while (i < text.Length && text[i] != '\n') i++;
            }
            else if (c == '@')
            {
                var start = ++i;
                while (i < text.Length && NameContinuation.Contains(text[i])) i++;
                if (i == start) throw new GeneratorException($"feature file, line {line}: expected a glyph class name");
                tokens.Add(("CLASS", text[start..i], line));
            }
            else if (NameStart.Contains(c))
            {
                var start = i++;
                while (i < text.Length && NameContinuation.Contains(text[i])) i++;
                tokens.Add(("NAME", text[start..i], line));
            }
            else if (char.IsAsciiDigit(c) || (c == '-' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1])))
            {
                var start = i++;
                while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
                if (i < text.Length && text[i] == '.') throw new GeneratorException($"feature file, line {line}: decimal numbers are not supported");
                if (c == '0' && i - start > 1) throw new GeneratorException($"feature file, line {line}: octal numbers are not supported");
                tokens.Add(("NUMBER", text[start..i], line));
            }
            else if (Symbols.Contains(c))
            {
                tokens.Add(("SYMBOL", c.ToString(), line));
                i++;
            }
            else
            {
                throw new GeneratorException($"feature file, line {line}: unexpected character '{new StringBuilder().Append(c)}'");
            }
        }
        return tokens;
    }
}
