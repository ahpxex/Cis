using System.Text;
using System.Xml.Linq;
using Cis.Books.Epub;

namespace Cis.Books.Tests;

/// <summary>A book's stylesheets: read as CSS reads them, applied by its cascade, and never more work than a budget.</summary>
public class CssTests
{
    /// <summary>The computed style of each element with an id in <paramref name="html"/>, styled by <paramref name="css"/>.</summary>
    private static Dictionary<string, CssStyle> Styles(string css, string html)
    {
        var document = XDocument.Parse(html);
        var resolver = new StyleResolver([StyleSheet.Parse(css)]);
        var styles = new Dictionary<string, CssStyle>(StringComparer.Ordinal);
        void Walk(CssElement element, CssStyle parent)
        {
            var style = resolver.Compute(element, parent);
            if (element.Id is { } id) styles[id] = style;
            foreach (var child in CssElement.ChildrenOf(element)) Walk(child, style);
        }
        Walk(CssElement.Root(document.Root!), CssStyle.Initial);
        return styles;
    }

    private static CssStyle Style(string css, string html, string id = "x") => Styles(css, html)[id];

    [Fact]
    public void Shorthands_set_their_parts_and_values_not_read_are_left_out_whole()
    {
        var style = Style("p { margin: 1px 2px 3px; padding: 4px; font: italic small-caps bold 20px/1.4 Georgia, serif }", "<p id='x'/>");
        Assert.Equal((1, 2, 3, 2), (style.MarginTop, style.MarginRight, style.MarginBottom, style.MarginLeft));
        Assert.Equal((4, 4, 4, 4), (style.PaddingTop, style.PaddingRight, style.PaddingBottom, style.PaddingLeft));
        Assert.Equal((20, 700, true, true, false), (style.FontSize, style.FontWeight, style.Italic, style.SmallCaps, style.Monospace));

        // A value this doesn't read (calc(), a negative padding, a unit it doesn't know) leaves the declaration out, and the earlier one stands.
        style = Style("p { margin-top: 5px; margin-top: calc(1em + 2px); padding-left: 3px; padding-left: -1px; text-indent: 2em; text-indent: 3vw }", "<p id='x'/>");
        Assert.Equal((5, 3, 32), (style.MarginTop, style.PaddingLeft, style.TextIndent));

        style = Style("p { font-family: 'Courier New', serif; text-decoration: underline wavy red; list-style: square inside }", "<p id='x'/>");
        Assert.True(style.Monospace);
        Assert.Equal(1, style.Decorations);
        Assert.Equal(CssListStyle.Square, style.ListStyle);
    }

    [Fact]
    public void Units_are_of_the_font_the_root_and_the_nominal_page()
    {
        var styles = Styles("""
            html { font-size: 20px }
            div { font-size: 150% }
            p { font-size: 0.5em; margin-left: 2em; margin-right: 2rem; text-indent: 10%; width: 50% }
            span { font-size: 12pt; vertical-align: super }
            """, "<html><body><div><p id='p'><span id='s'/></p></div></body></html>");
        var p = styles["p"];
        Assert.Equal(15, p.FontSize);
        Assert.Equal((30, 40), (p.MarginLeft, p.MarginRight));
        Assert.Equal(CssStyle.NominalWidth / 10, p.TextIndent);
        Assert.Equal(0.5f, p.Width);
        var span = styles["s"];
        Assert.Equal(16, span.FontSize);
        Assert.Equal(15f / 3, span.BaselineShift);
    }

    [Fact]
    public void Selectors_combine_and_count_their_specificity()
    {
        const string Html = """
            <html><body>
              <h2 id="h">Title</h2>
              <p id="first" class="a b">One</p>
              <p id="second" class="b">Two</p>
              <div class="box"><p id="nested">Three</p><p id="last" lang="fr-CA">Four</p></div>
            </body></html>
            """;
        var styles = Styles("""
            p { text-indent: 1px }
            h2 + p { text-indent: 2px; padding-bottom: 2px }
            p ~ p { font-weight: 500 }
            .box > p:first-child { text-indent: 3px }
            body p:nth-child(2n) { margin-top: 7px }
            p:not(.a):last-of-type { margin-bottom: 9px }
            .b.a { padding-top: 4px }
            #second { text-indent: 5px }
            p.b { text-indent: 6px }
            p:lang(fr) { padding-left: 8px }
            p::first-letter, p:hover { font-size: 99px }
            """, Html);
        Assert.Equal(2, styles["first"].PaddingBottom);
        Assert.Equal(0, styles["second"].PaddingBottom);
        // A class and a name outweigh two names.
        Assert.Equal(6, styles["first"].TextIndent);
        Assert.Equal(4, styles["first"].PaddingTop);
        Assert.Equal(400, styles["first"].FontWeight);
        // An id outweighs anything after it with less.
        Assert.Equal(5, styles["second"].TextIndent);
        Assert.Equal(500, styles["second"].FontWeight);
        Assert.Equal(3, styles["nested"].TextIndent);
        Assert.Equal(7, styles["first"].MarginTop);
        // Not the 2n-th: the default's 1em.
        Assert.Equal(16, styles["second"].MarginTop);
        Assert.Equal(9, styles["last"].MarginBottom);
        Assert.Equal(16, styles["nested"].MarginBottom);
        Assert.Equal(8, styles["last"].PaddingLeft);
        // A pseudo-element or a state the page is never in selects nothing.
        Assert.All(styles.Values, style => Assert.NotEqual(99, style.FontSize));
    }

    [Fact]
    public void The_cascade_puts_defaults_then_the_book_then_the_attribute_then_what_is_important()
    {
        var styles = Styles("""
            h1 { font-size: 10px }
            p { margin-top: 1px !important; margin-bottom: 1px; text-indent: 1px !important }
            p { margin-top: 2px; margin-bottom: 2px }
            """, """<html><body><h1 id="h"/><p id="x" style="margin-bottom: 3px; text-indent: 4px; padding-top: 5px !important"/></body></html>""");
        // The book's rule over the default's 2em.
        Assert.Equal(10, styles["h"].FontSize);
        Assert.Equal(700, styles["h"].FontWeight);
        var p = styles["x"];
        Assert.Equal(1, p.MarginTop);
        Assert.Equal(3, p.MarginBottom);
        Assert.Equal(1, p.TextIndent);
        Assert.Equal(5, p.PaddingTop);
    }

    [Fact]
    public void Properties_are_inherited_or_not_as_css_has_them_and_take_inherit_initial_and_unset()
    {
        var styles = Styles("""
            div { font-style: italic; margin-left: 10px; text-decoration: underline; text-align: center; white-space: pre }
            #inherit { margin-left: inherit }
            #initial { font-style: initial; text-align: unset; margin-left: unset }
            #none { text-decoration: none }
            """, "<html><body><div><p id='plain'/><p id='inherit'/><p id='initial'/><p id='none'/></div></body></html>");
        Assert.Equal((true, 0f, CssTextAlign.Center, CssWhiteSpace.Pre), (styles["plain"].Italic, styles["plain"].MarginLeft, styles["plain"].TextAlign, styles["plain"].WhiteSpace));
        Assert.Equal(10, styles["inherit"].MarginLeft);
        Assert.Equal((false, CssTextAlign.Center, 0f), (styles["initial"].Italic, styles["initial"].TextAlign, styles["initial"].MarginLeft));
        // A line drawn by an ancestor goes on through its descendants.
        Assert.Equal(1, styles["none"].Decorations);
    }

    [Fact]
    public void Media_blocks_for_screens_apply_and_others_and_at_rules_are_left_out()
    {
        var styles = Styles("""
            @charset "utf-8";
            @import url("other.css");
            @namespace epub "http://www.idpf.org/2007/ops";
            @font-face { font-family: X; src: url(x.otf) }
            @media print { p { margin-top: 1px } }
            @media screen { p { margin-left: 2px } }
            @media amzn-kf8, not print { p { margin-right: 3px } }
            @media (max-width: 600px) { p { margin-bottom: 4px } }
            @page { margin: 5px }
            p[epub|type~="z3998:roman"] { font-variant: small-caps }
            p[data-x="a;b{c}"] { text-indent: 6px } /* a comment with { braces } */
            p::after { content: "}" }
            p { padding-top: 7px }
            """, """<html xmlns:epub="http://www.idpf.org/2007/ops"><body><p id="x" epub:type="z3998:roman chapter" data-x="a;b{c}"/></body></html>""");
        var p = styles["x"];
        // Above and below, the default's 1em.
        Assert.Equal((16, 2, 3, 16), (p.MarginTop, p.MarginLeft, p.MarginRight, p.MarginBottom));
        Assert.True(p.SmallCaps);
        Assert.Equal(6, p.TextIndent);
        Assert.Equal(7, p.PaddingTop);
    }

    [Fact]
    public void A_rule_with_a_selector_not_read_is_dropped_whole_and_the_next_still_applies()
    {
        var styles = Styles("""
            p, p:unknown-thing { margin-top: 1px }
            p:nth-child(2n+1 of .a) { margin-top: 2px }
            p > > p { margin-top: 3px }
            { margin-top: 4px }
            p { margin-bottom: 5px
            """, "<html><body><p id='x'/></body></html>");
        // The default's 1em.
        Assert.Equal(16, styles["x"].MarginTop);
        // A block left open at the end of the sheet still applies, as CSS closes it there.
        Assert.Equal(5, styles["x"].MarginBottom);
    }

    [Fact]
    public void Matching_past_the_budget_refuses_the_document()
    {
        // A selector whose leftmost part matches no ancestor, so every way of matching the rest to them is tried: over a
        // deep document, that is more ways than there is time for.
        var css = "section div div div div div div div .never0 { margin-top: 1px }";
        var html = new StringBuilder("<html><body>");
        for (var i = 0; i < 250; i++) html.Append("<div class='never0'>");
        for (var i = 0; i < 250; i++) html.Append("</div>");
        html.Append("</body></html>");
        Assert.Throws<InvalidBookException>(() => Styles(css, html.ToString()));
    }

    [Fact]
    public void Mangled_stylesheets_never_throw()
    {
        var seed = Environment.GetEnvironmentVariable("CIS_FUZZ_SEED") is { } fixedSeed ? int.Parse(fixedSeed, System.Globalization.CultureInfo.InvariantCulture) : -1;
        var count = int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_SEEDS"), out var seeds) ? seeds : 200;
        const string Source = """
            @namespace epub "http://www.idpf.org/2007/ops";
            @media screen { h2 + p::first-line, .x > p:nth-child(-2n+3) { font: italic bold 1.2em/1.5 "Iowan Old Style", serif !important } }
            p:not(.a, #b)[epub|type~='z3998:roman' i] { margin: 1em auto -2px 4% ; text-indent: -1.5em; list-style: lower-roman url(x.png) }
            ul ~ ol li:is(:first-child, :last-of-type) { vertical-align: -0.3em; text-decoration: underline line-through; display: list-item }
            a:link, a[href^="http"] { font-size: larger; white-space: pre-line; page-break-before: always; width: 60% }
            """;
        const string Html = """<html xmlns:epub="http://www.idpf.org/2007/ops"><body><h2>T</h2><p class="x a" epub:type="z3998:roman">P</p><ul><li>a</li></ul><ol><li>b</li><li>c</li></ol><a href="http://x">l</a></body></html>""";
        for (var s = seed >= 0 ? seed : 0; s < (seed >= 0 ? seed + 1 : count); s++)
        {
            var random = new Random(s);
            var text = new StringBuilder(Source);
            for (var edit = random.Next(1, 12); edit > 0; edit--)
            {
                var at = random.Next(text.Length);
                switch (random.Next(4))
                {
                    case 0:
                        text.Remove(at, Math.Min(random.Next(1, 8), text.Length - at));
                        break;
                    case 1:
                        text.Insert(at, "{}()[]:;,.#>+~*\"'\\/!@-0123456789"[random.Next(31)]);
                        break;
                    case 2:
                        text.Insert(at, Source.AsSpan(random.Next(Source.Length - 20), random.Next(1, 20)));
                        break;
                    default:
                        text[at] = (char)random.Next(0x20, 0x3000);
                        break;
                }
            }
            try
            {
                Styles(text.ToString(), Html);
            }
            catch (Exception ex)
            {
                Assert.Fail($"Seed {s} threw {ex}");
            }
        }
    }
}
