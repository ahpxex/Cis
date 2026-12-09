namespace Cis.Books.Epub;

/// <summary>A rule: the selectors it applies to and the declarations it makes.</summary>
internal sealed class CssRule(CssComplexSelector[] selectors, CssDeclaration[] declarations)
{
    public CssComplexSelector[] Selectors { get; } = selectors;

    public CssDeclaration[] Declarations { get; } = declarations;
}

/// <summary>
/// A stylesheet, read: its rules in order, those in <c>@media</c> blocks for screens included. Imports, fonts, page
/// rules and the rest are left out, as are rules whose selectors aren't read here and declarations of properties that
/// aren't (see <see cref="CssDeclarations"/>).
/// </summary>
internal sealed class StyleSheet
{
    /// <summary>The longest stylesheet read, in characters; a longer one is left out whole.</summary>
    public const int MaxLength = 1 << 20;

    /// <summary>The most rules read from a stylesheet; those after are left out.</summary>
    public const int MaxRules = 10_000;

    private const int MaxNesting = 8;

    private readonly List<CssRule> _rules = [];
    private readonly Dictionary<string, string> _namespaces = new(StringComparer.Ordinal);

    private StyleSheet()
    {
    }

    public IReadOnlyList<CssRule> Rules => _rules;

    /// <summary>The empty stylesheet.</summary>
    public static StyleSheet Empty { get; } = new();

    public static StyleSheet Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sheet = new StyleSheet();
        if (text.Length <= MaxLength) sheet.ReadRules(CssSyntax.StripComments(text), 0);
        return sheet;
    }

    private void ReadRules(string text, int nesting)
    {
        var i = 0;
        while (i < text.Length && _rules.Count < MaxRules)
        {
            while (i < text.Length && (CssSyntax.IsWhite(text[i]) || text[i] == ';')) i++;
            if (i >= text.Length) break;
            var stop = CssSyntax.FindTopLevel(text, i, ['{', ';', '}']);
            if (stop < text.Length && text[stop] == '}')
            {
                // A stray closing brace: skipped.
                i = stop + 1;
                continue;
            }
            var prelude = text[i..stop].Trim();
            if (stop >= text.Length || text[stop] == ';')
            {
                if (prelude.StartsWith('@')) AtStatement(prelude);
                i = stop + 1;
                continue;
            }
            var end = CssSyntax.BlockEnd(text, stop);
            var body = text[(stop + 1)..Math.Max(stop + 1, end - (end <= text.Length && text[end - 1] == '}' ? 1 : 0))];
            if (prelude.StartsWith('@'))
            {
                if (nesting < MaxNesting && AtKeyword(prelude) == "media" && MediaApplies(prelude[6..])) ReadRules(body, nesting + 1);
            }
            else if (CssSelectorParser.Parse(prelude, _namespaces) is { Count: > 0 } selectors)
            {
                var declarations = new List<CssDeclaration>();
                CssDeclarations.Parse(body, declarations);
                if (declarations.Count > 0) _rules.Add(new CssRule([.. selectors], [.. declarations]));
            }
            i = end;
        }
    }

    private static string AtKeyword(string prelude)
    {
        var end = 1;
        while (end < prelude.Length && CssSyntax.IsName(prelude[end])) end++;
        return prelude[1..end].ToLowerInvariant();
    }

    /// <summary><c>@namespace prefix url(…)</c> or <c>"…"</c> declares a prefix selectors use; the rest (<c>@import</c>, <c>@charset</c>) are left out.</summary>
    private void AtStatement(string prelude)
    {
        if (AtKeyword(prelude) != "namespace") return;
        var rest = prelude[10..].Trim();
        var prefix = "";
        var space = 0;
        while (space < rest.Length && CssSyntax.IsName(rest[space])) space++;
        if (space > 0 && space < rest.Length && !rest.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            prefix = rest[..space];
            rest = rest[space..].Trim();
        }
        string? uri = null;
        if (rest.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && rest.EndsWith(')')) uri = rest[4..^1].Trim().Trim('"', '\'');
        else if (rest.Length >= 2 && rest[0] is '"' or '\'' && rest[^1] == rest[0]) uri = CssSyntax.Unescape(rest[1..^1]);
        // A default namespace is read and not applied: names in selectors are matched by their local part.
        if (uri is not null && prefix.Length > 0) _namespaces[prefix] = uri;
    }

    /// <summary>
    /// Whether a media query list applies to a book read on a screen: a query for all media or screens with no
    /// conditions (a reader's page has no fixed size to test against), or one that excludes a type a screen isn't.
    /// </summary>
    internal static bool MediaApplies(string queries)
    {
        foreach (var query in CssSyntax.SplitTopLevel(queries.ToLowerInvariant(), ','))
        {
            var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return true;
            if (query.Contains('(', StringComparison.Ordinal)) continue;
            var negated = words[0] == "not";
            var type = words[0] is "not" or "only" ? (words.Length > 1 ? words[1] : "") : words[0];
            var screen = type is "all" or "screen";
            if (negated ? !screen : screen) return true;
        }
        return false;
    }
}
