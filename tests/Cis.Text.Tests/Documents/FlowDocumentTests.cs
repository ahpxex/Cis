using Cis.Graphics;
using Cis.Rendering.Software;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Documents of blocks, and their layout: what a document reads as (the offsets positions are kept in), the flow of
/// its blocks, pages cut from it (checked over random documents and page heights for each line set exactly once,
/// pages that keep lines and headings together, and progress on pages shorter than a line), positions and hit tests
/// that agree in the flow and on pages, and drawing.
/// </summary>
public sealed class FlowDocumentTests
{
    private const float Tolerance = 0.01f;

    private static readonly FlowSettings s_settings = new() { Size = 16, LineHeight = 1.5f };
    private static readonly SpanStyle s_bold = new(Weight: 700);
    private static readonly SpanStyle s_link = new(Paint: 1, Decoration: TextDecoration.Underline);
    private static readonly ImageSource s_picture = new("images/plate.png", 400, 300, "A plate");
    private static readonly ImageSource s_initial = new("images/w.png", 30, 30, "W");

    private static FlowDocumentLayout Layout(FlowDocument document, float width = 300, float pageHeight = 400, FlowSettings? settings = null) =>
        new(document, LayoutFonts.Library, settings ?? s_settings, width, pageHeight);

    private static FlowDocument Sample() => new(
    [
        new TextBlock("Chapter One", role: BlockRole.Heading, headingLevel: 1, scale: 1.6f, alignment: TextAlignment.Center,
            spans: [new Span(0, s_bold)], spacing: new BlockSpacing(Above: 2, Below: 1, PageBreakBefore: true, KeepWithNext: true)),
        new TextBlock("It is a truth universally acknowledged, that a single man in possession of a good fortune, must be in want of a wife.",
            spans: [new Span(0, SpanStyle.Plain), new Span(8, s_link), new Span(13, SpanStyle.Plain)], spacing: new BlockSpacing(Below: 0.5f)),
        new TextBlock("￼hen however little known the feelings or views of such a man may be on his first entering a neighbourhood.",
            images: [new InlineImage(0, s_initial)], firstLineIndent: 1.5f, spacing: new BlockSpacing(Above: 0.5f, Below: 0.5f)),
        new TextBlock("A list item, set in from the edge.", role: BlockRole.ListItem, marker: "1.", spacing: new BlockSpacing(Left: 2)),
        new ImageBlock(s_picture, new BlockSpacing(Above: 1, Below: 1)),
        new RuleBlock(0.3f, new BlockSpacing(Above: 1, Below: 1)),
        new TableBlock([[new TextBlock("Frontispiece"), new TextBlock("iv")], [new TextBlock("Title-page"), new TextBlock("v")]]),
    ], "en");

    [Fact]
    public void A_document_reads_as_its_blocks_text_each_ending_a_line_and_offsets_find_their_blocks()
    {
        var document = Sample();
        var expected = "Chapter One\n" +
            "It is a truth universally acknowledged, that a single man in possession of a good fortune, must be in want of a wife.\n" +
            "￼hen however little known the feelings or views of such a man may be on his first entering a neighbourhood.\n" +
            "A list item, set in from the edge.\n" + // The marker isn't text.
            "￼\n" +
            "\n" +
            "Frontispiece\tiv\nTitle-page\tv\n";
        Assert.Equal(expected, document.Text);
        Assert.Equal(0, document.BlockStart(0));
        Assert.Equal(12, document.BlockStart(1));
        Assert.Equal(expected.Length, document.BlockStart(document.Blocks.Length));
        for (var b = 0; b < document.Blocks.Length; b++)
        {
            Assert.Equal(b, document.BlockAt(document.BlockStart(b)));
            // The line feed ending a block is in it.
            Assert.Equal(b, document.BlockAt(document.BlockStart(b + 1) - 1));
        }
        Assert.Equal(document.Blocks.Length - 1, document.BlockAt(expected.Length));
        var table = (TableBlock)document.Blocks[6];
        Assert.Equal("Title-page", document.Text.Substring(document.BlockStart(6) + table.CellStart(1, 0), 10));
    }

    [Fact]
    public void Each_placeholder_finds_the_image_it_stands_for_wherever_it_is()
    {
        var plate = new ImageSource("images/seal.png", 20, 20, "A seal");
        var document = new FlowDocument(
        [
            new TextBlock("￼hen", images: [new InlineImage(0, s_initial)]),
            new ImageBlock(s_picture),
            new TableBlock([[new TextBlock("Seal"), new TextBlock("of ￼", images: [new InlineImage(3, plate)])]]),
        ], "en");
        Assert.Same(s_initial, document.ImageAt(0));
        Assert.Same(s_picture, document.ImageAt(document.BlockStart(1)));
        Assert.Same(plate, document.ImageAt(document.Text.IndexOf("of ￼", StringComparison.Ordinal) + 3));
        // Text, a block's line feed and the end have none.
        Assert.Null(document.ImageAt(1));
        Assert.Null(document.ImageAt(document.BlockStart(1) - 1));
        Assert.Null(document.ImageAt(document.Text.Length));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.ImageAt(document.Text.Length + 1));
    }

    [Fact]
    public void Blocks_refuse_text_that_would_make_offsets_ambiguous()
    {
        Assert.Throws<ArgumentException>(() => new TextBlock("Two\nlines"));
        Assert.Throws<ArgumentException>(() => new TextBlock("A stray ￼"));
        Assert.Throws<ArgumentException>(() => new TextBlock("No image here", images: [new InlineImage(0, s_initial)]));
        Assert.Throws<ArgumentException>(() => new TableBlock([[new TextBlock("a\tb")]]));
        Assert.Throws<ArgumentException>(() => new TextBlock("Spans", spans: [new Span(2, SpanStyle.Plain)]));
        Assert.Throws<ArgumentException>(() => new TextBlock("Spans", spans: [new Span(0, SpanStyle.Plain), new Span(0, s_bold)]));
        Assert.Throws<ArgumentException>(() => new TextBlock("Paint", spans: [new Span(0, new SpanStyle(Paint: -1))]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextBlock("Heading", role: BlockRole.Heading));
        Assert.Throws<ArgumentException>(() => new ImageBlock(new ImageSource("x", 0, 10)));
        Assert.Throws<ArgumentException>(() => new TextBlock("x", spacing: new BlockSpacing(Above: -1)));
    }

    [Fact]
    public void Blocks_flow_one_under_another_with_the_larger_of_the_spaces_between_them()
    {
        var layout = Layout(new FlowDocument(
        [
            new TextBlock("First", spacing: new BlockSpacing(Below: 1)),
            new TextBlock("Second", spacing: new BlockSpacing(Above: 2, Left: 1, Right: 1)),
            new ImageBlock(s_picture, new BlockSpacing(Above: 0.5f)),
        ]), width: 200, pageHeight: 120);
        var first = layout.GetBlockBounds(0);
        var second = layout.GetBlockBounds(1);
        Assert.Equal(0, first.Y);
        Assert.Equal(first.Bottom + 32, second.Y, Tolerance); // 2 em: the larger.
        Assert.Equal(new Rect(16, second.Y, 168, second.Height), second);
        // An image as wide as its pixels at most and no taller than a page, keeping its shape.
        var image = layout.GetBlockBounds(2);
        Assert.Equal(120, image.Height, Tolerance);
        Assert.Equal(layout.Height, image.Bottom, Tolerance);
        layout.PageHeight = 1000;
        Assert.Equal(150, layout.GetBlockBounds(2).Height, Tolerance); // 200 wide, then.
    }

    public static TheoryData<int> Seeds { get; } = new(Enumerable.Range(0, 12));

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Pages_set_every_line_once_in_order_and_keep_lines_and_headings_together(int seed)
    {
        var random = new Random(seed);
        for (var round = 0; round < 25; round++)
        {
            var document = RandomDocument(random);
            float[] heights = [10, 37, 90, 200, 480];
            var layout = Layout(document, width: 120 + random.Next(300), pageHeight: heights[random.Next(heights.Length)]);
            var pages = layout.Pages;
            Assert.NotEmpty(pages);

            // Every piece of every block, once, in order.
            var expected = new List<(int Block, int Piece)>();
            for (var b = 0; b < document.Blocks.Length; b++)
            {
                for (var p = 0; p < PieceCount(layout, b); p++) expected.Add((b, p));
            }
            var actual = new List<(int, int)>();
            for (var i = 0; i < pages.Length; i++)
            {
                var page = pages[i];
                Assert.Equal(i, page.Index);
                if (document.Blocks.Length > 0) Assert.NotEmpty(page.Slices);
                foreach (var slice in page.Slices)
                {
                    Assert.True(slice.Count > 0);
                    for (var p = slice.First; p < slice.First + slice.Count; p++) actual.Add((slice.Block, p));
                }
                // On the page, below what came before; and within it, unless one piece taller than the page is alone on it.
                var bottom = 0f;
                foreach (var slice in page.Slices)
                {
                    Assert.True(slice.PageTop >= bottom - Tolerance);
                    bottom = slice.PageTop + slice.FlowBottom - slice.FlowTop;
                }
                Assert.True(page.Slices.IsEmpty || page.Slices[0].PageTop == 0);
                var alone = page.Slices.Length == 1 && page.Slices[0].Count == 1;
                Assert.True(alone || bottom <= layout.PageHeight + Tolerance, $"Page {i} runs {bottom} down a page {layout.PageHeight} tall.");
                if (i > 0) Assert.True(page.Start >= pages[i - 1].Start);
            }
            Assert.Equal(expected, actual);
            CheckKeeping(layout, document, pages);
        }
    }

    /// <summary>With room for a few lines a page, paragraphs don't leave one line alone, nor headings their text.</summary>
    private static void CheckKeeping(FlowDocumentLayout layout, FlowDocument document, System.Collections.Immutable.ImmutableArray<FlowPage> pages)
    {
        for (var i = 0; i < pages.Length - 1; i++)
        {
            var last = pages[i].Slices[^1];
            var next = pages[i + 1].Slices[0];
            var block = document.Blocks[last.Block];
            var roomy = layout.PageHeight >= 200;
            if (!roomy) continue;
            if (block is TextBlock && last.Block == next.Block)
            {
                var lines = PieceCount(layout, last.Block);
                if (lines >= 4)
                {
                    Assert.True(last.First + last.Count >= 2, $"Page {i} ends with one line of block {last.Block}.");
                    Assert.True(lines - next.First >= 2, $"Page {i + 1} starts with the last line of block {last.Block}.");
                }
            }
            // A heading ending a page apart from what follows: wrong, unless it started the page too (moving it gains
            // nothing), what follows starts a page of its own, or the two don't fit on a page together.
            if (block.Spacing.KeepWithNext && last.Block + 1 < document.Blocks.Length && last.First + last.Count == PieceCount(layout, last.Block) &&
                pages[i].Slices.Length > 1 && !document.Blocks[last.Block + 1].Spacing.PageBreakBefore &&
                next.FlowTop + Math.Min(next.FlowBottom - next.FlowTop, 2 * 16 * 1.5f * 1.4f) - last.FlowTop <= layout.PageHeight)
            {
                Assert.Fail($"Page {i} ends with heading {last.Block}, apart from what follows it.");
            }
        }
    }

    private static int PieceCount(FlowDocumentLayout layout, int block)
    {
        // The pages' slices say how many pieces a block has: the last slice of a block ends at its last piece.
        var count = 0;
        foreach (var page in layout.Pages)
        {
            foreach (var slice in page.Slices)
            {
                if (slice.Block == block) count = Math.Max(count, slice.First + slice.Count);
            }
        }
        return count;
    }

    private static readonly string[] s_words =
    [
        "the", "house", "of", "Mr.", "Bennet", "was", "at", "Longbourn,", "acknowledged", "universally", "汉字排版", "עברית",
        "neighbourhood", "a", "fortune.", "supercalifragilistic",
    ];

    private static FlowDocument RandomDocument(Random random)
    {
        var blocks = new List<Block>();
        var count = random.Next(0, 14);
        for (var i = 0; i < count; i++)
        {
            switch (random.Next(10))
            {
                case 0:
                    blocks.Add(new TextBlock(Words(random, 1, 5), role: BlockRole.Heading, headingLevel: 2, scale: 1.4f,
                        spacing: new BlockSpacing(Above: 1.5f, Below: 0.5f, PageBreakBefore: random.Next(3) == 0, KeepWithNext: true)));
                    break;
                case 1:
                    blocks.Add(new ImageBlock(new ImageSource("i", random.Next(1, 900), random.Next(1, 900)), new BlockSpacing(Above: 1, Below: 1)));
                    break;
                case 2:
                    blocks.Add(new RuleBlock(spacing: new BlockSpacing(Above: 1, Below: 1)));
                    break;
                case 3:
                    blocks.Add(new TableBlock(Enumerable.Range(0, random.Next(1, 6)).Select(_ =>
                        Enumerable.Range(0, random.Next(1, 4)).Select(_ => new TextBlock(Words(random, 1, 6))))));
                    break;
                default:
                    blocks.Add(new TextBlock(Words(random, 1, 120), firstLineIndent: random.Next(2), marker: random.Next(5) == 0 ? "•" : null,
                        spacing: new BlockSpacing(Below: random.Next(2), Left: random.Next(3))));
                    break;
            }
        }
        return new FlowDocument(blocks, "en");
    }

    private static string Words(Random random, int min, int max) =>
        string.Join(' ', Enumerable.Range(0, random.Next(min, max)).Select(_ => s_words[random.Next(s_words.Length)]));

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Lines_cover_the_text_end_to_end_and_offsets_and_heights_find_theirs(int seed)
    {
        var random = new Random(seed);
        for (var round = 0; round < 25; round++)
        {
            var document = RandomDocument(random);
            var layout = Layout(document, width: 120 + random.Next(300), pageHeight: 300);
            var text = document.Text;
            var lines = layout.LineCount;
            Assert.True(lines >= 1);
            var expectedLines = 0;
            for (var b = 0; b < document.Blocks.Length; b++) expectedLines += PieceCount(layout, b);
            Assert.Equal(Math.Max(1, expectedLines), lines);

            var end = 0;
            var bottom = 0f;
            for (var line = 0; line < lines; line++)
            {
                var (start, stop) = layout.GetLineRange(line);
                Assert.Equal(end, start);
                Assert.True(stop >= start);
                end = stop;
                for (var offset = start; offset < stop; offset++) Assert.Equal(line, layout.GetLineIndex(offset));
                var bounds = layout.GetLineBounds(line);
                Assert.True(bounds.Top >= bottom - Tolerance, $"Line {line} starts at {bounds.Top}, above the one before, which ends at {bottom}.");
                bottom = bounds.Bottom;
                if (bounds.Height > 0) Assert.Equal(line, layout.GetLineAt(bounds.Top + (bounds.Height / 2)));
            }
            Assert.Equal(text.Length, end);
            Assert.Equal(lines - 1, layout.GetLineIndex(text.Length));
            Assert.Equal(lines - 1, layout.GetLineAt(layout.Height + 100));
            Assert.Equal(0, layout.GetLineAt(-5));

            // A word holds the offset it was found at, within the block.
            for (var i = 0; i < 20 && text.Length > 0; i++)
            {
                var offset = random.Next(text.Length);
                var (start, stop) = layout.GetWordRange(offset);
                var block = document.BlockAt(offset);
                Assert.InRange(start, document.BlockStart(block), offset);
                Assert.InRange(stop, start, document.BlockStart(block + 1) - 1);
                if (text[offset] is not ('\n' or '\t' or ' ' or '\uFFFC') && document.Blocks[block] is not RuleBlock) Assert.True(stop > offset);
            }
        }
    }

    [Fact]
    public void A_double_click_finds_a_word_and_a_picture_whole()
    {
        var document = new FlowDocument([new TextBlock("It is a truth universally acknowledged"), new ImageBlock(s_picture), new RuleBlock()], "en");
        var layout = Layout(document);
        string Word(int offset)
        {
            var (start, end) = layout.GetWordRange(offset);
            return document.Text[start..end];
        }
        Assert.Equal("a", Word(6));
        Assert.Equal("truth", Word(10));
        Assert.Equal("acknowledged", Word(document.BlockStart(1) - 2));
        var picture = document.BlockStart(1);
        Assert.Equal((picture, picture + 1), layout.GetWordRange(picture));
        var rule = document.BlockStart(2);
        Assert.Equal((rule, rule), layout.GetWordRange(rule));
    }

    [Fact]
    public void A_document_without_blocks_has_one_empty_line()
    {
        var layout = Layout(new FlowDocument([], "en"));
        Assert.Equal(1, layout.LineCount);
        Assert.Equal((0, 0), layout.GetLineRange(0));
        Assert.Equal(0, layout.GetLineIndex(0));
        Assert.Equal(0, layout.GetLineAt(10));
        Assert.Equal((0, 0), layout.GetWordRange(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => layout.GetLineRange(1));
    }

    [Fact]
    public void The_character_at_the_middle_of_each_characters_bounds_is_it_and_space_with_no_text_is_none()
    {
        var document = Sample();
        var layout = Layout(document, width: 260, pageHeight: 160);
        var text = document.Text;
        var bounds = new List<Rect>();
        var checkedAny = false;
        for (var offset = 0; offset < text.Length; offset++)
        {
            // Characters drawn alone: not line feeds or tabs (which end a block, a row or a cell), nor the second half of a pair.
            if (text[offset] is '\n' or '\t' or ' ' or '\u2028' || char.IsLowSurrogate(text[offset])) continue;
            bounds.Clear();
            layout.GetSelectionBounds(offset, offset + (char.IsHighSurrogate(text[offset]) ? 2 : 1), bounds);
            if (bounds.Count != 1 || bounds[0].Width < 1) continue;
            var middle = new Point(bounds[0].X + (bounds[0].Width / 2), bounds[0].Y + (bounds[0].Height / 2));
            Assert.Equal(offset, layout.GetCharacterAt(middle));
            var page = layout.Pages[layout.PageOf(offset)];
            var onPage = new List<Rect>();
            layout.GetSelectionBounds(page, offset, offset + 1, onPage);
            Assert.Equal(offset, layout.GetCharacterAt(page, new Point(onPage[0].X + (onPage[0].Width / 2), onPage[0].Y + (onPage[0].Height / 2))));
            checkedAny = true;
        }
        Assert.True(checkedAny);
        Assert.Equal(-1, layout.GetCharacterAt(new Point(-1, 5)));
        Assert.Equal(-1, layout.GetCharacterAt(new Point(261, 5)));
        Assert.Equal(-1, layout.GetCharacterAt(new Point(5, layout.Height + 1)));
        Assert.Equal(-1, layout.GetCharacterAt(layout.Pages[0], new Point(5, layout.PageHeight + 1)));
        // A rule is no text.
        var rule = document.BlockStart(document.Blocks.IndexOf(document.Blocks.First(block => block is RuleBlock)));
        var ruleBounds = layout.GetCaretBounds(rule);
        Assert.Equal(-1, layout.GetCharacterAt(new Point(130, ruleBounds.Y + (ruleBounds.Height / 2))));
    }

    [Fact]
    public void Positions_in_the_flow_and_on_pages_agree_and_a_hit_on_a_caret_finds_its_offset()
    {
        var document = Sample();
        var layout = Layout(document, width: 260, pageHeight: 160, settings: s_settings with { Justify = true, Hyphenate = true });
        var text = document.Text;
        for (var offset = 0; offset < text.Length; offset++)
        {
            var block = document.BlockAt(offset);
            var local = offset - document.BlockStart(block);
            // Text positions: not a block's ending line feed, an image's far side or a rule, which share a caret with another offset.
            if (document.Blocks[block] is not TextBlock textBlock || local >= textBlock.Text.Length) continue;
            if (offset > 0 && text[offset - 1] == '￼') continue;
            var caret = layout.GetCaretBounds(offset);
            var hit = layout.HitTest(new Point(caret.X + 0.3f, caret.Y + (caret.Height / 2)));
            Assert.True(hit == offset || IsSameCaret(layout, hit, offset), $"A hit on the caret at {offset} found {hit}.");

            var page = layout.Pages[layout.PageOf(offset)];
            var onPage = layout.GetCaretBounds(page, offset);
            Assert.NotNull(onPage);
            var pageHit = layout.HitTest(page, new Point(onPage.Value.X + 0.3f, onPage.Value.Y + (onPage.Value.Height / 2)));
            Assert.True(pageHit == offset || IsSameCaret(layout, pageHit, offset), $"A hit on page {page.Index} at {offset} found {pageHit}.");
        }

        // A selection over everything covers something on every page.
        foreach (var page in layout.Pages)
        {
            var bounds = new List<Rect>();
            layout.GetSelectionBounds(page, 0, text.Length, bounds);
            Assert.NotEmpty(bounds);
            Assert.All(bounds, rect => Assert.InRange(rect.Bottom, 0, layout.PageHeight + 40));
        }
    }

    /// <summary>Offsets at a line's end and the next line's start draw their carets at different places but are both right.</summary>
    private static bool IsSameCaret(FlowDocumentLayout layout, int a, int b) =>
        Math.Abs(a - b) == 1 && Math.Abs(layout.GetCaretBounds(a).Y - layout.GetCaretBounds(b).Y) > Tolerance;

    [Fact]
    public void Hyphenating_breaks_words_in_paragraphs_and_list_items_and_leaves_the_other_blocks_whole()
    {
        const string Words = "Characteristically incomprehensible extraordinarily";
        var document = new FlowDocument(
        [
            new TextBlock(Words, role: BlockRole.Heading, headingLevel: 2),
            new TextBlock(Words),
            new TextBlock(Words, role: BlockRole.ListItem, marker: "\u2022", spacing: new BlockSpacing(Left: 1)),
            new TextBlock(Words, role: BlockRole.Caption),
            new TextBlock(Words, role: BlockRole.Preformatted),
        ], "en");

        // Which blocks have a line that ends inside a word, which is where a hyphen is drawn, at any of widths where every
        // word fits on a line.
        bool[] Hyphenated(FlowSettings settings)
        {
            var text = document.Text;
            var blocks = new bool[document.Blocks.Length];
            for (var width = 170; width <= 330; width += 8)
            {
                var layout = Layout(document, width: width, settings: settings);
                for (var line = 0; line < layout.LineCount; line++)
                {
                    var (_, end) = layout.GetLineRange(line);
                    if (end < text.Length && char.IsLetter(text[end - 1]) && char.IsLetter(text[end])) blocks[document.BlockAt(end)] = true;
                }
            }
            return blocks;
        }

        Assert.Equal([false, true, true, false, false], Hyphenated(s_settings with { Hyphenate = true }));
        Assert.Equal([false, false, false, false, false], Hyphenated(s_settings));
    }

    [Fact]
    public void A_narrower_column_breaks_lines_again_and_pages_follow()
    {
        var document = new FlowDocument(Enumerable.Range(0, 30).Select(i =>
            new TextBlock(string.Join(' ', Enumerable.Repeat($"Paragraph {i} of a chapter, long enough to wrap.", 4)))), "en");
        var layout = Layout(document, width: 400, pageHeight: 300);
        layout.Prepare();
        var wide = layout.Pages.Length;
        var start = layout.Pages[^1].Start;
        layout.Width = 200;
        Assert.True(layout.Pages.Length > wide);
        // The text at a page's start is where reading resumes: it's on the page PageOf finds after the change.
        var page = layout.Pages[layout.PageOf(start)];
        Assert.True(page.Start <= start);
        Assert.True(page.Index == layout.Pages.Length - 1 || layout.Pages[page.Index + 1].Start > start);
    }

    [Fact]
    public void A_page_draws_its_slices_of_the_flow()
    {
        const int Width = 300, Height = 420;
        var layout = Layout(Sample(), width: 260, pageHeight: 400, settings: s_settings with { Justify = true });
        var page = layout.Pages[0];
        var images = new Dictionary<string, Bitmap>
        {
            ["images/w.png"] = Bitmap.Create(30, 30, 0, static (pixels, _) =>
        {
            for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (40, 70, 140, 255);
        })
        };
        var paint = new FlowPaint([Colors.Black, new Color(0f, 0.35f, 0.8f)], new Color(0.6f, 0.6f, 0.6f), new Color(0.88f, 0.88f, 0.86f),
            (source, _) => images.GetValueOrDefault(source.Source));
        using var renderer = new SoftwareRenderer();
        var scene = TestScenes.Record(context =>
        {
            layout.DrawPage(context, new Point(20, 10), page, paint);
            layout.FinishDrawing(context);
        }, Colors.White);
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(Width, Height), 1, null));
        Snapshot.Match(renderer.Pixels, Width, Height, "flow-page");
    }

    [Fact]
    public void An_image_in_a_table_cell_is_set_in_its_line_no_wider_than_the_cell_and_drawn()
    {
        var wide = new ImageSource("plate.png", 900, 300, "A plate");
        var document = new FlowDocument(
        [
            new TableBlock([[new TextBlock("Plate"), new TextBlock("\uFFFC", images: [new InlineImage(0, wide)])]]),
        ], "en");
        var layout = Layout(document, width: 260, pageHeight: 400);
        var image = new List<Rect>();
        var cellStart = ((TableBlock)document.Blocks[0]).CellStart(0, 1);
        layout.GetSelectionBounds(cellStart, cellStart + 1, image);
        var bounds = Assert.Single(image);
        Assert.True(bounds.Right <= 260 + 0.01f, $"The image reaches {bounds.Right}, past the column.");
        // Scaled down to the cell, its line as tall as it is at that size (the selection covers the line).
        Assert.InRange(bounds.Width, 100, 260);
        Assert.True(bounds.Height >= (bounds.Width / 3) - 0.01f);
        Assert.Equal(cellStart, layout.GetCharacterAt(new Point(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2))));

        var asked = new List<(ImageSource Source, Size Size)>();
        var paint = new FlowPaint([Colors.Black], Colors.Gray, new Color(0.9f, 0.9f, 0.9f), (source, size) =>
        {
            asked.Add((source, size));
            return null;
        });
        TestScenes.Record(context =>
        {
            layout.DrawPage(context, default, layout.Pages[0], paint);
            layout.FinishDrawing(context);
        }, Colors.White);
        // Asked for at the size it is drawn: scaled down to the cell, in its own proportions.
        var (source, size) = Assert.Single(asked);
        Assert.Equal(wide, source);
        Assert.Equal(bounds.Width, size.Width, 0.01f);
        Assert.Equal(size.Width * wide.PixelHeight / wide.PixelWidth, size.Height, 0.01f);
    }

    [Fact]
    public void Drawing_the_flow_again_allocates_nothing()
    {
        var layout = Layout(Sample(), width: 260, pageHeight: 400);
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        var scene = new Scene();
        var paint = new FlowPaint([Colors.Black, Colors.Blue], Colors.Gray, new Color(0.9f, 0.9f, 0.9f), static (_, _) => null);
        var selection = new List<Rect>();
        void Frame(float top)
        {
            recycler.NextFrame();
            layout.Draw(context, default, top, top + 300, paint);
            layout.DrawPage(context, new Point(300, 0), layout.Pages[0], paint);
            layout.FinishDrawing(context);
            context.FinishScene(scene, Colors.White);
            // The selection on a page, all the text selected: only the page's part of it is looked at.
            selection.Clear();
            layout.GetSelectionBounds(layout.Pages[0], 0, layout.Document.Text.Length, selection);
        }
        for (var i = 0; i < 3; i++) Frame(i * 40);
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 3; i++) Frame(i * 40);
        }));
    }
}
