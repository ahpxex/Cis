using System.Collections.Immutable;
using Cis.Graphics;

namespace Cis.Text;

/// <summary>
/// A <see cref="FlowDocument"/> laid out in a column of a given width: its blocks one under another (the flow, which a
/// scrolling reader shows a window of), and cut into pages of a given height at line boundaries (which a paging reader
/// shows one or two of). Both are views of the same flow: a page is a list of <see cref="FlowSlice"/>s, stretches of
/// the flow set one under another, so positions, hit tests and selections are worked out in the flow and mapped.
/// </summary>
/// <remarks>
/// <para>
/// Making one shapes nothing; <see cref="Prepare"/> shapes all its text, which is the slow part (tens of milliseconds
/// for a long chapter), so a reader makes and prepares the layout of a chapter off the UI thread, then hands it over.
/// Changing <see cref="Width"/> afterwards only breaks lines again (a few milliseconds for a long chapter), and
/// <see cref="PageHeight"/> only cuts the pages again: both are fine on the UI thread as a window is resized. Another
/// font or size is another layout. Not thread-safe: one thread at a time uses a layout.
/// </para>
/// <para>
/// Pages are cut where a line ends (or a table's row, or around an image), keeping at least two lines of a paragraph
/// at the foot of a page and two at the head of the next where it has enough, and a heading with what follows it;
/// a page always takes something, so a page shorter than a line still advances. The space between blocks is left out
/// at the top of a page.
/// </para>
/// </remarks>
public sealed class FlowDocumentLayout
{
    /// <summary>Space between a list item's marker and its text, in ems of the marker's size.</summary>
    private const float MarkerGap = 0.5f;

    /// <summary>The space inside a table's cells, in ems of the body text: across and down.</summary>
    private const float CellPaddingX = 0.4f, CellPaddingY = 0.2f;

    private const int Orphans = 2, Widows = 2;

    private readonly Box[] _boxes;
    private readonly float _em;
    private readonly List<TextLayout> _drawn = new();
    private readonly List<Rect> _scratch = new();
    private readonly List<Rect> _flowScratch = new();
    // The index of each block's first line among the flow's, and the flow's line count after the last block.
    private readonly int[] _firstLine;
    private float _width;
    private float _pageHeight;
    private bool _arranged;
    private float _height;
    private ImmutableArray<FlowPage> _pages;

    /// <param name="width">The width of the column, in logical units (see <see cref="Width"/>).</param>
    /// <param name="pageHeight">The height of a page (see <see cref="PageHeight"/>).</param>
    public FlowDocumentLayout(FlowDocument document, FontLibrary fonts, FlowSettings settings, float width, float pageHeight)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(settings);
        Document = document;
        Settings = settings;
        _em = settings.Size;
        Width = width;
        PageHeight = pageHeight;
        var styles = new StyleCache(fonts, settings, document.Language);
        _boxes = new Box[document.Blocks.Length];
        _firstLine = new int[_boxes.Length + 1];
        for (var i = 0; i < _boxes.Length; i++)
        {
            _boxes[i] = document.Blocks[i] switch
            {
                TextBlock text => new TextBox(text, styles, settings, fonts),
                ImageBlock image => new ImageBox(image.Image),
                RuleBlock rule => new RuleBox(rule.Width),
                TableBlock table => new TableBox(table, styles, settings, fonts),
                var other => throw new ArgumentException($"{other.GetType().Name} isn't a block this layout knows.", nameof(document)),
            };
        }
    }

    public FlowDocument Document { get; }

    public FlowSettings Settings { get; }

    /// <summary>The width of the column the blocks are set in, in logical units.</summary>
    public float Width
    {
        get => _width;
        set
        {
            if (!(value >= 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A width is finite and not negative.");
            if (value == _width) return;
            _width = value;
            _arranged = false;
        }
    }

    /// <summary>
    /// The height of a page, in logical units: what <see cref="Pages"/> are cut to, and what an image is scaled down to
    /// fit within, in the flow too (a scrolling reader gives its viewport's height).
    /// </summary>
    public float PageHeight
    {
        get => _pageHeight;
        set
        {
            if (!(value > 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A page's height is positive and finite.");
            if (value == _pageHeight) return;
            _pageHeight = value;
            _arranged = false;
        }
    }

    /// <summary>The height of the flow: all the blocks, one under another.</summary>
    public float Height
    {
        get
        {
            Arrange();
            return _height;
        }
    }

    /// <summary>The pages, cut from the flow at the current width and page height.</summary>
    public ImmutableArray<FlowPage> Pages
    {
        get
        {
            Arrange();
            if (_pages.IsDefault) _pages = Paginate();
            return _pages;
        }
    }

    /// <summary>Shapes and lays out all the text now, rather than when it is first needed: for a layout made off the UI thread.</summary>
    public void Prepare() => _ = Pages;

    /// <summary>Where block <paramref name="index"/> is in the flow: its box, without the space around it.</summary>
    public Rect GetBlockBounds(int index)
    {
        Arrange();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _boxes.Length);
        var box = _boxes[index];
        return new Rect(box.Left, box.Top, box.ContentWidth, box.Height);
    }

    /// <summary>The page the text at <paramref name="offset"/> is on (a position the reader was at, a bookmark).</summary>
    public int PageOf(int offset)
    {
        var pages = Pages;
        offset = Math.Clamp(offset, 0, Document.Text.Length);
        for (var i = pages.Length - 1; i > 0; i--)
        {
            if (pages[i].Start <= offset) return i;
        }
        return 0;
    }

    // ---- Laying out ----

    private void Arrange()
    {
        if (_arranged) return;
        var top = 0f;
        var below = 0f;
        for (var i = 0; i < _boxes.Length; i++)
        {
            var box = _boxes[i];
            var spacing = Document.Blocks[i].Spacing;
            if (i > 0) top += Math.Max(below, spacing.Above * _em);
            box.Left = spacing.Left * _em;
            box.ContentWidth = Math.Max(0, _width - ((spacing.Left + spacing.Right) * _em));
            box.Arrange(this);
            box.Top = top;
            top += box.Height;
            below = spacing.Below * _em;
            _firstLine[i + 1] = _firstLine[i] + box.PieceCount;
        }
        _height = top;
        _pages = default;
        _arranged = true;
    }

    // ---- Cutting pages ----

    private ImmutableArray<FlowPage> Paginate()
    {
        var pages = ImmutableArray.CreateBuilder<FlowPage>();
        var slices = ImmutableArray.CreateBuilder<FlowSlice>();
        // The flow's y that the page's top is at.
        var anchor = 0f;
        var height = _pageHeight;

        void NewPage()
        {
            if (slices.Count == 0) return;
            pages.Add(new FlowPage(pages.Count, StartOf(slices[0]), slices.ToImmutable()));
            slices.Clear();
        }

        void Place(int block, int first, int count)
        {
            var box = _boxes[block];
            var top = box.Top + box.PieceTop(first);
            var bottom = box.Top + box.PieceBottom(first + count - 1);
            if (slices.Count == 0) anchor = top;
            slices.Add(new FlowSlice(block, first, count, top, bottom, top - anchor));
        }

        // Whether the flow from top (where an empty page would start) down to bottom fits on the page started.
        bool Fits(float top, float bottom) => bottom - (slices.Count == 0 ? top : anchor) <= height + 0.01f;

        for (var b = 0; b < _boxes.Length; b++)
        {
            var box = _boxes[b];
            var block = Document.Blocks[b];
            if (block.Spacing.PageBreakBefore) NewPage();
            var pieces = box.PieceCount;
            // A heading goes over with what follows it, when the two don't fit together.
            if (block.Spacing.KeepWithNext && slices.Count > 0 && pieces > 0 && !Fits(box.Top, KeptBottom(b, 0)) && FitsOnEmptyPage(b)) NewPage();
            for (var first = 0; first < pieces;)
            {
                // How many pieces from first fit on this page.
                var count = 0;
                var top = box.Top + box.PieceTop(first);
                while (first + count < pieces && Fits(top, box.Top + box.PieceBottom(first + count))) count++;
                if (first + count == pieces)
                {
                    Place(b, first, count);
                    break;
                }
                if (box.KeepsLinesTogether)
                {
                    // At least two lines at the foot of a page, and two at the head of the next.
                    var remaining = pieces - first;
                    if (count > 0 && remaining - count < Widows && remaining >= Orphans + Widows) count = remaining - Widows;
                    if (count > 0 && count < Orphans && remaining >= Orphans) count = 0;
                }
                if (count == 0 && slices.Count == 0) count = 1; // A page always takes something.
                if (count > 0) Place(b, first, count);
                first += count;
                NewPage();
            }
        }
        NewPage();
        if (pages.Count == 0) pages.Add(new FlowPage(0, 0, []));
        return pages.ToImmutable();
    }

    /// <summary>
    /// The flow's y down to which block <paramref name="block"/> must fit to be kept with the next: the end of its first
    /// pieces from <paramref name="depth"/> on, and, for a block kept with the next, all of it and the next's start.
    /// </summary>
    private float KeptBottom(int block, int depth)
    {
        var box = _boxes[block];
        // A block that starts a page of its own is never on one with what is before it.
        var keep = Document.Blocks[block].Spacing.KeepWithNext && depth < 4 && block + 1 < _boxes.Length &&
            !Document.Blocks[block + 1].Spacing.PageBreakBefore;
        if (keep && box.PieceCount > 0) return KeptBottom(block + 1, depth + 1);
        if (box.PieceCount == 0) return box.Top;
        var lines = box.KeepsLinesTogether ? Math.Min(Orphans, box.PieceCount) : 1;
        return box.Top + box.PieceBottom(lines - 1);
    }

    /// <summary>Whether a block kept with the next fits with its start on a page of its own: if not, moving it gains nothing.</summary>
    private bool FitsOnEmptyPage(int block) => KeptBottom(block, 0) - _boxes[block].Top <= _pageHeight;

    private int StartOf(FlowSlice slice) => Document.BlockStart(slice.Block) + _boxes[slice.Block].PieceStart(slice.First);

    // ---- Drawing ----

    /// <summary>
    /// Draws the part of the flow from <paramref name="top"/> to <paramref name="bottom"/> (as a scrolling reader shows
    /// it), with the flow's top left at <paramref name="origin"/>. Call <see cref="FinishDrawing"/> once the frame's
    /// drawing is done.
    /// </summary>
    public void Draw(DrawingContext context, Point origin, float top, float bottom, FlowPaint paint)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(paint);
        Arrange();
        for (var b = FirstBlockBelow(top); b < _boxes.Length && _boxes[b].Top < bottom; b++)
        {
            var box = _boxes[b];
            var first = 0;
            while (first < box.PieceCount - 1 && box.Top + box.PieceBottom(first) <= top) first++;
            var last = first;
            while (last < box.PieceCount - 1 && box.Top + box.PieceTop(last + 1) < bottom) last++;
            if (box.PieceCount > 0) box.Draw(this, context, new Point(origin.X + box.Left, origin.Y + box.Top), first, last - first + 1, paint);
        }
    }

    /// <summary>Draws <paramref name="page"/> with its top left at <paramref name="origin"/>. Call <see cref="FinishDrawing"/> once the frame's drawing is done.</summary>
    public void DrawPage(DrawingContext context, Point origin, FlowPage page, FlowPaint paint)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(paint);
        Arrange();
        foreach (var slice in page.Slices)
        {
            var box = _boxes[slice.Block];
            var y = origin.Y + slice.PageTop - slice.FlowTop + box.Top;
            box.Draw(this, context, new Point(origin.X + box.Left, y), slice.First, slice.Count, paint);
        }
    }

    /// <summary>
    /// Ends a frame's drawing: releases, to the context's recycler, the glyph runs of text broken again that the frame
    /// didn't draw (see <see cref="TextLayout.FinishDrawing"/>). A layout drawn into several display lists may instead
    /// be finished after each, as long as every list it is in is recorded again (before it is drawn) once its lines
    /// are broken again: when <see cref="Width"/> or <see cref="PageHeight"/> changes.
    /// </summary>
    public void FinishDrawing(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var layout in _drawn) layout.FinishDrawing(context);
        _drawn.Clear();
        foreach (var box in _boxes) box.Drawn = false;
    }

    /// <summary>Notes that a box drew its text this frame, for <see cref="FinishDrawing"/>.</summary>
    private void Drew(Box box)
    {
        if (box.Drawn) return;
        box.Drawn = true;
        box.AddLayouts(_drawn);
    }

    private int FirstBlockBelow(float y)
    {
        var low = 0;
        var high = _boxes.Length;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (_boxes[middle].Top + _boxes[middle].Height <= y) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    // ---- Positions ----

    /// <summary>The offset in the document nearest <paramref name="point"/>, in the flow.</summary>
    public int HitTest(Point point)
    {
        Arrange();
        if (_boxes.Length == 0) return 0;
        var b = Math.Min(FirstBlockBelow(point.Y), _boxes.Length - 1);
        // In the space between two blocks, the nearer.
        if (b > 0 && point.Y < _boxes[b].Top && _boxes[b].Top - point.Y > point.Y - (_boxes[b - 1].Top + _boxes[b - 1].Height)) b--;
        var box = _boxes[b];
        var local = new Point(point.X - box.Left, Math.Clamp(point.Y - box.Top, 0, Math.Max(box.Height - 0.01f, 0)));
        return Document.BlockStart(b) + box.HitTest(local);
    }

    /// <summary>The offset nearest <paramref name="point"/> on <paramref name="page"/>, from its top left.</summary>
    public int HitTest(FlowPage page, Point point)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Slices.IsEmpty) return page.Start;
        var slice = page.Slices[0];
        foreach (var candidate in page.Slices)
        {
            if (point.Y >= candidate.PageTop) slice = candidate;
        }
        var flowY = Math.Clamp(point.Y - slice.PageTop + slice.FlowTop, slice.FlowTop, Math.Max(slice.FlowTop, slice.FlowBottom - 0.01f));
        return HitTest(new Point(point.X, flowY));
    }

    /// <summary>
    /// The offset of what is drawn under <paramref name="point"/> in the flow (a character, an image); -1 where nothing
    /// is (a margin, the space between blocks or past a line's end, a rule). Unlike <see cref="HitTest(Point)"/>, which
    /// finds the nearest place for a caret, this is what was pointed at: a link is followed only where its text is.
    /// </summary>
    public int GetCharacterAt(Point point)
    {
        Arrange();
        var b = FirstBlockBelow(point.Y);
        if (b == _boxes.Length) return -1;
        var box = _boxes[b];
        if (point.Y < box.Top || point.X < box.Left || point.X >= box.Left + box.ContentWidth) return -1;
        var local = box.CharacterAt(new Point(point.X - box.Left, point.Y - box.Top));
        return local < 0 ? -1 : Document.BlockStart(b) + local;
    }

    /// <summary>What is drawn under <paramref name="point"/> on <paramref name="page"/>, from its top left, as <see cref="GetCharacterAt(Point)"/>.</summary>
    public int GetCharacterAt(FlowPage page, Point point)
    {
        ArgumentNullException.ThrowIfNull(page);
        foreach (var slice in page.Slices)
        {
            if (point.Y >= slice.PageTop && point.Y < slice.PageTop + (slice.FlowBottom - slice.FlowTop))
            {
                return GetCharacterAt(new Point(point.X, point.Y - slice.PageTop + slice.FlowTop));
            }
        }
        return -1;
    }

    /// <summary>The caret at <paramref name="offset"/>, in the flow.</summary>
    public Rect GetCaretBounds(int offset)
    {
        Arrange();
        if (_boxes.Length == 0) return new Rect(0, 0, 0, _em);
        offset = Math.Clamp(offset, 0, Document.Text.Length);
        var b = Document.BlockAt(offset);
        var box = _boxes[b];
        var caret = box.Caret(offset - Document.BlockStart(b));
        return new Rect(caret.X + box.Left, caret.Y + box.Top, caret.Width, caret.Height);
    }

    /// <summary>
    /// The caret at <paramref name="offset"/> on <paramref name="page"/>, from its top left; null if it isn't on it.
    /// </summary>
    public Rect? GetCaretBounds(FlowPage page, int offset)
    {
        ArgumentNullException.ThrowIfNull(page);
        var caret = GetCaretBounds(offset);
        foreach (var slice in page.Slices)
        {
            var middle = caret.Y + (caret.Height / 2);
            if (middle >= slice.FlowTop && middle <= slice.FlowBottom) return caret with { Y = caret.Y - slice.FlowTop + slice.PageTop };
        }
        return null;
    }

    /// <summary>Adds to <paramref name="bounds"/> rectangles covering the text from <paramref name="start"/> to <paramref name="end"/>, in the flow.</summary>
    public void GetSelectionBounds(int start, int end, List<Rect> bounds)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        Arrange();
        start = Math.Clamp(start, 0, Document.Text.Length);
        end = Math.Clamp(end, start, Document.Text.Length);
        if (start == end || _boxes.Length == 0) return;
        for (var b = Document.BlockAt(start); b < _boxes.Length && Document.BlockStart(b) < end; b++)
        {
            var box = _boxes[b];
            var blockStart = Document.BlockStart(b);
            _scratch.Clear();
            box.Selection(Math.Max(start - blockStart, 0), end - blockStart, _scratch);
            foreach (var rect in _scratch) bounds.Add(new Rect(rect.X + box.Left, rect.Y + box.Top, rect.Width, rect.Height));
        }
    }

    /// <summary>As <see cref="GetSelectionBounds(int, int, List{Rect})"/>, the parts on <paramref name="page"/>, from its top left.</summary>
    /// <remarks>Only the text on the page is looked at, so a page costs the same however long the selection.</remarks>
    public void GetSelectionBounds(FlowPage page, int start, int end, List<Rect> bounds)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(bounds);
        var pages = Pages;
        var pageEnd = page.Index + 1 < pages.Length ? pages[page.Index + 1].Start : Document.Text.Length;
        start = Math.Max(start, page.Start);
        end = Math.Min(end, pageEnd);
        if (end <= start) return;
        _flowScratch.Clear();
        GetSelectionBounds(start, end, _flowScratch);
        foreach (var rect in _flowScratch)
        {
            foreach (var slice in page.Slices)
            {
                var top = Math.Max(rect.Top, slice.FlowTop);
                var bottom = Math.Min(rect.Bottom, slice.FlowBottom);
                if (bottom <= top) continue;
                bounds.Add(new Rect(rect.X, top - slice.FlowTop + slice.PageTop, rect.Width, bottom - top));
            }
        }
    }

    // ---- Moving through the text ----
    //
    // As the keys move a caret: by character and word in the order the text reads, by character on the screen, by
    // line. Within a block each step is its text layout's (a grapheme, a word as UAX #29 has it, the next caret stop on
    // the screen); between blocks the line feed after a block is a step of its own. An image is one character and one
    // word; a rule has no text, so its one position is passed through; a table's tabs and the line feeds between its
    // rows are steps between its cells.

    /// <summary>The character boundary after <paramref name="offset"/>; the text's length at its end.</summary>
    public int GetNextCharacterBoundary(int offset)
    {
        Arrange();
        var text = Document.Text.Length;
        if (_boxes.Length == 0 || offset >= text) return text;
        var (b, local) = Locate(Math.Max(offset, 0));
        var start = Document.BlockStart(b);
        return local < BlockLength(b) ? start + _boxes[b].NextBoundary(local) : Document.BlockStart(b + 1);
    }

    /// <summary>The character boundary before <paramref name="offset"/>; zero at the start.</summary>
    public int GetPreviousCharacterBoundary(int offset)
    {
        Arrange();
        if (_boxes.Length == 0 || offset <= 0) return 0;
        offset = Math.Min(offset, Document.Text.Length);
        var b = Document.BlockAt(offset);
        var start = Document.BlockStart(b);
        var local = offset - start;
        // Back over the line feed ending the block before, or the last block's at the end of the text.
        if (local == 0) return start - 1;
        if (local > BlockLength(b)) return start + BlockLength(b);
        return start + _boxes[b].PreviousBoundary(local);
    }

    /// <summary>
    /// Where the word movement forward from <paramref name="offset"/> stops: at the end of the next word, in this
    /// block or a later one (as <see cref="TextLayout.GetNextWordEnd"/> within a block), or at the text's end.
    /// </summary>
    public int GetNextWordEnd(int offset)
    {
        Arrange();
        var text = Document.Text.Length;
        if (_boxes.Length == 0 || offset >= text) return text;
        var (b, local) = Locate(Math.Max(offset, 0));
        while (true)
        {
            if (local < BlockLength(b))
            {
                var end = _boxes[b].NextWordEnd(local);
                if (end > local) return Document.BlockStart(b) + end;
            }
            if (++b == _boxes.Length) return text;
            local = 0;
        }
    }

    /// <summary>
    /// Where the word movement backward from <paramref name="offset"/> stops: at the start of the word before, in this
    /// block or an earlier one, or at the text's start.
    /// </summary>
    public int GetPreviousWordStart(int offset)
    {
        Arrange();
        if (_boxes.Length == 0 || offset <= 0) return 0;
        var (b, local) = Locate(Math.Min(offset, Document.Text.Length));
        while (true)
        {
            if (local > 0)
            {
                var start = _boxes[b].PreviousWordStart(local);
                if (start < local) return Document.BlockStart(b) + start;
            }
            if (--b < 0) return 0;
            local = BlockLength(b);
        }
    }

    /// <summary>
    /// The caret position one character left or right of <paramref name="position"/> on the screen, as the arrow keys
    /// move (see <see cref="TextLayout.MoveVisually"/>): within a block's lines, and off a block's end onto the next
    /// block in reading order (the block after for a left-to-right line, moving right), entering it from the side moved
    /// toward. Returns the position itself at the text's visual ends.
    /// </summary>
    public TextPosition MoveVisually(TextPosition position, bool toRight)
    {
        Arrange();
        if (_boxes.Length == 0) return new TextPosition(0);
        var (b, local) = Locate(position);
        var box = _boxes[b];
        var start = Document.BlockStart(b);
        var moved = box.MoveVisually(local, toRight);
        if (moved != local) return new TextPosition(start + moved.Offset, moved.Affinity);
        var forward = toRight != box.IsRightToLeft(box.PieceOf(local));
        var target = forward ? b + 1 : b - 1;
        if (target < 0 || target >= _boxes.Length) return position;
        var next = _boxes[target];
        var piece = forward ? 0 : next.PieceCount - 1;
        var entry = toRight ? next.LineLeft(piece) : next.LineRight(piece);
        return new TextPosition(Document.BlockStart(target) + entry.Offset, entry.Affinity);
    }

    /// <summary>The block an offset is in, and the offset in its text: the end of the text is the end of the last block's.</summary>
    private (int Block, int Local) Locate(int offset)
    {
        var b = Document.BlockAt(offset);
        return (b, Math.Min(offset - Document.BlockStart(b), BlockLength(b)));
    }

    /// <summary>
    /// The block a position is in, and the position in its text. Affinity tells the two lines of a wrap apart within a
    /// block; at a block's start the line feed before it ends the block before, so a position there is in this one.
    /// </summary>
    private (int Block, TextPosition Local) Locate(TextPosition position)
    {
        var (b, local) = Locate(Math.Clamp(position.Offset, 0, Document.Text.Length));
        return (b, new TextPosition(local, local > 0 ? position.Affinity : CaretAffinity.Downstream));
    }

    /// <summary>How long block <paramref name="index"/>'s text is, without the line feed after it.</summary>
    private int BlockLength(int index) => Document.BlockStart(index + 1) - Document.BlockStart(index) - 1;

    // ---- Lines ----
    //
    // The flow's lines are its pieces: lines of text, images, rules and tables' rows, each a line, in order. Their
    // ranges cover the text end to end: the line feed after a block is in its last line.

    /// <summary>How many lines the flow has: lines of text, and images, rules and tables' rows, each a line. At least one.</summary>
    public int LineCount
    {
        get
        {
            Arrange();
            return Math.Max(1, _firstLine[_boxes.Length]);
        }
    }

    /// <summary>The line the text at <paramref name="offset"/> is on; the last line for the end of the text.</summary>
    public int GetLineIndex(int offset)
    {
        Arrange();
        if (_boxes.Length == 0) return 0;
        offset = Math.Clamp(offset, 0, Document.Text.Length);
        var b = Document.BlockAt(offset);
        var box = _boxes[b];
        var local = offset - Document.BlockStart(b);
        var low = 0;
        var high = box.PieceCount - 1;
        while (low < high)
        {
            var middle = (low + high + 1) >>> 1;
            if (box.PieceStart(middle) <= local) low = middle;
            else high = middle - 1;
        }
        return _firstLine[b] + low;
    }

    /// <summary>
    /// The text of line <paramref name="line"/>: from its start to the next line's (the line feed after a block in
    /// the block's last line), or to the end of the text for the last.
    /// </summary>
    public (int Start, int End) GetLineRange(int line)
    {
        var (b, piece) = Line(line);
        if (b < 0) return (0, 0);
        var start = Document.BlockStart(b) + _boxes[b].PieceStart(piece);
        var end = piece + 1 < _boxes[b].PieceCount ? Document.BlockStart(b) + _boxes[b].PieceStart(piece + 1) : Document.BlockStart(b + 1);
        return (start, end);
    }

    /// <summary>Where line <paramref name="line"/> is in the flow: across its block's box, from its top to its bottom.</summary>
    public Rect GetLineBounds(int line)
    {
        var (b, piece) = Line(line);
        if (b < 0) return new Rect(0, 0, _width, _em);
        var box = _boxes[b];
        var top = box.PieceTop(piece);
        return new Rect(box.Left, box.Top + top, box.ContentWidth, box.PieceBottom(piece) - top);
    }

    /// <summary>
    /// The line at <paramref name="y"/> in the flow: the first whose bottom is below it (the next line, in the space
    /// between two), the last past the end.
    /// </summary>
    public int GetLineAt(float y)
    {
        Arrange();
        if (_boxes.Length == 0) return 0;
        var b = FirstBlockBelow(y);
        if (b == _boxes.Length) return _firstLine[_boxes.Length] - 1;
        var box = _boxes[b];
        var piece = 0;
        while (piece < box.PieceCount - 1 && box.Top + box.PieceBottom(piece) <= y) piece++;
        return _firstLine[b] + piece;
    }

    /// <summary>
    /// The word at <paramref name="offset"/> (with the spaces after it, as a double click selects), within its block:
    /// an image whole, nothing in a rule.
    /// </summary>
    public (int Start, int End) GetWordRange(int offset)
    {
        Arrange();
        if (_boxes.Length == 0) return (0, 0);
        offset = Math.Clamp(offset, 0, Document.Text.Length);
        var b = Document.BlockAt(offset);
        var blockStart = Document.BlockStart(b);
        var (start, end) = _boxes[b].WordRange(Math.Min(offset - blockStart, Document.BlockStart(b + 1) - blockStart - 1));
        return (blockStart + start, blockStart + end);
    }

    /// <summary>
    /// The line <paramref name="position"/> is on: at a wrap within a block, the line before for an upstream position
    /// (the end of a line) and the line after for a downstream one; the last line for the end of the text.
    /// </summary>
    public int GetLineIndex(TextPosition position)
    {
        Arrange();
        if (_boxes.Length == 0) return 0;
        var (b, local) = Locate(position);
        return _firstLine[b] + _boxes[b].PieceOf(local);
    }

    /// <summary>The caret at <paramref name="position"/>, in the flow: at a wrap, on the line its affinity picks.</summary>
    public Rect GetCaretBounds(TextPosition position)
    {
        Arrange();
        if (_boxes.Length == 0) return new Rect(0, 0, 0, _em);
        var (b, local) = Locate(position);
        var box = _boxes[b];
        var caret = box.Caret(local);
        return new Rect(caret.X + box.Left, caret.Y + box.Top, caret.Width, caret.Height);
    }

    /// <summary>Where line <paramref name="line"/> starts in the text.</summary>
    public TextPosition GetLineStart(int line) => LinePosition(line, static (box, piece) => box.LineStart(piece));

    /// <summary>Where line <paramref name="line"/>'s text ends: before a line separator or the line feed after its block, sticking to the line.</summary>
    public TextPosition GetLineEnd(int line) => LinePosition(line, static (box, piece) => box.LineEnd(piece));

    /// <summary>The caret position at line <paramref name="line"/>'s left end on the screen.</summary>
    public TextPosition GetLineLeft(int line) => LinePosition(line, static (box, piece) => box.LineLeft(piece));

    /// <summary>The caret position at line <paramref name="line"/>'s right end on the screen.</summary>
    public TextPosition GetLineRight(int line) => LinePosition(line, static (box, piece) => box.LineRight(piece));

    /// <summary>Whether line <paramref name="line"/> reads right to left (a line of a right-to-left paragraph).</summary>
    public bool IsLineRightToLeft(int line)
    {
        var (b, piece) = Line(line);
        return b >= 0 && _boxes[b].IsRightToLeft(piece);
    }

    /// <summary>The caret position on line <paramref name="line"/> nearest <paramref name="x"/> in the flow, as moving up or down a line keeps the caret's x.</summary>
    public TextPosition HitTestLine(int line, float x)
    {
        var (b, piece) = Line(line);
        if (b < 0) return new TextPosition(0);
        var box = _boxes[b];
        var local = box.HitTestPiece(piece, x - box.Left);
        return new TextPosition(Document.BlockStart(b) + local.Offset, local.Affinity);
    }

    private TextPosition LinePosition(int line, Func<Box, int, TextPosition> get)
    {
        var (b, piece) = Line(line);
        if (b < 0) return new TextPosition(0);
        var local = get(_boxes[b], piece);
        return new TextPosition(Document.BlockStart(b) + local.Offset, local.Affinity);
    }

    /// <summary>The block and piece of line <paramref name="line"/>, or (-1, 0) for a flow without blocks.</summary>
    private (int Block, int Piece) Line(int line)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(line);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(line, LineCount);
        if (_boxes.Length == 0) return (-1, 0);
        var b = Array.BinarySearch(_firstLine, 0, _boxes.Length, line);
        // Several blocks may start at the same line only if some have no pieces, which none have: still, take the last.
        if (b < 0) b = ~b - 1;
        while (b + 1 < _boxes.Length && _firstLine[b + 1] <= line) b++;
        return (b, line - _firstLine[b]);
    }

    // ---- Boxes ----

    /// <summary>Text styles for spans, made once per distinct style, size and font, and shared.</summary>
    private sealed class StyleCache(FontLibrary fonts, FlowSettings settings, string language)
    {
        private readonly Dictionary<(SpanStyle Span, float Size, FontRole Font), TextStyle> _styles = new();

        public FontLibrary Fonts => fonts;

        public TextStyle Get(SpanStyle span, float blockScale, FontRole blockFont)
        {
            var font = span.Font == FontRole.Body ? blockFont : span.Font;
            var size = settings.Size * blockScale * span.Scale;
            if (_styles.TryGetValue((span, size, font), out var style)) return style;
            var description = new FontDescription(settings.FamiliesOf(font), span.Weight, style: span.Italic ? FontStyle.Italic : FontStyle.Normal);
            style = new TextStyle(description, size, span.Language ?? language, span.SmallCaps ? [new FontFeature("smcp")] : null);
            _styles[(span, size, font)] = style;
            return style;
        }

        /// <summary>The style runs of a block's text, with the shifts of its raised and lowered spans in its size.</summary>
        public TextStyleRun[] Runs(TextBlock block, FontRole blockFont)
        {
            var size = settings.Size * block.Scale;
            if (block.Spans.IsEmpty) return [new TextStyleRun(0, Get(SpanStyle.Plain, block.Scale, blockFont))];
            var runs = new TextStyleRun[block.Spans.Length];
            for (var i = 0; i < runs.Length; i++)
            {
                var span = block.Spans[i];
                runs[i] = new TextStyleRun(span.Start, Get(span.Style, block.Scale, blockFont), span.Style.Paint, span.Style.Decoration,
                    span.Style.BaselineShift * size);
            }
            return runs;
        }
    }

    private abstract class Box
    {
        /// <summary>Where the box is in the flow, and how wide its content is (the column less its margins).</summary>
        public float Left, Top, ContentWidth, Height;

        /// <summary>Whether it drew text since the frame's drawing was last finished.</summary>
        public bool Drawn;

        /// <summary>The pieces pages are cut between: lines, a table's rows, or the box whole.</summary>
        public abstract int PieceCount { get; }

        /// <summary>Whether the pieces are lines, which pages keep a few of together.</summary>
        public virtual bool KeepsLinesTogether => false;

        public abstract void Arrange(FlowDocumentLayout layout);

        public abstract float PieceTop(int piece);

        public abstract float PieceBottom(int piece);

        /// <summary>The offset in the block's text that a piece starts at.</summary>
        public abstract int PieceStart(int piece);

        public abstract void Draw(FlowDocumentLayout layout, DrawingContext context, Point origin, int first, int count, FlowPaint paint);

        public virtual void AddLayouts(List<TextLayout> layouts)
        {
        }

        /// <summary>The offset in the block's text nearest <paramref name="point"/>, from the box's top left.</summary>
        public abstract int HitTest(Point point);

        /// <summary>The offset in the block's text of what is drawn under <paramref name="point"/>, from the box's top left; -1 for nothing.</summary>
        public abstract int CharacterAt(Point point);

        public abstract Rect Caret(int offset);

        public abstract void Selection(int start, int end, List<Rect> bounds);

        /// <summary>The word at <paramref name="offset"/> in the block's text, as <see cref="GetWordRange"/>.</summary>
        public abstract (int Start, int End) WordRange(int offset);

        // Moving through the block's text (see "Moving through the text"); offsets are in the block's text, without
        // the line feed after it.

        /// <summary>The character boundary after <paramref name="offset"/>, which is before the text's end.</summary>
        public abstract int NextBoundary(int offset);

        /// <summary>The character boundary before <paramref name="offset"/>, which is after the text's start.</summary>
        public abstract int PreviousBoundary(int offset);

        /// <summary>Where the word movement forward from <paramref name="offset"/> stops in the block; the offset itself if nowhere.</summary>
        public abstract int NextWordEnd(int offset);

        /// <summary>Where the word movement backward from <paramref name="offset"/> stops in the block; the offset itself if nowhere.</summary>
        public abstract int PreviousWordStart(int offset);

        /// <summary>One character left or right on the screen within the block; the position itself at its visual ends.</summary>
        public abstract TextPosition MoveVisually(TextPosition position, bool toRight);

        public abstract bool IsRightToLeft(int piece);

        /// <summary>The piece (line, row) <paramref name="position"/> is on.</summary>
        public abstract int PieceOf(TextPosition position);

        public abstract TextPosition LineStart(int piece);

        public abstract TextPosition LineEnd(int piece);

        public abstract TextPosition LineLeft(int piece);

        public abstract TextPosition LineRight(int piece);

        /// <summary>The position on piece <paramref name="piece"/> nearest <paramref name="x"/>, from the box's left.</summary>
        public abstract TextPosition HitTestPiece(int piece, float x);

        /// <summary>The caret at <paramref name="position"/>; at a wrap, on the line its affinity picks.</summary>
        public virtual Rect Caret(TextPosition position) => Caret(position.Offset);

        /// <summary>The images in <paramref name="block"/>'s text at their own size, as its layout first takes them.</summary>
        protected static InlineObject[] NaturalImages(TextBlock block)
        {
            var objects = new InlineObject[block.Images.Length];
            for (var i = 0; i < objects.Length; i++)
            {
                var image = block.Images[i];
                objects[i] = new InlineObject(image.Offset, image.Image.PixelWidth, image.Image.PixelHeight);
            }
            return objects;
        }

        /// <summary>Sets each image in <paramref name="block"/>'s text no wider than <paramref name="width"/> and no taller than a page.</summary>
        protected static void FitImages(TextLayout text, TextBlock block, float width, float pageHeight)
        {
            if (block.Images.IsEmpty) return;
            var objects = new InlineObject[block.Images.Length];
            var changed = false;
            for (var i = 0; i < objects.Length; i++)
            {
                var image = block.Images[i].Image;
                var scale = Math.Min(1, Math.Min(width / image.PixelWidth, pageHeight / image.PixelHeight));
                objects[i] = new InlineObject(block.Images[i].Offset, image.PixelWidth * scale, image.PixelHeight * scale);
                changed |= objects[i] != text.Objects[i];
            }
            if (!changed) return;
            text.SetText(block.Text, text.Styles, objects);
        }

        /// <summary>Draws the images in lines <paramref name="first"/> to <paramref name="first"/> + <paramref name="count"/> of <paramref name="text"/>, set at <paramref name="origin"/>.</summary>
        protected static void DrawImages(TextLayout text, TextBlock block, DrawingContext context, Point origin, int first, int count, FlowPaint paint)
        {
            foreach (var placement in text.ObjectPlacements)
            {
                if (placement.Line < first || placement.Line >= first + count) continue;
                var bounds = placement.Bounds;
                paint.DrawImage(context, block.Images[placement.Index].Image, new Rect(origin.X + bounds.X, origin.Y + bounds.Y, bounds.Width, bounds.Height));
            }
        }
    }

    private sealed class TextBox : Box
    {
        private readonly TextBlock _block;
        private readonly TextLayout _layout;
        private readonly TextLayout? _marker;
        private readonly float _indent;

        public TextBox(TextBlock block, StyleCache styles, FlowSettings settings, FontLibrary fonts)
        {
            _block = block;
            var font = block.Role switch
            {
                BlockRole.Heading => FontRole.Heading,
                BlockRole.Preformatted => FontRole.Monospace,
                _ => FontRole.Body,
            };
            var runs = styles.Runs(block, font);
            _layout = new TextLayout(fonts)
            {
                Alignment = settings.Justify && block.Role == BlockRole.Paragraph && block.Alignment == TextAlignment.Start ? TextAlignment.Justify : block.Alignment,
                LineHeight = block.LineHeight > 0 ? block.LineHeight : settings.LineHeight,
                Hyphenation = settings.Hyphenate && block.Role is BlockRole.Paragraph or BlockRole.ListItem,
            };
            _indent = block.FirstLineIndent * settings.Size;
            _layout.SetText(block.Text, runs, NaturalImages(block));
            _layout.FirstLineIndent = _indent;
            if (block.Marker is { Length: > 0 } marker)
            {
                _marker = new TextLayout(fonts) { LineHeight = _layout.LineHeight };
                _marker.SetText(marker, runs[0].Style);
            }
        }

        public override int PieceCount => _layout.Lines.Length;

        public override bool KeepsLinesTogether => true;

        public override void Arrange(FlowDocumentLayout layout)
        {
            _layout.MaxWidth = ContentWidth;
            FitImages(_layout, _block, ContentWidth, layout._pageHeight);
            Height = _layout.Height;
        }

        public override float PieceTop(int piece) => _layout.Lines[piece].Top;

        public override float PieceBottom(int piece) => _layout.Lines[piece].Top + _layout.Lines[piece].Height;

        public override int PieceStart(int piece) => _layout.Lines[piece].Start;

        public override void Draw(FlowDocumentLayout layout, DrawingContext context, Point origin, int first, int count, FlowPaint paint)
        {
            _layout.Draw(context, origin, paint.Palette, first, count);
            layout.Drew(this);
            if (_marker is not null && first == 0) DrawMarker(context, origin, paint);
            DrawImages(_layout, _block, context, origin, first, count, paint);
        }

        /// <summary>Sets the marker before the first line, on its baseline, in the margin on the side the line starts at.</summary>
        private void DrawMarker(DrawingContext context, Point origin, FlowPaint paint)
        {
            var line = _layout.Lines[0];
            var marker = _marker!;
            var gap = MarkerGap * marker.Styles[0].Style.Size;
            var x = line.IsRightToLeft ? line.Left + line.Width + gap : line.Left - gap - marker.Width;
            marker.Draw(context, new Point(origin.X + x, origin.Y + line.Baseline - marker.Lines[0].Baseline), paint.Palette);
        }

        public override void AddLayouts(List<TextLayout> layouts) => layouts.Add(_layout);

        public override int HitTest(Point point) => _layout.HitTest(point).Offset;

        public override int CharacterAt(Point point) => _layout.GetCharacterAt(point);

        public override Rect Caret(int offset) => _layout.GetCaretBounds(new TextPosition(Math.Min(offset, _block.Text.Length)));

        public override void Selection(int start, int end, List<Rect> bounds) =>
            _layout.GetSelectionBounds(start, Math.Min(end, _block.Text.Length), bounds);

        public override (int Start, int End) WordRange(int offset) => _layout.GetWordRange(new TextPosition(Math.Min(offset, _block.Text.Length)));

        public override int NextBoundary(int offset) => _layout.GetNextGraphemeBoundary(offset);

        public override int PreviousBoundary(int offset) => _layout.GetPreviousGraphemeBoundary(offset);

        public override int NextWordEnd(int offset) => _layout.GetNextWordEnd(offset);

        public override int PreviousWordStart(int offset) => _layout.GetPreviousWordStart(offset);

        public override TextPosition MoveVisually(TextPosition position, bool toRight) => _layout.MoveVisually(position, toRight);

        public override bool IsRightToLeft(int piece) => _layout.Lines[piece].IsRightToLeft;

        public override int PieceOf(TextPosition position) => _layout.GetLineIndex(position);

        public override TextPosition LineStart(int piece) => _layout.GetLineStart(piece);

        public override TextPosition LineEnd(int piece) => _layout.GetLineEnd(piece);

        public override TextPosition LineLeft(int piece) => _layout.GetLineLeft(piece);

        public override TextPosition LineRight(int piece) => _layout.GetLineRight(piece);

        public override TextPosition HitTestPiece(int piece, float x) => _layout.HitTestLine(piece, x);

        public override Rect Caret(TextPosition position) => _layout.GetCaretBounds(position);
    }

    private sealed class ImageBox(ImageSource image) : Box
    {
        private Rect _bounds;

        public override int PieceCount => 1;

        public override void Arrange(FlowDocumentLayout layout)
        {
            var scale = Math.Min(1, Math.Min(ContentWidth / image.PixelWidth, layout._pageHeight / image.PixelHeight));
            var width = image.PixelWidth * scale;
            _bounds = new Rect((ContentWidth - width) / 2, 0, width, image.PixelHeight * scale);
            Height = _bounds.Height;
        }

        public override float PieceTop(int piece) => 0;

        public override float PieceBottom(int piece) => Height;

        public override int PieceStart(int piece) => 0;

        public override void Draw(FlowDocumentLayout layout, DrawingContext context, Point origin, int first, int count, FlowPaint paint) =>
            paint.DrawImage(context, image, new Rect(origin.X + _bounds.X, origin.Y + _bounds.Y, _bounds.Width, _bounds.Height));

        public override int HitTest(Point point) => point.X < _bounds.X + (_bounds.Width / 2) ? 0 : 1;

        public override int CharacterAt(Point point) => _bounds.Contains(point) ? 0 : -1;

        public override Rect Caret(int offset) => new(offset == 0 ? _bounds.X : _bounds.Right, 0, 0, Height);

        public override void Selection(int start, int end, List<Rect> bounds)
        {
            if (start < 1 && end > 0) bounds.Add(_bounds);
        }

        public override (int Start, int End) WordRange(int offset) => (0, 1);

        // One character, and one word: its text is the one U+FFFC.
        public override int NextBoundary(int offset) => 1;

        public override int PreviousBoundary(int offset) => 0;

        public override int NextWordEnd(int offset) => 1;

        public override int PreviousWordStart(int offset) => 0;

        public override TextPosition MoveVisually(TextPosition position, bool toRight)
        {
            var target = toRight ? 1 : 0;
            return position.Offset == target ? position : new TextPosition(target);
        }

        public override bool IsRightToLeft(int piece) => false;

        public override int PieceOf(TextPosition position) => 0;

        public override TextPosition LineStart(int piece) => new(0);

        public override TextPosition LineEnd(int piece) => new(1);

        public override TextPosition LineLeft(int piece) => new(0);

        public override TextPosition LineRight(int piece) => new(1);

        public override TextPosition HitTestPiece(int piece, float x) => new(HitTest(new Point(x, 0)));
    }

    private sealed class RuleBox(float fraction) : Box
    {
        public override int PieceCount => 1;

        public override void Arrange(FlowDocumentLayout layout) => Height = Math.Max(1, layout._em / 16);

        public override float PieceTop(int piece) => 0;

        public override float PieceBottom(int piece) => Height;

        public override int PieceStart(int piece) => 0;

        public override void Draw(FlowDocumentLayout layout, DrawingContext context, Point origin, int first, int count, FlowPaint paint)
        {
            var width = ContentWidth * fraction;
            context.FillRectangle(new Rect(origin.X + ((ContentWidth - width) / 2), origin.Y, width, Height), paint.Rule);
        }

        public override int HitTest(Point point) => 0;

        public override int CharacterAt(Point point) => -1;

        public override Rect Caret(int offset) => new(0, 0, 0, Height);

        public override void Selection(int start, int end, List<Rect> bounds)
        {
        }

        public override (int Start, int End) WordRange(int offset) => (0, 0);

        // No text: its one position, before the line feed after it, is all there is.
        public override int NextBoundary(int offset) => 0;

        public override int PreviousBoundary(int offset) => 0;

        public override int NextWordEnd(int offset) => 0;

        public override int PreviousWordStart(int offset) => 0;

        public override TextPosition MoveVisually(TextPosition position, bool toRight) => position;

        public override bool IsRightToLeft(int piece) => false;

        public override int PieceOf(TextPosition position) => 0;

        public override TextPosition LineStart(int piece) => new(0);

        public override TextPosition LineEnd(int piece) => new(0);

        public override TextPosition LineLeft(int piece) => new(0);

        public override TextPosition LineRight(int piece) => new(0);

        public override TextPosition HitTestPiece(int piece, float x) => new(0);
    }

    private sealed class TableBox : Box
    {
        private readonly TableBlock _table;
        private readonly TextLayout[][] _cells;
        private readonly float[] _natural;
        private readonly float[] _columns;
        private readonly float[] _rowTops;
        private readonly float _padX, _padY;
        private readonly List<Rect> _cellScratch = new();
        private bool _measured;

        public TableBox(TableBlock table, StyleCache styles, FlowSettings settings, FontLibrary fonts)
        {
            _table = table;
            _padX = CellPaddingX * settings.Size;
            _padY = CellPaddingY * settings.Size;
            _cells = new TextLayout[table.Rows.Length][];
            for (var r = 0; r < _cells.Length; r++)
            {
                var row = table.Rows[r];
                _cells[r] = new TextLayout[row.Length];
                for (var c = 0; c < row.Length; c++)
                {
                    var cell = row[c];
                    var layout = new TextLayout(fonts)
                    {
                        Alignment = cell.Alignment,
                        LineHeight = cell.LineHeight > 0 ? cell.LineHeight : settings.LineHeight,
                    };
                    layout.SetText(cell.Text, styles.Runs(cell, cell.Role == BlockRole.Heading ? FontRole.Heading : FontRole.Body), NaturalImages(cell));
                    _cells[r][c] = layout;
                }
            }
            _natural = new float[table.Columns];
            _columns = new float[table.Columns];
            _rowTops = new float[table.Rows.Length + 1];
        }

        public override int PieceCount => _cells.Length;

        public override void Arrange(FlowDocumentLayout layout)
        {
            // Each column as wide as its widest cell's text on one line; if they don't all fit, the width is shared in
            // proportion to that.
            if (!_measured)
            {
                _measured = true;
                foreach (var row in _cells)
                {
                    for (var c = 0; c < row.Length; c++)
                    {
                        row[c].MaxWidth = float.PositiveInfinity;
                        _natural[c] = Math.Max(_natural[c], row[c].Width + (2 * _padX));
                    }
                }
            }
            var total = _natural.Sum();
            for (var c = 0; c < _columns.Length; c++)
            {
                _columns[c] = total <= ContentWidth || total == 0 ? _natural[c] : _natural[c] * ContentWidth / total;
            }
            var top = 0f;
            for (var r = 0; r < _cells.Length; r++)
            {
                _rowTops[r] = top;
                var height = 0f;
                for (var c = 0; c < _cells[r].Length; c++)
                {
                    var width = Math.Max(0, _columns[c] - (2 * _padX));
                    _cells[r][c].MaxWidth = width;
                    FitImages(_cells[r][c], _table.Rows[r][c], width, layout._pageHeight);
                    height = Math.Max(height, _cells[r][c].Height);
                }
                top += height + (2 * _padY);
            }
            _rowTops[_cells.Length] = top;
            Height = top;
        }

        public override float PieceTop(int piece) => _rowTops[piece];

        public override float PieceBottom(int piece) => _rowTops[piece + 1];

        public override int PieceStart(int piece) => _table.CellStart(piece, 0);

        private float ColumnLeft(int column)
        {
            var x = 0f;
            for (var c = 0; c < column; c++) x += _columns[c];
            return x;
        }

        public override void Draw(FlowDocumentLayout layout, DrawingContext context, Point origin, int first, int count, FlowPaint paint)
        {
            for (var r = first; r < first + count; r++)
            {
                var x = 0f;
                for (var c = 0; c < _cells[r].Length; c++)
                {
                    var cellOrigin = new Point(origin.X + x + _padX, origin.Y + _rowTops[r] + _padY);
                    _cells[r][c].Draw(context, cellOrigin, paint.Palette);
                    DrawImages(_cells[r][c], _table.Rows[r][c], context, cellOrigin, 0, _cells[r][c].Lines.Length, paint);
                    x += _columns[c];
                }
            }
        }

        public override int HitTest(Point point)
        {
            var r = 0;
            while (r < _cells.Length - 1 && point.Y >= _rowTops[r + 1]) r++;
            var c = 0;
            while (c < _cells[r].Length - 1 && point.X >= ColumnLeft(c + 1)) c++;
            var cell = _cells[r][c];
            return _table.CellStart(r, c) + cell.HitTest(new Point(point.X - ColumnLeft(c) - _padX, point.Y - _rowTops[r] - _padY)).Offset;
        }

        public override int CharacterAt(Point point)
        {
            for (var r = 0; r < _cells.Length; r++)
            {
                if (point.Y < _rowTops[r] || point.Y >= _rowTops[r + 1]) continue;
                for (var c = 0; c < _cells[r].Length; c++)
                {
                    var left = ColumnLeft(c);
                    if (point.X < left || point.X >= left + _columns[c]) continue;
                    var local = _cells[r][c].GetCharacterAt(new Point(point.X - left - _padX, point.Y - _rowTops[r] - _padY));
                    return local < 0 ? -1 : _table.CellStart(r, c) + local;
                }
                return -1;
            }
            return -1;
        }

        /// <summary>The cell the offset is in, and the offset in it.</summary>
        private (int Row, int Column, int Offset) CellAt(int offset)
        {
            for (var r = 0; r < _cells.Length; r++)
            {
                for (var c = 0; c < _cells[r].Length; c++)
                {
                    var start = _table.CellStart(r, c);
                    if (offset <= start + _table.Rows[r][c].Text.Length) return (r, c, Math.Max(offset - start, 0));
                }
            }
            var last = _cells.Length - 1;
            return (last, _cells[last].Length - 1, _table.Rows[last][^1].Text.Length);
        }

        public override Rect Caret(int offset)
        {
            var (r, c, local) = CellAt(offset);
            var caret = _cells[r][c].GetCaretBounds(new TextPosition(local));
            return caret with { X = caret.X + ColumnLeft(c) + _padX, Y = caret.Y + _rowTops[r] + _padY };
        }

        public override void Selection(int start, int end, List<Rect> bounds)
        {
            var cell = _cellScratch;
            for (var r = 0; r < _cells.Length; r++)
            {
                for (var c = 0; c < _cells[r].Length; c++)
                {
                    var cellStart = _table.CellStart(r, c);
                    var length = _table.Rows[r][c].Text.Length;
                    if (end <= cellStart || start > cellStart + length) continue;
                    cell.Clear();
                    _cells[r][c].GetSelectionBounds(Math.Max(start - cellStart, 0), Math.Min(end - cellStart, length), cell);
                    foreach (var rect in cell) bounds.Add(new Rect(rect.X + ColumnLeft(c) + _padX, rect.Y + _rowTops[r] + _padY, rect.Width, rect.Height));
                }
            }
        }

        public override (int Start, int End) WordRange(int offset)
        {
            var (r, c, local) = CellAt(offset);
            var start = _table.CellStart(r, c);
            var (wordStart, wordEnd) = _cells[r][c].GetWordRange(new TextPosition(local));
            return (start + wordStart, start + wordEnd);
        }

        // Within a cell, its text layout's steps; between cells, over the tab or line feed that parts them.

        private int CellLength(int row, int column) => _table.Rows[row][column].Text.Length;

        private int TextLength
        {
            get
            {
                var last = _cells.Length - 1;
                return _table.CellStart(last, _cells[last].Length - 1) + CellLength(last, _cells[last].Length - 1);
            }
        }

        public override int NextBoundary(int offset)
        {
            var (r, c, local) = CellAt(offset);
            return local < CellLength(r, c) ? _table.CellStart(r, c) + _cells[r][c].GetNextGraphemeBoundary(local) : offset + 1;
        }

        public override int PreviousBoundary(int offset)
        {
            var (r, c, local) = CellAt(offset);
            return local > 0 ? _table.CellStart(r, c) + _cells[r][c].GetPreviousGraphemeBoundary(local) : offset - 1;
        }

        public override int NextWordEnd(int offset)
        {
            var (r, c, local) = CellAt(offset);
            while (true)
            {
                if (local < CellLength(r, c))
                {
                    var end = _cells[r][c].GetNextWordEnd(local);
                    if (end > local) return _table.CellStart(r, c) + end;
                }
                if (++c == _cells[r].Length)
                {
                    if (++r == _cells.Length) return TextLength;
                    c = 0;
                }
                local = 0;
            }
        }

        public override int PreviousWordStart(int offset)
        {
            var (r, c, local) = CellAt(offset);
            while (true)
            {
                if (local > 0)
                {
                    var start = _cells[r][c].GetPreviousWordStart(local);
                    if (start < local) return _table.CellStart(r, c) + start;
                }
                if (--c < 0)
                {
                    if (--r < 0) return 0;
                    c = _cells[r].Length - 1;
                }
                local = CellLength(r, c);
            }
        }

        /// <summary>Within the cell on the screen; off its ends, to the cell before or after in reading order.</summary>
        public override TextPosition MoveVisually(TextPosition position, bool toRight)
        {
            var (r, c, local) = CellAt(position.Offset);
            var start = _table.CellStart(r, c);
            var from = new TextPosition(local, local > 0 ? position.Affinity : CaretAffinity.Downstream);
            var moved = _cells[r][c].MoveVisually(from, toRight);
            if (moved != from) return new TextPosition(start + moved.Offset, moved.Affinity);
            if (toRight) return start + CellLength(r, c) < TextLength ? new TextPosition(start + CellLength(r, c) + 1) : position;
            return start > 0 ? new TextPosition(start - 1) : position;
        }

        public override bool IsRightToLeft(int piece) => false;

        public override int PieceOf(TextPosition position) => CellAt(position.Offset).Row;

        public override TextPosition LineStart(int piece) => new(_table.CellStart(piece, 0));

        public override TextPosition LineEnd(int piece)
        {
            var last = _cells[piece].Length - 1;
            return new TextPosition(_table.CellStart(piece, last) + CellLength(piece, last));
        }

        public override TextPosition LineLeft(int piece) => LineStart(piece);

        public override TextPosition LineRight(int piece) => LineEnd(piece);

        public override TextPosition HitTestPiece(int piece, float x) => new(HitTest(new Point(x, (_rowTops[piece] + _rowTops[piece + 1]) / 2)));
    }
}

/// <summary>
/// A stretch of the flow set on a page: pieces <see cref="First"/> to <see cref="First"/> + <see cref="Count"/> of
/// block <see cref="Block"/> (lines, a table's rows, or the block whole), which run from <see cref="FlowTop"/> to
/// <see cref="FlowBottom"/> in the flow, set from <see cref="PageTop"/> on the page.
/// </summary>
public readonly record struct FlowSlice(int Block, int First, int Count, float FlowTop, float FlowBottom, float PageTop);

/// <summary>A page of a <see cref="FlowDocumentLayout"/>: the slices of the flow on it, and the offset its text starts at.</summary>
public sealed class FlowPage(int index, int start, ImmutableArray<FlowSlice> slices)
{
    public int Index { get; } = index;

    /// <summary>The offset in the document of the first text on the page.</summary>
    public int Start { get; } = start;

    public ImmutableArray<FlowSlice> Slices { get; } = slices;
}

/// <summary>
/// How a <see cref="FlowDocumentLayout"/> is drawn: the brushes its spans' paints pick, the brush of its rules, and
/// the images, which the caller decodes (only those to be seen) and keeps.
/// </summary>
/// <param name="palette">The brushes, by paint; at least as many as the document's spans use.</param>
/// <param name="rule">The brush rules are drawn with.</param>
/// <param name="placeholder">What an image not yet decoded is drawn as.</param>
/// <param name="images">
/// The decoded image for a source to draw at a size (in the layout's units, before any scale the drawing has), or null
/// while it isn't (yet). Knowing the size, the app can give the image at the pixels it shows at: one much larger is
/// sampled down by the renderer, which aliases it.
/// </param>
public sealed class FlowPaint(Brush[] palette, Brush rule, Brush placeholder, Func<ImageSource, Size, Bitmap?> images)
{
    private readonly Func<ImageSource, Size, Bitmap?> _images = images ?? throw new ArgumentNullException(nameof(images));

    public Brush[] Palette { get; } = palette ?? throw new ArgumentNullException(nameof(palette));

    public Brush Rule { get; } = rule;

    public Brush Placeholder { get; } = placeholder;

    internal void DrawImage(DrawingContext context, ImageSource image, Rect bounds)
    {
        if (_images(image, bounds.Size) is { } bitmap) context.DrawBitmap(bitmap, bounds);
        else context.FillRectangle(bounds, Placeholder);
    }
}
