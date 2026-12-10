namespace Cis.Text;

/// <summary>Which character a caret position sticks to, where one offset has two places on the screen.</summary>
/// <remarks>
/// An offset is ambiguous where a line wraps (the end of one line is the start of the next) and where text changes
/// direction (the end of a left-to-right run and the start of the right-to-left run after it are far apart).
/// </remarks>
public enum CaretAffinity : byte
{
    /// <summary>To the character after the offset: at a wrap, the start of the next line.</summary>
    Downstream,

    /// <summary>To the character before the offset: at a wrap, the end of the line.</summary>
    Upstream,
}

/// <summary>A caret position in a <see cref="TextLayout"/>: a UTF-16 offset and the side it sticks to.</summary>
public readonly record struct TextPosition(int Offset, CaretAffinity Affinity = CaretAffinity.Downstream);

public sealed partial class TextLayout
{
    // Caret stops of the line last moved across, in visual order (reused).
    private CaretStop[] _stops = [];

    /// <summary>The index of the line <paramref name="position"/> is on.</summary>
    public int GetLineIndex(TextPosition position)
    {
        Update();
        var offset = Math.Clamp(position.Offset, 0, _text.Length);
        var lo = 0;
        var hi = _lineCount - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_lines[mid].Start <= offset) lo = mid;
            else hi = mid - 1;
        }
        // At a wrap (no separator between the lines), sticking upstream is the end of the line before.
        if (position.Affinity == CaretAffinity.Upstream && lo > 0 && _lines[lo].Start == offset && ContentEnd(lo - 1) == _lines[lo - 1].End) return lo - 1;
        return lo;
    }

    /// <summary>
    /// Where the caret at <paramref name="position"/> is drawn: a zero-wide rectangle over its line's height, in the
    /// layout's coordinates. On the side of the character it sticks to, where the offset has two places.
    /// </summary>
    public Rect GetCaretBounds(TextPosition position)
    {
        var lineIndex = GetLineIndex(position);
        var line = _lines[lineIndex];
        return new Rect(CaretX(lineIndex, position), line.Top, 0, line.Height);
    }

    /// <summary>The caret position nearest <paramref name="point"/>, in the layout's coordinates.</summary>
    public TextPosition HitTest(Point point)
    {
        Update();
        var lineIndex = _lineCount - 1;
        for (var l = 0; l < _lineCount; l++)
        {
            if (point.Y < _lines[l].Top + _lines[l].Height)
            {
                lineIndex = l;
                break;
            }
        }
        return HitTestLine(lineIndex, point.X);
    }

    /// <summary>
    /// The caret position on line <paramref name="lineIndex"/> nearest <paramref name="x"/>. At the end of a run (where
    /// the line wraps, or the text changes direction) it sticks to the grapheme hit. Moving up or down a line keeps the
    /// caret's x and hits the line above or below with it.
    /// </summary>
    public TextPosition HitTestLine(int lineIndex, float x)
    {
        Update();
        ArgumentOutOfRangeException.ThrowIfNegative(lineIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(lineIndex, _lineCount);
        var line = _lines[lineIndex];
        if (line.RunCount == 0) return new TextPosition(line.Start);
        var first = _runs[line.RunStart];
        var last = _runs[line.RunStart + line.RunCount - 1];
        if (x <= first.X) return GetLineLeft(lineIndex);
        if (x >= last.X + last.Width) return GetLineRight(lineIndex);
        for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
        {
            var run = _runs[r];
            if (x >= run.X + run.Width) continue;
            // The grapheme edge nearest x: the half of a grapheme nearer its leading edge puts the caret before it,
            // sticking to it, and the other half after it. Where two graphemes meet, the one after wins: the caret
            // sticks downstream, as it does everywhere but a line's or run's end.
            var best = new TextPosition(run.Start);
            var bestDistance = float.PositiveInfinity;
            for (var g = run.Start; g < run.End;)
            {
                var next = Math.Min(NextGrapheme(g), run.End);
                var leading = Math.Abs(x - EdgeX(r, g));
                var trailing = Math.Abs(x - EdgeX(r, next));
                if (leading <= bestDistance)
                {
                    best = new TextPosition(g);
                    bestDistance = leading;
                }
                if (trailing < bestDistance)
                {
                    best = new TextPosition(next, CaretAffinity.Upstream);
                    bestDistance = trailing;
                }
                g = next;
            }
            return best;
        }
        return GetLineRight(lineIndex);
    }

    /// <summary>
    /// The offset of the grapheme drawn under <paramref name="point"/>, in the layout's coordinates; -1 where no text is
    /// (above or below the lines, past a line's ends, in the space a first-line indent leaves). Unlike <see cref="HitTest"/>,
    /// which finds the nearest caret position, this is what was pointed at: a link is followed only when its text is.
    /// </summary>
    public int GetCharacterAt(Point point)
    {
        Update();
        for (var l = 0; l < _lineCount; l++)
        {
            var line = _lines[l];
            if (point.Y < line.Top) return -1;
            if (point.Y >= line.Top + line.Height) continue;
            for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
            {
                var run = _runs[r];
                if (point.X < run.X || point.X >= run.X + run.Width) continue;
                for (var g = run.Start; g < run.End;)
                {
                    var next = Math.Min(NextGrapheme(g), run.End);
                    var a = EdgeX(r, g);
                    var b = EdgeX(r, next);
                    if (point.X >= Math.Min(a, b) && point.X < Math.Max(a, b)) return g;
                    g = next;
                }
            }
            return -1;
        }
        return -1;
    }

    /// <summary>
    /// Adds to <paramref name="bounds"/> the rectangles that cover the text from <paramref name="start"/> to <paramref name="end"/>, in the layout's
    /// coordinates: one per run of each line it touches (text that changes direction within a line is selected in
    /// pieces). A line whose separator is selected gets a third of its height past its end, so selecting an empty line
    /// shows.
    /// </summary>
    public void GetSelectionBounds(int start, int end, List<Rect> bounds)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        Update();
        start = Math.Clamp(start, 0, _text.Length);
        end = Math.Clamp(end, start, _text.Length);
        if (start == end) return;
        for (var l = 0; l < _lineCount; l++)
        {
            var line = _lines[l];
            if (line.End <= start && !(line.Start == line.End && line.Start == start)) continue;
            if (line.Start >= end) break;
            for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
            {
                var run = _runs[r];
                var from = Math.Max(start, run.Start);
                var to = Math.Min(end, run.End);
                if (from >= to) continue;
                var x0 = EdgeX(r, from);
                var x1 = EdgeX(r, to);
                bounds.Add(new Rect(Math.Min(x0, x1), line.Top, Math.Abs(x1 - x0), line.Height));
            }
            var contentEnd = ContentEnd(l);
            if (contentEnd < line.End && start <= contentEnd && end > contentEnd)
            {
                var width = line.Height / 3;
                var edge = CaretX(l, new TextPosition(contentEnd, CaretAffinity.Upstream));
                bounds.Add(new Rect(line.IsRightToLeft ? edge - width : edge, line.Top, width, line.Height));
            }
        }
    }

    /// <summary>Where line <paramref name="lineIndex"/> starts in the text.</summary>
    public TextPosition GetLineStart(int lineIndex) => new(LineAt(lineIndex).Start);

    /// <summary>Where line <paramref name="lineIndex"/>'s text ends: before its separator, sticking to the line.</summary>
    public TextPosition GetLineEnd(int lineIndex)
    {
        LineAt(lineIndex);
        return new TextPosition(ContentEnd(lineIndex), CaretAffinity.Upstream);
    }

    /// <summary>The caret position at line <paramref name="lineIndex"/>'s left end on the screen.</summary>
    public TextPosition GetLineLeft(int lineIndex)
    {
        var line = LineAt(lineIndex);
        if (line.RunCount == 0) return new TextPosition(line.Start);
        var run = _runs[line.RunStart];
        return run.IsRightToLeft ? new TextPosition(run.End, CaretAffinity.Upstream) : new TextPosition(run.Start);
    }

    /// <summary>The caret position at line <paramref name="lineIndex"/>'s right end on the screen.</summary>
    public TextPosition GetLineRight(int lineIndex)
    {
        var line = LineAt(lineIndex);
        if (line.RunCount == 0) return new TextPosition(line.Start);
        var run = _runs[line.RunStart + line.RunCount - 1];
        return run.IsRightToLeft ? new TextPosition(run.Start) : new TextPosition(run.End, CaretAffinity.Upstream);
    }

    /// <summary>The grapheme boundary after <paramref name="offset"/> (the text's length at its end).</summary>
    public int GetNextGraphemeBoundary(int offset)
    {
        Update();
        return offset >= _text.Length ? _text.Length : NextGrapheme(Math.Max(offset, 0));
    }

    /// <summary>The grapheme boundary before <paramref name="offset"/> (zero at the start).</summary>
    public int GetPreviousGraphemeBoundary(int offset)
    {
        Update();
        offset = Math.Min(offset, _text.Length);
        if (offset <= 0) return 0;
        // Graphemes don't cross a line's start: search from the line that holds the character before.
        var from = _lines[GetLineIndex(new TextPosition(offset - 1))].Start;
        var previous = from;
        for (var b = from; b < offset; b = NextGrapheme(b)) previous = b;
        return previous;
    }

    /// <summary>
    /// Where the word movement forward from <paramref name="offset"/> stops: past the spaces and punctuation after it,
    /// at the end of the next word (UAX #29 word boundaries), or at the text's end.
    /// </summary>
    public int GetNextWordEnd(int offset)
    {
        Update();
        var start = Math.Clamp(offset, 0, _text.Length);
        while (start < _text.Length)
        {
            var end = Words.NextBoundary(_text.Span, start);
            if (Words.IsWord(_text.Span, start, end)) return end;
            start = end;
        }
        return _text.Length;
    }

    /// <summary>
    /// Where the word movement backward from <paramref name="offset"/> stops: past the spaces and punctuation before
    /// it, at the start of the word before, or at the text's start.
    /// </summary>
    public int GetPreviousWordStart(int offset)
    {
        Update();
        var end = Math.Clamp(offset, 0, _text.Length);
        while (end > 0)
        {
            var start = Words.PreviousBoundary(_text.Span, end);
            if (Words.IsWord(_text.Span, start, end)) return start;
            end = start;
        }
        return 0;
    }

    /// <summary>
    /// The word segment at <paramref name="position"/>, as a double click selects it: the word, run of spaces or
    /// punctuation mark the position sticks to (the segment before it, sticking upstream; else the one after).
    /// </summary>
    public (int Start, int End) GetWordRange(TextPosition position)
    {
        Update();
        var offset = Math.Clamp(position.Offset, 0, _text.Length);
        if (_text.Length == 0) return (0, 0);
        // The character the position sticks to, and the segment holding it.
        var inside = offset;
        if ((position.Affinity == CaretAffinity.Upstream || offset == _text.Length) && offset > 0)
        {
            _ = Utf16.CodePointBefore(_text.Span, offset, out var length);
            inside = offset - length;
        }
        var start = Words.IsBoundary(_text.Span, inside) ? inside : Words.PreviousBoundary(_text.Span, inside);
        return (start, Words.NextBoundary(_text.Span, start));
    }

    /// <summary>
    /// The caret position one grapheme left or right of <paramref name="position"/> on the screen, as the arrow keys
    /// move: across text of either direction, and at a line's end onto the next line in reading order (the line after
    /// for left-to-right paragraphs, the line before for right-to-left ones, moving right; the other way moving left).
    /// Returns the position itself at the text's visual ends.
    /// </summary>
    public TextPosition MoveVisually(TextPosition position, bool toRight)
    {
        var lineIndex = GetLineIndex(position);
        var count = BuildStops(lineIndex);
        var x = CaretX(lineIndex, position);
        var found = FindStop(count, position, x);
        var step = toRight ? 1 : -1;
        for (var i = found + step; i >= 0 && i < count; i += step)
        {
            if (Math.Abs(_stops[i].X - x) > StopTolerance) return _stops[i].Position;
        }

        // Off the line's end: onto the next line in reading order, entering it from the side moved toward.
        var forward = toRight != _lines[lineIndex].IsRightToLeft;
        var target = forward ? lineIndex + 1 : lineIndex - 1;
        if (target < 0 || target >= _lineCount) return position;
        var entry = toRight ? GetLineLeft(target) : GetLineRight(target);
        // Where the lines meet at a wrap, the next line's near end is the same offset: move one grapheme into it.
        if (entry.Offset != position.Offset) return entry;
        count = BuildStops(target);
        x = CaretX(target, entry);
        found = FindStop(count, entry, x);
        for (var i = found + step; i >= 0 && i < count; i += step)
        {
            if (Math.Abs(_stops[i].X - x) > StopTolerance) return _stops[i].Position;
        }
        return entry;
    }

    private const float StopTolerance = 0.01f;

    private TextLine LineAt(int lineIndex)
    {
        Update();
        ArgumentOutOfRangeException.ThrowIfNegative(lineIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(lineIndex, _lineCount);
        return _lines[lineIndex];
    }

    /// <summary>Where line <paramref name="lineIndex"/>'s text ends, before the separator it ends with.</summary>
    private int ContentEnd(int lineIndex)
    {
        var line = _lines[lineIndex];
        var end = line.End;
        while (end > line.Start && _items[_unitItems[end - 1]].Kind == ItemKind.Break) end--;
        return end;
    }

    private int NextGrapheme(int offset) => Graphemes.NextBoundary(_text.Span, offset);

    /// <summary>The caret's x on line <paramref name="lineIndex"/>, at the edge of the character it sticks to.</summary>
    private float CaretX(int lineIndex, TextPosition position)
    {
        var line = _lines[lineIndex];
        if (line.RunCount == 0) return line.Left;
        var offset = Math.Clamp(position.Offset, line.Start, ContentEnd(lineIndex));
        // The character the caret sticks to: after the offset going downstream, before it going upstream, and the
        // other one where the line has none on that side.
        var after = offset < ContentEnd(lineIndex) ? RunHolding(line, offset) : -1;
        var before = offset > line.Start ? RunHolding(line, offset - 1) : -1;
        var run = position.Affinity == CaretAffinity.Upstream ? (before >= 0 ? before : after) : (after >= 0 ? after : before);
        return run >= 0 ? EdgeX(run, offset) : line.Left;
    }

    /// <summary>The index of the run of <paramref name="line"/> holding the character at <paramref name="offset"/>, or -1.</summary>
    private int RunHolding(in TextLine line, int offset)
    {
        for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
        {
            if (_runs[r].Start <= offset && offset < _runs[r].End) return r;
        }
        return -1;
    }

    /// <summary>
    /// The x of the boundary at <paramref name="offset"/> (from the run's start to its end) in run
    /// <paramref name="runIndex"/>: the leading edge of the character there, or the run's trailing edge at its end.
    /// Graphemes within one glyph cluster (a ligature) share its width evenly.
    /// </summary>
    private float EdgeX(int runIndex, int offset)
    {
        var run = _runs[runIndex];
        offset = Math.Clamp(offset, run.Start, run.End);
        var rightToLeft = run.IsRightToLeft;
        // How far the boundary is from the run's leading edge.
        float along;
        if (_items[_unitItems[run.Start]].Kind == ItemKind.Object) along = offset > run.Start ? run.Width : 0;
        else if (run.Typeface is null || run.GlyphCount == 0) along = TabsWidth(runIndex, offset);
        else if (offset == run.End) along = run.Width;
        else along = GlyphsAlong(run, offset);
        // Right to left, measured back from the run's right edge: exactly its left edge at the run's end.
        return rightToLeft ? run.X + (run.Width - along) : run.X + along;
    }

    /// <summary>How far along a glyph run (from its leading edge) the boundary at <paramref name="offset"/> is.</summary>
    private float GlyphsAlong(in TextLayoutRun run, int offset)
    {
        var rightToLeft = run.IsRightToLeft;
        var end = run.GlyphStart + run.GlyphCount;
        // Walk the clusters in logical order: forward through the glyphs left to right, backward right to left.
        var along = 0f;
        var g = rightToLeft ? end - 1 : run.GlyphStart;
        var step = rightToLeft ? -1 : 1;
        while (g >= run.GlyphStart && g < end)
        {
            var cluster = _glyphClusters[g];
            var width = 0f;
            var h = g;
            while (h >= run.GlyphStart && h < end && _glyphClusters[h] == cluster)
            {
                width += _glyphAdvances[h];
                h += step;
            }
            var clusterEnd = h >= run.GlyphStart && h < end ? _glyphClusters[h] : run.End;
            if (offset < clusterEnd || clusterEnd <= cluster)
            {
                if (offset <= cluster) return along;
                // Inside a cluster of several graphemes: their share of its width.
                var graphemes = 0;
                var before = 0;
                for (var b = cluster; b < clusterEnd; b = NextGrapheme(b))
                {
                    graphemes++;
                    if (b < offset) before++;
                }
                return along + (width * before / graphemes);
            }
            along += width;
            g = h;
        }
        return along;
    }

    /// <summary>How far along a run of tabs the boundary at <paramref name="offset"/> is, tab by tab as the line set them.</summary>
    private float TabsWidth(int runIndex, int offset)
    {
        var run = _runs[runIndex];
        var lineIndex = LineOfRun(runIndex);
        var line = _lines[lineIndex];
        // Tabs advance from where they start along the line in logical order: the width of the runs before them.
        var x = 0f;
        for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
        {
            if (_runs[r].Start < run.Start) x += _runs[r].Width;
        }
        var interval = _items[_unitItems[run.Start]].TabInterval;
        var width = 0f;
        for (var u = run.Start; u < offset; u++) width += TabAdvance(interval, x + width);
        return width;
    }

    private int LineOfRun(int runIndex)
    {
        for (var l = 0; l < _lineCount; l++)
        {
            if (runIndex < _lines[l].RunStart + _lines[l].RunCount) return l;
        }
        return _lineCount - 1;
    }

    /// <summary>Fills <see cref="_stops"/> with line <paramref name="lineIndex"/>'s caret stops, left to right; returns how many.</summary>
    private int BuildStops(int lineIndex)
    {
        var line = _lines[lineIndex];
        var count = 0;
        if (line.RunCount == 0)
        {
            Grow(ref _stops, 1);
            _stops[count++] = new CaretStop(line.Left, new TextPosition(line.Start));
            return count;
        }
        for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
        {
            var run = _runs[r];
            Grow(ref _stops, count + run.End - run.Start + 1);
            if (!run.IsRightToLeft)
            {
                for (var g = run.Start; g < run.End; g = Math.Min(NextGrapheme(g), run.End)) _stops[count++] = new CaretStop(EdgeX(r, g), new TextPosition(g));
                _stops[count++] = new CaretStop(EdgeX(r, run.End), new TextPosition(run.End, CaretAffinity.Upstream));
            }
            else
            {
                // Right to left, the run's left edge is its end; its graphemes' leading edges follow to the right.
                var first = count;
                _stops[count++] = new CaretStop(EdgeX(r, run.End), new TextPosition(run.End, CaretAffinity.Upstream));
                for (var g = run.Start; g < run.End; g = Math.Min(NextGrapheme(g), run.End)) _stops[count++] = new CaretStop(EdgeX(r, g), new TextPosition(g));
                _stops.AsSpan(first + 1, count - first - 1).Reverse();
            }
        }
        return count;
    }

    /// <summary>The stop at <paramref name="position"/>, or else the first at its x, or else the nearest.</summary>
    private int FindStop(int count, TextPosition position, float x)
    {
        var nearest = 0;
        for (var i = 0; i < count; i++)
        {
            if (_stops[i].Position == position) return i;
            if (Math.Abs(_stops[i].X - x) < Math.Abs(_stops[nearest].X - x)) nearest = i;
        }
        return nearest;
    }

    private readonly record struct CaretStop(float X, TextPosition Position);
}
