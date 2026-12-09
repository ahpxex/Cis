namespace Cis.Books.Epub;

/// <summary>
/// Computes the styles of a document's elements from its stylesheets, as CSS's cascade does: the reader's own
/// defaults (<see cref="UserAgent"/>), then the book's sheets in order, then each element's <c>style</c> attribute,
/// then the book's <c>!important</c> declarations and the attribute's. Not thread-safe: one per document converted.
/// </summary>
internal sealed class StyleResolver
{
    /// <summary>The longest <c>style</c> attribute read; a longer one is left out.</summary>
    public const int MaxInlineStyle = 16 << 10;

    /// <summary>How many compound selectors matching may look at for a document (see <see cref="CssMatchBudget"/>).</summary>
    public const long MatchBudget = 50_000_000;

    /// <summary>
    /// What an element is before a book's styles say otherwise: HTML's default styles, of the properties read here.
    /// Margins of the body and the page are the reader's, so it has none.
    /// </summary>
    public static StyleSheet UserAgent { get; } = StyleSheet.Parse("""
        html, body, div, p, blockquote, ul, ol, dl, dt, dd, h1, h2, h3, h4, h5, h6, pre, hr, table, thead, tbody, tfoot, tr, td, th,
        caption, figure, figcaption, section, article, aside, header, footer, nav, main, hgroup, address, center, details, summary,
        fieldset, legend, form, dir, menu, listing, plaintext, xmp, search { display: block }
        li { display: list-item }
        head, script, style, title, meta, link, base, template, noscript, area, datalist, param, rp, [hidden] { display: none }
        p, dl, figure, pre, listing, xmp, plaintext { margin: 1em 0 }
        blockquote, figure { margin: 1em 40px }
        ul, ol, dir, menu { margin: 1em 0; padding-left: 40px }
        ul ul, ul ol, ol ul, ol ol { margin-top: 0; margin-bottom: 0 }
        ol { list-style-type: decimal }
        ul ul, ol ul { list-style-type: circle }
        ul ul ul, ul ol ul, ol ul ul, ol ol ul { list-style-type: square }
        dd { margin-left: 40px }
        h1 { font-size: 2em; margin: 0.67em 0 }
        h2 { font-size: 1.5em; margin: 0.83em 0 }
        h3 { font-size: 1.17em; margin: 1em 0 }
        h4 { margin: 1.33em 0 }
        h5 { font-size: 0.83em; margin: 1.67em 0 }
        h6 { font-size: 0.67em; margin: 2.33em 0 }
        h1, h2, h3, h4, h5, h6, b, strong, th { font-weight: bold }
        i, em, cite, var, dfn, address { font-style: italic }
        pre, code, kbd, samp, tt, listing, xmp, plaintext { font-family: monospace }
        pre, listing, xmp, plaintext { white-space: pre }
        u, ins { text-decoration: underline }
        s, strike, del { text-decoration: line-through }
        sub { vertical-align: sub; font-size: smaller }
        sup { vertical-align: super; font-size: smaller }
        small { font-size: smaller }
        big { font-size: larger }
        hr { margin: 0.5em auto }
        center, th, caption { text-align: center }
        """);

    private readonly List<Entry> _universal = [];
    private readonly Dictionary<string, List<Entry>> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Entry>> _byClass = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Entry>> _byName = new(StringComparer.Ordinal);
    private readonly List<Entry> _matched = [];
    private readonly CssValue?[] _declared = new CssValue?[Enum.GetValues<CssProperty>().Length];
    private readonly List<CssDeclaration> _inline = [];
    private readonly CssMatchBudget _budget = new(MatchBudget);
    private float _rootFontSize = 16;

    /// <param name="sheets">The book's stylesheets that apply to the document, in the order it gives them.</param>
    public StyleResolver(IEnumerable<StyleSheet> sheets)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        var order = 0;
        Add(UserAgent, author: false, ref order);
        foreach (var sheet in sheets) Add(sheet, author: true, ref order);
    }

    private void Add(StyleSheet sheet, bool author, ref int order)
    {
        foreach (var rule in sheet.Rules)
        {
            foreach (var selector in rule.Selectors)
            {
                var subject = selector.Subject;
                // A selector of a pseudo-element selects no element: it isn't looked at.
                if (subject.PseudoElement) continue;
                var entry = new Entry(selector, rule, author, order++);
                if (subject.Id is { } id) Bucket(_byId, id).Add(entry);
                else if (subject.Classes.Count > 0) Bucket(_byClass, subject.Classes[0]).Add(entry);
                else if (subject.Name is { } name) Bucket(_byName, name).Add(entry);
                else _universal.Add(entry);
            }
        }
    }

    private static List<Entry> Bucket(Dictionary<string, List<Entry>> buckets, string key)
    {
        if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = [];
        return list;
    }

    /// <summary>The style of <paramref name="element"/>, whose parent's is <paramref name="parent"/> (<see cref="CssStyle.Initial"/> for the root).</summary>
    public CssStyle Compute(CssElement element, CssStyle parent)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(parent);
        _matched.Clear();
        if (element.Id is { } id && _byId.TryGetValue(id, out var byId)) Match(byId, element);
        for (var c = 0; c < element.Classes.Length; c++)
        {
            // A class written twice is looked up once.
            if (Array.IndexOf(element.Classes, element.Classes[c]) == c && _byClass.TryGetValue(element.Classes[c], out var byClass)) Match(byClass, element);
        }
        if (_byName.TryGetValue(element.Name, out var byName)) Match(byName, element);
        Match(_universal, element);
        _matched.Sort(static (a, b) => a.Author != b.Author ? (a.Author ? 1 : -1)
            : a.Selector.Specificity != b.Selector.Specificity ? a.Selector.Specificity.CompareTo(b.Selector.Specificity) : a.Order.CompareTo(b.Order));

        _inline.Clear();
        if ((string?)element.Element.Attribute("style") is { Length: > 0 and <= MaxInlineStyle } inline) CssDeclarations.Parse(inline, _inline);

        Array.Clear(_declared);
        // Later declarations win: the defaults, the book's, the attribute's; then those marked important, in the same order.
        foreach (var entry in _matched)
        {
            foreach (var declaration in entry.Rule.Declarations)
            {
                if (!declaration.Important || !entry.Author) _declared[(int)declaration.Property] = declaration.Value;
            }
        }
        foreach (var declaration in _inline)
        {
            if (!declaration.Important) _declared[(int)declaration.Property] = declaration.Value;
        }
        foreach (var entry in _matched)
        {
            if (!entry.Author) continue;
            foreach (var declaration in entry.Rule.Declarations)
            {
                if (declaration.Important) _declared[(int)declaration.Property] = declaration.Value;
            }
        }
        foreach (var declaration in _inline)
        {
            if (declaration.Important) _declared[(int)declaration.Property] = declaration.Value;
        }

        var style = CssStyle.Compute(parent, _declared, element.Parent is null ? 16 : _rootFontSize);
        if (element.Parent is null) _rootFontSize = style.FontSize;
        return style;
    }

    private void Match(List<Entry> entries, CssElement element)
    {
        foreach (var entry in entries)
        {
            if (entry.Selector.Matches(element, _budget)) _matched.Add(entry);
        }
    }

    private readonly record struct Entry(CssComplexSelector Selector, CssRule Rule, bool Author, int Order);
}
