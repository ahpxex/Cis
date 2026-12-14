namespace Cis.Text;

// Positions: hit testing, carets and selections, moving through the text as the keys do, and the flow's lines.
public sealed partial class FlowDocumentLayout
{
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
}
