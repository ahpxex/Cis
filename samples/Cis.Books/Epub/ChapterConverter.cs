using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Cis.Text;

namespace Cis.Books.Epub;

/// <summary>
/// Converts a book's parts (XHTML with CSS) into <see cref="Chapter"/>s: documents of blocks a reader lays out.
/// Keeps what parts share (stylesheets, image sizes), so one is made per book; it reads from the book, so it is
/// used on the thread the book is.
/// </summary>
/// <remarks>
/// <para>
/// The text of a chapter, which positions in it are offsets into, depends on the book's files alone: on its markup,
/// and on its stylesheets only for what they hide and for where blocks and lines break (<c>display</c>,
/// <c>white-space</c>), never on the reader's settings, the theme or the window. Every <c>&lt;img&gt;</c> shown takes
/// its place in the text whether or not its file can be read, so the text doesn't change when one can.
/// </para>
/// <para>
/// How it looks follows the book's styles where they say what the reader can't (alignment, indents, the space
/// around blocks, sizes, weights, slants, small capitals, sub- and superscripts, lines through text, list markers)
/// and leaves the rest to the reader: its fonts, the body text's size, line height and justification, and the
/// colors, which come from the theme (links take <see cref="BookPaint.Link"/>). Lengths are in ems of the body text,
/// percentages of a nominal page (<see cref="CssStyle.NominalWidth"/>).
/// </para>
/// <para>
/// A book is untrusted: what it can't hold to (a block with a line feed, a character the layout reserves) is
/// cleaned, sizes and spaces are kept within bounds, and only <see cref="InvalidBookException"/> leaves.
/// </para>
/// </remarks>
public sealed class ChapterConverter
{
    /// <summary>The size an image is taken to have when its file gives none (it can't be read, or isn't in a format whose header is read).</summary>
    public const int NominalImageWidth = 600, NominalImageHeight = 400;

    /// <summary>The largest stylesheet file read, in bytes.</summary>
    public const int MaxStyleSheetBytes = 4 << 20;

    /// <summary>The most stylesheets a part may use; those after are left out.</summary>
    public const int MaxStyleSheets = 32;

    private readonly EpubBook _book;
    private readonly Dictionary<string, StyleSheet> _sheets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Width, int Height)?> _imageSizes = new(StringComparer.Ordinal);
    private readonly Dictionary<SpanStyle, SpanStyle> _spanStyles = new();

    public ChapterConverter(EpubBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        _book = book;
    }

    /// <summary>Converts the part at <paramref name="path"/> in the book.</summary>
    public Chapter Convert(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var document = _book.LoadXml(path);
        var root = document.Root!;
        var sheets = StyleSheetsOf(path, document);
        return new Conversion(this, path, new StyleResolver(sheets), root).Run();
    }

    private List<StyleSheet> StyleSheetsOf(string path, XDocument document)
    {
        var sheets = new List<StyleSheet>();
        foreach (var element in document.Descendants())
        {
            if (sheets.Count == MaxStyleSheets) break;
            var media = (string?)element.Attribute("media");
            if (media is not null && !StyleSheet.MediaApplies(media)) continue;
            switch (element.Name.LocalName)
            {
                case "link" when IsStyleSheetLink(element) && (string?)element.Attribute("href") is { Length: > 0 } href:
                    sheets.Add(SheetAt(EpubBook.ResolvePath(path, href)));
                    break;
                case "style" when (string?)element.Attribute("type") is null or "text/css":
                    sheets.Add(StyleSheet.Parse(element.Value));
                    break;
            }
        }
        return sheets;
    }

    private static bool IsStyleSheetLink(XElement link)
    {
        var rel = ((string?)link.Attribute("rel") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return rel.Contains("stylesheet", StringComparer.OrdinalIgnoreCase) && !rel.Contains("alternate", StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The stylesheet at <paramref name="path"/>, read once for the book; an empty one if it is missing, too large or can't be read.</summary>
    private StyleSheet SheetAt(string path)
    {
        if (_sheets.TryGetValue(path, out var sheet)) return sheet;
        try
        {
            using var reader = new StreamReader(new MemoryStream(_book.ReadBytes(path, MaxStyleSheetBytes)), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            sheet = StyleSheet.Parse(reader.ReadToEnd());
        }
        catch (InvalidBookException)
        {
            sheet = StyleSheet.Empty;
        }
        _sheets[path] = sheet;
        return sheet;
    }

    /// <summary>The size of the image at <paramref name="path"/> from its header, read once for the book; null if it gives none.</summary>
    private (int Width, int Height)? ImageSizeAt(string path)
    {
        if (_imageSizes.TryGetValue(path, out var size)) return size;
        try
        {
            size = ImageHeaders.TryReadSize(_book.ReadStart(path, ImageHeaders.PrefixLength));
        }
        catch (InvalidBookException)
        {
            size = null;
        }
        _imageSizes[path] = size;
        return size;
    }

    /// <summary>One instance of each distinct span style, shared by the book's chapters.</summary>
    private SpanStyle Intern(SpanStyle style)
    {
        if (_spanStyles.TryGetValue(style, out var shared)) return shared;
        _spanStyles[style] = style;
        return style;
    }

    /// <summary>The marker a list item numbered <paramref name="number"/> has in <paramref name="style"/>; null for none.</summary>
    internal static string? Marker(CssListStyle style, int number) => style switch
    {
        CssListStyle.None => null,
        CssListStyle.Disc => "•",
        CssListStyle.Circle => "◦",
        CssListStyle.Square => "▪",
        CssListStyle.DecimalLeadingZero => number.ToString("00", CultureInfo.InvariantCulture) + ".",
        CssListStyle.LowerRoman when number is > 0 and < 4000 => Roman(number).ToLowerInvariant() + ".",
        CssListStyle.UpperRoman when number is > 0 and < 4000 => Roman(number) + ".",
        CssListStyle.LowerAlpha when number > 0 => Alphabetic(number, 'a', 26) + ".",
        CssListStyle.UpperAlpha when number > 0 => Alphabetic(number, 'A', 26) + ".",
        CssListStyle.LowerGreek when number > 0 => Alphabetic(number, 'α', 24) + ".",
        _ => number.ToString(CultureInfo.InvariantCulture) + ".",
    };

    private static string Roman(int number)
    {
        ReadOnlySpan<int> values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
        string[] numerals = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
        var text = new StringBuilder();
        for (var i = 0; i < values.Length; i++)
        {
            while (number >= values[i])
            {
                text.Append(numerals[i]);
                number -= values[i];
            }
        }
        return text.ToString();
    }

    /// <summary>a, b, … z, aa, ab, … as CSS counts in letters.</summary>
    private static string Alphabetic(int number, char first, int count)
    {
        var text = new StringBuilder();
        while (number > 0)
        {
            number--;
            var letter = (char)(first + (number % count));
            // Greek has no letter at U+03C2 for a list: final sigma is skipped.
            if (first == 'α' && letter >= 'ς') letter++;
            text.Insert(0, letter);
            number /= count;
        }
        return text.ToString();
    }

    /// <summary>The text and styles of one block, gathered as its content is walked: a paragraph's, or a table cell's.</summary>
    private sealed class Inline(CssStyle style)
    {
        /// <summary>The style of the element the block is: what its spans' sizes are relative to.</summary>
        public CssStyle Style { get; } = style;

        public StringBuilder Text { get; } = new();

        public List<Span> Spans { get; } = [];

        public List<InlineImage> Images { get; } = [];

        /// <summary>Ids, and where in the text their elements start.</summary>
        public List<(string Id, int Offset)> Anchors { get; } = [];

        public List<(int Start, int End, string Href)> Links { get; } = [];

        /// <summary>Whether white space was collapsed into a space that is written only if more text follows.</summary>
        public bool PendingSpace { get; set; }

        public char Last => Text.Length > 0 ? Text[Text.Length - 1] : '\0';

        /// <summary>Where the next character goes: after the pending space, if there is one.</summary>
        public int Next => Text.Length + (PendingSpace ? 1 : 0);

        /// <summary>Writes <paramref name="c"/> in <paramref name="span"/>, the pending space first (in the style before).</summary>
        public void Append(char c, SpanStyle span)
        {
            if (PendingSpace)
            {
                PendingSpace = false;
                Text.Append(' ');
            }
            if (Spans.Count == 0 || Spans[^1].Style != span)
            {
                // A style that starts where the last one did replaces it: nothing was written in that one.
                if (Spans.Count > 0 && Spans[^1].Start == Text.Length)
                {
                    Spans.RemoveAt(Spans.Count - 1);
                    if (Spans.Count > 0 && Spans[^1].Style == span)
                    {
                        Text.Append(c);
                        return;
                    }
                }
                Spans.Add(new Span(Text.Length, span));
            }
            Text.Append(c);
        }
    }

    /// <summary>A link open in the walk; its text so far is in <see cref="Buffer"/> from <see cref="Start"/>.</summary>
    private sealed class OpenLink(string href)
    {
        public string Href { get; } = href;

        public Inline? Buffer { get; set; }

        public int Start { get; set; }
    }

    /// <summary>A list being walked: the number its next item takes, and the step to the one after.</summary>
    private sealed class ListCounter(int next, int step)
    {
        public int Next { get; set; } = next;

        public int Step { get; } = step;
    }

    /// <summary>The block element whose content is being gathered: its style, and what its blocks are.</summary>
    private sealed record Container(CssStyle Style, BlockRole Role, int HeadingLevel);

    /// <summary>Converting one part.</summary>
    private sealed class Conversion
    {
        // Bounds on what a book's styles may do to a block, in ems of the body text.
        private const float MaxSpace = 8;
        private const float MaxIndent = 8;
        private const float MinScale = 0.5f, MaxScale = 4;

        private readonly ChapterConverter _owner;
        private readonly string _path;
        private readonly StyleResolver _styles;
        private readonly XElement _root;
        private readonly List<Block> _blocks = [];
        private readonly List<(string Id, int Block, int Offset)> _anchors = [];
        private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
        private readonly List<string> _pendingAnchors = [];
        // Ids in a table's rows that wait for its next cell: those of rows, and of rows and cells not shown.
        private List<string>? _cellAnchors;
        private readonly List<(int Block, int Start, int End, string Href)> _links = [];
        private readonly List<OpenLink> _openLinks = [];
        private readonly Stack<ListCounter> _lists = new();
        // The block elements entered, and what their content is set as.
        private readonly Dictionary<CssElement, Container> _containers = new(ReferenceEqualityComparer.Instance);
        private string _language = "";
        // The body text's size, which lengths are ems of.
        private float _em = 16;
        // The space before the next block: margins that collapse into the largest, and paddings that add to it.
        private float _gapMargin, _gapFixed;
        private bool _breakBefore;
        private float _left, _right;
        private Container _container = new(CssStyle.Initial, BlockRole.Paragraph, 0);
        private Inline? _inline;
        // A table cell being gathered: blocks in it are lines of its text.
        private Inline? _cell;
        private string? _marker;
        private bool _markerPending;

        public Conversion(ChapterConverter owner, string path, StyleResolver styles, XElement root)
        {
            _owner = owner;
            _path = path;
            _styles = styles;
            _root = root;
        }

        public Chapter Run()
        {
            var root = CssElement.Root(_root);
            _language = root.Language ?? _owner._book.Metadata.Language ?? "";
            Walk(root, CssStyle.Initial, 0, false);
            FlushInline();
            var document = new FlowDocument(_blocks, _language);
            var anchors = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (id, block, offset) in _anchors) anchors.TryAdd(id, Math.Min(document.BlockStart(block) + offset, document.Text.Length));
            foreach (var id in _pendingAnchors) anchors.TryAdd(id, document.Text.Length);
            var links = ImmutableArray.CreateBuilder<ChapterLink>(_links.Count);
            foreach (var (block, start, end, href) in _links)
            {
                var blockStart = document.BlockStart(block);
                links.Add(Link(blockStart + start, blockStart + end, href));
            }
            links.Sort(static (a, b) => a.Start.CompareTo(b.Start));
            return new Chapter(_path, document, anchors, links.ToImmutable());
        }

        private ChapterLink Link(int start, int end, string href)
        {
            if (href.StartsWith('#')) return new ChapterLink(start, end, _path, EpubBook.FragmentOf(href), null);
            // A scheme before any path or fragment (http:, mailto:) leaves the book.
            var colon = href.IndexOf(':', StringComparison.Ordinal);
            var cut = href.IndexOfAny(['/', '#', '?']);
            if (colon > 0 && (cut < 0 || colon < cut)) return new ChapterLink(start, end, null, null, href);
            return new ChapterLink(start, end, EpubBook.ResolvePath(_path, href), EpubBook.FragmentOf(href), null);
        }

        // ---- The walk ---------------------------------------------------------------------------------------------

        private void Walk(CssElement element, CssStyle parent, float shift, bool inLink)
        {
            var style = _styles.Compute(element, parent);
            if (style.Display == CssDisplay.None)
            {
                // Links to what is hidden land where it would be.
                AnchorsWithin(element.Element);
                return;
            }
            Anchor(element.Element);
            var block = style.Display is CssDisplay.Block or CssDisplay.ListItem;
            switch (element.Name)
            {
                case "br":
                    LineBreak(force: true);
                    return;
                case "img" or "svg":
                    if (block) EnterBlock(element, style);
                    Image(element, style, shift, inLink);
                    if (block) ExitBlock(element, style);
                    return;
                case "hr":
                    Rule(element, style);
                    return;
                case "table" when _cell is null:
                    Table(element, style);
                    return;
            }
            if (block)
            {
                EnterBlock(element, style);
                WalkChildren(element, style, 0, inLink);
                ExitBlock(element, style);
                return;
            }
            var href = element.Name is "a" or "area" ? (string?)element.Element.Attribute("href") : null;
            OpenLink? link = null;
            if (!string.IsNullOrWhiteSpace(href))
            {
                link = new OpenLink(href.Trim());
                if ((_cell ?? _inline) is { } buffer)
                {
                    link.Buffer = buffer;
                    link.Start = buffer.Next;
                }
                _openLinks.Add(link);
            }
            WalkChildren(element, style, shift + style.BaselineShift, inLink || link is not null);
            if (link is not null)
            {
                _openLinks.Remove(link);
                if (link.Buffer is { } open && open.Text.Length > link.Start) open.Links.Add((link.Start, open.Text.Length, link.Href));
            }
        }

        private void WalkChildren(CssElement element, CssStyle style, float shift, bool inLink)
        {
            var children = CssElement.ChildrenOf(element);
            var next = 0;
            SpanStyle? span = null;
            foreach (var node in element.Element.Nodes())
            {
                if (node is XElement)
                {
                    Walk(children[next++], style, shift, inLink);
                }
                else if (node is XText text && text.Value.Length > 0)
                {
                    // The block holding the text is the same for all of it (blocks inside the element have closed by now).
                    span ??= SpanOf(style, element.Language, shift, inLink);
                    Text(text.Value, style.WhiteSpace, span);
                }
            }
        }

        // ---- Blocks -----------------------------------------------------------------------------------------------

        private static bool IsFrame(CssElement element) => element.Parent is null || element.Name == "body";

        private void EnterBlock(CssElement element, CssStyle style)
        {
            if (_cell is not null)
            {
                LineBreak(force: false);
                return;
            }
            FlushInline();
            if (element.Name == "body") _em = style.FontSize;
            if (!IsFrame(element))
            {
                // The page's margins are the reader's: the root's and the body's own aren't kept.
                _gapMargin = Math.Max(_gapMargin, Math.Max(0, style.MarginTop));
                if (style.PaddingTop > 0)
                {
                    _gapFixed += _gapMargin + style.PaddingTop;
                    _gapMargin = 0;
                }
                _left += style.MarginLeft + style.PaddingLeft;
                _right += style.MarginRight + style.PaddingRight;
                _breakBefore |= style.BreakBefore;
            }
            _container = new Container(style, RoleOf(element, style, out var level), level);
            if (element.Name is "ol" or "ul" or "menu" or "dir") EnterList(element);
            if (style.Display == CssDisplay.ListItem)
            {
                _marker = Marker(element, style);
                _markerPending = true;
            }
        }

        private void ExitBlock(CssElement element, CssStyle style)
        {
            if (_cell is not null)
            {
                LineBreak(force: false);
                return;
            }
            FlushInline();
            if (element.Name is "ol" or "ul" or "menu" or "dir") _lists.Pop();
            if (style.Display == CssDisplay.ListItem) _markerPending = false;
            if (!IsFrame(element))
            {
                if (style.PaddingBottom > 0)
                {
                    _gapFixed += _gapMargin + style.PaddingBottom;
                    _gapMargin = 0;
                }
                _gapMargin = Math.Max(_gapMargin, Math.Max(0, style.MarginBottom));
                _breakBefore |= style.BreakAfter;
                _left -= style.MarginLeft + style.PaddingLeft;
                _right -= style.MarginRight + style.PaddingRight;
            }
            // The rest of the parent's content: its own style again.
            _container = ContainerOf(element.Parent);
        }

        /// <summary>The container an element's parent block is, for the content after a block inside it.</summary>
        private Container ContainerOf(CssElement? element)
        {
            // Walk up to the nearest block ancestor, recomputing nothing: its style is the one its content was walked with.
            while (element is not null && !_containers.ContainsKey(element)) element = element.Parent;
            return element is null ? new Container(CssStyle.Initial, BlockRole.Paragraph, 0) : _containers[element];
        }

        private BlockRole RoleOf(CssElement element, CssStyle style, out int level)
        {
            level = 0;
            var role = element.Name switch
            {
                "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => BlockRole.Heading,
                "pre" or "listing" or "xmp" or "plaintext" => BlockRole.Preformatted,
                "figcaption" or "caption" => BlockRole.Caption,
                _ => style.Display == CssDisplay.ListItem ? BlockRole.ListItem : BlockRole.Paragraph,
            };
            if (role == BlockRole.Heading) level = element.Name[1] - '0';
            _containers[element] = new Container(style, role, level);
            return role;
        }

        private void EnterList(CssElement list)
        {
            var reversed = list.Element.Attribute("reversed") is not null;
            var items = list.Element.Elements().Count(child => child.Name.LocalName == "li");
            var start = reversed ? items : 1;
            if (list.Name == "ol" && int.TryParse((string?)list.Element.Attribute("start"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var given)) start = given;
            _lists.Push(new ListCounter(start, reversed ? -1 : 1));
        }

        private string? Marker(CssElement item, CssStyle style)
        {
            var counter = _lists.Count > 0 ? _lists.Peek() : null;
            var number = counter?.Next ?? 1;
            if (int.TryParse((string?)item.Element.Attribute("value"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)) number = value;
            counter?.Next = number + counter.Step;
            var listStyle = style.ListStyle;
            // An ordered list's type attribute, where the book's styles leave the default numbering.
            if (listStyle == CssListStyle.Decimal && item.Parent is { Name: "ol" } list && (string?)list.Element.Attribute("type") is { } type)
            {
                listStyle = type switch { "a" => CssListStyle.LowerAlpha, "A" => CssListStyle.UpperAlpha, "i" => CssListStyle.LowerRoman, "I" => CssListStyle.UpperRoman, _ => listStyle };
            }
            return ChapterConverter.Marker(listStyle, number);
        }

        /// <summary>The space and indents of the next block, and whether it starts a page; the gap before it is then used up.</summary>
        private BlockSpacing Spacing(bool keepWithNext = false)
        {
            var spacing = new BlockSpacing(
                Above: Math.Clamp((_gapFixed + _gapMargin) / _em, 0, MaxSpace),
                Left: Math.Clamp(_left / _em, 0, MaxIndent),
                Right: Math.Clamp(_right / _em, 0, MaxIndent),
                PageBreakBefore: _breakBefore,
                KeepWithNext: keepWithNext);
            _gapFixed = _gapMargin = 0;
            _breakBefore = false;
            return spacing;
        }

        /// <summary>Adds a block; ids waiting for one land at its start.</summary>
        private int Add(Block block)
        {
            var index = _blocks.Count;
            _blocks.Add(block);
            foreach (var id in _pendingAnchors) _anchors.Add((id, index, 0));
            _pendingAnchors.Clear();
            // A list item's marker goes with its first block, or with none if that isn't text.
            _markerPending = false;
            return index;
        }

        /// <summary>Makes a block of the content gathered so far, if there is any.</summary>
        private void FlushInline()
        {
            var inline = _inline;
            _inline = null;
            if (inline is null) return;
            Seal(inline);
            if (inline.Text.Length == 0)
            {
                foreach (var (id, _) in inline.Anchors) _pendingAnchors.Add(id);
                return;
            }
            var container = _container;
            int index;
            if (inline.Images.Count == 1 && inline.Text.Length == 1 && !_markerPending)
            {
                // An image on its own: as wide as it can be, between the blocks around it.
                index = Add(new ImageBlock(inline.Images[0].Image, Spacing()));
            }
            else
            {
                var role = container.Role;
                string? marker = null;
                if (_markerPending && role is BlockRole.Paragraph or BlockRole.ListItem)
                {
                    role = BlockRole.ListItem;
                    marker = _marker;
                }
                else if (role == BlockRole.ListItem)
                {
                    // The item's text after its first block: a paragraph of it.
                    role = BlockRole.Paragraph;
                }
                var style = container.Style;
                var spacing = Spacing(keepWithNext: role == BlockRole.Heading);
                var indent = Math.Clamp(style.TextIndent / _em, -MaxIndent, MaxIndent);
                index = Add(new TextBlock(inline.Text.ToString(), inline.Spans, role, container.HeadingLevel,
                    Math.Clamp(style.FontSize / _em, MinScale, MaxScale), Alignment(style.TextAlign, role), Math.Max(indent, -spacing.Left),
                    marker: marker, images: inline.Images, spacing: spacing));
            }
            Record(inline, index, 0);
        }

        /// <summary>Ends a buffer's text: drops a trailing space and line break as a browser does, and closes the links still open in it.</summary>
        private void Seal(Inline inline)
        {
            inline.PendingSpace = false;
            // A line break that ends a block makes no empty line.
            if (inline.Last == '\u2028') inline.Text.Length--;
            var length = inline.Text.Length;
            while (inline.Spans.Count > 0 && inline.Spans[^1].Start >= length) inline.Spans.RemoveAt(inline.Spans.Count - 1);
            if (inline.Spans is [{ } only] && only.Style == SpanStyle.Plain) inline.Spans.Clear();
            foreach (var link in _openLinks)
            {
                if (link.Buffer != inline) continue;
                if (length > link.Start) inline.Links.Add((link.Start, length, link.Href));
                // The link goes on in whatever text comes next.
                link.Buffer = null;
            }
            for (var i = 0; i < inline.Anchors.Count; i++) inline.Anchors[i] = (inline.Anchors[i].Id, Math.Min(inline.Anchors[i].Offset, length));
            for (var i = 0; i < inline.Links.Count; i++)
            {
                var (start, end, href) = inline.Links[i];
                inline.Links[i] = (Math.Min(start, length), Math.Min(end, length), href);
            }
            inline.Links.RemoveAll(link => link.End <= link.Start);
        }

        /// <summary>Notes where a buffer's ids and links are, now that its text is block <paramref name="block"/>'s from <paramref name="offset"/>.</summary>
        private void Record(Inline inline, int block, int offset)
        {
            foreach (var (id, at) in inline.Anchors) _anchors.Add((id, block, offset + at));
            foreach (var (start, end, href) in inline.Links) _links.Add((block, offset + start, offset + end, href));
        }

        private static TextAlignment Alignment(CssTextAlign align, BlockRole role) => align switch
        {
            CssTextAlign.End => TextAlignment.End,
            CssTextAlign.Left => TextAlignment.Left,
            CssTextAlign.Right => TextAlignment.Right,
            CssTextAlign.Center => TextAlignment.Center,
            // Whether paragraphs are justified is the reader's to choose (FlowSettings.Justify); other blocks keep the book's.
            CssTextAlign.Justify => role == BlockRole.Paragraph ? TextAlignment.Start : TextAlignment.Justify,
            _ => TextAlignment.Start,
        };

        private void Rule(CssElement element, CssStyle style)
        {
            if (_cell is not null)
            {
                LineBreak(force: false);
                return;
            }
            EnterBlock(element, style);
            Add(new RuleBlock(Math.Clamp(style.Width ?? 1, 0.05f, 1), Spacing()));
            ExitBlock(element, style);
        }

        // ---- Tables -----------------------------------------------------------------------------------------------

        private void Table(CssElement table, CssStyle style)
        {
            EnterBlock(table, style);
            var rows = new List<List<(Inline Cell, CssStyle Style)>>();
            var waiting = new List<string>();
            _cellAnchors = waiting;
            foreach (var child in CssElement.ChildrenOf(table))
            {
                var childStyle = _styles.Compute(child, style);
                if (childStyle.Display == CssDisplay.None)
                {
                    AnchorsWithin(child.Element);
                    continue;
                }
                switch (child.Name)
                {
                    case "caption":
                        // Set as a block before the table, with its own ids.
                        _cellAnchors = null;
                        Anchor(child.Element);
                        EnterBlock(child, childStyle);
                        WalkChildren(child, childStyle, 0, false);
                        ExitBlock(child, childStyle);
                        _cellAnchors = waiting;
                        break;
                    case "thead" or "tbody" or "tfoot":
                        Anchor(child.Element);
                        foreach (var row in CssElement.ChildrenOf(child)) Row(row, childStyle, rows);
                        break;
                    case "tr":
                        Row(child, style, rows);
                        break;
                    default:
                        AnchorsWithin(child.Element);
                        break;
                }
            }
            if (rows.Count > 0)
            {
                var cells = rows.Select(row => row.Select(cell => CellBlock(cell.Cell, cell.Style)).ToList()).ToList();
                var block = new TableBlock(cells, Spacing());
                var index = Add(block);
                for (var r = 0; r < rows.Count; r++)
                {
                    for (var c = 0; c < rows[r].Count; c++) Record(rows[r][c].Cell, index, block.CellStart(r, c));
                }
            }
            _cellAnchors = null;
            // Ids after the last cell land on what follows the table.
            _pendingAnchors.AddRange(waiting);
            ExitBlock(table, style);
        }

        private void Row(CssElement row, CssStyle parent, List<List<(Inline, CssStyle)>> rows)
        {
            var style = _styles.Compute(row, parent);
            if (style.Display == CssDisplay.None || row.Name != "tr")
            {
                AnchorsWithin(row.Element);
                return;
            }
            Anchor(row.Element);
            var cells = new List<(Inline, CssStyle)>();
            foreach (var cell in CssElement.ChildrenOf(row))
            {
                var cellStyle = _styles.Compute(cell, style);
                if (cellStyle.Display == CssDisplay.None || cell.Name is not ("td" or "th"))
                {
                    AnchorsWithin(cell.Element);
                    continue;
                }
                var buffer = new Inline(cellStyle);
                foreach (var id in _cellAnchors!) buffer.Anchors.Add((id, 0));
                _cellAnchors.Clear();
                foreach (var link in _openLinks)
                {
                    if (link.Buffer is not null) continue;
                    link.Buffer = buffer;
                    link.Start = 0;
                }
                _cell = buffer;
                Anchor(cell.Element);
                WalkChildren(cell, cellStyle, 0, _openLinks.Count > 0);
                _cell = null;
                Seal(buffer);
                cells.Add((buffer, cellStyle));
            }
            if (cells.Count > 0) rows.Add(cells);
        }

        private TextBlock CellBlock(Inline cell, CssStyle style) => new(cell.Text.ToString(), cell.Spans, BlockRole.Paragraph,
            scale: Math.Clamp(style.FontSize / _em, MinScale, MaxScale), alignment: Alignment(style.TextAlign, BlockRole.Paragraph), images: cell.Images);

        // ---- Text -------------------------------------------------------------------------------------------------

        /// <summary>The buffer text goes to: the cell being gathered, or the current block's (started if there is none).</summary>
        private Inline Current
        {
            get
            {
                if (_cell is not null) return _cell;
                if (_inline is null)
                {
                    _inline = new Inline(_container.Style);
                    // Links that went on past the last block go on here.
                    foreach (var link in _openLinks)
                    {
                        if (link.Buffer is not null) continue;
                        link.Buffer = _inline;
                        link.Start = 0;
                    }
                }
                return _inline;
            }
        }

        /// <summary>How text in an element styled <paramref name="style"/> is set, relative to the block it is in.</summary>
        private SpanStyle SpanOf(CssStyle style, string? language, float shift, bool inLink)
        {
            var block = (_cell ?? _inline)?.Style ?? _container.Style;
            // The document's language is every span's that doesn't say otherwise.
            if (string.IsNullOrWhiteSpace(language) || language.Equals(_language, StringComparison.OrdinalIgnoreCase)) language = null;
            return _owner.Intern(new SpanStyle(
                Scale: Math.Clamp(style.FontSize / block.FontSize, 0.25f, 4),
                Weight: Math.Clamp(style.FontWeight, 1, 1000),
                Italic: style.Italic,
                Font: style.Monospace ? FontRole.Monospace : FontRole.Body,
                SmallCaps: style.SmallCaps,
                BaselineShift: Math.Clamp(shift / block.FontSize, -2, 2),
                Paint: inLink ? BookPaint.Link : BookPaint.Text,
                Decoration: (TextDecoration)(style.Decorations & 3),
                Language: language));
        }

        private void Text(string text, CssWhiteSpace whiteSpace, SpanStyle span)
        {
            var inline = Current;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c is ' ' or '\t' or '\n' or '\r' or '\f')
                {
                    if (whiteSpace == CssWhiteSpace.Pre)
                    {
                        // As written: a line feed breaks the line (but the one a block starts with, which HTML drops); a tab
                        // stays (but in a cell, whose text tabs separate).
                        if (c == '\n' && inline.Text.Length > 0) LineBreak(force: true);
                        else if (c is ' ' or '\t') inline.Append(c == '\t' && _cell is null ? '\t' : ' ', span);
                    }
                    else if (whiteSpace == CssWhiteSpace.PreLine && c == '\n')
                    {
                        LineBreak(force: true);
                    }
                    else if (inline.Text.Length > 0 && inline.Last != '\u2028')
                    {
                        inline.PendingSpace = true;
                    }
                    continue;
                }
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    if (inline.Last == '\uFFFC' && IsMark(CharUnicodeInfo.GetUnicodeCategory(text, i)))
                    {
                        i++;
                        continue;
                    }
                    inline.Append(c, span);
                    inline.Append(text[++i], span);
                    continue;
                }
                switch (c)
                {
                    // What the layout reserves: U+FFFC marks an image, U+2029 would end the block.
                    case '\uFFFC':
                        c = '\uFFFD';
                        break;
                    case '\u2029' or '\u2028':
                        LineBreak(force: true);
                        continue;
                }
                // Controls draw nothing, and a lone surrogate can't be drawn.
                if (char.IsControl(c) || char.IsSurrogate(c)) continue;
                // A mark after an image would join it into one character: it has nothing to go on.
                if (inline.Last == '\uFFFC' && IsMark(CharUnicodeInfo.GetUnicodeCategory(c))) continue;
                inline.Append(c, span);
            }
        }

        private static bool IsMark(UnicodeCategory category) =>
            category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

        /// <summary>
        /// Breaks the line: <c>&lt;br&gt;</c> and line feeds kept as written (<paramref name="force"/>) always do; the
        /// edge of a block inside a cell does unless the cell's text is empty or at a line's start already.
        /// </summary>
        private void LineBreak(bool force)
        {
            var inline = Current;
            inline.PendingSpace = false;
            if (!force && (inline.Text.Length == 0 || inline.Last == '\u2028')) return;
            var span = inline.Spans.Count > 0 ? inline.Spans[^1].Style : SpanStyle.Plain;
            inline.Append('\u2028', span);
        }

        // ---- Images -----------------------------------------------------------------------------------------------

        private void Image(CssElement element, CssStyle style, float shift, bool inLink)
        {
            var (source, description) = element.Name == "svg" ? SvgImage(element.Element) : (Src(element.Element, "src"), (string?)element.Element.Attribute("alt") ?? "");
            var path = source is null ? "" : EpubBook.ResolvePath(_path, source);
            var size = (path.Length > 0 ? _owner.ImageSizeAt(path) : null)
                ?? AttributeSize(element.Element)
                ?? (NominalImageWidth, NominalImageHeight);
            var image = new ImageSource(path, size.Width, size.Height, Clean(description));
            var inline = Current;
            var span = SpanOf(style, element.Language, shift, inLink);
            inline.Append('\uFFFC', span);
            inline.Images.Add(new InlineImage(inline.Text.Length - 1, image));
        }

        private static string? Src(XElement element, string name) => (string?)element.Attribute(name) is { Length: > 0 } src ? src.Trim() : null;

        /// <summary>The raster image an SVG wrapper shows (as a book's cover page is), and its title; none if it draws something else.</summary>
        private static (string? Source, string Description) SvgImage(XElement svg)
        {
            var image = svg.Descendants().FirstOrDefault(element => element.Name.LocalName == "image");
            var href = image?.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "href")?.Value;
            var title = svg.Elements().FirstOrDefault(element => element.Name.LocalName == "title")?.Value ?? "";
            return (string.IsNullOrWhiteSpace(href) ? null : href.Trim(), title);
        }

        /// <summary>The size the element's width and height attributes give, in pixels, if both are whole numbers.</summary>
        private static (int Width, int Height)? AttributeSize(XElement element)
        {
            static int? Pixels(string? value) =>
                int.TryParse(value?.Trim().TrimEnd('x').TrimEnd('p'), NumberStyles.None, CultureInfo.InvariantCulture, out var pixels) && pixels is > 0 and <= ImageHeaders.MaxSide ? pixels : null;
            return Pixels((string?)element.Attribute("width")) is { } width && Pixels((string?)element.Attribute("height")) is { } height ? (width, height) : null;
        }

        private static string Clean(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        // ---- Anchors ----------------------------------------------------------------------------------------------

        /// <summary>Notes where an element's id (or a link's name) is: where its text starts.</summary>
        private void Anchor(XElement element)
        {
            var ids = new List<string>(1);
            AnchorIdsOf(element, ids);
            if (ids.Count == 0) return;
            var buffer = _cell ?? _inline;
            foreach (var id in ids)
            {
                if (buffer is { Text.Length: > 0 }) buffer.Anchors.Add((id, buffer.Next));
                else if (buffer is not null && _cell is not null) buffer.Anchors.Add((id, 0));
                else (_cellAnchors ?? _pendingAnchors).Add(id);
            }
        }

        private void AnchorIdsOf(XElement element, List<string> ids)
        {
            if ((string?)element.Attribute("id") is { Length: > 0 } id && _ids.Add(id)) ids.Add(id);
            if (element.Name.LocalName == "a" && (string?)element.Attribute("name") is { Length: > 0 } name && _ids.Add(name)) ids.Add(name);
        }

        /// <summary>Notes the ids in a part that isn't shown, at the place it would be.</summary>
        private void AnchorsWithin(XElement element)
        {
            foreach (var descendant in element.DescendantsAndSelf()) Anchor(descendant);
        }
    }
}
