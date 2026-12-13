using Cis.Graphics;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Text kept to <see cref="TextLayout.MaxLines"/>: the last line allowed ends in an ellipsis after as much as fits,
/// found from the text's shaping rather than by shaping shortened texts, and matching what laying the shortened text out
/// afresh gives.
/// </summary>
public class TruncationTests
{
    private const float Tolerance = 1e-3f;

    // Measured code reads its inputs from arrays: in unoptimized builds, every read of a span over constant data
    // allocates.
    private static readonly float[] s_widths = [90, 37, 200, 64];

    private static TextLayout Layout(string text, float width, int maxLines, TextStyle? style = null,
        ParagraphDirection direction = ParagraphDirection.Auto, TextAlignment alignment = TextAlignment.Start)
    {
        var layout = new TextLayout(LayoutFonts.Library) { MaxWidth = width, MaxLines = maxLines, Direction = direction, Alignment = alignment };
        layout.SetText(text, style ?? LayoutFonts.Style());
        return layout;
    }

    private static ushort EllipsisGlyph =>
        LayoutFonts.Library.GetTypeface(FontDescription.Default, 16)!.Face.TryGetGlyph('…', out var glyph) ? glyph : throw new InvalidOperationException("No ellipsis in the test font.");

    /// <summary>The glyphs of the line in display order, as (glyph, cluster).</summary>
    private static List<(ushort Glyph, int Cluster)> LineGlyphs(TextLayout layout, TextLine line)
    {
        var glyphs = new List<(ushort, int)>();
        foreach (var run in layout.Runs.Slice(line.RunStart, line.RunCount))
        {
            for (var g = run.GlyphStart; g < run.GlyphStart + run.GlyphCount; g++) glyphs.Add((layout.Glyphs[g].GlyphId, layout.GlyphClusters[g]));
        }
        return glyphs;
    }

    [Fact]
    public void Text_that_takes_more_lines_ends_the_last_one_allowed_in_an_ellipsis_after_as_much_as_fits()
    {
        const string Text = "Hello world, again and again.";
        var layout = Layout(Text, 80, 2);
        Assert.True(layout.IsTruncated);
        Assert.Equal(2, layout.Lines.Length);
        var whole = Layout(Text, 80, 0);
        Assert.False(whole.IsTruncated);
        Assert.Equal(whole.Lines[0], layout.Lines[0]);
        // The second line takes the start of the word that went to the third, cut short: "world, ag…" or so.
        var last = layout.Lines[1];
        Assert.Equal(whole.Lines[1].Start, last.Start);
        Assert.True(last.End > whole.Lines[1].End, $"{last.End}");
        Assert.InRange(last.Width, 0, 80 + Tolerance);
        Assert.Equal(EllipsisGlyph, LineGlyphs(layout, last)[^1].Glyph);
        // One more grapheme cluster and it wouldn't fit.
        var longer = Layout(Text[..(last.End + 1)] + "…", float.PositiveInfinity, 0);
        Assert.True(longer.Width > 80, $"{longer.Width}");
        // Enough lines: nothing cut.
        Assert.False(Layout(Text, 80, 4).IsTruncated);
        Assert.Equal(LayoutFonts.Dump(whole), LayoutFonts.Dump(Layout(Text, 80, 4)));
    }

    [Fact]
    public void Spaces_before_the_cut_are_left_out_and_a_line_with_room_for_nothing_holds_only_the_ellipsis()
    {
        var layout = Layout("Hello world", Layout("Hello …", float.PositiveInfinity, 0).Width + 1, 1);
        Assert.Equal("Hello", layout.Text[layout.Lines[0].Start..layout.Lines[0].End]);
        var narrow = Layout("Hello world", 1, 1);
        Assert.True(narrow.IsTruncated);
        Assert.Equal(0, narrow.Lines[0].End);
        Assert.Equal([(EllipsisGlyph, 0)], LineGlyphs(narrow, narrow.Lines[0]));
    }

    [Fact]
    public void Paragraphs_after_the_last_line_allowed_cut_it_short_even_where_its_own_text_fits()
    {
        var layout = Layout("one\ntwo\nthree", 200, 2);
        Assert.True(layout.IsTruncated);
        Assert.Equal(2, layout.Lines.Length);
        Assert.Equal("two", layout.Text[layout.Lines[1].Start..layout.Lines[1].End]);
        Assert.Equal(EllipsisGlyph, LineGlyphs(layout, layout.Lines[1])[^1].Glyph);
        // An empty line allowed last holds the ellipsis alone.
        var empty = Layout("a\n\nb", 200, 2);
        Assert.Equal(2, empty.Lines.Length);
        Assert.Equal(empty.Lines[1].Start, empty.Lines[1].End);
        Assert.Equal(EllipsisGlyph, Assert.Single(LineGlyphs(empty, empty.Lines[1])).Glyph);
        // Text ending in a separator ends with an empty line, which is one line too many for one.
        var separated = Layout("abc\n", 200, 1);
        Assert.True(separated.IsTruncated);
        Assert.Equal("abc", separated.Text[separated.Lines[0].Start..separated.Lines[0].End]);
        Assert.False(Layout("abc\n", 200, 2).IsTruncated);
    }

    [Fact]
    public void The_ellipsis_is_at_the_end_the_paragraph_runs_to()
    {
        // Hebrew right to left: the ellipsis is the leftmost glyph.
        var layout = Layout("שלום עולם שלום עולם", 60, 1);
        Assert.True(layout.IsTruncated);
        var line = layout.Lines[0];
        Assert.True(line.IsRightToLeft);
        var first = layout.Runs[line.RunStart];
        Assert.Equal(EllipsisGlyph, layout.Glyphs[first.GlyphStart].GlyphId);
        // English words ending a right-to-left paragraph: still at the left, past them.
        var mixed = Layout("שלום hello world again", 70, 1, direction: ParagraphDirection.RightToLeft);
        Assert.True(mixed.IsTruncated);
        var mixedFirst = mixed.Runs[mixed.Lines[0].RunStart];
        Assert.Equal(EllipsisGlyph, mixed.Glyphs[mixedFirst.GlyphStart].GlyphId);
    }

    [Fact]
    public void The_ellipsis_is_set_in_the_style_of_the_text_before_it()
    {
        var small = LayoutFonts.Style(12);
        var large = LayoutFonts.Style(24);
        var layout = new TextLayout(LayoutFonts.Library) { MaxWidth = 120, MaxLines = 1 };
        layout.SetText("small text then large text", [new TextStyleRun(0, small), new TextStyleRun(16, large)]);
        Assert.True(layout.IsTruncated);
        var line = layout.Lines[0];
        Assert.True(line.End > 16, $"{line.End}");
        var runs = layout.Runs.Slice(line.RunStart, line.RunCount);
        Assert.Equal(24, runs[^1].FontSize);
        Assert.InRange(line.Width, 0, 120 + Tolerance);
    }

    [Fact]
    public void A_justified_line_cut_short_is_not_widened()
    {
        var layout = Layout("Hello world, again and again.", 90, 1, alignment: TextAlignment.Justify);
        Assert.True(layout.IsTruncated);
        Assert.Equal(0, layout.Lines[0].Left);
        Assert.True(layout.Lines[0].Width < 90 - 1, $"{layout.Lines[0].Width}");
    }

    [Fact]
    public void Keeping_to_fewer_lines_shapes_nothing_again_but_where_the_cut_falls_inside_an_item()
    {
        var text = string.Concat(Enumerable.Repeat("lorem ipsum dolor sit amet ", 200));
        var layout = Layout(text, 300, 0);
        _ = layout.Lines;
        var shaped = layout.ShapedUnits;
        for (var lines = 1; lines < 6; lines++)
        {
            layout.MaxLines = lines;
            Assert.True(layout.IsTruncated);
            Assert.Equal(lines, layout.Lines.Length);
        }
        // The end of the last line is shaped again with the ellipsis, a few characters for each cut tried and the line's
        // last run for the one kept: in proportion to a line, not to the text.
        var line = layout.Lines[0].End - layout.Lines[0].Start;
        Assert.InRange(layout.ShapedUnits - shaped, 1, 5 * 2 * line);
        Assert.True(5 * 2 * line < text.Length / 10, $"{line}");
    }

    [Fact]
    public void Cutting_short_again_at_other_widths_and_drawing_with_a_recycler_allocates_nothing()
    {
        var text = "Mixed \u6C49\u5B57\u6392\u7248 and \u0628\u0633\u0645 \u0627\u0644\u0644\u0647 \U0001F600\U0001F44D\U0001F3FD!\tabc supercalifragilistic\nAVATAR office";
        var layout = Layout(text, 90, 2);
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

        for (var i = 0; i < 3; i++)
        {
            foreach (var width in s_widths) Frame(width);
        }
        Assert.True(layout.IsTruncated);
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            foreach (var width in s_widths) Frame(width);
        }));
    }

    /// <summary>
    /// Text pieces of one paragraph (no separators, and no no-break space, which the shortening by trimming treats as a
    /// space and the layout doesn't), for comparing with laying shortened texts out.
    /// </summary>
    private static readonly string[] s_pieces =
    [
        "Hello", "world", "office", "AVATAR", "To", "ẹ́", " ", " ", "  ", "\t",
        "123", "4.5", "(", ")", "[א]", "-", ",", "!", "שָׁלוֹם", "אבג",
        "بسم", "الله", "لا", "رحمن", "١٢",
        "汉字", "排版测试", "，", "。", "\U0001F600", "\U0001F44D\U0001F3FD", "❤️", "​",
        "supercalifragilistic", "characteristically",
    ];

    [Fact]
    public void Random_text_cut_short_matches_laying_the_shortened_text_out()
    {
        var random = new Random(4321);
        float[] widths = [20, 40, 80, 150];
        var cut = 0;
        for (var i = 0; i < 1500; i++)
        {
            var builder = new System.Text.StringBuilder();
            var count = random.Next(1, 24);
            for (var p = 0; p < count; p++) builder.Append(s_pieces[random.Next(s_pieces.Length)]);
            var text = builder.ToString();
            var width = widths[random.Next(widths.Length)];
            var direction = (ParagraphDirection)random.Next(3);
            var maxLines = random.Next(1, 4);
            var layout = Layout(text, width, maxLines, direction: direction);
            var expected = Shortened(text, width, maxLines, direction);
            try
            {
                Assert.Equal(expected.Lines, layout.Lines.Length);
                Assert.Equal(expected.Cut >= 0, layout.IsTruncated);
                if (expected.Cut < 0) continue;
                cut++;
                Assert.Equal(expected.Cut, layout.Lines[^1].End);
                // Lines before the last are the whole text's.
                var whole = Layout(text, width, 0, direction: direction);
                for (var l = 0; l < maxLines - 1; l++) Assert.Equal(whole.Lines[l], layout.Lines[l]);
                // Every offset has a caret and a line, those cut away at the end of the last.
                for (var offset = 0; offset <= text.Length; offset++)
                {
                    _ = layout.GetCaretBounds(new TextPosition(offset));
                    Assert.InRange(layout.GetLineIndex(new TextPosition(offset)), 0, maxLines - 1);
                }
                _ = layout.HitTest(new Point(width / 2, layout.Height - 1));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                throw new InvalidOperationException($"Text \"{text}\" at {width}, {direction}, {maxLines} lines: {e.Message}", e);
            }
        }
        Assert.True(cut > 500, $"{cut} texts cut short.");
    }

    /// <summary>
    /// How laying out shortened texts keeps <paramref name="text"/> to <paramref name="maxLines"/> (as labels did before
    /// layouts did it themselves): the longest of the texts up to a grapheme cluster boundary from the start of the last
    /// line allowed, without the spaces before the boundary, with an ellipsis after, that takes no more lines; found by
    /// halving. The lines taken, and where the text shown ends (-1 if it all fits).
    /// </summary>
    private static (int Lines, int Cut) Shortened(string text, float width, int maxLines, ParagraphDirection direction)
    {
        var full = Layout(text, width, 0, direction: direction);
        if (full.Lines.Length <= maxLines) return (full.Lines.Length, -1);
        var first = full.Lines[maxLines - 1].Start;
        var end = full.Lines[maxLines].End;
        var cuts = new List<int> { first };
        for (var c = full.GetNextGraphemeBoundary(first); c <= end && c > cuts[^1]; c = full.GetNextGraphemeBoundary(c)) cuts.Add(c);
        // Spaces before the cut left out, but not past the line's start: the ellipsis ends the last line allowed.
        int Trimmed(int c) => Math.Max(first, text[..c].TrimEnd().Length);
        int Lines(int c) => Layout(text[..Trimmed(c)] + "…", width, 0, direction: direction).Lines.Length;
        var low = 0;
        var high = cuts.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (Lines(cuts[middle]) <= maxLines) low = middle;
            else high = middle - 1;
        }
        return (maxLines, Trimmed(cuts[low]));
    }
}
