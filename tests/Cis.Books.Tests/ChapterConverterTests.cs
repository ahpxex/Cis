using Cis.Books.Epub;
using Cis.Books.Reading;
using Cis.Graphics;
using Cis.Text;
using Path = System.IO.Path;

namespace Cis.Books.Tests;

/// <summary>
/// Converts small chapters, written as a publisher would, and checks the document each becomes: its text (which
/// positions in it are offsets into), its blocks and their styles, where its ids land and what its links are.
/// </summary>
public sealed class ChapterConverterTests
{
    private const string ChapterPath = "OEBPS/text/chapter1.xhtml";
    private const string ImagePath = "OEBPS/images/a.png";

    [Fact]
    public void Space_between_inline_elements_is_kept_as_one_and_trailing_space_is_dropped()
    {
        var chapter = Convert("""<p>  <i>a</i>   <b>b</b> <span>  </span> </p>""");
        var block = Assert.IsType<TextBlock>(Assert.Single(chapter.Document.Blocks));
        Assert.Equal("a b", block.Text);
        // The space between is in the style before it, and the next style starts at the "b".
        Assert.Equal([0, 2], block.Spans.Select(span => span.Start));
        Assert.True(block.Spans[0].Style.Italic);
        Assert.Equal(700, block.Spans[1].Style.Weight);
    }

    [Fact]
    public void Inline_elements_with_no_text_leave_no_span()
    {
        var chapter = Convert("""<p>Hello <i></i>world<b> </b><em/></p><p>a<b>b</b><i> </i></p>""");
        var first = Assert.IsType<TextBlock>(chapter.Document.Blocks[0]);
        Assert.Equal("Hello world", first.Text);
        Assert.Empty(first.Spans);
        var second = Assert.IsType<TextBlock>(chapter.Document.Blocks[1]);
        Assert.Equal("ab", second.Text);
        Assert.Equal([0, 1], second.Spans.Select(span => span.Start));
        Assert.Equal(SpanStyle.Plain, second.Spans[0].Style);
    }

    [Fact]
    public void Text_beside_blocks_in_a_block_is_a_block_of_its_own_and_space_between_blocks_is_none()
    {
        var chapter = Convert("""
            <div>Before<p>Inside</p>After</div>
            <div>
              <p>Alone</p>
            </div>
            """);
        Assert.Equal("Before\nInside\nAfter\nAlone\n", chapter.Document.Text);
        // A paragraph's margins (1em) are the space above it and above what follows it.
        Assert.Equal([0f, 1f, 1f, 1f], chapter.Document.Blocks.Select(block => block.Spacing.Above));
        Assert.All(chapter.Document.Blocks, block => Assert.Equal(0, block.Spacing.Below));
    }

    [Fact]
    public void Margins_collapse_into_the_largest_and_paddings_add_to_them()
    {
        var chapter = Convert(
            """<p>a</p><div class="box"><p>b</p></div><p class="far">c</p>""",
            "<style>.box { margin-top: 2em; padding-top: 0.5em } .far { margin-top: 3em }</style>");
        // a: its own margin; b: the box's margin and the paragraph's collapse into 2em, then the box's padding and
        // the paragraph's margin, which the padding keeps apart; c: 3em beats the 1em before it.
        Assert.Equal([1f, 2.5f + 1, 3f], chapter.Document.Blocks.Select(block => block.Spacing.Above));
    }

    [Fact]
    public void Headings_lists_and_preformatted_text_have_their_roles()
    {
        var chapter = Convert("""
            <h2>Title</h2>
            <p>Body</p>
            <pre>
            line one
              indented&#9;x
            </pre>
            <figure><img src="../images/a.png"/><figcaption>A caption</figcaption></figure>
            """, files: Png());
        var heading = Assert.IsType<TextBlock>(chapter.Document.Blocks[0]);
        Assert.Equal((BlockRole.Heading, 2, 1.5f, true), (heading.Role, heading.HeadingLevel, heading.Scale, heading.Spacing.KeepWithNext));
        var body = Assert.IsType<TextBlock>(chapter.Document.Blocks[1]);
        Assert.Equal((BlockRole.Paragraph, 1f, false), (body.Role, body.Scale, body.Spacing.KeepWithNext));
        // A preformatted block keeps its spaces, tabs and line breaks, but the line feed it starts with and the one it ends with.
        var pre = Assert.IsType<TextBlock>(chapter.Document.Blocks[2]);
        Assert.Equal(BlockRole.Preformatted, pre.Role);
        Assert.Equal("line one\u2028  indented\tx", pre.Text);
        Assert.Equal(FontRole.Monospace, Assert.Single(pre.Spans).Style.Font);
        Assert.IsType<ImageBlock>(chapter.Document.Blocks[3]);
        var caption = Assert.IsType<TextBlock>(chapter.Document.Blocks[4]);
        Assert.Equal((BlockRole.Caption, "A caption"), (caption.Role, caption.Text));
    }

    [Fact]
    public void List_items_take_markers_their_lists_number_and_their_later_blocks_are_paragraphs()
    {
        var chapter = Convert("""
            <ol start="3"><li>three</li><li>four</li><li value="10">ten</li><li>eleven</li></ol>
            <ul><li>disc<ul><li>circle</li></ul></li></ul>
            <ol type="i" reversed=""><li>two</li><li>one</li></ol>
            <ol style="list-style-type: upper-alpha"><li>A</li></ol>
            <ul><li><p>first</p><p>second</p></li></ul>
            """);
        var blocks = chapter.Document.Blocks.Cast<TextBlock>().ToList();
        Assert.Equal(
            [("three", "3."), ("four", "4."), ("ten", "10."), ("eleven", "11."), ("disc", "•"), ("circle", "◦"), ("two", "ii."), ("one", "i."), ("A", "A."), ("first", "•"), ("second", null)],
            blocks.Select(block => (block.Text, block.Marker)));
        Assert.Equal(BlockRole.ListItem, blocks[0].Role);
        Assert.Equal(BlockRole.Paragraph, blocks[^1].Role);
        // A list is set in by its padding (40px, 2.5em), and a list in it by its own as well.
        Assert.Equal(2.5f, blocks[4].Spacing.Left);
        Assert.Equal(5f, blocks[5].Spacing.Left);
    }

    [Fact]
    public void Line_breaks_break_lines_and_one_that_ends_a_block_makes_no_line()
    {
        var chapter = Convert("""<p>a<br/> b<br/></p><p><br/></p><p>c</p><hr/><hr style="width: 50%"/>""");
        Assert.Equal("a\u2028b\nc\n\n\n", chapter.Document.Text);
        Assert.Equal([1f, 0.5f], chapter.Document.Blocks.OfType<RuleBlock>().Select(rule => rule.Width));
    }

    [Fact]
    public void Characters_the_layout_reserves_and_controls_are_cleaned()
    {
        var chapter = Convert("""<p>a&#xFFFC;b&#x2029;c&#x9F;d</p><p>e<img src="../images/a.png"/>&#x301;f</p><table><tr><td><pre>g&#9;h</pre></td></tr></table>""", files: Png());
        var first = Assert.IsType<TextBlock>(chapter.Document.Blocks[0]);
        Assert.Equal("a\uFFFDb\u2028cd", first.Text);
        // A combining mark after an image has nothing to go on.
        var second = Assert.IsType<TextBlock>(chapter.Document.Blocks[1]);
        Assert.Equal("e\uFFFCf", second.Text);
        // A tab in a cell would end it.
        var table = Assert.IsType<TableBlock>(chapter.Document.Blocks[2]);
        Assert.Equal("g h", table.Rows[0][0].Text);
    }

    [Fact]
    public void Ids_land_where_their_elements_text_starts_and_empty_ones_on_the_next_block()
    {
        var chapter = Convert("""
            <h1 id="top">Title</h1>
            <p>One <span id="mid">two</span> <a name="named">three</a></p>
            <p><a id="empty"></a></p>
            <div id="hidden" style="display: none"><p id="inside">gone</p></div>
            <p id="top">Again</p>
            <p>End<a id="end"/></p>
            <div id="tail"></div>
            """);
        var text = chapter.Document.Text;
        Assert.Equal("Title\nOne two three\nAgain\nEnd\n", text);
        Assert.Equal(0, chapter.OffsetOf("top"));
        Assert.Equal("two", text.Substring(chapter.OffsetOf("mid")!.Value, 3));
        Assert.Equal("three", text.Substring(chapter.OffsetOf("named")!.Value, 5));
        // An element with no text, or one not shown, lands on the start of what comes next.
        var again = chapter.Document.BlockStart(2);
        Assert.Equal(again, chapter.OffsetOf("empty"));
        Assert.Equal(again, chapter.OffsetOf("hidden"));
        Assert.Equal(again, chapter.OffsetOf("inside"));
        // At the end of a block's text, its line feed; past the last block, the end.
        Assert.Equal(text.IndexOf("End", StringComparison.Ordinal) + 3, chapter.OffsetOf("end"));
        Assert.Equal(text.Length, chapter.OffsetOf("tail"));
        Assert.Equal(0, chapter.OffsetOf(null));
        Assert.Null(chapter.OffsetOf("missing"));
    }

    [Fact]
    public void Links_go_to_parts_of_the_book_or_out_of_it_and_are_painted_as_links()
    {
        var chapter = Convert("""<p>Go <a href="chapter2.xhtml#sec">there</a>, <a href=" http://example.com/x ">out</a>, <a href="#top">up</a> or <a href="../text/chapter3.xhtml">on</a>.</p>""");
        var text = chapter.Document.Text;
        Assert.Equal("Go there, out, up or on.\n", text);
        Assert.Equal(
            [
                new ChapterLink(3, 8, "OEBPS/text/chapter2.xhtml", "sec", null),
                new ChapterLink(10, 13, null, null, "http://example.com/x"),
                new ChapterLink(15, 17, ChapterPath, "top", null),
                new ChapterLink(21, 23, "OEBPS/text/chapter3.xhtml", null, null),
            ],
            chapter.Links);
        Assert.Equal(chapter.Links[0], chapter.LinkAt(3));
        Assert.Equal(chapter.Links[0], chapter.LinkAt(7));
        Assert.Null(chapter.LinkAt(8));
        Assert.Null(chapter.LinkAt(0));
        var block = Assert.IsType<TextBlock>(chapter.Document.Blocks[0]);
        Assert.Equal(BookPaint.Link, SpanAt(block, 3).Paint);
        Assert.Equal(BookPaint.Text, SpanAt(block, 0).Paint);
    }

    [Fact]
    public void A_link_around_blocks_is_a_link_in_each_and_nested_links_find_the_innermost()
    {
        var chapter = Convert("""<a href="#x"><p>one</p><p>two</p></a><p><a href="#outer">a <a href="#inner">b</a> c</a></p>""");
        Assert.Equal("one\ntwo\na b c\n", chapter.Document.Text);
        Assert.Equal([(0, 3, "x"), (4, 7, "x"), (8, 13, "outer"), (10, 11, "inner")], chapter.Links.Select(link => (link.Start, link.End, link.Fragment)));
        Assert.Equal("inner", chapter.LinkAt(10)!.Value.Fragment);
        Assert.Equal("outer", chapter.LinkAt(12)!.Value.Fragment);
    }

    [Fact]
    public void A_tables_cells_hold_their_ids_and_links_at_their_place_in_its_text()
    {
        var chapter = Convert("""
            <table id="t">
              <caption>Cap</caption>
              <thead><tr><th>H1</th><th>H2</th></tr></thead>
              <tbody>
                <tr id="row"><td>a</td><td id="c">b <a href="#t">link</a></td></tr>
                <tr style="display: none"><td id="gone">x</td></tr>
                <tr><td><p>one</p><p>two</p></td></tr>
                <tr hidden=""><td id="last">z</td></tr>
              </tbody>
            </table>
            <p>After</p>
            """);
        var text = chapter.Document.Text;
        Assert.Equal("Cap\nH1\tH2\na\tb link\none\u2028two\nAfter\n", text);
        var caption = Assert.IsType<TextBlock>(chapter.Document.Blocks[0]);
        Assert.Equal((BlockRole.Caption, TextAlignment.Center), (caption.Role, caption.Alignment));
        var table = Assert.IsType<TableBlock>(chapter.Document.Blocks[1]);
        Assert.Equal(2, table.Columns);
        Assert.Equal(0, chapter.OffsetOf("t"));
        Assert.Equal("a\t", text.Substring(chapter.OffsetOf("row")!.Value, 2));
        Assert.Equal("b link", text.Substring(chapter.OffsetOf("c")!.Value, 6));
        // Ids in rows not shown land on the next cell, or after the table.
        Assert.Equal("one", text.Substring(chapter.OffsetOf("gone")!.Value, 3));
        Assert.Equal("After", text.Substring(chapter.OffsetOf("last")!.Value, 5));
        var link = Assert.Single(chapter.Links);
        Assert.Equal("link", text[link.Start..link.End]);
        Assert.Equal("t", link.Fragment);
    }

    [Fact]
    public void Images_take_their_size_from_their_file_then_their_attributes_then_a_nominal_one()
    {
        var chapter = Convert("""
            <p><img src="../images/a.png" alt="A"/></p>
            <p><img src="../images/missing.png" alt=" A
              picture "/></p>
            <p><img src="../images/missing.jpg" width="300" height="200px"/></p>
            <p><img/></p>
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink"><title>Cover</title><image xlink:href="../images/a.png"/></svg>
            <p>See <img src="../images/a.png"/> here</p>
            """, files: Png());
        var images = chapter.Document.Blocks.OfType<ImageBlock>().Select(block => block.Image).ToList();
        Assert.Equal(
            [
                new ImageSource(ImagePath, 120, 80, "A"),
                new ImageSource("OEBPS/images/missing.png", ChapterConverter.NominalImageWidth, ChapterConverter.NominalImageHeight, "A picture"),
                new ImageSource("OEBPS/images/missing.jpg", 300, 200),
                new ImageSource("", ChapterConverter.NominalImageWidth, ChapterConverter.NominalImageHeight),
                new ImageSource(ImagePath, 120, 80, "Cover"),
            ],
            images);
        var inline = Assert.IsType<TextBlock>(chapter.Document.Blocks[^1]);
        Assert.Equal("See \uFFFC here", inline.Text);
        Assert.Equal(new InlineImage(4, new ImageSource(ImagePath, 120, 80)), Assert.Single(inline.Images));
    }

    [Fact]
    public void The_text_does_not_depend_on_whether_images_can_be_read()
    {
        const string Body = """<p><img src="../images/a.png"/></p><p>An <img src="../images/a.png" alt="x"/> inline one</p><p id="after">After</p>""";
        var with = Convert(Body, files: Png());
        var without = Convert(Body);
        Assert.Equal(with.Document.Text, without.Document.Text);
        Assert.Equal(with.OffsetOf("after"), without.OffsetOf("after"));
        Assert.Equal(120, ((ImageBlock)with.Document.Blocks[0]).Image.PixelWidth);
        Assert.Equal(ChapterConverter.NominalImageWidth, ((ImageBlock)without.Document.Blocks[0]).Image.PixelWidth);
    }

    [Fact]
    public void The_books_styles_set_alignment_indents_and_sizes_but_not_what_is_the_readers()
    {
        var chapter = Convert(
            """
            <p class="c">Centered</p>
            <p class="j">Justified</p>
            <h3 class="j">Heading</h3>
            <p class="reader">Reader's</p>
            <p class="hang">Hanging</p>
            <p class="huge">Huge</p>
            <p>x<sup>2</sup> H<sub>2</sub>O <small>small</small> <code>code</code> <span class="sc">caps</span> <u>under</u></p>
            """,
            """
            <link rel="stylesheet" href="../styles/book.css"/>
            <link rel="alternate stylesheet" href="../styles/alternate.css"/>
            <style media="print">p { text-align: right }</style>
            """,
            new Dictionary<string, byte[]>
            {
                ["OEBPS/styles/book.css"] = "body { font-size: 20px } .c { text-align: center; text-indent: 2em } .j { text-align: justify } .reader { line-height: 3; color: red; font-family: Papyrus; text-transform: uppercase } .hang { margin-left: 2em; text-indent: -5em } .huge { font-size: 100em } .sc { font-variant: small-caps }"u8.ToArray(),
                ["OEBPS/styles/alternate.css"] = "p { text-align: right }"u8.ToArray(),
            });
        var blocks = chapter.Document.Blocks.Cast<TextBlock>().ToList();
        // Lengths are in ems of the body's text (20px).
        Assert.Equal((TextAlignment.Center, 2f), (blocks[0].Alignment, blocks[0].FirstLineIndent));
        // Justification is the reader's choice for paragraphs; other blocks keep the book's.
        Assert.Equal(TextAlignment.Start, blocks[1].Alignment);
        Assert.Equal(TextAlignment.Justify, blocks[2].Alignment);
        // Line height, colors, fonts and changes of case are the reader's.
        Assert.Equal(("Reader's", 0f), (blocks[3].Text, blocks[3].LineHeight));
        Assert.Empty(blocks[3].Spans);
        // A hanging indent goes no further left than the block's margin.
        Assert.Equal((2f, -2f), (blocks[4].Spacing.Left, blocks[4].FirstLineIndent));
        Assert.Equal(4f, blocks[5].Scale);
        var spans = blocks[6];
        Assert.Equal("x2 H2O small code caps under", spans.Text);
        var sup = SpanAt(spans, 1);
        Assert.True(sup.Scale < 1 && sup.BaselineShift > 0, $"{sup}");
        var sub = SpanAt(spans, 4);
        Assert.True(sub.Scale < 1 && sub.BaselineShift < 0, $"{sub}");
        Assert.True(SpanAt(spans, 7).Scale < 1);
        Assert.Equal(FontRole.Monospace, SpanAt(spans, 13).Font);
        Assert.True(SpanAt(spans, 18).SmallCaps);
        Assert.Equal(TextDecoration.Underline, SpanAt(spans, 23).Decoration);
        Assert.Equal(SpanStyle.Plain, SpanAt(spans, 0));
    }

    [Fact]
    public void Spans_in_another_language_say_so_and_the_documents_language_is_the_parts_or_the_books()
    {
        var chapter = Convert("""<p><span lang="fr">oui</span> <span xml:lang="EN">yes</span></p>""");
        Assert.Equal("en", chapter.Document.Language);
        var block = Assert.IsType<TextBlock>(Assert.Single(chapter.Document.Blocks));
        Assert.Equal("fr", SpanAt(block, 0).Language);
        Assert.Null(SpanAt(block, 4).Language);
    }

    [Fact]
    public void Breaks_before_and_after_blocks_start_pages()
    {
        var chapter = Convert(
            """<p>a</p><div class="chapter"><h2>Two</h2><p>b</p></div><p>c</p>""",
            "<style>.chapter { page-break-before: always; break-after: page }</style>");
        Assert.Equal([false, true, false, true], chapter.Document.Blocks.Select(block => block.Spacing.PageBreakBefore));
    }

    /// <summary>
    /// Books from the web, if a folder of them is given in CIS_BOOKS_CORPUS: every part in the reading order converts and
    /// lays out in pages in a time limit, every entry of the contents lands on a place in its part, and the links into
    /// the book go to parts it has.
    /// </summary>
    [Fact]
    public void Real_books_convert_and_lay_out_if_a_folder_of_them_is_given()
    {
        var folder = Environment.GetEnvironmentVariable("CIS_BOOKS_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "CIS_BOOKS_CORPUS names no folder of books.");
        var files = Directory.GetFiles(folder!, "*.epub");
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            using var book = EpubBook.Open(file);
            var converter = new ChapterConverter(book);
            var chapters = new Dictionary<string, Chapter>(StringComparer.Ordinal);
            foreach (var part in book.Spine)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var chapter = converter.Convert(part.Item.Path);
                var layout = new FlowDocumentLayout(chapter.Document, BookFonts.Library, new FlowSettings(), 400, 600);
                layout.Prepare();
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{Path.GetFileName(file)}: {part.Item.Path} took {watch.Elapsed}.");
                Assert.NotEmpty(layout.Pages);
                chapters[part.Item.Path] = chapter;
            }
            foreach (var entry in Entries(book.Toc))
            {
                if (!chapters.TryGetValue(entry.Path, out var chapter)) continue;
                Assert.True(chapter.OffsetOf(entry.Fragment) is not null, $"{Path.GetFileName(file)}: the contents' '{entry.Title}' goes to {entry.Path}#{entry.Fragment}, which isn't there.");
            }
            foreach (var chapter in chapters.Values)
            {
                foreach (var link in chapter.Links)
                {
                    if (link.Path is { } path) Assert.True(book.Contains(path), $"{Path.GetFileName(file)}: a link in {chapter.Path} goes to {path}, which the book doesn't have.");
                }
            }
        }
    }

    /// <summary>
    /// Books from the web, if a folder of them is given in CIS_BOOKS_CORPUS: every picture in their text, on a line of
    /// its own or among words, is read and decoded within the reader's limits, at the size its header gave.
    /// </summary>
    [Fact]
    public void Real_books_pictures_all_decode_if_a_folder_of_them_is_given()
    {
        var folder = Environment.GetEnvironmentVariable("CIS_BOOKS_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "CIS_BOOKS_CORPUS names no folder of books.");
        var pictures = 0;
        var failures = new List<string>();
        foreach (var file in Directory.GetFiles(folder!, "*.epub"))
        {
            using var book = EpubBook.Open(file);
            var converter = new ChapterConverter(book);
            var sources = new Dictionary<string, ImageSource>(StringComparer.Ordinal);
            foreach (var part in book.Spine)
            {
                foreach (var block in converter.Convert(part.Item.Path).Document.Blocks)
                {
                    if (block is ImageBlock image)
                    {
                        sources.TryAdd(image.Image.Source, image.Image);
                    }
                    else if (block is TextBlock text)
                    {
                        foreach (var inline in text.Images) sources.TryAdd(inline.Image.Source, inline.Image);
                    }
                }
            }
            foreach (var source in sources.Values)
            {
                pictures++;
                var data = book.ReadBytes(source.Source, ReadingSession.MaxImageBytes);
                if (!ImageDecoder.TryDecode(data, out var bitmap, ReadingSession.MaxImagePixels))
                {
                    failures.Add($"{Path.GetFileName(file)}: {source.Source} ({data.Length} bytes) doesn't decode");
                }
                else if ((bitmap.Width, bitmap.Height) != (source.PixelWidth, source.PixelHeight))
                {
                    failures.Add($"{Path.GetFileName(file)}: {source.Source} is {bitmap.Width}x{bitmap.Height}, its header said {source.PixelWidth}x{source.PixelHeight}");
                }
            }
        }
        Assert.True(failures.Count == 0, $"Of {pictures} pictures:\n{string.Join("\n", failures)}");
        Assert.True(pictures > 0, "The books have no pictures to decode.");
    }

    private static IEnumerable<TocEntry> Entries(IEnumerable<TocEntry> entries) => entries.SelectMany(entry => Entries(entry.Children).Prepend(entry));

    /// <summary>The style of the span the character at <paramref name="offset"/> in a block is in.</summary>
    private static SpanStyle SpanAt(TextBlock block, int offset) =>
        block.Spans.LastOrDefault(span => span.Start <= offset) is { Style: { } style } ? style : SpanStyle.Plain;

    /// <summary>The start of a PNG 120 by 80 pixels: enough for its size to be read, though not to draw it.</summary>
    internal static Dictionary<string, byte[]> Png() => new()
    {
        [ImagePath] = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 120, 0, 0, 0, 80, 8, 6, 0, 0, 0],
    };

    private static Chapter Convert(string body, string head = "", Dictionary<string, byte[]>? files = null)
    {
        var builder = new EpubBuilder { Head = head }.Chapter("One", body);
        foreach (var (path, data) in files ?? []) builder.Extra[path] = data;
        using var book = EpubBook.Open(new MemoryStream(builder.Build()));
        var chapter = new ChapterConverter(book).Convert(book.Spine[0].Item.Path);
        Assert.Equal(ChapterPath, chapter.Path);
        return chapter;
    }
}
