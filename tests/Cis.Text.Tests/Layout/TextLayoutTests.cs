using Cis.Graphics;
using Cis.Rendering.Software;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Paragraph layout over the test fonts: where lines break, what hangs, how bidi runs are ordered and placed, which
/// face each cluster gets, tabs, separators, alignment and metrics; checked against shaping each run alone, against
/// laying the text out afresh, for its invariants over random text, for allocation, and drawn.
/// </summary>
public class TextLayoutTests
{
    // Measured code reads its inputs from arrays: in unoptimized builds, every read of a span over constant data
    // (a collection expression of ints or floats) allocates.
    private static readonly float[] s_relayoutWidths = [90, 37, 200, float.PositiveInfinity];
    private static readonly float[] s_recycledWidths = [90, 64, 37, 90, 64, 37];

    private const float Tolerance = 1e-3f;

    private static TextLayout Layout(string text, float width = float.PositiveInfinity, TextStyle? style = null,
        ParagraphDirection direction = ParagraphDirection.Auto, TextAlignment alignment = TextAlignment.Start)
    {
        var layout = new TextLayout(LayoutFonts.Library) { MaxWidth = width, Direction = direction, Alignment = alignment };
        layout.SetText(text, style ?? LayoutFonts.Style());
        return layout;
    }

    private static string[] LineTexts(TextLayout layout)
    {
        var lines = layout.Lines;
        var texts = new string[lines.Length];
        for (var i = 0; i < lines.Length; i++) texts[i] = layout.Text[lines[i].Start..lines[i].End];
        return texts;
    }

    private static Typeface Noto16 => LayoutFonts.Library.GetTypeface(FontDescription.Default, 16)!;

    private static float Advance(Typeface typeface, char c, float size = 16) =>
        typeface.Face.TryGetGlyph(c, out var glyph) ? typeface.GetAdvanceWidth(glyph) * size / typeface.UnitsPerEm : float.NaN;

    [Fact]
    public void Lines_break_where_UAX_14_allows_and_spaces_at_their_ends_hang()
    {
        var layout = Layout("Hello world, again and again.", 80);
        Assert.Equal(["Hello ", "world, ", "again and ", "again."], LineTexts(layout));
        var space = Advance(Noto16, ' ');
        foreach (var line in layout.Lines)
        {
            Assert.InRange(line.Width, 0, 80);
            var run = layout.Runs[line.RunStart];
            // The run holds the space; the line's width doesn't.
            Assert.Equal(run.Width - (layout.Text[line.End - 1] == ' ' ? space : 0), line.Width, Tolerance);
        }
        // Each line is as long as it can be: the next word would have made it too wide.
        Assert.True(layout.Lines[0].Width + space + Layout("world,").Width > 80);
        Assert.True(Layout("again and again.").Width > 80);
        // Without a width, lines break only at separators.
        Assert.Equal(["Hello world, again and again."], LineTexts(Layout("Hello world, again and again.")));
    }

    [Fact]
    public void Spaces_hang_past_the_end_of_a_right_to_left_line()
    {
        // Hebrew, Latin, Hebrew: the space ending the first line hangs left of its text, which sits at the right edge.
        var layout = Layout("\u05D0\u05D1\u05D2 abc \u05D3\u05D4 ", 60);
        Assert.Equal(["\u05D0\u05D1\u05D2 abc ", "\u05D3\u05D4 "], LineTexts(layout));
        foreach (var line in layout.Lines)
        {
            Assert.True(line.IsRightToLeft);
            Assert.Equal(60, line.Left + line.Width, Tolerance);
            var runs = layout.Runs.Slice(line.RunStart, line.RunCount);
            Assert.True(runs[0].X < line.Left);
            Assert.Equal(60, runs[^1].X + runs[^1].Width, Tolerance);
        }
        // The first line's runs, left to right: the hanging space, abc (level 2), the space, then the Hebrew.
        var first = layout.Runs.Slice(layout.Lines[0].RunStart, layout.Lines[0].RunCount);
        Assert.Equal([(7, 8, 1), (4, 7, 2), (3, 4, 1), (0, 3, 1)], first.ToArray().Select(r => (r.Start, r.End, (int)r.BidiLevel)));
    }

    [Fact]
    public void A_word_wider_than_the_line_breaks_between_grapheme_clusters()
    {
        var layout = Layout("supercalifragilistic", 40);
        Assert.Equal(["supe", "rcalif", "ragili", "stic"], LineTexts(layout));
        // At no width, each line holds one grapheme cluster: a base with its marks, an emoji with its modifier.
        var clusters = "e\u0301\u0323x\U0001F44D\U0001F3FD\U0001F600";
        Assert.Equal(["e\u0301\u0323", "x", "\U0001F44D\U0001F3FD", "\U0001F600"], LineTexts(Layout(clusters, 0)));
        // A word too wide after another breaks at the opportunity first.
        Assert.Equal(["a ", "supe", "rcalif", "ragili", "stic"], LineTexts(Layout("a supercalifragilistic", 40)));
    }

    [Fact]
    public void Kept_whole_a_word_wider_than_the_line_runs_past_it_and_at_no_width_the_widest_word_is_the_least_width()
    {
        var layout = Layout("a supercalifragilistic word", 40);
        layout.BreakWithinWords = false;
        Assert.Equal(["a ", "supercalifragilistic ", "word"], LineTexts(layout));
        var word = Layout("supercalifragilistic").Width;
        Assert.Equal(word, layout.Lines[1].Width, Tolerance);
        Assert.Equal(word, layout.Width, Tolerance);

        // At no width, a word to a line: the widest is the least the text can be set in without breaking one.
        layout.MaxWidth = 0;
        Assert.Equal(["a ", "supercalifragilistic ", "word"], LineTexts(layout));
        Assert.Equal(word, layout.Width, Tolerance);
        // A mandatory break still ends a line, and the text's end ends the last.
        Assert.Equal(["ab\n", "cd"], LineTexts(WholeWords("ab\ncd", 0)));
        // Where a word may break (a soft hyphen), it does, with its hyphen, however wide.
        Assert.Equal(["Ultra\u00AD", "marine"], LineTexts(WholeWords("Ultra\u00ADmarine", 0)));
        // Running past the width only at its last character, a word still ends at the opportunity right after it: the
        // text's end, or the one after a hyphen, not the next word's.
        var whole = Layout("supercalifragilistic").Width;
        Assert.Equal(["supercalifragilistic"], LineTexts(WholeWords("supercalifragilistic", whole - 0.5f)));
        var hyphened = Layout("blue-").Width;
        Assert.Equal(["blue-", "green"], LineTexts(WholeWords("blue-green", hyphened - 0.5f)));

        // Breaking within words again, the same text breaks between grapheme clusters as before.
        layout.BreakWithinWords = true;
        layout.MaxWidth = 40;
        Assert.Equal(["a ", "supe", "rcalif", "ragili", "stic ", "word"], LineTexts(layout));
    }

    private static TextLayout WholeWords(string text, float width)
    {
        var layout = Layout(text, width);
        layout.BreakWithinWords = false;
        return layout;
    }

    [Fact]
    public void Separators_end_lines_and_draw_nothing()
    {
        var text = "a\nb\r\nc\u2028d\u2029e\u000Bf\u0085";
        var layout = Layout(text);
        Assert.Equal(["a\n", "b\r\n", "c\u2028", "d\u2029", "e\u000B", "f\u0085", ""], LineTexts(layout));
        foreach (var cluster in layout.GlyphClusters) Assert.True(char.IsAsciiLetter(text[cluster]));
        // A text that ends with a separator ends with an empty line, for a caret, as tall as a line of the font.
        var last = layout.Lines[^1];
        Assert.Equal((text.Length, text.Length, 0), (last.Start, last.End, last.RunCount));
        Assert.Equal(layout.Lines[0].Height, last.Height);
        Assert.Equal(last.Top + last.Height, layout.Height, Tolerance);
        Assert.Equal(["a"], LineTexts(Layout("a")));
        // A line separator, vertical tab or form feed ending the text, or a paragraph, is followed by an empty line too.
        foreach (var separator in "\u2028\u000B\u000C") Assert.Equal(["a" + separator, ""], LineTexts(Layout("a" + separator)));
        Assert.Equal(["a\u2028", "\n", "b"], LineTexts(Layout("a\u2028\nb")));
        Assert.Equal(["a\u2028", "\u2028", "\r\n", ""], LineTexts(Layout("a\u2028\u2028\r\n")));
    }

    [Fact]
    public void Empty_text_has_one_empty_line_as_tall_as_its_font()
    {
        var layout = Layout("");
        var line = Assert.Single(layout.Lines.ToArray());
        var metrics = Noto16.Metrics;
        var scale = 16f / metrics.UnitsPerEm;
        Assert.Equal((metrics.Ascent + metrics.Descent + metrics.LineGap) * scale, line.Height, Tolerance);
        Assert.Equal((metrics.LineGap / 2 + metrics.Ascent) * scale, line.Baseline, Tolerance);
        Assert.Equal((0, 0f, line.Height), (layout.Runs.Length, layout.Width, layout.Height));
        // Its direction is the one set, else left to right.
        Assert.True(Layout("", direction: ParagraphDirection.RightToLeft).Lines[0].IsRightToLeft);
        // An empty last paragraph takes the direction of the paragraph before it.
        Assert.True(Layout("\u05D0\n").Lines[^1].IsRightToLeft);
    }

    [Fact]
    public void Tabs_advance_to_the_next_multiple_of_eight_spaces_from_the_line_start()
    {
        var interval = 8 * Advance(Noto16, ' ');
        var layout = Layout("a\tbc\t\td\tabcdefghijklmnop\t.");
        var runs = layout.Runs;
        Assert.Equal(["a", "\t", "bc", "\t\t", "d", "\t", "abcdefghijklmnop", "\t", "."], runs.ToArray().Select(r => layout.Text[r.Start..r.End]));
        Assert.Null(runs[1].Typeface);
        Assert.Equal(interval, runs[2].X, Tolerance);
        Assert.Equal(3 * interval, runs[4].X, Tolerance);
        Assert.Equal(4 * interval, runs[6].X, Tolerance);
        // Less than half a space from a stop, a tab goes on to the next.
        var past = runs[6].X + runs[6].Width;
        var stop = MathF.Ceiling(past / interval) * interval;
        Assert.Equal(stop - past < interval / 16 ? stop + interval : stop, runs[8].X, Tolerance);
        // A stop less than half a space (a sixteenth of the interval) away is skipped.
        Assert.Equal(80, TextLayout.TabAdvance(80, 0));
        Assert.Equal(10, TextLayout.TabAdvance(80, 70));
        Assert.Equal(5, TextLayout.TabAdvance(80, 75));
        Assert.Equal(84.5f, TextLayout.TabAdvance(80, 75.5f));
        Assert.Equal(80, TextLayout.TabAdvance(80, 80));
        Assert.Equal(0, TextLayout.TabAdvance(0, 10));
        // Tabs at the end of a line hang, like spaces.
        var hanging = Layout("ab\t\t");
        Assert.Equal(hanging.Runs[0].Width, hanging.Lines[0].Width, Tolerance);
    }

    [Fact]
    public void Bidi_runs_are_placed_in_display_order()
    {
        var layout = Layout("abc \u05D0\u05D1\u05D2 def");
        var runs = layout.Runs;
        Assert.Equal([(0, 4, 0), (4, 7, 1), (7, 8, 0), (8, 11, 0)], runs.ToArray().Select(r => (r.Start, r.End, (int)r.BidiLevel)));
        Assert.Equal("NotoSansHebrew-Thin", runs[1].Typeface!.Face.PostScriptName);
        // A right-to-left run's glyphs run from its last character back to its first.
        Assert.Equal([6, 5, 4], layout.GlyphClusters.Slice(runs[1].GlyphStart, runs[1].GlyphCount).ToArray());
        for (var r = 1; r < runs.Length; r++) Assert.Equal(runs[r - 1].X + runs[r - 1].Width, runs[r].X, Tolerance);

        // Set right to left, the paragraph's runs reverse: def, a space, the Hebrew, a space, then abc, at the right edge.
        var rtl = Layout("abc \u05D0\u05D1 def", 100, direction: ParagraphDirection.RightToLeft);
        Assert.Equal([(7, 10, 2), (6, 7, 1), (4, 6, 1), (3, 4, 1), (0, 3, 2)], rtl.Runs.ToArray().Select(r => (r.Start, r.End, (int)r.BidiLevel)));
        Assert.Equal(100, rtl.Runs[^1].X + rtl.Runs[^1].Width, Tolerance);
        // Each paragraph finds its own direction.
        Assert.Equal([0, 1, 0], Layout("abc\n\u05D0\u05D1\n123").Lines.ToArray().Select(l => (int)l.ParagraphLevel));
    }

    [Fact]
    public void Each_cluster_gets_the_first_face_of_the_chain_that_draws_it()
    {
        var layout = Layout("Mixed 汉字 and \u0628\u0633\u0645 \U0001F600\U0001F44D\U0001F3FD!");
        var faces = layout.Runs.ToArray().Select(r => (layout.Text[r.Start..r.End], r.Typeface?.Face.PostScriptName)).ToArray();
        // Spaces and punctuation are the first face's, which has them, between runs of other faces.
        Assert.Equal(
        [
            ("Mixed ", "NotoSans-Regular"),
            ("汉字", "NotoSansCJKsc-Regular"),
            (" ", "NotoSans-Regular"),
            ("and ", "NotoSans-Regular"),
            ("\u0628\u0633\u0645", "NotoSansArabic-Regular"),
            (" ", "NotoSans-Regular"),
            ("\U0001F600\U0001F44D\U0001F3FD", "NotoColorEmoji"),
            ("!", "NotoSans-Regular"),
        ], faces);
        Assert.DoesNotContain((ushort)0, layout.Glyphs.ToArray().Select(g => g.GlyphId));
        // A family named first comes first; one that doesn't draw a character falls back.
        var arabicFirst = Layout("\u0628 a", style: LayoutFonts.Style(families: ["Noto Sans Arabic"]));
        Assert.All(arabicFirst.Runs.ToArray(), r => Assert.Equal("NotoSansArabic-Regular", r.Typeface!.Face.PostScriptName));
    }

    [Fact]
    public void Lines_are_as_tall_as_their_tallest_font_and_styles_split_runs()
    {
        TextStyleRun[] styles = [new(0, LayoutFonts.Style(16)), new(4, LayoutFonts.Style(32)), new(8, LayoutFonts.Style(16))];
        var layout = new TextLayout(LayoutFonts.Library);
        layout.SetText("abc defg hij\n\u0628", styles);
        Assert.Equal([(0, 4, 16f), (4, 8, 32f), (8, 12, 16f), (13, 14, 16f)], layout.Runs.ToArray().Select(r => (r.Start, r.End, r.FontSize)));
        var metrics = Noto16.Metrics;
        var scale = 32f / metrics.UnitsPerEm;
        var first = layout.Lines[0];
        Assert.Equal((metrics.Ascent + metrics.Descent + metrics.LineGap) * scale, first.Height, Tolerance);
        Assert.Equal(first.Top + (metrics.LineGap / 2 + metrics.Ascent) * scale, first.Baseline, Tolerance);
        // The Arabic font is taller than Noto Sans.
        var arabic = LayoutFonts.Library.GetTypeface(new FontDescription(["Noto Sans Arabic"]), 16)!.Metrics;
        Assert.Equal((arabic.Ascent + arabic.Descent + arabic.LineGap) * 16f / arabic.UnitsPerEm, layout.Lines[1].Height, Tolerance);
        Assert.Equal(first.Height, layout.Lines[1].Top, Tolerance);

        Assert.Throws<ArgumentException>(() => layout.SetText("ab", [new(1, LayoutFonts.Style())]));
        Assert.Throws<ArgumentException>(() => layout.SetText("ab", [new(0, LayoutFonts.Style()), new(0, LayoutFonts.Style())]));
        Assert.Throws<ArgumentException>(() => layout.SetText("ab", [new(0, LayoutFonts.Style()), new(2, LayoutFonts.Style())]));
        Assert.Throws<InvalidOperationException>(() => new TextLayout(LayoutFonts.Library).Lines.Length);
    }

    [Fact]
    public void A_line_of_fallback_glyphs_is_as_tall_as_one_of_the_font_asked_for()
    {
        // Asked in the Arabic font, which is taller than the CJK font its characters come from: typing them into an empty
        // box, or between letters of the font itself, moves nothing.
        var style = LayoutFonts.Style(16, "", "Noto Sans Arabic");
        TextLayout Asked(string text, float lineHeight = 0)
        {
            var layout = new TextLayout(LayoutFonts.Library) { LineHeight = lineHeight };
            layout.SetText(text, style);
            return layout;
        }
        var (empty, own, fallback, both) = (Asked("").Lines[0], Asked("\u0628").Lines[0], Asked("\u4E2D\u6587"), Asked("\u0628\u4E2D").Lines[0]);
        var line = fallback.Lines[0];
        Assert.Equal("NotoSansCJKsc-Regular", Assert.Single(fallback.Runs.ToArray()).Typeface!.Face.PostScriptName);
        Assert.Equal(empty.Height, own.Height, Tolerance);
        Assert.InRange(line.Height, empty.Height - Tolerance, float.MaxValue);
        Assert.InRange(line.Baseline, empty.Baseline - Tolerance, float.MaxValue);
        Assert.Equal((both.Height, both.Baseline), (line.Height, line.Baseline));
        // Asked in the shorter Noto Sans, the taller fallback font still makes the room it needs.
        var tall = new TextLayout(LayoutFonts.Library);
        tall.SetText("\u0628", LayoutFonts.Style(16));
        Assert.InRange(tall.Height, Layout("").Height + 1, float.MaxValue);
        // With a line height set, each is that many times its size, whatever the font.
        Assert.Equal(24, Asked("\u4E2D", 1.5f).Height, Tolerance);
    }

    [Theory]
    [InlineData(TextAlignment.Start, false, 0)]
    [InlineData(TextAlignment.Start, true, 1)]
    [InlineData(TextAlignment.End, false, 1)]
    [InlineData(TextAlignment.End, true, 0)]
    [InlineData(TextAlignment.Left, true, 0)]
    [InlineData(TextAlignment.Right, false, 1)]
    [InlineData(TextAlignment.Center, false, 0.5f)]
    public void Lines_are_aligned_between_the_edges(TextAlignment alignment, bool rightToLeft, float share)
    {
        var direction = rightToLeft ? ParagraphDirection.RightToLeft : ParagraphDirection.LeftToRight;
        var bounded = Layout("one two three four", 70, direction: direction, alignment: alignment);
        foreach (var line in bounded.Lines) Assert.Equal((70 - line.Width) * share, line.Left, Tolerance);
        // Without a width, between the edges of the widest line.
        var free = Layout("one\nthree", direction: direction, alignment: alignment);
        foreach (var line in free.Lines) Assert.Equal((free.Width - line.Width) * share, line.Left, Tolerance);
        Assert.Equal(free.Lines[1].Width, free.Width);
    }

    [Fact]
    public void Lines_that_end_where_breaking_changes_the_glyphs_are_shaped_alone()
    {
        // An Arabic word broken between grapheme clusters: each line's letters take the forms they have at its ends.
        var text = "\u0628\u0633\u0645\u0627\u0644\u0644\u0647\u0627\u0644\u0631\u062D\u0645\u0646";
        var layout = Layout(text, 30);
        Assert.True(layout.Lines.Length > 2);
        var typeface = LayoutFonts.Library.GetTypeface(new FontDescription(["Noto Sans Arabic"]), 16)!;
        var shaper = new TextShaper();
        foreach (var line in layout.Lines)
        {
            shaper.Shape(typeface, text, line.Start, line.End - line.Start, Script.Arabic, TextDirection.RightToLeft,
                beginningOfText: line.Start == 0, endOfText: line.End == text.Length);
            var run = layout.Runs[line.RunStart];
            Assert.Equal(shaper.Glyphs.ToArray().Select(g => (ushort)g.Codepoint), layout.Glyphs.Slice(run.GlyphStart, run.GlyphCount).ToArray().Select(g => g.GlyphId));
            Assert.InRange(line.Width, 0, 30 + Tolerance);
        }
        // Letters keep joining across the break (the text around a line is its context), but a ligature across it
        // comes apart, as does a kerned pair: ffi, one glyph in the word, is a glyph on each line; A is as wide as alone.
        Assert.Equal(4, Layout("office").Glyphs.Length);
        var office = Layout("office", 0);
        Assert.Equal(["o", "f", "f", "i", "c", "e"], LineTexts(office));
        Assert.All(office.Runs.ToArray(), r => Assert.Equal(1, r.GlyphCount));
        Assert.True(Layout("AV").Width < Layout("A").Width + Layout("V").Width - 0.5f);
        var apart = Layout("AV", 0);
        Assert.Equal(["A", "V"], LineTexts(apart));
        Assert.Equal(Layout("A").Width, apart.Lines[0].Width, Tolerance);
    }

    [Fact]
    public void Faces_follow_the_size_on_their_optical_size_axis_and_tracking()
    {
        var at30 = Layout("AAA", style: LayoutFonts.Style(30, "", "Cis Match Variable"));
        Assert.Equal([0, 0, 0.5f, 0], at30.Runs[0].Typeface!.Coordinates.ToArray());
        // At the axis default, the face as it is.
        Assert.False(Layout("AAA", style: LayoutFonts.Style(12, "", "Cis Match Variable")).Runs[0].Typeface!.IsVariationInstance);

        // trak tracks text set at 24 differently from text at 12: the layout shapes at its size.
        var trak = LayoutFonts.Library.GetTypeface(new FontDescription(["AatTest Trak"]), 24)!;
        var shaper = new TextShaper();
        shaper.Shape(trak, "Wave", 0, 4, Script.Latin, TextDirection.LeftToRight, pointSize: 24);
        var expected = 0f;
        foreach (var position in shaper.Positions) expected += position.XAdvance * 24f / trak.UnitsPerEm;
        var layout = Layout("Wave", style: LayoutFonts.Style(24, "", "AatTest Trak"));
        Assert.Equal(expected, layout.Width, Tolerance);
        shaper.Shape(trak, "Wave", 0, 4, Script.Latin, TextDirection.LeftToRight, pointSize: 12);
        var at12 = 0f;
        foreach (var position in shaper.Positions) at12 += position.XAdvance * 24f / trak.UnitsPerEm;
        Assert.NotEqual(at12, expected, Tolerance);
    }

    [Fact]
    public void The_language_picks_fallback_fonts_and_language_systems()
    {
        var source = LayoutFonts.Source();
        var layout = new TextLayout(new FontLibrary(source));
        layout.SetText("汉", LayoutFonts.Style(16, "ja"));
        _ = layout.Lines;
        Assert.Contains("fallback NotoSans-Regular ja", source.Calls);
        // Noto Sans has Romanian forms of S and s with cedilla (with a comma below), for ro and for mo, which is ROM.
        ushort[] Glyphs(string language) => [.. Layout("\u015E\u015F", style: LayoutFonts.Style(16, language)).Glyphs.ToArray().Select(g => g.GlyphId)];
        var shaper = new TextShaper();
        shaper.Shape(Noto16, "\u015E\u015F", 0, 2, Script.Latin, TextDirection.LeftToRight, OpenTypeLanguage.FromBcp47("ro"));
        Assert.Equal(shaper.Glyphs.ToArray().Select(g => (ushort)g.Codepoint), Glyphs("ro"));
        Assert.NotEqual(Glyphs(""), Glyphs("ro"));
        Assert.Equal(Glyphs("ro"), Glyphs("mo"));

        // Apple's morx turns on records for the languages ltag names, here pl: so in pl-PL too, as the layout shapes it.
        ushort[] AppleGlyphs(string language) =>
            [.. Layout("abc", style: LayoutFonts.Style(16, language, "AatTest Ltag")).Glyphs.ToArray().Select(g => g.GlyphId)];
        var ltag = LayoutFonts.Library.GetTypeface(new FontDescription(["AatTest Ltag"]), 16)!;
        shaper.Shape(ltag, "abc", 0, 3, Script.Latin, TextDirection.LeftToRight, OpenTypeLanguage.FromBcp47("pl-PL"), languageTag: "pl-pl");
        Assert.Equal(shaper.Glyphs.ToArray().Select(g => (ushort)g.Codepoint), AppleGlyphs("pl-PL"));
        Assert.NotEqual(AppleGlyphs(""), AppleGlyphs("pl-PL"));
        Assert.Equal(AppleGlyphs(""), AppleGlyphs("plx"));
    }

    /// <summary>Text from pieces of every kind the layout treats apart, for the invariant and oracle tests.</summary>
    private static readonly string[] s_pieces =
    [
        "Hello", "world", "office", "AVATAR", "To", "e\u0301\u0323", " ", " ", "  ", "\t", "\n", "\r\n", "\u2028", "\u2029",
        "123", "4.5", "(", ")", "[\u05D0]", "-", ",", "!", "\u05E9\u05B8\u05C1\u05DC\u05D5\u05B9\u05DD", "\u05D0\u05D1\u05D2",
        "\u0628\u0633\u0645", "\u0627\u0644\u0644\u0647", "\u0644\u0627", "\u0631\u062D\u0645\u0646", "\u0661\u0662",
        "汉字", "排版测试", "，", "。", "\U0001F600", "\U0001F44D\U0001F3FD", "\u2764\uFE0F", "\u200D", "\u200B",
        "\u202B", "\u202C", "\u2067", "\u2069", "\u00AD", "supercalifragilistic", "\u00A0",
        "characteristically", "hyphenation", "Incomprehensibilities",
    ];

    private static string RandomText(Random random)
    {
        var builder = new System.Text.StringBuilder();
        var count = random.Next(1, 24);
        for (var i = 0; i < count; i++) builder.Append(s_pieces[random.Next(s_pieces.Length)]);
        return builder.ToString();
    }

    /// <summary>
    /// A layout drawn with a text long enough that its buffers are given up for a short one (see TextBuffers) lays out
    /// and draws the short one: the runs drawn before are read for reuse before the buffers holding them go.
    /// </summary>
    [Fact]
    public void A_drawn_long_text_replaced_by_a_short_one_lays_out_and_draws_it()
    {
        var layout = new TextLayout(LayoutFonts.Library) { MaxWidth = 300 };
        layout.SetText(string.Concat(Enumerable.Repeat("lorem ipsum dolor \u0628\u0633\u0645 ", 100_000 / 22)), LayoutFonts.Style());
        _ = TestScenes.Record(context => layout.Draw(context, new Point(5, 5), Colors.Black), Colors.White);
        Assert.True(layout.Lines.Length > 2000);
        layout.SetText("short", LayoutFonts.Style());
        _ = TestScenes.Record(context => layout.Draw(context, new Point(5, 5), Colors.Black), Colors.White);
        Assert.Equal(1, layout.Lines.Length);
        Assert.Equal(5, layout.Runs.ToArray().Sum(r => r.End - r.Start));
    }

    [Fact]
    public void Random_text_keeps_the_invariants_and_cutting_runs_matches_shaping_them_alone()
    {
        var random = new Random(1234);
        float[] widths = [0, 15, 40, 80, 150, float.PositiveInfinity];
        var hyphenatedLines = 0;
        for (var i = 0; i < 2000; i++)
        {
            var text = RandomText(random);
            var width = widths[random.Next(widths.Length)];
            var direction = (ParagraphDirection)random.Next(3);
            var styles = RandomStyles(random, text);
            // Half the time, the settings a book's paragraphs have.
            var book = random.Next(2) == 0;
            var alignment = book ? (TextAlignment)random.Next((int)TextAlignment.Justify + 1) : TextAlignment.Start;
            var lineHeight = book ? s_lineHeights[random.Next(s_lineHeights.Length)] : 0;
            var indent = book ? s_indents[random.Next(s_indents.Length)] : 0;
            var objects = book ? RandomObjects(random, ref text) : [];
            var hyphenation = book && random.Next(2) == 0;
            var layout = new TextLayout(LayoutFonts.Library)
            {
                MaxWidth = width,
                Direction = direction,
                Alignment = alignment,
                LineHeight = lineHeight,
                FirstLineIndent = indent,
                Hyphenation = hyphenation,
            };
            if (book) styles = RandomStyles(random, text);
            layout.SetText(text, styles, objects);
            try
            {
                CheckInvariants(layout);
                var oracle = new TextLayout(LayoutFonts.Library)
                {
                    MaxWidth = width,
                    Direction = direction,
                    Alignment = alignment,
                    LineHeight = lineHeight,
                    FirstLineIndent = indent,
                    Hyphenation = hyphenation,
                    ReshapeEveryRun = true,
                };
                oracle.SetText(text, styles, objects);
                Assert.Equal(LayoutFonts.Dump(oracle, byCluster: true), LayoutFonts.Dump(layout, byCluster: true));
                // Breaking again at another width and back, or laying out afresh, gives the same.
                var dump = LayoutFonts.Dump(layout);
                layout.MaxWidth = widths[random.Next(widths.Length)];
                _ = layout.Lines;
                layout.MaxWidth = width;
                Assert.Equal(dump, LayoutFonts.Dump(layout));
                layout.SetText(RandomText(random), LayoutFonts.Style());
                _ = layout.Lines;
                layout.SetText(text, styles, objects);
                Assert.Equal(dump, LayoutFonts.Dump(layout));
                CheckObjects(layout);
                if (hyphenation) hyphenatedLines += CountHyphenated(layout);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                var described = string.Join(", ", styles.Select(r => $"{r.Start}: {r.Style}"));
                throw new InvalidOperationException(
                    $"Text {Escape(text)} at {width}, {direction}, {alignment}, line height {lineHeight}, indent {indent}, hyphenation {hyphenation}, styles {described}: {e.Message}", e);
            }
        }
        // The texts hyphenated were laid out with hyphens, so what hyphenation does was checked.
        Assert.True(hyphenatedLines > 20, $"{hyphenatedLines} lines hyphenated.");
    }

    /// <summary>The lines that end inside a word with a hyphen drawn after it (a soft hyphen's, or hyphenation's).</summary>
    private static int CountHyphenated(TextLayout layout)
    {
        var count = 0;
        foreach (var line in layout.Lines)
        {
            if (line.RunCount == 0 || line.End <= line.Start || line.End >= layout.Text.Length || layout.Text[line.End - 1] == '-') continue;
            var run = layout.Runs[line.RunStart..(line.RunStart + line.RunCount)].ToArray().MaxBy(r => r.End);
            if (run.Typeface is not { } typeface || run.End != line.End || run.GlyphCount == 0) continue;
            var last = LastLogicalGlyph(layout, line);
            var hyphenated = last.Cluster == line.End - 1 && char.IsLetter(layout.Text[line.End - 1]) &&
                (typeface.Face.TryGetGlyph(0x2010, out var hyphen) || typeface.Face.TryGetGlyph('-', out hyphen)) && last.Glyph.GlyphId == hyphen;
            if (hyphenated) count++;
        }
        return count;
    }

    /// <summary>Puts a few objects in the text, at U+FFFCs written over characters that aren't in a surrogate pair or CRLF.</summary>
    private static InlineObject[] RandomObjects(Random random, ref string text)
    {
        var objects = new List<InlineObject>();
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (random.Next(12) != 0 || char.IsSurrogate(chars[i]) || chars[i] is '\r' or '\n') continue;
            var was = chars[i];
            chars[i] = '\uFFFC';
            // Only where it is a grapheme cluster alone.
            if (Graphemes.NextBoundary(chars, i) != i + 1 || (i > 0 && Graphemes.NextBoundary(chars, i - 1) != i && chars[i - 1] != '\uFFFC'))
            {
                chars[i] = was;
                continue;
            }
            var height = random.Next(0, 40);
            objects.Add(new InlineObject(i, random.Next(0, 60), height, random.Next(0, height + 1)));
        }
        text = new string(chars);
        return [.. objects];
    }

    /// <summary>Every object is placed once, on the line holding it, in its run's box.</summary>
    private static void CheckObjects(TextLayout layout)
    {
        var placements = layout.ObjectPlacements;
        Assert.Equal(layout.Objects.Length, placements.Length);
        for (var i = 0; i < placements.Length; i++)
        {
            var placement = placements[i];
            var o = layout.Objects[i];
            Assert.Equal(i, placement.Index);
            var line = layout.Lines[placement.Line];
            Assert.InRange(o.Offset, line.Start, line.End - 1);
            Assert.Equal(o.Width, placement.Bounds.Width, Tolerance);
            Assert.Equal(o.Height, placement.Bounds.Height, Tolerance);
            Assert.True(placement.Bounds.Top >= line.Top - 0.01f && placement.Bounds.Bottom <= line.Top + line.Height + 0.01f,
                $"Object {i} sticks out of line {placement.Line}.");
        }
    }

    private static readonly float[] s_lineHeights = [0, 1.2f, 1.6f, 0.5f];
    private static readonly float[] s_indents = [0, 12, -8, 500];

    private static readonly TextStyle[] s_styles =
    [
        LayoutFonts.Style(), LayoutFonts.Style(11), LayoutFonts.Style(24), LayoutFonts.Style(16, "ja"), LayoutFonts.Style(16, "ro"),
        LayoutFonts.Style(16, "", "Noto Sans Arabic"), LayoutFonts.Style(20, "", "Noto Sans CJK SC"), LayoutFonts.Style(16, "", "AatTest Trak"),
        LayoutFonts.Style(16, "en"), LayoutFonts.Style(13, "en-GB"),
    ];

    /// <summary>One style, or several starting anywhere: inside words, clusters, surrogate pairs and CRLF.</summary>
    private static TextStyleRun[] RandomStyles(Random random, string text)
    {
        var runs = new List<TextStyleRun> { new(0, s_styles[random.Next(s_styles.Length)]) };
        if (random.Next(2) == 0) return [.. runs];
        for (var start = random.Next(1, 6); start < text.Length; start += random.Next(1, 12)) runs.Add(new(start, s_styles[random.Next(s_styles.Length)]));
        return [.. runs];
    }

    private static string Escape(string text) =>
        string.Concat(text.Select(c => c is >= ' ' and < '\u007F' ? c.ToString() : $"\\u{(int)c:X4}"));

    /// <summary>Whether a unit is a line or paragraph separator (none is a surrogate).</summary>
    private static bool IsSeparator(string text, int unit)
    {
        var properties = CharacterData.Get(text[unit]);
        return !char.IsSurrogate(text[unit]) &&
            (properties.LineBreakClass is LineBreakClass.BK or LineBreakClass.CR or LineBreakClass.LF or LineBreakClass.NL || properties.BidiClass == BidiClass.B);
    }

    private static void CheckInvariants(TextLayout layout)
    {
        var text = layout.Text;
        var lines = layout.Lines;
        var runs = layout.Runs;
        var glyphs = layout.Glyphs;
        var clusters = layout.GlyphClusters;
        var advances = layout.GlyphAdvances;
        Assert.True(lines.Length >= 1);
        Assert.Equal(0, lines[0].Start);
        Assert.Equal(text.Length, lines[^1].End);
        var top = 0f;
        var nextRun = 0;
        var nextGlyph = 0;
        for (var l = 0; l < lines.Length; l++)
        {
            var line = lines[l];
            if (l > 0) Assert.Equal(lines[l - 1].End, line.Start);
            Assert.True(line.End > line.Start || l == lines.Length - 1);
            // A separator ends its line (CR LF together), and the last line has none.
            for (var u = line.Start; u < line.End; u++)
            {
                if (!IsSeparator(text, u)) continue;
                Assert.True(u == line.End - 1 || (text[u] == '\r' && text[u + 1] == '\n' && u + 2 == line.End), $"Line {l} goes on past a separator.");
                Assert.True(l < lines.Length - 1, "The last line holds a separator.");
            }
            Assert.Equal(top, line.Top, Tolerance);
            Assert.True(line.Height >= 0);
            top += line.Height;
            var firstLine = l == 0 || CharacterData.Get(text[lines[l - 1].End - 1]).BidiClass == BidiClass.B;
            var indent = firstLine ? layout.FirstLineIndent : 0;
            Assert.Equal(nextRun, line.RunStart);
            nextRun += line.RunCount;

            // Every character but separators is in exactly one run of its line.
            var covered = new int[line.End - line.Start];
            var x = float.NaN;
            var glyphRanges = new List<(int Start, int Count)>();
            foreach (var run in runs.Slice(line.RunStart, line.RunCount))
            {
                Assert.InRange(run.Start, line.Start, run.End - 1);
                Assert.InRange(run.End, run.Start + 1, line.End);
                for (var u = run.Start; u < run.End; u++) covered[u - line.Start]++;
                if (!float.IsNaN(x)) Assert.Equal(x, run.X, 0.01f);
                x = run.X + run.Width;
                glyphRanges.Add((run.GlyphStart, run.GlyphCount));
                var sum = 0f;
                for (var g = run.GlyphStart; g < run.GlyphStart + run.GlyphCount; g++)
                {
                    Assert.InRange(clusters[g], run.Start, run.End - 1);
                    if (g > run.GlyphStart) Assert.True(run.IsRightToLeft ? clusters[g] <= clusters[g - 1] : clusters[g] >= clusters[g - 1]);
                    Assert.NotEqual(0, glyphs[g].GlyphId);
                    sum += advances[g];
                }
                if (run.Typeface is not null) Assert.Equal(sum, run.Width, 0.01f);
                else if (layout.Objects.ToArray().Any(o => o.Offset == run.Start)) Assert.Equal(run.Start + 1, run.End);
                else Assert.True(text.AsSpan(run.Start, run.End - run.Start).IndexOfAnyExcept('\t') < 0);
            }
            // The runs' glyphs, in logical order, follow the line before's.
            foreach (var (start, count) in glyphRanges.OrderBy(r => r.Start).ThenBy(r => r.Count))
            {
                Assert.Equal(nextGlyph, start);
                nextGlyph += count;
            }
            for (var u = line.Start; u < line.End; u++) Assert.Equal(IsSeparator(text, u) ? 0 : 1, covered[u - line.Start]);

            // The line fits, or holds one grapheme cluster (with what hangs after it).
            if (line.Width > Math.Max(0, layout.MaxWidth - indent) + Tolerance)
            {
                var span = text.AsSpan(0, line.End);
                var first = Graphemes.NextBoundary(span, line.Start);
                var hangs = true;
                foreach (var c in span[first..]) hangs &= CharacterData.Get(c).BidiClass is BidiClass.WS or BidiClass.S or BidiClass.B;
                Assert.True(hangs,
                    $"Line {l} is {line.Width} wide and holds more than one grapheme cluster.");
            }
            if (line.RunCount > 0)
            {
                var left = runs[line.RunStart].X;
                var right = runs[line.RunStart + line.RunCount - 1].X + runs[line.RunStart + line.RunCount - 1].Width;
                var hang = right - left - line.Width;
                Assert.True(hang >= -0.01f);
                if (line.IsRightToLeft) Assert.Equal(line.Left - hang, left, 0.01f);
                else Assert.Equal(line.Left, left, 0.01f);
            }
        }
        Assert.Equal(runs.Length, nextRun);
        Assert.Equal(glyphs.Length, nextGlyph);
        Assert.Equal(top, layout.Height, Tolerance);
    }

    [Fact]
    public void Long_runs_with_nowhere_to_break_take_work_in_proportion()
    {
        // A token with no break opportunity, a kerned one and a joined Arabic word with nowhere safe to break, broken
        // into thousands of lines at two widths: each line costs its own length, not the rest of the text's. (Shaping
        // what was left of the word at each line, or reading on to the next opportunity, costs thousands of times the
        // text.)
        foreach (var piece in (ReadOnlySpan<string>)["a", "AV", "\u0628\u0633\u0645"])
        {
            var text = string.Concat(Enumerable.Repeat(piece, 60_000 / piece.Length));
            var layout = Layout(text, 40);
            Assert.True(layout.Lines.Length > 1000);
            layout.MaxWidth = 90;
            foreach (var line in layout.Lines) Assert.InRange(line.Width, 0, 90 + Tolerance);
            Assert.InRange(layout.ShapedUnits, text.Length, 20L * text.Length);
            Assert.InRange(layout.MeasuredUnits, 1, 20L * text.Length);
        }
    }

    [Fact]
    public void Text_given_as_characters_lays_out_as_the_same_string_does_and_is_the_layouts_own_copy()
    {
        var text = "Mixed 汉字排版 and \u0628\u0633\u0645 \U0001F600\U0001F44D\U0001F3FD!\tabc \u05D0\u05D1\u05D2 supercalifragilistic\nAVATAR office";
        var style = LayoutFonts.Style();
        var buffer = text.ToCharArray();
        var layout = new TextLayout(LayoutFonts.Library) { MaxWidth = 90 };
        layout.SetText(buffer, style);
        var fromString = Layout(text, 90);
        Assert.Equal(LineTexts(fromString), LineTexts(layout));
        Assert.Equal(fromString.Glyphs.ToArray(), layout.Glyphs.ToArray());
        Assert.Equal(fromString.Width, layout.Width);
        Assert.True(layout.TextSpan.SequenceEqual(text));

        // What the caller does with its characters afterwards is no concern of the layout's.
        Array.Fill(buffer, 'x');
        Assert.Equal(text, layout.Text);
        Assert.Equal(LineTexts(fromString), LineTexts(layout));

        // Given its own characters back (shorter, then longer than its buffer), it copies them before they move.
        layout.SetText(layout.TextSpan[6..10], style);
        Assert.Equal("汉字排版", layout.Text);
        layout.SetText(string.Concat(Enumerable.Repeat(text, 3)).AsSpan(), style);
        Assert.Equal(string.Concat(Enumerable.Repeat(text, 3)), layout.Text);
        // A string given is the layout's text as it was given.
        layout.SetText(text, style);
        Assert.Same(text, layout.Text);
    }

    [Fact]
    public void Text_given_as_characters_again_and_again_allocates_nothing()
    {
        var style = LayoutFonts.Style();
        var first = "Page 12 of 97 · 85 pages left".ToCharArray();
        var second = "Page 13 of 97 · 84 pages left".ToCharArray();
        var layout = new TextLayout(LayoutFonts.Library);
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        var scene = new Scene();

        // As a window does: a frame starts, then the text is set and drawn again, its glyph runs recycled.
        void Turn(char[] text)
        {
            recycler.NextFrame();
            layout.SetText(text, style);
            layout.Draw(context, new Point(5, 5), Colors.Black);
            context.FinishScene(scene, Colors.White);
        }

        for (var i = 0; i < 4; i++) Turn(i % 2 == 0 ? first : second);
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 6; i++) Turn(i % 2 == 0 ? first : second);
        }));
    }

    [Fact]
    public void Laying_out_again_allocates_nothing()
    {
        var text = "Mixed 汉字排版 and \u0628\u0633\u0645 \u0627\u0644\u0644\u0647 \U0001F600\U0001F44D\U0001F3FD!\tabc \u05D0\u05D1\u05D2 supercalifragilistic\nAVATAR office";
        var style = LayoutFonts.Style();
        var layout = Layout(text, 90);
        var context = new DrawingContext();
        var scene = new Scene();

        void Relayout()
        {
            foreach (var width in s_relayoutWidths)
            {
                layout.MaxWidth = width;
                _ = layout.Lines;
            }
            layout.SetText(text, style);
            layout.MaxWidth = 90;
            _ = layout.Lines;
        }

        void Redraw()
        {
            layout.Draw(context, new Point(5, 5), Colors.Black);
            context.FinishScene(scene, Colors.White);
        }

        Relayout();
        Redraw();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 3; i++) Redraw();
        }));
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 3; i++) Relayout();
        }));
    }

    [Fact]
    public void Breaking_again_keeps_the_glyph_runs_of_runs_it_leaves_the_same_and_draws_as_a_fresh_layout()
    {
        var text = "Mixed \u6C49\u5B57\u6392\u7248 and \u0628\u0633\u0645 \u0627\u0644\u0644\u0647 \U0001F600\U0001F44D\U0001F3FD!\tabc \u05D0\u05D1\u05D2 supercalifragilistic\nAVATAR office";
        var layout = Layout(text, 90);
        var context = new DrawingContext();
        var scene = new Scene();
        void BreakAndDraw(float width, TextAlignment alignment)
        {
            layout.MaxWidth = width;
            layout.Alignment = alignment;
            layout.Draw(context, new Point(5, 5), Colors.Black);
            context.FinishScene(scene, Colors.White);
        }

        BreakAndDraw(90, TextAlignment.Start);
        var lines = LineTexts(layout);
        BreakAndDraw(91, TextAlignment.Start);
        Assert.Equal(lines, LineTexts(layout));

        // Where the lines do change, the text draws as a layout that was never drawn at another width.
        foreach (var width in (ReadOnlySpan<float>)[37, 200, 90, float.PositiveInfinity, 64, 91])
        {
            BreakAndDraw(width, TextAlignment.Center);
            Assert.Equal(Render(Layout(text, width, alignment: TextAlignment.Center)), Render(layout));
        }

        // Each attempt breaks the lines again before drawing them, at widths that move no break and in other
        // alignments, so making the glyph runs again would allocate in every one.
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            BreakAndDraw(90, TextAlignment.Start);
            BreakAndDraw(91, TextAlignment.Start);
            BreakAndDraw(91, TextAlignment.Center);
            BreakAndDraw(90, TextAlignment.End);
        }));

        static byte[] Render(TextLayout layout)
        {
            using var renderer = new SoftwareRenderer();
            var scene = TestScenes.Record(context => layout.Draw(context, new Point(5, 5), Colors.Black), Colors.White);
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(260, 640), 1, null));
            return renderer.Pixels.ToArray();
        }
    }

    /// <summary>The glyph runs <paramref name="layout"/> draws, in the order it draws them.</summary>
    private static GlyphRun[] DrawnRuns(TextLayout layout)
    {
        var context = new DrawingContext();
        layout.Draw(context, default, Colors.Black);
        var scene = new Scene();
        context.FinishScene(scene, Colors.White);
        var runs = new List<GlyphRun>();
        foreach (var op in scene.Ops)
        {
            if (op.Payload is GlyphRun run) runs.Add(run);
        }
        return [.. runs];
    }

    /// <summary>Each cluster's text, in the order of the run's glyphs: what a reader of the run (a PDF's text) gets.</summary>
    private static string[] ClusterTexts(GlyphRun run)
    {
        var clusters = run.Clusters;
        var texts = new List<string>();
        for (var g = 0; g < clusters.Length; g++)
        {
            if (g > 0 && clusters[g] == clusters[g - 1]) continue;
            var end = run.Text.Length;
            foreach (var c in clusters)
            {
                if (c > clusters[g]) end = Math.Min(end, c);
            }
            texts.Add(new string(run.Text[clusters[g]..end]));
        }
        return [.. texts];
    }

    [Fact]
    public void Drawn_glyph_runs_say_which_text_they_show()
    {
        // Left to right: the run's own characters, a cluster per glyph here.
        var latin = Assert.Single(DrawnRuns(Layout("Hello world")));
        Assert.Equal("Hello world", latin.Text.ToString());
        Assert.Equal(["H", "e", "l", "l", "o", " ", "w", "o", "r", "l", "d"], ClusterTexts(latin));

        // Right to left: the text in logical order, the glyphs in visual order, so their clusters fall.
        const string Arabic = "\u0627\u0644\u0644\u063A\u0629";
        var arabic = Assert.Single(DrawnRuns(Layout(Arabic)));
        Assert.Equal(Arabic, arabic.Text.ToString());
        var clusters = arabic.Clusters.ToArray();
        Assert.Equal(clusters.OrderDescending(), clusters);
        Assert.Equal(Arabic, string.Concat(ClusterTexts(arabic).Reverse()));

        // Cut short: the run ending in the ellipsis shows it, its glyph the last cluster.
        var cut = new TextLayout(LayoutFonts.Library) { MaxWidth = 60, MaxLines = 1 };
        cut.SetText("Hello wonderful world", LayoutFonts.Style());
        var shown = string.Concat(DrawnRuns(cut).Select(r => r.Text.ToString()));
        Assert.EndsWith("\u2026", shown);
        Assert.StartsWith(shown[..^1], "Hello wonderful world");

        // Hyphenated: the hyphen joins the cluster of the last character before the break, which shows no hyphen.
        var hyphenated = Hyphenated("Typesetters hyphenate extraordinarily long words.", 130);
        var runs = DrawnRuns(hyphenated);
        Assert.Equal(hyphenated.Lines.Length, runs.Length);
        for (var l = 0; l < runs.Length; l++)
        {
            var line = hyphenated.Lines[l];
            Assert.Equal(hyphenated.Text[line.Start..line.End], runs[l].Text.ToString());
            Assert.Equal(runs[l].Glyphs.Length, runs[l].Clusters.Length);
        }
    }

    [Fact]
    public void A_space_in_a_run_of_its_own_is_drawn_to_say_its_text()
    {
        // The Arabic font has no space, so the space between the words is Noto Sans's, a run of its own that draws
        // nothing: it reaches the scene all the same, so what reads the drawn runs gets the space between the words.
        const string Word = "\u0627\u0644\u0644\u063A\u0629";
        var runs = DrawnRuns(Layout(Word + " " + Word));
        Assert.Equal([" ", Word, Word], runs.Select(r => r.Text.ToString()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_glyph_run_takes_one_cluster_per_glyph_inside_its_text()
    {
        var face = LayoutFonts.Library.GetTypeface(FontDescription.Default, 16)!;
        GlyphPlacement[] glyphs = [new(1, 0, 0), new(2, 5, 0)];
        var run = new GlyphRun(face, 16, glyphs, "ab", [0, 1]);
        Assert.Equal("ab", run.Text.ToString());
        Assert.Equal([0, 1], run.Clusters.ToArray());
        Assert.True(new GlyphRun(face, 16, glyphs).Text.IsEmpty);
        Assert.Throws<ArgumentException>(() => new GlyphRun(face, 16, glyphs, "ab", [0]));
        Assert.Throws<ArgumentException>(() => new GlyphRun(face, 16, glyphs, "ab", [0, 2]));
        Assert.Throws<ArgumentException>(() => new GlyphRun(face, 16, glyphs, "", [0, 0]));
    }

    [Fact]
    public void Drawn_with_a_recycler_lines_broken_differently_draw_with_recycled_runs_and_allocate_nothing()
    {
        var text = "Mixed \u6C49\u5B57\u6392\u7248 and \u0628\u0633\u0645 \u0627\u0644\u0644\u0647 \U0001F600\U0001F44D\U0001F3FD!\tabc supercalifragilistic\nAVATAR office";
        var layout = Layout(text, 90);
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        var scene = new Scene();
        void Frame(float width)
        {
            // As a window does: a frame starts, then the text is broken and drawn again.
            recycler.NextFrame();
            layout.MaxWidth = width;
            layout.Draw(context, new Point(5, 5), Colors.Black);
            context.FinishScene(scene, Colors.White);
        }

        Frame(90);
        var before = LineTexts(layout);
        Frame(64);
        Assert.NotEqual(before, LineTexts(layout));
        // The runs the narrower lines don't have went back, to reuse from the next frame.
        Assert.Equal(0, recycler.FreeGlyphRuns);
        recycler.NextFrame();
        Assert.True(recycler.FreeGlyphRuns > 0);
        for (var i = 0; i < 2; i++)
        {
            foreach (var width in (ReadOnlySpan<float>)[90, 64, 37]) Frame(width);
        }
        // Recycled runs draw what new ones would.
        foreach (var width in (ReadOnlySpan<float>)[37, 200, 64])
        {
            Frame(width);
            Assert.Equal(Render(Layout(text, width), new DrawingContext()), Render(layout, context));
        }
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            foreach (var width in s_recycledWidths) Frame(width);
        }));

        static byte[] Render(TextLayout layout, DrawingContext context)
        {
            using var renderer = new SoftwareRenderer();
            var scene = new Scene();
            layout.Draw(context, new Point(5, 5), Colors.Black);
            context.FinishScene(scene, Colors.White);
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(260, 640), 1, null));
            return renderer.Pixels.ToArray();
        }
    }

    [Fact]
    public void Drawn_with_another_recycler_the_runs_kept_are_left_to_the_collector_and_new_ones_made()
    {
        var layout = Layout("Text drawn by one window, then another.", 90);
        var first = new Recycler();
        var second = new Recycler();
        var firstContext = new DrawingContext(first);
        var secondContext = new DrawingContext(second);
        layout.Draw(firstContext, Point.Zero, Colors.Black);
        var drawn = firstContext.FinishDisplayList();
        // The other window's scenes may hold these runs: drawn there, the layout makes its own and releases none.
        layout.Draw(secondContext, Point.Zero, Colors.Black);
        var other = secondContext.FinishDisplayList();
        Assert.Empty(drawn.Ops.ToArray().Select(op => op.Payload).Intersect(other.Ops.ToArray().Select(op => op.Payload)));
        layout.MaxWidth = 40;
        layout.Draw(secondContext, Point.Zero, Colors.Black);
        secondContext.Reset();
        first.NextFrame();
        second.NextFrame();
        Assert.Equal(0, first.FreeGlyphRuns);
        Assert.True(second.FreeGlyphRuns > 0);
        // And back: the runs from the second are left alone too.
        layout.MaxWidth = 90;
        layout.Draw(firstContext, Point.Zero, Colors.Black);
        firstContext.Reset();
        first.NextFrame();
        Assert.Equal(0, first.FreeGlyphRuns);
    }

    [Fact]
    public void Paragraphs_draw_as_laid_out()
    {
        const int Width = 320, Height = 240;
        var layout = Layout("Text layout: \u05E2\u05D1\u05E8\u05D9\u05EA and \u0627\u0644\u0639\u0631\u0628\u064A\u0629 (123), 汉字排版测试, \U0001F600\U0001F44D\U0001F3FD!\n" +
            "a\tb\tc\n\u0628\u0633\u0645 \u0627\u0644\u0644\u0647 abc 12 \u0627\u0644\u0631\u062D\u0645\u0646\u2028supercalifragilisticexpialidocious", 150);
        var centered = Layout("Centered over\ntwo lines", alignment: TextAlignment.Center);
        using var renderer = new SoftwareRenderer();
        var scene = TestScenes.Record(context =>
        {
            context.FillRectangle(new Rect(10, 10, 150, layout.Height), new Color(0.9f, 0.95f, 1f));
            layout.Draw(context, new Point(10, 10), Colors.Black);
            context.FillRectangle(new Rect(170, 10, centered.Width, centered.Height), new Color(1f, 0.95f, 0.9f));
            centered.Draw(context, new Point(170, 10), new Color(0.1f, 0.2f, 0.6f));
        }, Colors.White);
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(Width, Height), 1, null));
        Snapshot.Match(renderer.Pixels, Width, Height, "layout-paragraphs");
    }

    [Fact]
    public void Paints_and_decorations_split_runs_and_a_new_palette_draws_without_laying_out_again()
    {
        const string Text = "Read the notes now, \u0627\u0644\u0644\u0647 here.";
        var style = LayoutFonts.Style();
        var layout = new TextLayout(LayoutFonts.Library) { MaxWidth = 120 };
        TextStyleRun[] styles =
        [
            new(0, style), new(9, style, 1, TextDecoration.Underline), new(14, style),
            new(20, style, 2, TextDecoration.Underline | TextDecoration.Strikethrough), new(25, style),
        ];
        layout.SetText(Text, styles);
        foreach (var run in layout.Runs)
        {
            var styleRun = styles[Array.FindLastIndex(styles, candidate => candidate.Start <= run.Start)];
            Assert.Equal(styleRun.Paint, run.Paint);
            Assert.Equal(styleRun.Decoration, run.Decoration);
            // A run doesn't cross from one style run into the next.
            Assert.DoesNotContain(styles, candidate => candidate.Start > run.Start && candidate.Start < run.End);
        }
        Assert.Contains(layout.Runs.ToArray(), run => run.Paint == 1 && layout.Text[run.Start..run.End] == "notes");

        Brush[] light = [Colors.Black, new Color(0, 0.4f, 1f), Colors.Red];
        Brush[] dark = [Colors.White, new Color(0.4f, 0.7f, 1f), new Color(1f, 0.5f, 0.5f)];
        var context = new DrawingContext();
        var scene = new Scene();
        layout.Draw(context, default, light);
        context.FinishScene(scene, Colors.White);
        var shaped = layout.ShapedUnits;
        var measured = layout.MeasuredUnits;
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 4; i++)
            {
                layout.Draw(context, default, (i & 1) == 0 ? dark : light);
                context.FinishScene(scene, Colors.White);
            }
        }));
        Assert.Equal(shaped, layout.ShapedUnits);
        Assert.Equal(measured, layout.MeasuredUnits);

        Assert.Throws<ArgumentException>(() => layout.Draw(context, default, light.AsSpan(0, 2)));
        Assert.Throws<ArgumentException>(() => layout.SetText(Text, [new TextStyleRun(0, style, -1)]));
    }

    [Fact]
    public void Lines_drawn_a_range_at_a_time_draw_as_the_whole_layout()
    {
        const int Width = 200, Height = 220;
        var layout = Layout("The lines of a paragraph that a page break splits: the first lines at the foot of one page, " +
            "the rest at the head of the next, \u05E2\u05D1\u05E8\u05D9\u05EA and \u0627\u0644\u0639\u0631\u0628\u064A\u0629 too.", 180);
        Assert.True(layout.Lines.Length >= 5);
        Brush[] palette = [Colors.Black];
        using var renderer = new SoftwareRenderer();
        byte[] Render(Action<DrawingContext> draw)
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(TestScenes.Record(draw, Colors.White), new Size(Width, Height), 1, null));
            return renderer.Pixels.ToArray();
        }
        var whole = Render(context => layout.Draw(context, new Point(10, 10), palette));
        var pieces = Render(context =>
        {
            var lines = layout.Lines.Length;
            layout.Draw(context, new Point(10, 10), palette, 2, lines - 2);
            layout.Draw(context, new Point(10, 10), palette, 0, 1);
            layout.Draw(context, new Point(10, 10), palette, 1, 1);
            layout.Draw(context, new Point(10, 10), palette, lines, 0);
        });
        Assert.Equal(whole, pieces);

        var context = new DrawingContext();
        Assert.Throws<ArgumentOutOfRangeException>(() => layout.Draw(context, default, palette, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => layout.Draw(context, default, palette, 1, layout.Lines.Length));
    }

    [Fact]
    public void Decorations_draw_at_their_fonts_positions_under_the_text_and_not_its_hanging_spaces()
    {
        const int Width = 360, Height = 150;
        var style = LayoutFonts.Style(20);
        var layout = new TextLayout(LayoutFonts.Library) { MaxWidth = 340 };
        const string Text = "Underlined words then struck out ones, and both at once.     \u05E2\u05D1\u05E8\u05D9\u05EA underlined.";
        var struck = Text.IndexOf("struck", StringComparison.Ordinal);
        var both = Text.IndexOf("both", StringComparison.Ordinal);
        var hebrew = Text.IndexOf('\u05E2', StringComparison.Ordinal);
        layout.SetText(Text,
        [
            new TextStyleRun(0, style, 1, TextDecoration.Underline), new TextStyleRun(16, style),
            new TextStyleRun(struck, style, 2, TextDecoration.Strikethrough), new TextStyleRun(struck + 16, style),
            new TextStyleRun(both, style, 1, TextDecoration.Underline | TextDecoration.Strikethrough),
            new TextStyleRun(hebrew, style, 0, TextDecoration.Underline),
        ]);
        using var renderer = new SoftwareRenderer();
        var scene = TestScenes.Record(context =>
        {
            context.FillRectangle(new Rect(10, 10, 340, layout.Height), new Color(0.95f, 0.95f, 0.95f));
            layout.Draw(context, new Point(10, 10), [Colors.Black, new Color(0f, 0.4f, 0.9f), new Color(0.8f, 0.1f, 0.1f)]);
        }, Colors.White);
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(Width, Height), 1, null));
        Snapshot.Match(renderer.Pixels, Width, Height, "layout-decorations");
    }

    [Fact]
    public void A_line_height_sets_lines_as_css_sets_line_boxes()
    {
        var layout = Layout("One line\nand another", style: LayoutFonts.Style(20));
        layout.LineHeight = 1.5f;
        var metrics = Noto16.Metrics;
        var ascent = metrics.Ascent * 20 / metrics.UnitsPerEm;
        var descent = metrics.Descent * 20 / metrics.UnitsPerEm;
        foreach (var line in layout.Lines)
        {
            Assert.Equal(30, line.Height, Tolerance);
            // The room past the font's height is split above and below.
            Assert.Equal(line.Top + ((30 - ascent - descent) / 2) + ascent, line.Baseline, Tolerance);
        }
        Assert.Equal(60, layout.Height, Tolerance);

        // Runs of two sizes: each its own half-leading, on one baseline.
        var mixed = new TextLayout(LayoutFonts.Library) { LineHeight = 1.5f };
        mixed.SetText("small BIG", [new TextStyleRun(0, LayoutFonts.Style(10)), new TextStyleRun(6, LayoutFonts.Style(40))]);
        float Above(float size) => (metrics.Ascent * size / metrics.UnitsPerEm) + (((size * 1.5f) - ((metrics.Ascent + metrics.Descent) * size / metrics.UnitsPerEm)) / 2);
        Assert.Equal(Above(40), mixed.Lines[0].Baseline, Tolerance);
        Assert.Equal(60, mixed.Lines[0].Height, Tolerance);

        // Back to the fonts' own, breaking again without shaping.
        var shaped = layout.ShapedUnits;
        layout.LineHeight = 0;
        Assert.Equal(Layout("One line\nand another", style: LayoutFonts.Style(20)).Height, layout.Height, Tolerance);
        Assert.Equal(shaped, layout.ShapedUnits);
        Assert.Throws<ArgumentOutOfRangeException>(() => layout.LineHeight = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => layout.LineHeight = float.NaN);
    }

    [Fact]
    public void A_first_line_indent_sets_in_each_paragraphs_first_line_from_the_edge_it_starts_at()
    {
        const string Text = "The first paragraph runs on over a few lines of text.\nThe second as well, over lines.";
        var plain = Layout(Text, 200);
        var layout = Layout(Text, 200);
        layout.FirstLineIndent = 30;
        var lines = layout.Lines;
        var firsts = new[] { 0, Text.IndexOf('\n', StringComparison.Ordinal) + 1 };
        foreach (var line in lines)
        {
            var first = firsts.Contains(line.Start);
            Assert.Equal(first ? 30 : 0, line.Left, Tolerance);
            Assert.InRange(line.Width, 0, first ? 170 + Tolerance : 200 + Tolerance);
        }
        // The first line breaks narrower than without the indent.
        Assert.True(lines[0].End < plain.Lines[0].End);

        // Right to left, from the right edge; centered, in what is left.
        var hebrew = Layout("\u05E2\u05D1\u05E8\u05D9\u05EA \u05E2\u05D1\u05E8\u05D9\u05EA", 200, direction: ParagraphDirection.RightToLeft);
        hebrew.FirstLineIndent = 30;
        Assert.Equal(170, hebrew.Lines[0].Left + hebrew.Lines[0].Width, Tolerance);
        var centered = Layout("Centered", 200, alignment: TextAlignment.Center);
        centered.FirstLineIndent = 40;
        Assert.Equal(40 + ((160 - centered.Lines[0].Width) / 2), centered.Lines[0].Left, Tolerance);

        // Hung out past the edge; and counted in the width when there is none.
        var hanging = Layout("1. A list item", 200);
        hanging.FirstLineIndent = -20;
        Assert.Equal(-20, hanging.Lines[0].Left, Tolerance);
        var unbounded = Layout("Short", alignment: TextAlignment.Start);
        unbounded.FirstLineIndent = 25;
        Assert.Equal(25 + Layout("Short").Width, unbounded.Width, Tolerance);
        Assert.Throws<ArgumentOutOfRangeException>(() => unbounded.FirstLineIndent = float.PositiveInfinity);
    }

    [Fact]
    public void Justified_lines_fill_the_width_but_the_last_of_a_paragraph_and_those_a_separator_ends()
    {
        const string Text = "Justified text widens the spaces between its words so that every line but the last fills the width.\u2028" +
            "After a line separator, it starts again; and the last line sits at the start.";
        var layout = Layout(Text, 180, alignment: TextAlignment.Justify);
        layout.FirstLineIndent = 16;
        var start = Layout(Text, 180);
        start.FirstLineIndent = 16;
        Assert.Equal(LineTexts(start), LineTexts(layout)); // Justifying moves no break.
        var lines = layout.Lines;
        var separator = Text.IndexOf('\u2028', StringComparison.Ordinal);
        for (var l = 0; l < lines.Length; l++)
        {
            var line = lines[l];
            var indent = l == 0 ? 16 : 0;
            if (line.End == separator + 1 || l == lines.Length - 1)
            {
                Assert.Equal(start.Lines[l].Width, line.Width, Tolerance);
                Assert.Equal(indent, line.Left, Tolerance);
                continue;
            }
            Assert.Equal(indent, line.Left, Tolerance);
            Assert.Equal(180 - indent, line.Width, 0.01f);
            // The words keep their widths: only the spaces between them grew.
            var advances = layout.GlyphAdvances;
            var clusters = layout.GlyphClusters;
            var run = layout.Runs[line.RunStart];
            for (var g = run.GlyphStart; g < run.GlyphStart + run.GlyphCount; g++)
            {
                if (Text[clusters[g]] != ' ') Assert.Equal(start.GlyphAdvances[g], advances[g], Tolerance);
            }
        }

        // Chinese has no spaces: the gaps after its characters widen, but not after the line's last.
        var chinese = Layout("汉字排版测试，中文排版。日本語「汉字」、한국어，永国体测试。" /* only what the test font covers */, 150, LayoutFonts.Style(16, "", "Noto Sans CJK SC"),
            alignment: TextAlignment.Justify);
        Assert.True(chinese.Lines.Length >= 2);
        var firstLine = chinese.Lines[0];
        Assert.Equal(150, firstLine.Width, 0.01f);
        var lastGlyph = chinese.Runs[firstLine.RunStart + firstLine.RunCount - 1];
        var right = lastGlyph.X + lastGlyph.Width;
        Assert.Equal(150, right, 0.01f);
        var placed = chinese.Glyphs[lastGlyph.GlyphStart + lastGlyph.GlyphCount - 1];
        Assert.Equal(right, lastGlyph.X + placed.X + chinese.GlyphAdvances[lastGlyph.GlyphStart + lastGlyph.GlyphCount - 1], 0.01f);

        // Carets follow the widened spaces.
        var caret = layout.GetCaretBounds(new TextPosition(Text.IndexOf("text", StringComparison.Ordinal)));
        Assert.Equal(caret.X, layout.Runs[0].X + layout.Glyphs[Array.IndexOf(layout.GlyphClusters.ToArray(), Text.IndexOf("text", StringComparison.Ordinal))].X, 0.01f);

        // A word alone on its line, or no width, stays at the start.
        var lone = Layout("Supercalifragilistic", 300, alignment: TextAlignment.Justify);
        Assert.Equal(0, lone.Lines[0].Left);
        var unbounded = Layout("Some words\nmore", alignment: TextAlignment.Justify);
        Assert.Equal(Layout("Some words\nmore").Lines[0].Width, unbounded.Lines[0].Width, Tolerance);
    }

    [Fact]
    public void Justified_paragraphs_draw_as_laid_out()
    {
        const int Width = 360, Height = 260;
        var english = Layout("Call me Ishmael. Some years ago\u2014never mind how long precisely\u2014having little or no money in my purse, and " +
            "nothing particular to interest me on shore, I thought I would sail about a little and see the watery part of the world.", 160,
            alignment: TextAlignment.Justify);
        english.FirstLineIndent = 16;
        english.LineHeight = 1.4f;
        var chinese = Layout("汉字排版测试，中文排版。日本語「汉字」、한국어，永国体测试。汉字排版测试中文。永国体。", 150,
            LayoutFonts.Style(15, "", "Noto Sans CJK SC"), alignment: TextAlignment.Justify);
        chinese.FirstLineIndent = 30;
        chinese.LineHeight = 1.6f;
        using var renderer = new SoftwareRenderer();
        var scene = TestScenes.Record(context =>
        {
            context.FillRectangle(new Rect(10, 10, 160, english.Height), new Color(0.95f, 0.95f, 0.9f));
            english.Draw(context, new Point(10, 10), Colors.Black);
            context.FillRectangle(new Rect(195, 10, 150, chinese.Height), new Color(0.95f, 0.95f, 0.9f));
            chinese.Draw(context, new Point(195, 10), Colors.Black);
        }, Colors.White);
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(Width, Height), 1, null));
        Snapshot.Match(renderer.Pixels, Width, Height, "layout-justified");
    }

    [Fact]
    public async Task A_layout_shaped_on_another_thread_breaks_again_here_as_one_laid_out_here()
    {
        const string Text = "A chapter shaped in the background, \u05E2\u05D1\u05E8\u05D9\u05EA and \u0627\u0644\u0639\u0631\u0628\u064A\u0629, " +
            "汉字排版测试, then handed to the UI thread, which breaks it again as the window is resized.";
        TextStyleRun[] styles = [new(0, LayoutFonts.Style(16)), new(10, LayoutFonts.Style(16), 1, TextDecoration.Underline), new(20, LayoutFonts.Style(20))];
        // Shaped and broken on a worker, as a reader prepares the next chapter.
        var handed = await Task.Run(() =>
        {
            var layout = new TextLayout(LayoutFonts.Library) { MaxWidth = 150, Alignment = TextAlignment.Justify, LineHeight = 1.4f, FirstLineIndent = 12 };
            layout.SetText(Text, styles);
            _ = layout.Lines;
            return layout;
        }, TestContext.Current.CancellationToken);
        var shaped = handed.ShapedUnits;
        handed.MaxWidth = 110;

        var here = new TextLayout(LayoutFonts.Library) { MaxWidth = 110, Alignment = TextAlignment.Justify, LineHeight = 1.4f, FirstLineIndent = 12 };
        here.SetText(Text, styles);
        Assert.Equal(LayoutFonts.Dump(here), LayoutFonts.Dump(handed));
        Assert.True(handed.ShapedUnits - shaped < Text.Length, "Breaking again here shaped the whole text again.");
    }

    [Fact]
    public void Ranges_drawn_in_any_order_after_breaking_again_take_back_their_runs_and_finishing_releases_the_rest()
    {
        var text = "A paragraph split over two pages, drawn a range of lines on each, in whichever order the pages are recorded.";
        var layout = Layout(text, 120);
        var lines = layout.Lines.Length;
        Assert.True(lines >= 4);
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        var scene = new Scene();
        Brush[] palette = [Colors.Black];
        void Frame(TextAlignment alignment, bool finish = true)
        {
            recycler.NextFrame();
            // Another alignment moves the lines but keeps their glyphs, so every run is taken back.
            layout.Alignment = alignment;
            layout.Draw(context, new Point(5, 5), palette, 2, lines - 2);
            layout.Draw(context, new Point(5, 300), palette, 0, 2);
            if (finish) layout.FinishDrawing(context);
            context.FinishScene(scene, Colors.White);
        }

        Frame(TextAlignment.Start);
        for (var i = 0; i < 4; i++) Frame((i & 1) == 0 ? TextAlignment.Center : TextAlignment.Start);
        recycler.NextFrame();
        Assert.Equal(0, recycler.FreeGlyphRuns);

        // Broken narrower, the runs no line has go back once the frame is finished, and not before.
        layout.MaxWidth = 70;
        lines = layout.Lines.Length;
        Frame(TextAlignment.Start, finish: false);
        recycler.NextFrame();
        Assert.Equal(0, recycler.FreeGlyphRuns);
        layout.FinishDrawing(context);
        recycler.NextFrame();
        Assert.True(recycler.FreeGlyphRuns > 0);
    }

    [Fact]
    public void A_justified_line_with_tabs_keeps_them_at_their_stops_and_its_carets_where_it_was_laid_out()
    {
        const string Text = "First name\t\tValue then words that fill the line and run on to another one after it.";
        var layout = Layout(Text, 260, alignment: TextAlignment.Justify);
        var start = Layout(Text, 260);
        var line = layout.Lines[0];
        Assert.Equal(260, line.Width, 0.01f);
        var tabs = Text.IndexOf('\t', StringComparison.Ordinal);
        // The text before the last tab and the tabs themselves are where they were without justifying.
        for (var offset = 0; offset <= tabs + 2; offset++)
        {
            Assert.Equal(start.GetCaretBounds(new TextPosition(offset)).X, layout.GetCaretBounds(new TextPosition(offset)).X, 0.01f);
        }
        // Carets after the tabs move right in step with the glyphs, and every caret is inside the line.
        var previous = float.NegativeInfinity;
        for (var offset = 0; offset < layout.Lines[0].End; offset++)
        {
            var x = layout.GetCaretBounds(new TextPosition(offset)).X;
            Assert.True(x >= previous - 0.01f, $"The caret at {offset} is left of the one before.");
            Assert.InRange(x, 0, 260 + 0.01f);
            previous = x;
        }
        var value = Text.IndexOf("Value", StringComparison.Ordinal);
        Assert.Equal(layout.HitTest(new Point(layout.GetCaretBounds(new TextPosition(value)).X + 0.1f, 5)).Offset, value);
    }

    [Fact]
    public void Features_set_in_a_style_reach_the_shaper()
    {
        var plain = Layout("Small caps", style: LayoutFonts.Style());
        var smallCaps = Layout("Small caps", style: new TextStyle(FontDescription.Default, 16, features: [new FontFeature("smcp")]));
        var glyphs = plain.Glyphs.ToArray().Select(g => g.GlyphId).ToArray();
        var capsGlyphs = smallCaps.Glyphs.ToArray().Select(g => g.GlyphId).ToArray();
        // The capital keeps its glyph; the lowercase letters take the font's small capitals.
        Assert.Equal(glyphs[0], capsGlyphs[0]);
        Assert.NotEqual(glyphs[1], capsGlyphs[1]);
        Assert.NotEqual(plain.Width, smallCaps.Width);

        Assert.Equal(new TextStyle(FontDescription.Default, 16, features: [new FontFeature("smcp")]),
            new TextStyle(FontDescription.Default, 16, features: [new FontFeature("smcp")]));
        Assert.NotEqual(LayoutFonts.Style(), new TextStyle(FontDescription.Default, 16, features: [new FontFeature("smcp")]));
        Assert.Throws<ArgumentException>(() => new TextStyle(FontDescription.Default, 16, features: [new FontFeature("smc")]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextStyle(FontDescription.Default, 16, features: [new FontFeature("smcp", -1)]));
    }

    [Fact]
    public void Raised_and_lowered_runs_sit_off_the_baseline_and_make_the_line_tall_enough()
    {
        var metrics = Noto16.Metrics;
        float Ascent(float size) => metrics.Ascent * size / metrics.UnitsPerEm;
        float Descent(float size) => metrics.Descent * size / metrics.UnitsPerEm;
        var raised = new TextLayout(LayoutFonts.Library);
        raised.SetText("Mrs. Bennet", [new TextStyleRun(0, LayoutFonts.Style(16)), new TextStyleRun(1, LayoutFonts.Style(10), BaselineShift: 9),
            new TextStyleRun(3, LayoutFonts.Style(16))]);
        var superscript = raised.Runs.ToArray().Single(run => run.Start == 1);
        Assert.Equal(9, superscript.BaselineShift);
        Assert.Equal(Math.Max(Ascent(16), Ascent(10) + 9), raised.Lines[0].Baseline - raised.Lines[0].Top, Tolerance);

        var lowered = new TextLayout(LayoutFonts.Library);
        lowered.SetText("H2O", [new TextStyleRun(0, LayoutFonts.Style(16)), new TextStyleRun(1, LayoutFonts.Style(10), BaselineShift: -8),
            new TextStyleRun(2, LayoutFonts.Style(16))]);
        var line = lowered.Lines[0];
        Assert.True(line.Top + line.Height - line.Baseline >= Descent(10) + 8 - Tolerance);

        // Drawn raised, within a line the capital keeps as tall: the superscript's ink is 4 higher than unraised.
        int TopInk(float shift)
        {
            var layout = new TextLayout(LayoutFonts.Library);
            layout.SetText("Mrs", [new TextStyleRun(0, LayoutFonts.Style(16)), new TextStyleRun(1, LayoutFonts.Style(10), BaselineShift: shift)]);
            var from = (int)MathF.Ceiling(layout.Runs[1].X) + 3;
            using var renderer = new SoftwareRenderer();
            var scene = TestScenes.Record(context => layout.Draw(context, default, Colors.Black), Colors.White);
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(40, 40), 1, null));
            var pixels = renderer.Pixels;
            for (var y = 0; y < 40; y++)
            {
                for (var x = from; x < 40; x++)
                {
                    if (pixels[((y * 40) + x) * 4] < 128) return y;
                }
            }
            return -1;
        }
        Assert.Equal(TopInk(0) - 4, TopInk(4));
        var level = new TextLayout(LayoutFonts.Library);
        Assert.Throws<ArgumentException>(() => level.SetText("x", [new TextStyleRun(0, LayoutFonts.Style(), BaselineShift: float.NaN)]));
    }

    [Fact]
    public void Inline_objects_are_set_in_lines_as_characters_and_placed_for_the_caller_to_draw()
    {
        const string Text = "An initial \uFFFC then text, and \uFFFC another.";
        var first = Text.IndexOf('\uFFFC', StringComparison.Ordinal);
        var second = Text.LastIndexOf('\uFFFC');
        var layout = new TextLayout(LayoutFonts.Library);
        layout.SetText(Text, [new TextStyleRun(0, LayoutFonts.Style())], [new InlineObject(first, 30, 40), new InlineObject(second, 12, 12, 4)]);
        var line = Assert.Single(layout.Lines.ToArray());
        // Standing on the baseline, taller than the text: the line rises to hold it.
        Assert.Equal(40, line.Baseline - line.Top, Tolerance);
        var placements = layout.ObjectPlacements;
        Assert.Equal(new Rect(placements[0].Bounds.X, line.Baseline - 40, 30, 40), placements[0].Bounds);
        Assert.Equal(line.Baseline + 4, placements[1].Bounds.Bottom, Tolerance);
        var run = layout.Runs.ToArray().Single(r => r.Start == first);
        Assert.Equal((first + 1, 30f, (Typeface?)null), (run.End, run.Width, run.Typeface));
        Assert.Equal(run.X, placements[0].Bounds.X);

        // Carets go either side of it, and a click on its right half goes after it.
        Assert.Equal(run.X, layout.GetCaretBounds(new TextPosition(first)).X, Tolerance);
        Assert.Equal(run.X + 30, layout.GetCaretBounds(new TextPosition(first + 1)).X, Tolerance);
        Assert.Equal(first + 1, layout.HitTest(new Point(run.X + 22, 20)).Offset);
        Assert.Equal(first, layout.HitTest(new Point(run.X + 8, 20)).Offset);

        // It breaks like a word: to the next line when it doesn't fit, alone on a line when wider than it.
        layout.MaxWidth = 100;
        Assert.All(layout.ObjectPlacements.ToArray(), p => Assert.InRange(p.Bounds.Right, 0, 100 + Tolerance));
        layout.SetText("Wide \uFFFC here", [new TextStyleRun(0, LayoutFonts.Style())], [new InlineObject(5, 150, 10)]);
        Assert.Equal(["Wide ", "\uFFFC ", "here"], LineTexts(layout));

        // A U+FFFC without an object is a character as any other.
        layout.SetText("Just \uFFFC", LayoutFonts.Style());
        Assert.Empty(layout.ObjectPlacements.ToArray());
        Assert.NotNull(layout.Runs[0].Typeface);

        Assert.Throws<ArgumentException>(() => layout.SetText("No object", [new TextStyleRun(0, LayoutFonts.Style())], [new InlineObject(1, 1, 1)]));
        Assert.Throws<ArgumentException>(() => layout.SetText("\uFFFC", [new TextStyleRun(0, LayoutFonts.Style())], [new InlineObject(0, 1, 1, 2)]));
        Assert.Throws<ArgumentException>(() => layout.SetText("\uFFFC\u0301", [new TextStyleRun(0, LayoutFonts.Style())], [new InlineObject(0, 1, 1)]));
        Assert.Throws<ArgumentException>(() => layout.SetText("\uFFFC\uFFFC", [new TextStyleRun(0, LayoutFonts.Style())],
            [new InlineObject(1, 1, 1), new InlineObject(0, 1, 1)]));
    }

    private static readonly TextStyle s_english = LayoutFonts.Style(16, "en");

    private static ushort HyphenGlyph(Typeface typeface) =>
        typeface.Face.TryGetGlyph(0x2010, out var glyph) || typeface.Face.TryGetGlyph('-', out glyph) ? glyph : throw new InvalidOperationException("No hyphen");

    private static TextLayout Hyphenated(string text, float width, TextStyle? style = null)
    {
        var layout = new TextLayout(LayoutFonts.Library) { MaxWidth = width, Hyphenation = true };
        layout.SetText(text, style ?? s_english);
        return layout;
    }

    /// <summary>The glyphs of <paramref name="line"/>'s last run in logical order: its last character's are its last.</summary>
    private static (GlyphPlacement Glyph, int Cluster, float Advance) LastLogicalGlyph(TextLayout layout, in TextLine line)
    {
        var run = layout.Runs[line.RunStart..(line.RunStart + line.RunCount)].ToArray().MaxBy(r => r.End);
        var g = run.IsRightToLeft ? run.GlyphStart : run.GlyphStart + run.GlyphCount - 1;
        return (layout.Glyphs[g], layout.GlyphClusters[g], layout.GlyphAdvances[g]);
    }

    private static bool EndsInsideWord(TextLayout layout, in TextLine line) =>
        line.End < layout.Text.Length && line.End > line.Start && char.IsLetter(layout.Text[line.End - 1]) && char.IsLetter(layout.Text[line.End]);

    [Fact]
    public void Hyphenation_breaks_a_word_that_does_not_fit_where_its_language_allows_and_draws_the_hyphen_at_the_line_end()
    {
        var layout = Hyphenated("Typesetters hyphenate extraordinarily long words.", 130);
        Assert.Equal(["Typesetters hy", "phenate extraor", "dinarily long ", "words."], LineTexts(layout));

        var hyphen = HyphenGlyph(Noto16);
        var hyphenAdvance = Advance(Noto16, '\u2010') is var a && !float.IsNaN(a) ? a : Advance(Noto16, '-');
        var english = Hyphenator.ForLanguage("en")!;
        var hyphenatedLines = 0;
        var breaks = new bool[Hyphenator.MaxWordLength];
        for (var width = 60f; width <= 300; width += 7)
        {
            layout.MaxWidth = width;
            // Breaking where words may break fills each line as much as or more than breaking between words, so takes no
            // more lines, where every word fits on a line (where one doesn't, it is cut wherever it fills the line).
            var plain = Layout(layout.Text, width, s_english);
            if (!plain.Lines.ToArray().Any(l => EndsInsideWord(plain, l))) Assert.True(layout.Lines.Length <= plain.Lines.Length);
            foreach (var line in layout.Lines)
            {
                var last = LastLogicalGlyph(layout, line);
                if (!EndsInsideWord(layout, line))
                {
                    Assert.NotEqual(hyphen, last.Glyph.GlyphId);
                    continue;
                }
                hyphenatedLines++;
                // The break is one the patterns allow, the line ends with the hyphen in its last character's cluster, and
                // fits with it.
                var wordStart = line.End;
                while (wordStart > 0 && char.IsLetter(layout.Text[wordStart - 1])) wordStart--;
                var wordEnd = line.End;
                while (wordEnd < layout.Text.Length && char.IsLetter(layout.Text[wordEnd])) wordEnd++;
                english.Hyphenate(layout.Text.AsSpan(wordStart, wordEnd - wordStart), breaks);
                Assert.True(breaks[line.End - wordStart], $"{layout.Text[wordStart..line.End]}-{layout.Text[line.End..wordEnd]}");
                Assert.Equal(hyphen, last.Glyph.GlyphId);
                Assert.Equal(line.End - 1, last.Cluster);
                Assert.Equal(hyphenAdvance, last.Advance, Tolerance);
                Assert.True(line.Width <= width + Tolerance);
                Assert.Equal(layout.Runs[line.RunStart..(line.RunStart + line.RunCount)].ToArray().Sum(r => r.Width), line.Width, Tolerance);
                // The hyphen is placed after the text, which is as wide as it is alone.
                Assert.Equal(Layout(layout.Text[line.Start..line.End], style: s_english).Lines[0].Width + hyphenAdvance, line.Width, 0.01f);
            }
        }
        Assert.True(hyphenatedLines > 10);

        // Turning it off breaks the lines again between words.
        layout.MaxWidth = 130;
        layout.Hyphenation = false;
        Assert.Equal(["Typesetters ", "hyphenate ", "extraordinarily ", "long words."], LineTexts(layout));
    }

    [Fact]
    public void Hyphenated_justified_paragraphs_draw_with_the_hyphens_at_the_line_ends()
    {
        const int Width = 360, Height = 300;
        const string Text = "Call me Ishmael. Some years ago\u2014never mind how long precisely\u2014having little or no money in my purse, " +
            "and nothing particular to interest me on shore, I thought I would sail about a little and see the watery part of the world.";
        var plain = Layout(Text, 160, s_english, alignment: TextAlignment.Justify);
        var hyphenated = Layout(Text, 160, s_english, alignment: TextAlignment.Justify);
        hyphenated.Hyphenation = true;
        foreach (var layout in (TextLayout[])[plain, hyphenated]) layout.LineHeight = 1.4f;
        Assert.Contains(hyphenated.Lines.ToArray(), line => EndsInsideWord(hyphenated, line));
        using var renderer = new SoftwareRenderer();
        var scene = TestScenes.Record(context =>
        {
            context.FillRectangle(new Rect(10, 10, 160, plain.Height), new Color(0.95f, 0.95f, 0.9f));
            plain.Draw(context, new Point(10, 10), Colors.Black);
            context.FillRectangle(new Rect(190, 10, 160, hyphenated.Height), new Color(0.95f, 0.95f, 0.9f));
            hyphenated.Draw(context, new Point(190, 10), Colors.Black);
        }, Colors.White);
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(Width, Height), 1, null));
        Snapshot.Match(renderer.Pixels, Width, Height, "layout-hyphenated");
    }

    [Fact]
    public void Text_in_a_language_without_patterns_or_in_capitals_is_not_hyphenated()
    {
        const string Text = "Typesetters hyphenate extraordinarily long words.";
        var plain = LineTexts(Layout(Text, 130, s_english));
        Assert.Equal(plain, LineTexts(Hyphenated(Text, 130, LayoutFonts.Style())));
        Assert.Equal(plain, LineTexts(Hyphenated(Text, 130, LayoutFonts.Style(16, "fr"))));
        Assert.NotEqual(plain, LineTexts(Hyphenated(Text, 130, LayoutFonts.Style(16, "en-GB"))));

        // A word in capitals is a name or an abbreviation; one that fits alone moves to the next line whole.
        var capitals = Hyphenated("The INTERNATIONALIZATION", Layout("INTERNATIONALIZATION").Lines[0].Width + 1);
        Assert.Equal(["The ", "INTERNATIONALIZATION"], LineTexts(capitals));
        var lowercase = Hyphenated("The internationalization", Layout("internationalization").Lines[0].Width + 1);
        Assert.Equal(2, lowercase.Lines.Length);
        Assert.NotEqual("The ", LineTexts(lowercase)[0]);
    }

    [Fact]
    public void Hyphenation_ends_no_more_than_two_lines_in_a_row_inside_a_word()
    {
        // Long words, each of which fits on a line alone, in a column little wider than the longest.
        const string Text = "Characteristically incomprehensibilities internationalization representationalism institutionalization " +
            "uncharacteristically counterrevolutionaries";
        var widest = Text.Split(' ').Max(word => Layout(word, style: s_english).Lines[0].Width);
        var layout = Hyphenated(Text, widest + 10);
        var inRow = 0;
        var most = 0;
        foreach (var line in layout.Lines)
        {
            inRow = EndsInsideWord(layout, line) && LastLogicalGlyph(layout, line).Glyph.GlyphId == HyphenGlyph(Noto16) ? inRow + 1 : 0;
            most = Math.Max(most, inRow);
        }
        Assert.Equal(2, most);

        // A word too long for a line alone breaks where it may on every line, with the hyphen, not anywhere.
        var long_ = Hyphenated("incomprehensibilities", 60);
        var english = Hyphenator.ForLanguage("en")!;
        var breaks = new bool[Hyphenator.MaxWordLength];
        english.Hyphenate(long_.Text, breaks);
        Assert.True(long_.Lines.Length > 3);
        foreach (var line in long_.Lines[..^1])
        {
            Assert.True(breaks[line.End], LineTexts(long_)[Array.IndexOf(long_.Lines.ToArray(), line)]);
            Assert.Equal(HyphenGlyph(Noto16), LastLogicalGlyph(long_, line).Glyph.GlyphId);
            Assert.True(line.Width <= 60 + Tolerance);
        }
    }

    [Fact]
    public void A_soft_hyphen_shows_as_a_hyphen_only_where_a_line_breaks_at_it()
    {
        var hyphen = HyphenGlyph(Noto16);
        var wide = Layout("Ultra\u00ADmarine paint", 300);
        Assert.Single(wide.Lines.ToArray());
        Assert.DoesNotContain(wide.Glyphs.ToArray(), g => g.GlyphId == hyphen);
        Assert.Equal(Layout("Ultramarine paint").Lines[0].Width, wide.Lines[0].Width, Tolerance);

        // It breaks there when the hyphen fits, whether or not hyphenation is on.
        var hyphenAdvance = Advance(Noto16, '\u2010') is var a && !float.IsNaN(a) ? a : Advance(Noto16, '-');
        var ultra = Layout("Ultra").Lines[0].Width;
        foreach (var hyphenation in (bool[])[false, true])
        {
            var narrow = Layout("Ultra\u00ADmarine paint", Layout("marine ").Lines[0].Width + 1);
            narrow.Hyphenation = hyphenation;
            Assert.Equal(["Ultra\u00AD", "marine ", "paint"], LineTexts(narrow));
            var last = LastLogicalGlyph(narrow, narrow.Lines[0]);
            Assert.Equal(hyphen, last.Glyph.GlyphId);
            Assert.Equal(5, last.Cluster);
            Assert.Equal(ultra + hyphenAdvance, narrow.Lines[0].Width, 0.01f);
            Assert.DoesNotContain(narrow.Glyphs[narrow.Runs[narrow.Lines[1].RunStart].GlyphStart..].ToArray(), g => g.GlyphId == hyphen);
        }

        // Where the hyphen wouldn't fit, the line breaks before the word, as it would without the soft hyphen.
        Assert.Equal(["Ultra\u00ADmarine ", "paint"], LineTexts(Layout("Ultra\u00ADmarine paint", Layout("Ultramarine ").Lines[0].Width + 1)));
        var cut = Layout("Ultra\u00ADmarine paint", ultra + hyphenAdvance - 1);
        Assert.Equal("Ultra", LineTexts(cut)[0]);
        Assert.True(cut.Lines[0].Width <= ultra + hyphenAdvance - 1 + Tolerance);
        Assert.DoesNotContain(cut.Glyphs.ToArray(), g => g.GlyphId == hyphen);
        // The soft hyphen starts the next line, where it shows nothing and breaks nothing.
        Assert.Equal("\u00ADmari", LineTexts(cut)[1]);
    }

    [Fact]
    public void A_soft_hyphen_right_to_left_puts_the_hyphen_at_the_line_end_on_the_left()
    {
        const string Text = "\u05E2\u05D1\u05E8\u00AD\u05D9\u05EA \u05D0\u05D1\u05D2";
        var head = Layout("\u05E2\u05D1\u05E8").Lines[0].Width;
        var layout = Layout(Text, head + 12);
        Assert.Equal(["\u05E2\u05D1\u05E8\u00AD", "\u05D9\u05EA ", "\u05D0\u05D1\u05D2"], LineTexts(layout));
        var line = layout.Lines[0];
        var run = layout.Runs[line.RunStart];
        Assert.True(run.IsRightToLeft);
        var typeface = run.Typeface!;
        Assert.Equal(HyphenGlyph(typeface), layout.Glyphs[run.GlyphStart].GlyphId);
        Assert.Equal(3, layout.GlyphClusters[run.GlyphStart]);
        // The letters follow it, moved along by its advance from where they are on a line of their own.
        var alone = Layout("\u05E2\u05D1\u05E8\u00AD");
        var aloneRun = alone.Runs[0];
        var hyphenAdvance = layout.GlyphAdvances[run.GlyphStart];
        Assert.Equal(0, layout.Glyphs[run.GlyphStart].X);
        Assert.Equal(aloneRun.GlyphCount + 1, run.GlyphCount);
        for (var g = 0; g < aloneRun.GlyphCount; g++)
        {
            var placed = layout.Glyphs[run.GlyphStart + 1 + g];
            Assert.Equal(alone.Glyphs[aloneRun.GlyphStart + g].GlyphId, placed.GlyphId);
            Assert.Equal(alone.Glyphs[aloneRun.GlyphStart + g].X + hyphenAdvance, placed.X, Tolerance);
            Assert.Equal(alone.GlyphClusters[aloneRun.GlyphStart + g], layout.GlyphClusters[run.GlyphStart + 1 + g]);
        }
        Assert.Equal(aloneRun.Width + hyphenAdvance, run.Width, Tolerance);
        Assert.Equal(run.Width, line.Width, Tolerance);
    }

    [Fact]
    public void Laying_out_hyphenated_text_again_allocates_nothing()
    {
        const string Text = "Typesetters hyphenate extraordinarily long words, ultra\u00ADmarine and \u05E2\u05D1\u05E8\u00AD\u05D9\u05EA, " +
            "characteristically incomprehensibilities.";
        var layout = Hyphenated(Text, 90);
        var context = new DrawingContext();
        var scene = new Scene();

        void Relayout()
        {
            foreach (var width in s_relayoutWidths)
            {
                layout.MaxWidth = width;
                _ = layout.Lines;
            }
            layout.SetText(Text, s_english);
            layout.MaxWidth = 90;
            _ = layout.Lines;
        }

        void Redraw()
        {
            layout.Draw(context, new Point(5, 5), Colors.Black);
            context.FinishScene(scene, Colors.White);
        }

        Relayout();
        Redraw();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 3; i++) Redraw();
        }));
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 3; i++) Relayout();
        }));
    }
}
