namespace Cis.Text.Tests;

/// <summary>
/// Carets in laid-out text: where a position is drawn, which position a point hits, the ranges a selection covers,
/// and moving by grapheme on the screen and in the text; over wraps, separators, ligatures, tabs and bidi text.
/// </summary>
public class CaretTests
{
    private const float Tolerance = 1e-3f;

    private static TextLayout Layout(string text, float width = float.PositiveInfinity,
        ParagraphDirection direction = ParagraphDirection.Auto, TextAlignment alignment = TextAlignment.Start)
    {
        var layout = new TextLayout(LayoutFonts.Library) { MaxWidth = width, Direction = direction, Alignment = alignment };
        layout.SetText(text, LayoutFonts.Style());
        return layout;
    }

    private static float X(TextLayout layout, int offset, CaretAffinity affinity = CaretAffinity.Downstream) =>
        layout.GetCaretBounds(new TextPosition(offset, affinity)).X;

    [Fact]
    public void Carets_in_left_to_right_text_sit_at_the_sum_of_the_advances_before_them()
    {
        var layout = Layout("Hello");
        var x = 0f;
        for (var i = 0; i <= 5; i++)
        {
            Assert.Equal(x, X(layout, i), Tolerance);
            Assert.Equal(x, X(layout, i, CaretAffinity.Upstream), Tolerance);
            if (i < 5) x += layout.GlyphAdvances[i];
        }
        var bounds = layout.GetCaretBounds(new TextPosition(2));
        Assert.Equal(0, bounds.Width);
        Assert.Equal(layout.Lines[0].Height, bounds.Height, Tolerance);

        // Each half of a grapheme hits the boundary on its side; only at the end of the run does it stick upstream.
        var mid = (X(layout, 1) + X(layout, 2)) / 2;
        Assert.Equal(new TextPosition(1), layout.HitTest(new Point(mid - 0.5f, 5)));
        Assert.Equal(new TextPosition(2), layout.HitTest(new Point(mid + 0.5f, 5)));
        Assert.Equal(new TextPosition(5, CaretAffinity.Upstream), layout.HitTest(new Point(X(layout, 5) - 0.5f, 5)));
        Assert.Equal(new TextPosition(0), layout.HitTest(new Point(-10, -10)));
        Assert.Equal(new TextPosition(5, CaretAffinity.Upstream), layout.HitTest(new Point(1000, 1000)));
    }

    [Fact]
    public void Graphemes_in_one_ligature_share_its_width_and_a_cluster_of_marks_is_one_stop()
    {
        var layout = Layout("office");
        // Noto Sans forms "ffi" into one glyph: its three graphemes split it evenly.
        Assert.True(layout.Glyphs.Length < 6);
        var start = X(layout, 1);
        var end = X(layout, 4);
        Assert.Equal(start + ((end - start) / 3), X(layout, 2), Tolerance);
        Assert.Equal(start + (2 * (end - start) / 3), X(layout, 3), Tolerance);

        var marks = Layout("ẹ́x");
        Assert.Equal(3, marks.GetNextGraphemeBoundary(0));
        Assert.Equal(0, marks.GetPreviousGraphemeBoundary(3));
        Assert.Equal(3, marks.GetPreviousGraphemeBoundary(4));
        Assert.Equal(4, marks.GetNextGraphemeBoundary(4));
        Assert.Equal(new TextPosition(3), marks.MoveVisually(new TextPosition(0), toRight: true));
    }

    [Fact]
    public void At_a_wrap_upstream_is_the_end_of_the_line_and_downstream_the_start_of_the_next()
    {
        var layout = Layout("Hello world", 60);
        Assert.Equal(2, layout.Lines.Length);
        Assert.Equal(6, layout.Lines[1].Start);
        var end = new TextPosition(6, CaretAffinity.Upstream);
        var start = new TextPosition(6);
        Assert.Equal(0, layout.GetLineIndex(end));
        Assert.Equal(1, layout.GetLineIndex(start));
        Assert.Equal(layout.Lines[0].Top, layout.GetCaretBounds(end).Y);
        Assert.Equal(layout.Lines[1].Top, layout.GetCaretBounds(start).Y);
        // The hanging space is past the line's width, and the caret after it.
        Assert.True(layout.GetCaretBounds(end).X > layout.Lines[0].Width);
        Assert.Equal(0, layout.GetCaretBounds(start).X, Tolerance);
        Assert.Equal(end, layout.HitTest(new Point(500, layout.Lines[0].Top + 1)));
        Assert.Equal(end, layout.GetLineEnd(0));

        // Moving right off the line's end steps one grapheme into the next line, not onto the same offset there.
        Assert.Equal(new TextPosition(7), layout.MoveVisually(end, toRight: true));
        Assert.Equal(end, layout.MoveVisually(new TextPosition(5), toRight: true));
        Assert.Equal(new TextPosition(5), layout.MoveVisually(start, toRight: false));
    }

    [Fact]
    public void A_separator_ends_its_line_before_it_and_selected_it_shows_past_the_line()
    {
        var layout = Layout("ab\r\n\ncd");
        Assert.Equal(3, layout.Lines.Length);
        Assert.Equal(new TextPosition(2, CaretAffinity.Upstream), layout.GetLineEnd(0));
        Assert.Equal(new TextPosition(4, CaretAffinity.Upstream), layout.GetLineEnd(1));
        // After a separator the caret is on the next line whichever way it sticks.
        Assert.Equal(1, layout.GetLineIndex(new TextPosition(4, CaretAffinity.Upstream)));
        Assert.Equal(2, layout.GetLineIndex(new TextPosition(5, CaretAffinity.Upstream)));
        // Inside "\r\n" the caret stays before the separator.
        Assert.Equal(X(layout, 2), X(layout, 3), Tolerance);
        Assert.Equal(new TextPosition(4), layout.MoveVisually(new TextPosition(2, CaretAffinity.Upstream), toRight: true));

        var bounds = new List<Rect>();
        layout.GetSelectionBounds(1, 6, bounds);
        // "b" and its separator, the empty line's separator, and "c".
        Assert.Equal(4, bounds.Count);
        Assert.Equal(layout.Lines[1].Height / 3, bounds[2].Width, Tolerance);
        Assert.Equal(layout.Lines[1].Top, bounds[2].Y);
        bounds.Clear();
        layout.GetSelectionBounds(3, 3, bounds);
        Assert.Empty(bounds);
    }

    [Fact]
    public void Empty_lines_put_the_caret_where_their_alignment_starts()
    {
        Assert.Equal(0, Layout("").GetCaretBounds(new TextPosition(0)).X);
        Assert.Equal(50, Layout("", 100, alignment: TextAlignment.Center).GetCaretBounds(new TextPosition(0)).X, Tolerance);
        Assert.Equal(100, Layout("", 100, ParagraphDirection.RightToLeft).GetCaretBounds(new TextPosition(0)).X, Tolerance);
        var layout = Layout("a\n", 100, alignment: TextAlignment.Right);
        Assert.Equal(100, layout.GetCaretBounds(new TextPosition(2)).X, Tolerance);
        Assert.Equal(new TextPosition(2), layout.HitTest(new Point(0, layout.Lines[1].Top + 1)));
    }

    [Fact]
    public void Carets_between_tabs_sit_at_the_tab_stops()
    {
        var layout = Layout("a\t\tb");
        var interval = 8 * Advance(' ');
        Assert.Equal(interval, X(layout, 2), Tolerance);
        Assert.Equal(2 * interval, X(layout, 3), Tolerance);
        Assert.Equal(2 * interval, layout.Runs[^1].X, Tolerance);
    }

    [Fact]
    public void In_mixed_text_an_offset_where_the_direction_changes_has_a_place_on_each_side()
    {
        // "abc אבג def": the Hebrew word is drawn reversed between the Latin ones.
        var layout = Layout("abc אבג def");
        var hebrew = layout.Runs[1];
        Assert.True(hebrew.IsRightToLeft);
        Assert.Equal(4, hebrew.Start);
        // Offset 4 sticking to the space before it is at the run's left edge; sticking to alef, its right edge.
        Assert.Equal(hebrew.X, X(layout, 4, CaretAffinity.Upstream), Tolerance);
        Assert.Equal(hebrew.X + hebrew.Width, X(layout, 4), Tolerance);
        Assert.Equal(hebrew.X, X(layout, 7, CaretAffinity.Upstream), Tolerance);

        // Moving right visits every place on the line once, left to right; moving left comes back the same way.
        var positions = new List<TextPosition> { layout.GetLineLeft(0) };
        while (true)
        {
            var next = layout.MoveVisually(positions[^1], toRight: true);
            if (next == positions[^1]) break;
            Assert.True(layout.GetCaretBounds(next).X > layout.GetCaretBounds(positions[^1]).X);
            positions.Add(next);
        }
        Assert.Equal(layout.GetLineRight(0), positions[^1]);
        Assert.Equal(12, positions.Count);
        for (var i = positions.Count - 1; i > 0; i--) Assert.Equal(X(layout, positions[i - 1].Offset, positions[i - 1].Affinity), X(layout, layout.MoveVisually(positions[i], toRight: false).Offset, layout.MoveVisually(positions[i], toRight: false).Affinity), Tolerance);

        // A selection across the change in direction covers the pieces on each side.
        var bounds = new List<Rect>();
        layout.GetSelectionBounds(2, 5, bounds);
        Assert.Equal(2, bounds.Count);
        Assert.Equal(hebrew.X + hebrew.Width, bounds[1].Right, Tolerance);
    }

    [Fact]
    public void The_character_at_a_point_is_the_grapheme_drawn_there_and_none_off_the_text()
    {
        var layout = Layout("abc אבג def office", 120);
        Assert.True(layout.Lines.Length > 1);
        var line = layout.Lines[0];
        var y = line.Top + (line.Height / 2);
        // Both halves of a grapheme are it (a caret would go to the nearer edge instead).
        var mid = (X(layout, 1) + X(layout, 2)) / 2;
        Assert.Equal(1, layout.GetCharacterAt(new Point(mid - 0.5f, y)));
        Assert.Equal(1, layout.GetCharacterAt(new Point(X(layout, 2) - 0.1f, y)));
        Assert.Equal(2, layout.GetCharacterAt(new Point(X(layout, 2) + 0.1f, y)));
        // In right-to-left text, alef is at the run's right end and gimel at its left.
        var hebrew = layout.Runs[1];
        Assert.Equal(4, layout.GetCharacterAt(new Point(hebrew.X + hebrew.Width - 0.5f, y)));
        Assert.Equal(6, layout.GetCharacterAt(new Point(hebrew.X + 0.5f, y)));
        // Above and below the text, before a line's start and past its end are nothing.
        Assert.Equal(-1, layout.GetCharacterAt(new Point(1, -1)));
        Assert.Equal(-1, layout.GetCharacterAt(new Point(1, layout.Height + 1)));
        Assert.Equal(-1, layout.GetCharacterAt(new Point(-1, y)));
        var last = layout.Lines[^1];
        Assert.Equal(-1, layout.GetCharacterAt(new Point(last.Left + last.Width + 1, last.Top + 1)));
        // A grapheme of a ligature is its share of it.
        var office = layout.Text.IndexOf("office", StringComparison.Ordinal);
        var fi = layout.GetCaretBounds(new TextPosition(office + 2));
        Assert.Equal(office + 2, layout.GetCharacterAt(new Point(fi.X + 0.5f, fi.Y + 1)));
    }

    [Fact]
    public void In_right_to_left_paragraphs_moving_right_goes_back_through_the_text_and_up_a_line()
    {
        var layout = Layout("אבג דהו", 30, ParagraphDirection.RightToLeft);
        Assert.Equal(2, layout.Lines.Length);
        // The paragraph starts at the right.
        Assert.Equal(new TextPosition(0), layout.GetLineRight(0));
        Assert.Equal(layout.Lines[0].Left + layout.Lines[0].Width, X(layout, 0), Tolerance);
        Assert.Equal(new TextPosition(1), layout.MoveVisually(new TextPosition(0), toRight: false));
        // Right from the second line's right end is the end of the first line, at its left.
        var secondStart = layout.GetLineRight(1);
        Assert.Equal(4, secondStart.Offset);
        var moved = layout.MoveVisually(secondStart, toRight: true);
        Assert.Equal(0, layout.GetLineIndex(moved));
        Assert.Equal(3, moved.Offset);
    }

    [Fact]
    public void Hitting_where_a_caret_is_drawn_finds_a_caret_drawn_there_in_random_text()
    {
        var random = new Random(77);
        string[] pieces = ["Hello", " ", "office", "אבג", "بسم", "123", "\t", "\n", "汉字", "é", "\U0001F44D\U0001F3FD", "(", ")"];
        float[] widths = [40, 90, float.PositiveInfinity];
        for (var n = 0; n < 300; n++)
        {
            var builder = new System.Text.StringBuilder();
            for (var i = random.Next(1, 10); i > 0; i--) builder.Append(pieces[random.Next(pieces.Length)]);
            var text = builder.ToString();
            var layout = Layout(text, widths[random.Next(widths.Length)], (ParagraphDirection)random.Next(3));
            for (var offset = 0; offset <= text.Length; offset = layout.GetNextGraphemeBoundary(offset))
            {
                foreach (var affinity in (ReadOnlySpan<CaretAffinity>)[CaretAffinity.Downstream, CaretAffinity.Upstream])
                {
                    var caret = layout.GetCaretBounds(new TextPosition(offset, affinity));
                    var hit = layout.HitTest(new Point(caret.X, caret.Y + (caret.Height / 2)));
                    var found = layout.GetCaretBounds(hit);
                    Assert.True(Math.Abs(found.X - caret.X) < 0.01f && found.Y == caret.Y,
                        $"{Escape(text)}: {offset} {affinity} is at {caret.X}, {caret.Y}; hitting there finds {hit} at {found.X}, {found.Y}");
                }
                if (offset == text.Length) break;
            }
        }
    }

    [Fact]
    public void Word_movement_passes_spaces_and_punctuation_and_a_double_click_takes_the_segment_hit()
    {
        var layout = Layout("Hello, world  can't 😀 stop");
        Assert.Equal(5, layout.GetNextWordEnd(0));
        Assert.Equal(12, layout.GetNextWordEnd(5));
        Assert.Equal(19, layout.GetNextWordEnd(12));
        // The emoji isn't a word: the movement goes past it.
        Assert.Equal(27, layout.GetNextWordEnd(19));
        Assert.Equal(27, layout.GetNextWordEnd(27));
        Assert.Equal(23, layout.GetPreviousWordStart(27));
        Assert.Equal(14, layout.GetPreviousWordStart(23));
        Assert.Equal(7, layout.GetPreviousWordStart(14));
        Assert.Equal(0, layout.GetPreviousWordStart(3));

        Assert.Equal((14, 19), layout.GetWordRange(new TextPosition(16)));
        Assert.Equal((12, 14), layout.GetWordRange(new TextPosition(12)));
        // Upstream sticks to the segment before: the end of "world" selects "world".
        Assert.Equal((7, 12), layout.GetWordRange(new TextPosition(12, CaretAffinity.Upstream)));
        Assert.Equal((20, 22), layout.GetWordRange(new TextPosition(22, CaretAffinity.Upstream)));
        Assert.Equal((23, 27), layout.GetWordRange(new TextPosition(27)));
        Assert.Equal((0, 0), Layout("").GetWordRange(new TextPosition(0)));
    }

    [Fact]
    public void Moving_across_a_line_of_random_text_goes_one_way_on_the_screen_from_end_to_end()
    {
        var random = new Random(78);
        string[] pieces = ["Hello", " ", "office", "אבג", "بسم", "123", "	", "汉字", "é", "👍🏽", "(", ")", "4.5"];
        for (var n = 0; n < 300; n++)
        {
            var builder = new System.Text.StringBuilder();
            for (var i = random.Next(1, 10); i > 0; i--) builder.Append(pieces[random.Next(pieces.Length)]);
            var text = builder.ToString();
            var layout = Layout(text, direction: (ParagraphDirection)random.Next(3));
            Assert.Single(layout.Lines.ToArray());
            foreach (var toRight in (ReadOnlySpan<bool>)[true, false])
            {
                var position = toRight ? layout.GetLineLeft(0) : layout.GetLineRight(0);
                var x = X(layout, position.Offset, position.Affinity);
                for (var steps = 0; ; steps++)
                {
                    Assert.True(steps <= text.Length + 1, $"{Escape(text)}: moving {(toRight ? "right" : "left")} doesn't stop");
                    var next = layout.MoveVisually(position, toRight);
                    if (next == position) break;
                    var nextX = X(layout, next.Offset, next.Affinity);
                    Assert.True(toRight ? nextX > x : nextX < x, $"{Escape(text)}: {position} at {x} moved {(toRight ? "right" : "left")} to {next} at {nextX}");
                    (position, x) = (next, nextX);
                }
                Assert.Equal(toRight ? layout.GetLineRight(0) : layout.GetLineLeft(0), position);
            }
        }
    }

    private static float Advance(char c)
    {
        var typeface = LayoutFonts.Library.GetTypeface(FontDescription.Default, 16)!;
        return typeface.Face.TryGetGlyph(c, out var glyph) ? typeface.GetAdvanceWidth(glyph) * 16 / typeface.UnitsPerEm : float.NaN;
    }

    private static string Escape(string text) =>
        string.Concat(text.Select(c => c is >= ' ' and < '\u007F' ? c.ToString() : $"\\u{(int)c:X4}"));
}
