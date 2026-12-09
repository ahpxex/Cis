using System.Xml.Linq;

namespace Cis.Books.Epub;

/// <summary>
/// An element of a document as selectors see it: its name, id and classes, and where it is among its siblings.
/// Made for each element as the document is walked, its siblings counted first.
/// </summary>
internal sealed class CssElement
{
    private static readonly string[] s_noClasses = [];

    private CssElement(XElement element, CssElement? parent, CssElement? previous, int index, int typeIndex)
    {
        Element = element;
        Parent = parent;
        Previous = previous;
        Index = index;
        TypeIndex = typeIndex;
        Name = element.Name.LocalName;
        Id = (string?)element.Attribute("id");
        var classes = (string?)element.Attribute("class");
        Classes = string.IsNullOrWhiteSpace(classes) ? s_noClasses : classes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var lang = element.Attribute(XNamespace.Xml + "lang") ?? element.Attribute("lang");
        Language = lang is null ? parent?.Language : lang.Value.Trim();
    }

    public XElement Element { get; }

    public CssElement? Parent { get; }

    /// <summary>The element before it among its parent's children.</summary>
    public CssElement? Previous { get; }

    public string Name { get; }

    public string? Id { get; }

    public string[] Classes { get; }

    /// <summary>Its language: its own <c>xml:lang</c> or <c>lang</c>, or its parent's; null for none given.</summary>
    public string? Language { get; }

    /// <summary>Its place among its parent's element children, and among those of its name, from 1; and their counts.</summary>
    public int Index { get; }

    public int TypeIndex { get; }

    public int Count { get; private set; }

    public int TypeCount { get; private set; }

    /// <summary>The root element.</summary>
    public static CssElement Root(XElement element)
    {
        var root = new CssElement(element, null, null, 1, 1);
        root.Count = root.TypeCount = 1;
        return root;
    }

    /// <summary>The element children of <paramref name="parent"/>, in order.</summary>
    public static List<CssElement> ChildrenOf(CssElement parent)
    {
        var children = new List<CssElement>();
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        CssElement? previous = null;
        foreach (var element in parent.Element.Elements())
        {
            var name = element.Name.LocalName;
            var typeIndex = byName.GetValueOrDefault(name) + 1;
            byName[name] = typeIndex;
            previous = new CssElement(element, parent, previous, children.Count + 1, typeIndex);
            children.Add(previous);
        }
        foreach (var child in children)
        {
            child.Count = children.Count;
            child.TypeCount = byName[child.Name];
        }
        return children;
    }

    public bool HasClass(string name) => Array.IndexOf(Classes, name) >= 0;
}

/// <summary>How a compound selector relates to the one to its left.</summary>
internal enum CssCombinator : byte
{
    Descendant,
    Child,
    NextSibling,
    LaterSibling,
}

/// <summary>
/// An attribute selector: <c>[name]</c>, <c>[name=value]</c>, <c>[name~=value]</c> and the rest. Its name is null where
/// CSS allows one XML doesn't (no attribute has it, so it matches nothing).
/// </summary>
internal sealed record CssAttributeTest(XName? Name, char Operator, string Value, bool IgnoreCase)
{
    public bool Matches(XElement element)
    {
        if (Name is null || element.Attribute(Name) is not { } attribute) return false;
        if (Operator == '\0') return true;
        var actual = attribute.Value;
        var comparison = IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return Operator switch
        {
            '=' => actual.Equals(Value, comparison),
            '~' => Value.Length > 0 && !Value.Any(CssSyntax.IsWhite)
                && actual.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(word => word.Equals(Value, comparison)),
            '|' => actual.Equals(Value, comparison) || actual.StartsWith(Value + "-", comparison),
            '^' => Value.Length > 0 && actual.StartsWith(Value, comparison),
            '$' => Value.Length > 0 && actual.EndsWith(Value, comparison),
            '*' => Value.Length > 0 && actual.Contains(Value, comparison),
            _ => false,
        };
    }
}

/// <summary>What a pseudo-class tests.</summary>
internal enum CssPseudo : byte
{
    FirstChild,
    LastChild,
    OnlyChild,
    FirstOfType,
    LastOfType,
    OnlyOfType,
    NthChild,
    NthLastChild,
    NthOfType,
    NthLastOfType,
    Root,
    Empty,

    /// <summary><c>:link</c> and <c>:any-link</c>: a link with a destination.</summary>
    Link,

    /// <summary><c>:not(…)</c>, over <see cref="CssPseudoTest.Selectors"/>.</summary>
    Not,

    /// <summary><c>:is(…)</c> and <c>:where(…)</c>, over <see cref="CssPseudoTest.Selectors"/>.</summary>
    Is,

    /// <summary><c>:lang(…)</c>, of <see cref="CssPseudoTest.Language"/>.</summary>
    Lang,

    /// <summary>A pseudo-class of a state a page that is only read is never in (<c>:hover</c>, <c>:visited</c>, <c>:focus</c>).</summary>
    Never,
}

/// <summary>A pseudo-class: for <c>:nth-*</c>, the <c>an+b</c> it takes; for <c>:not</c> and <c>:is</c>, the selectors in it.</summary>
internal sealed record CssPseudoTest(CssPseudo Kind, int A = 0, int B = 0, CssComplexSelector[]? Selectors = null, string? Language = null);

/// <summary>A compound selector: what one element must be (<c>p.note#first:first-child</c>).</summary>
internal sealed class CssCompound
{
    /// <summary>The element's local name; null for any.</summary>
    public string? Name { get; set; }

    public string? Id { get; set; }

    public List<string> Classes { get; } = [];

    public List<CssAttributeTest> Attributes { get; } = [];

    public List<CssPseudoTest> Pseudos { get; } = [];

    /// <summary>Whether it selects a pseudo-element (<c>::before</c>, <c>::first-letter</c>): no element is one.</summary>
    public bool PseudoElement { get; set; }
}

/// <summary>
/// A complex selector (<c>div.chapter &gt; p + p</c>): compounds from left to right, each related to the one before
/// by a combinator, and its specificity.
/// </summary>
internal sealed class CssComplexSelector(CssCompound[] compounds, CssCombinator[] combinators, int specificity)
{
    public CssCompound[] Compounds { get; } = compounds;

    /// <summary>Combinators[i] relates Compounds[i + 1] to Compounds[i].</summary>
    public CssCombinator[] Combinators { get; } = combinators;

    /// <summary>Ids, then classes, attributes and pseudo-classes, then names, each counted in base 1000.</summary>
    public int Specificity { get; } = specificity;

    /// <summary>The rightmost compound: the one the element itself must match.</summary>
    public CssCompound Subject => Compounds[^1];

    /// <summary>Whether <paramref name="element"/> is selected; each compound looked at is charged to <paramref name="budget"/>.</summary>
    public bool Matches(CssElement element, CssMatchBudget budget) => Matches(Compounds.Length - 1, element, budget);

    private bool Matches(int index, CssElement element, CssMatchBudget budget)
    {
        if (!MatchesCompound(Compounds[index], element, budget)) return false;
        if (index == 0) return true;
        switch (Combinators[index - 1])
        {
            case CssCombinator.Child:
                return element.Parent is { } parent && Matches(index - 1, parent, budget);
            case CssCombinator.NextSibling:
                return element.Previous is { } previous && Matches(index - 1, previous, budget);
            case CssCombinator.Descendant:
                for (var ancestor = element.Parent; ancestor is not null; ancestor = ancestor.Parent)
                {
                    if (Matches(index - 1, ancestor, budget)) return true;
                }
                return false;
            default:
                for (var sibling = element.Previous; sibling is not null; sibling = sibling.Previous)
                {
                    if (Matches(index - 1, sibling, budget)) return true;
                }
                return false;
        }
    }

    private static bool MatchesCompound(CssCompound compound, CssElement element, CssMatchBudget budget)
    {
        budget.Charge();
        if (compound.PseudoElement) return false;
        if (compound.Name is { } name && !string.Equals(name, element.Name, StringComparison.Ordinal)) return false;
        if (compound.Id is { } id && !string.Equals(id, element.Id, StringComparison.Ordinal)) return false;
        foreach (var className in compound.Classes)
        {
            if (!element.HasClass(className)) return false;
        }
        foreach (var attribute in compound.Attributes)
        {
            if (!attribute.Matches(element.Element)) return false;
        }
        foreach (var pseudo in compound.Pseudos)
        {
            if (!MatchesPseudo(pseudo, element, budget)) return false;
        }
        return true;
    }

    private static bool MatchesPseudo(CssPseudoTest pseudo, CssElement element, CssMatchBudget budget) => pseudo.Kind switch
    {
        CssPseudo.FirstChild => element.Index == 1,
        CssPseudo.LastChild => element.Index == element.Count,
        CssPseudo.OnlyChild => element.Count == 1,
        CssPseudo.FirstOfType => element.TypeIndex == 1,
        CssPseudo.LastOfType => element.TypeIndex == element.TypeCount,
        CssPseudo.OnlyOfType => element.TypeCount == 1,
        CssPseudo.NthChild => Nth(pseudo, element.Index),
        CssPseudo.NthLastChild => Nth(pseudo, element.Count - element.Index + 1),
        CssPseudo.NthOfType => Nth(pseudo, element.TypeIndex),
        CssPseudo.NthLastOfType => Nth(pseudo, element.TypeCount - element.TypeIndex + 1),
        CssPseudo.Root => element.Parent is null,
        CssPseudo.Empty => !element.Element.Nodes().Any(node => node is XElement || (node is XText text && text.Value.Length > 0)),
        CssPseudo.Link => element.Name is "a" or "area" && element.Element.Attribute("href") is not null,
        CssPseudo.Not => !pseudo.Selectors!.Any(selector => selector.Matches(element, budget)),
        CssPseudo.Is => pseudo.Selectors!.Any(selector => selector.Matches(element, budget)),
        CssPseudo.Lang => element.Language is { } language
            && (language.Equals(pseudo.Language, StringComparison.OrdinalIgnoreCase) || language.StartsWith(pseudo.Language + "-", StringComparison.OrdinalIgnoreCase)),
        _ => false,
    };

    /// <summary>Whether a 1-based <paramref name="position"/> is a·n + b for some n ≥ 0.</summary>
    private static bool Nth(CssPseudoTest pseudo, int position)
    {
        var (a, b) = (pseudo.A, pseudo.B);
        if (a == 0) return position == b;
        var n = position - b;
        return n % a == 0 && n / a >= 0;
    }
}

/// <summary>
/// How much matching a document's styles may do: a book can pair many selectors with a large document, and their
/// cost multiplies; past the budget, the document is refused rather than read for minutes.
/// </summary>
internal sealed class CssMatchBudget(long steps)
{
    private long _steps = steps;

    public void Charge()
    {
        if (--_steps < 0) throw new InvalidBookException("The book's styles take too long to apply to it.");
    }
}

/// <summary>Reads selectors (<c>h1, div.chapter &gt; p:first-child</c>); a selector list with anything it doesn't read is dropped whole, as CSS drops it.</summary>
internal static class CssSelectorParser
{
    /// <summary>The most compound selectors a complex selector may have, and the most selectors a list may.</summary>
    public const int MaxCompounds = 32;

    public const int MaxSelectors = 256;

    /// <summary>
    /// The selectors of <paramref name="text"/>; null if it isn't a list of selectors read here (then the rule is
    /// dropped). <paramref name="namespaces"/> are the stylesheet's prefixes.
    /// </summary>
    public static List<CssComplexSelector>? Parse(string text, IReadOnlyDictionary<string, string> namespaces, int depth = 0)
    {
        var parts = CssSyntax.SplitTopLevel(text, ',');
        if (parts.Count > MaxSelectors) return null;
        var selectors = new List<CssComplexSelector>(parts.Count);
        foreach (var part in parts)
        {
            if (ParseComplex(part, namespaces, depth) is not { } selector) return null;
            selectors.Add(selector);
        }
        return selectors;
    }

    private static CssComplexSelector? ParseComplex(string text, IReadOnlyDictionary<string, string> namespaces, int depth)
    {
        var compounds = new List<CssCompound>();
        var combinators = new List<CssCombinator>();
        var specificity = 0;
        var i = 0;
        var pending = (CssCombinator?)null;
        while (true)
        {
            var white = SkipWhite(text, ref i);
            if (i >= text.Length) break;
            var c = text[i];
            if (c is '>' or '+' or '~')
            {
                if (compounds.Count == 0 || pending is not null && pending != CssCombinator.Descendant) return null;
                pending = c switch { '>' => CssCombinator.Child, '+' => CssCombinator.NextSibling, _ => CssCombinator.LaterSibling };
                i++;
                continue;
            }
            if (compounds.Count > 0)
            {
                if (pending is null && !white) return null;
                combinators.Add(pending ?? CssCombinator.Descendant);
            }
            pending = null;
            if (ParseCompound(text, ref i, namespaces, depth, ref specificity) is not { } compound) return null;
            compounds.Add(compound);
            if (compounds.Count > MaxCompounds) return null;
        }
        if (compounds.Count == 0 || pending is not null) return null;
        return new CssComplexSelector([.. compounds], [.. combinators], specificity);
    }

    private static bool SkipWhite(string text, ref int i)
    {
        var start = i;
        while (i < text.Length && CssSyntax.IsWhite(text[i])) i++;
        return i > start;
    }

    private static CssCompound? ParseCompound(string text, ref int i, IReadOnlyDictionary<string, string> namespaces, int depth, ref int specificity)
    {
        var compound = new CssCompound();
        var start = i;
        // A name, or *, perhaps with a namespace prefix (ns|p, *|p, |p): names are matched by their local part.
        if (i < text.Length && (text[i] == '*' || text[i] == '|' || CssSyntax.IsNameStart(text[i]) || text[i] == '\\'))
        {
            string name;
            if (text[i] == '*')
            {
                i++;
                name = "*";
            }
            else
            {
                name = text[i] == '|' ? "" : ReadName(text, ref i);
            }
            if (i < text.Length && text[i] == '|' && (i + 1 >= text.Length || text[i + 1] != '='))
            {
                if (name is not ("*" or "") && !namespaces.ContainsKey(name)) return null;
                i++;
                if (i < text.Length && text[i] == '*')
                {
                    i++;
                    name = "*";
                }
                else
                {
                    name = ReadName(text, ref i);
                }
            }
            if (name.Length == 0) return null;
            if (name != "*")
            {
                compound.Name = name;
                specificity += 1;
            }
        }
        while (i < text.Length && !CssSyntax.IsWhite(text[i]) && text[i] is not ('>' or '+' or '~' or ','))
        {
            switch (text[i])
            {
                case '#':
                    i++;
                    var id = ReadName(text, ref i);
                    if (id.Length == 0) return null;
                    compound.Id = id;
                    specificity += 1_000_000;
                    break;
                case '.':
                    i++;
                    var className = ReadName(text, ref i);
                    if (className.Length == 0) return null;
                    compound.Classes.Add(className);
                    specificity += 1000;
                    break;
                case '[':
                    var close = CssSyntax.FindTopLevel(text, i + 1, [']']);
                    if (close >= text.Length || ParseAttribute(text[(i + 1)..close], namespaces) is not { } attribute) return null;
                    compound.Attributes.Add(attribute);
                    specificity += 1000;
                    i = close + 1;
                    break;
                case ':':
                    if (!ParsePseudo(text, ref i, compound, namespaces, depth, ref specificity)) return null;
                    break;
                default:
                    return null;
            }
        }
        return i > start ? compound : null;
    }

    private static string ReadName(string text, ref int i)
    {
        var start = i;
        while (i < text.Length && (CssSyntax.IsName(text[i]) || text[i] == '\\'))
        {
            if (text[i] == '\\') i++;
            i++;
        }
        return CssSyntax.Unescape(text[start..Math.Min(i, text.Length)]);
    }

    private static bool IsXmlName(string name)
    {
        if (!System.Xml.XmlConvert.IsStartNCNameChar(name[0])) return false;
        foreach (var c in name)
        {
            if (!System.Xml.XmlConvert.IsNCNameChar(c)) return false;
        }
        return true;
    }

    private static CssAttributeTest? ParseAttribute(string inside, IReadOnlyDictionary<string, string> namespaces)
    {
        var text = inside.Trim();
        var i = 0;
        var ns = "";
        var name = ReadName(text, ref i);
        if (i < text.Length && text[i] == '|' && (i + 1 >= text.Length || text[i + 1] != '='))
        {
            // A prefixed name: its namespace is the one the stylesheet declared for the prefix.
            if (name == "*" || !namespaces.TryGetValue(name, out var uri)) return null;
            ns = uri;
            i++;
            name = ReadName(text, ref i);
        }
        if (name.Length == 0) return null;
        var xname = IsXmlName(name) ? XName.Get(name, ns) : null;
        SkipWhite(text, ref i);
        if (i >= text.Length) return new CssAttributeTest(xname, '\0', "", false);
        var op = text[i];
        if (op == '=') i++;
        else if (op is '~' or '|' or '^' or '$' or '*' && i + 1 < text.Length && text[i + 1] == '=') i += 2;
        else return null;
        SkipWhite(text, ref i);
        if (i >= text.Length) return null;
        string value;
        if (text[i] is '"' or '\'')
        {
            var end = CssSyntax.StringEnd(text, i);
            if (end > text.Length || text[end - 1] != text[i] || end == i + 1) return null;
            value = CssSyntax.Unescape(text[(i + 1)..(end - 1)]);
            i = end;
        }
        else
        {
            value = ReadName(text, ref i);
            if (value.Length == 0) return null;
        }
        SkipWhite(text, ref i);
        var ignoreCase = false;
        if (i < text.Length && text[i] is 'i' or 'I')
        {
            ignoreCase = true;
            i++;
        }
        else if (i < text.Length && text[i] is 's' or 'S')
        {
            i++;
        }
        SkipWhite(text, ref i);
        return i == text.Length ? new CssAttributeTest(xname, op == '=' ? '=' : op, value, ignoreCase) : null;
    }

    private static bool ParsePseudo(string text, ref int i, CssCompound compound, IReadOnlyDictionary<string, string> namespaces, int depth, ref int specificity)
    {
        i++;
        var element = i < text.Length && text[i] == ':';
        if (element) i++;
        var name = ReadName(text, ref i).ToLowerInvariant();
        if (name.Length == 0) return false;
        string? argument = null;
        if (i < text.Length && text[i] == '(')
        {
            var close = CssSyntax.FindTopLevel(text, i + 1, [')']);
            if (close >= text.Length) return false;
            argument = text[(i + 1)..close].Trim();
            i = close + 1;
        }
        // The pseudo-elements CSS 2 wrote with one colon, and those with two: they select no element.
        if (element || (argument is null && name is "before" or "after" or "first-letter" or "first-line"))
        {
            compound.PseudoElement = true;
            specificity += 1;
            return true;
        }
        var test = (name, argument) switch
        {
            ("first-child", null) => new(CssPseudo.FirstChild),
            ("last-child", null) => new(CssPseudo.LastChild),
            ("only-child", null) => new(CssPseudo.OnlyChild),
            ("first-of-type", null) => new(CssPseudo.FirstOfType),
            ("last-of-type", null) => new(CssPseudo.LastOfType),
            ("only-of-type", null) => new(CssPseudo.OnlyOfType),
            ("root", null) => new(CssPseudo.Root),
            ("empty", null) => new(CssPseudo.Empty),
            ("link" or "any-link", null) => new(CssPseudo.Link),
            ("visited" or "hover" or "active" or "focus" or "focus-within" or "focus-visible" or "target" or "checked" or "indeterminate"
                or "disabled" or "enabled" or "default", null) => new(CssPseudo.Never),
            ("nth-child" or "nth-last-child" or "nth-of-type" or "nth-last-of-type", { } nth) => ParseNth(name, nth),
            ("not" or "is" or "where" or "matches" or "-webkit-any", { } inner) when depth < 4 => Nested(name, inner),
            ("lang", { } language) when language.Length > 0 => new(CssPseudo.Lang, Language: language.Trim('"', '\'')),
            _ => null,
        };
        if (test is null) return false;
        compound.Pseudos.Add(test);
        if (name is "not" or "is" or "matches" or "-webkit-any") specificity += test.Selectors!.Max(selector => selector.Specificity);
        else if (name != "where") specificity += 1000;
        return true;

        CssPseudoTest? Nested(string kind, string inner) =>
            Parse(inner, namespaces, depth + 1) is { Count: > 0 } selectors ? new(kind == "not" ? CssPseudo.Not : CssPseudo.Is, Selectors: [.. selectors]) : null;
    }

    /// <summary><c>:nth-child(an+b)</c> and the rest: <c>odd</c>, <c>even</c>, <c>3</c>, <c>2n+1</c>, <c>-n+3</c>.</summary>
    private static CssPseudoTest? ParseNth(string name, string argument)
    {
        var kind = name switch
        {
            "nth-child" => CssPseudo.NthChild,
            "nth-last-child" => CssPseudo.NthLastChild,
            "nth-of-type" => CssPseudo.NthOfType,
            _ => CssPseudo.NthLastOfType,
        };
        var text = string.Concat(argument.Where(c => !CssSyntax.IsWhite(c))).ToLowerInvariant();
        if (text == "odd") return new(kind, 2, 1);
        if (text == "even") return new(kind, 2, 0);
        var n = text.IndexOf('n', StringComparison.Ordinal);
        if (n < 0) return int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var only) ? new(kind, 0, only) : null;
        var aText = text[..n];
        int a;
        if (aText is "" or "+") a = 1;
        else if (aText == "-") a = -1;
        else if (!int.TryParse(aText, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out a)) return null;
        var bText = text[(n + 1)..];
        var b = 0;
        if (bText.Length > 0 && (bText[0] is not ('+' or '-') || !int.TryParse(bText, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out b))) return null;
        if (Math.Abs(a) > 100_000 || Math.Abs(b) > 100_000) return null;
        return new(kind, a, b);
    }
}
