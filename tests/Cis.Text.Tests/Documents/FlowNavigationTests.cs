namespace Cis.Text.Tests;

/// <summary>
/// Moving through a laid-out document as the keys move a caret: by character and word in reading order, by character
/// on the screen, and by line, through every kind of block (text of either direction, text that wraps without spaces,
/// images, rules with no text, tables).
/// </summary>
public sealed class FlowNavigationTests
{
    private static readonly FlowSettings s_settings = new() { Size = 16, LineHeight = 1.5f };
    private static readonly ImageSource s_picture = new("images/plate.png", 400, 300, "A plate");

    private static FlowDocumentLayout Layout(FlowDocument document, float width = 240) =>
        new(document, LayoutFonts.Library, s_settings, width, 400);

    private static readonly string s_cjk = string.Concat(Enumerable.Repeat("汉字", 30));

    /// <summary>Every kind of block, a paragraph in Hebrew and one that wraps without spaces among them.</summary>
    private static FlowDocument Mixed() => new(
    [
        new TextBlock("Chapter One", role: BlockRole.Heading, headingLevel: 1),
        new TextBlock("It is a truth universally acknowledged, that a single man in possession of a good fortune, must be in want of a wife."),
        new RuleBlock(),
        new TextBlock(string.Join(' ', Enumerable.Repeat("אבג", 20))),
        new ImageBlock(s_picture),
        new TextBlock(s_cjk),
        new TableBlock([[new TextBlock("Frontispiece"), new TextBlock("iv")], [new TextBlock(""), new TextBlock("Title-page v")]]),
        new TextBlock("The end."),
    ], "en");

    /// <summary>The same kinds of block, all reading left to right.</summary>
    private static FlowDocument LeftToRight() => new(
    [
        new TextBlock("Chapter One", role: BlockRole.Heading, headingLevel: 1),
        new TextBlock("It is a truth universally acknowledged, that a single man in possession of a good fortune, must be in want of a wife."),
        new RuleBlock(),
        new ImageBlock(s_picture),
        new TextBlock(s_cjk),
        new TableBlock([[new TextBlock("Frontispiece"), new TextBlock("iv")], [new TextBlock(""), new TextBlock("Title-page v")]]),
    ], "en");

    private static List<int> Walk(int from, Func<int, int> step)
    {
        var stops = new List<int> { from };
        for (var i = 0; i < 10_000; i++)
        {
            var next = step(stops[^1]);
            if (next == stops[^1]) return stops;
            stops.Add(next);
        }
        throw new InvalidOperationException("The walk didn't end.");
    }

    [Fact]
    public void Characters_step_forward_through_every_block_to_the_end_and_back_the_same_way()
    {
        var layout = Layout(Mixed());
        var text = layout.Document.Text;
        var forward = Walk(0, layout.GetNextCharacterBoundary);
        Assert.Equal(text.Length, forward[^1]);
        for (var i = 1; i < forward.Count; i++) Assert.True(forward[i] > forward[i - 1], $"Stuck or back at {forward[i - 1]}.");
        // The line feed after each block, and a table's tabs and the line feed between its rows, are steps of their own.
        for (var b = 1; b <= layout.Document.Blocks.Length; b++) Assert.Contains(layout.Document.BlockStart(b) - 1, forward);
        Assert.Contains(text.IndexOf('\t', StringComparison.Ordinal) + 1, forward);
        var backward = Walk(text.Length, layout.GetPreviousCharacterBoundary);
        backward.Reverse();
        Assert.Equal(forward, backward);
    }

    [Fact]
    public void Words_step_forward_to_word_ends_through_every_block_and_back_to_word_starts()
    {
        var layout = Layout(Mixed());
        var document = layout.Document;
        var text = document.Text;
        var forward = Walk(0, layout.GetNextWordEnd);
        Assert.Equal(text.Length, forward[^1]);
        for (var i = 1; i < forward.Count; i++) Assert.True(forward[i] > forward[i - 1], $"Stuck or back at {forward[i - 1]}.");
        Assert.Equal("Chapter".Length, forward[1]);
        var truth = document.BlockStart(1);
        Assert.Contains(truth + "It".Length, forward);
        Assert.Contains(text.IndexOf("Frontispiece", StringComparison.Ordinal) + "Frontispiece".Length, forward);
        // The image is a word.
        Assert.Contains(document.BlockStart(4) + 1, forward);

        var backward = Walk(text.Length, layout.GetPreviousWordStart);
        Assert.Equal(0, backward[^1]);
        for (var i = 1; i < backward.Count; i++) Assert.True(backward[i] < backward[i - 1], $"Stuck or forward at {backward[i - 1]}.");
        Assert.Contains(truth + "It is a ".Length, backward);
        Assert.Contains(text.IndexOf("Title-page", StringComparison.Ordinal), backward);
        Assert.Contains(document.BlockStart(4), backward);
    }

    [Fact]
    public void In_text_read_left_to_right_moving_right_on_the_screen_steps_as_characters_do()
    {
        var layout = Layout(LeftToRight());
        var characters = Walk(0, layout.GetNextCharacterBoundary);
        var right = WalkVisually(layout, new TextPosition(0), toRight: true);
        // Off the last block's end there is no more to move to on the screen: the text's end is its last line feed.
        Assert.Equal(characters.SkipLast(1), right.Select(p => p.Offset));
        var left = WalkVisually(layout, right[^1], toRight: false);
        Assert.Equal(0, left[^1].Offset);
        Assert.Equal(right.Select(p => p.Offset).Reverse(), left.Select(p => p.Offset));
    }

    /// <summary>
    /// Off a block's end, moving on the screen goes on in the order the line reads, as it does between the lines of
    /// one text (<see cref="TextLayout.MoveVisually"/>): moving right off a right-to-left paragraph's right end, its
    /// start, goes back to the block before, and moving left off its left end goes on to the block after.
    /// </summary>
    [Fact]
    public void Moving_on_the_screen_off_a_right_to_left_paragraph_goes_on_the_way_it_reads()
    {
        var layout = Layout(Mixed());
        var document = layout.Document;
        var rule = document.BlockStart(2);
        var hebrew = document.BlockStart(3);
        var hebrewEnd = document.BlockStart(4) - 1;
        Assert.True(layout.IsLineRightToLeft(layout.GetLineIndex(hebrew)));

        // From the start, right through the heading, the paragraph and the rule into the Hebrew, entering it at the
        // left end of its first line and crossing it, every step a move.
        var right = WalkVisually(layout, new TextPosition(0), toRight: true, untilRepeat: true);
        Assert.Contains(right, p => p.Offset == rule);
        Assert.Equal(layout.GetLineLeft(layout.GetLineIndex(hebrew)), right[right.FindIndex(p => p.Offset == rule) + 1]);
        Assert.Equal(new TextPosition(rule), layout.MoveVisually(new TextPosition(hebrew), toRight: true));

        // Left from its start reads on into it; left off its end goes on to the image after it.
        Assert.InRange(layout.MoveVisually(new TextPosition(hebrew), toRight: false).Offset, hebrew + 1, hebrewEnd);
        var last = layout.GetLineIndex(hebrewEnd);
        Assert.Equal(new TextPosition(document.BlockStart(4) + 1), layout.MoveVisually(layout.GetLineLeft(last), toRight: false));

        // From the end, left through the table and the wrapped paragraph to the image and into the Hebrew.
        var left = WalkVisually(layout, new TextPosition(document.Text.Length - 1), toRight: false, untilRepeat: true);
        Assert.Contains(left, p => p.Offset == document.BlockStart(4));
        Assert.Contains(left, p => p.Offset >= hebrew && p.Offset <= hebrewEnd);
    }

    /// <param name="untilRepeat">Whether to stop at a position met before, rather than fail: across text of both directions the way on can lead back.</param>
    private static List<TextPosition> WalkVisually(FlowDocumentLayout layout, TextPosition from, bool toRight, bool untilRepeat = false)
    {
        var stops = new List<TextPosition> { from };
        for (var i = 0; i < 10_000; i++)
        {
            var next = layout.MoveVisually(stops[^1], toRight);
            if (next == stops[^1]) return stops;
            if (stops.Contains(next))
            {
                Assert.True(untilRepeat, $"Moving {(toRight ? "right" : "left")} from {stops[^1]} came back to {next}.");
                return stops;
            }
            stops.Add(next);
        }
        throw new InvalidOperationException("The walk didn't end.");
    }

    [Fact]
    public void A_line_s_end_sticks_to_it_where_text_wraps_without_a_space_and_its_ends_and_hits_are_on_it()
    {
        var layout = Layout(Mixed());
        var block = layout.Document.BlockStart(5);
        var first = layout.GetLineIndex(block);
        var last = layout.GetLineIndex(block + s_cjk.Length);
        Assert.True(last > first, "The paragraph should wrap.");
        for (var line = first; line < last; line++)
        {
            var end = layout.GetLineEnd(line);
            var next = layout.GetLineStart(line + 1);
            // Nothing parts the lines: one offset is both the end of one and the start of the next.
            Assert.Equal(next.Offset, end.Offset);
            Assert.Equal(CaretAffinity.Upstream, end.Affinity);
            Assert.Equal(line, layout.GetLineIndex(end));
            Assert.Equal(line + 1, layout.GetLineIndex(next));
            Assert.Equal(line + 1, layout.GetLineIndex(end.Offset));
            var bounds = layout.GetLineBounds(line);
            var caret = layout.GetCaretBounds(end);
            Assert.InRange(caret.Y + (caret.Height / 2), bounds.Top, bounds.Bottom);
        }

        for (var line = 0; line < layout.LineCount; line++)
        {
            var bounds = layout.GetLineBounds(line);
            var start = layout.GetLineStart(line);
            Assert.Equal(line, layout.GetLineIndex(start));
            Assert.Equal(line, layout.GetLineIndex(layout.GetLineEnd(line)));
            Assert.Equal(line, layout.GetLineIndex(layout.HitTestLine(line, bounds.X + (bounds.Width / 2))));
            Assert.Equal(line, layout.GetLineIndex(layout.GetLineLeft(line)));
            Assert.Equal(line, layout.GetLineIndex(layout.GetLineRight(line)));
        }
    }
}
