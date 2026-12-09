using Cis.Books.Epub;

namespace Cis.Books.Tests;

/// <summary>A book's description, which may be markup, made into plain text to show.</summary>
public sealed class PlainTextTests
{
    [Fact]
    public void Tags_go_paragraphs_stay_apart_and_whitespace_collapses()
    {
        Assert.Equal("A novel of manners.\nIt begins in Bath,\nwith a ball.",
            PlainText.FromMarkup("<p>A <i>novel</i> of\n   manners.</p>\n\n<p>It begins in <a href=\"x\">Bath</a>,<br/>with a ball.</p>"));
        Assert.Equal("One\nTwo", PlainText.FromMarkup("One<br>Two"));
        Assert.Equal("Plain text stays as it is.", PlainText.FromMarkup("  Plain text   stays as it is. "));
        Assert.Equal("Item\nOther", PlainText.FromMarkup("<ul><li>Item</li><li>Other</li></ul>"));
        Assert.Equal("Kept", PlainText.FromMarkup("<html:p xmlns:html=\"http://www.w3.org/1999/xhtml\">Kept</html:p>"));
    }

    [Fact]
    public void Entities_are_read_and_what_isnt_one_is_kept()
    {
        Assert.Equal("Fish & chips — “quoted” é é 😀", PlainText.FromMarkup("Fish &amp; chips &mdash; &ldquo;quoted&rdquo; &eacute; &#233; &#x1F600;"));
        Assert.Equal("AT&T &unknown; &#xD800; & alone", PlainText.FromMarkup("AT&T &unknown; &#xD800; & alone"));
    }

    [Fact]
    public void Scripts_and_styles_are_dropped_with_what_they_hold_and_a_broken_tag_ends_the_text()
    {
        Assert.Equal("Before after", PlainText.FromMarkup("Before <script>alert('<p>x</p>')</script>after<style>p { color: red }</style>"));
        Assert.Equal("Cut", PlainText.FromMarkup("Cut <p class=\"never closed"));
    }

    [Fact]
    public void Long_text_is_cut_at_a_word_with_an_ellipsis_and_never_runs_past_the_length()
    {
        var words = string.Join(' ', Enumerable.Repeat("word", 300));
        var cut = PlainText.FromMarkup(words, maxLength: 100);
        Assert.True(cut.Length <= 100, $"{cut.Length}");
        Assert.EndsWith("word…", cut, StringComparison.Ordinal);
        // One long word: cut inside it, not inside a surrogate pair.
        var emoji = string.Concat(Enumerable.Repeat("😀", 100));
        var cutEmoji = PlainText.FromMarkup(emoji, maxLength: 51);
        Assert.True(cutEmoji.Length <= 51);
        Assert.False(char.IsHighSurrogate(cutEmoji[^2]));
        // Megabytes of markup take one pass.
        var huge = string.Concat(Enumerable.Repeat("<b>bold</b> &amp; ", 200_000));
        Assert.True(PlainText.FromMarkup(huge).Length <= PlainText.DefaultMaxLength);
    }
}
