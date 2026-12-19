using Cis.Graphics;
using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>A range of a document's text marked with a brush behind it: a search's hit, a passage the reader marked.</summary>
/// <param name="Range">The offsets in the document's text it covers.</param>
/// <param name="Brush">
/// What it is filled with: translucent to show what is under it, as a marker does; or, with a
/// <paramref name="Foreground"/>, whatever that reads on.
/// </param>
/// <param name="Foreground">
/// The color the text it covers is drawn in instead of its own, or null to leave the text as it is, reading through
/// <paramref name="Brush"/>. Given, the highlight is drawn over the text (so over every highlight without one) and the
/// text again in it, as a selection in a theme with a <see cref="Theme.SelectionForeground"/> is: for a mark in colors
/// that are a pair, such as a high contrast theme's highlight and the highlight's text.
/// </param>
public readonly record struct TextHighlight(TextRange Range, Brush Brush, Brush? Foreground = null);

public sealed partial class FlowDocumentReader
{
    private IReadOnlyList<TextHighlight> _highlights = [];

    /// <summary>
    /// Ranges of the text marked behind it, under the selection, in either mode. Ranges past the text's end are cut at
    /// it; where ranges overlap, those later in the list are drawn over those before. Setting another list draws again
    /// only the pages (or the part of the column) where what is marked changed.
    /// </summary>
    public IReadOnlyList<TextHighlight> Highlights
    {
        get => _highlights;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(value, _highlights)) return;
            var before = _highlights;
            _highlights = value;
            if (_layout is not { } layout) return;
            _strip.HighlightsChanged(layout, before, value);
            var (top, bottom) = _scroller.DrawnRange;
            if (bottom > top)
            {
                var (start, end) = ColumnRange(layout, top - _pageMargins.Top, bottom - _pageMargins.Top);
                if (!SameHighlights(before, value, start, end)) _scroller.InvalidateColumn();
            }
        }
    }

    /// <summary>
    /// Shows <paramref name="range"/>, which lies within the document's text: turns (without sliding) to the spread
    /// holding its start, or scrolls the column as little as shows its first line, and as much of the rest as fits. The
    /// selection stays as it is; <see cref="PositionChanged"/> is raised when the position moves, as for any move.
    /// </summary>
    public void BringIntoView(TextRange range)
    {
        if (range.End > TextLength) throw new ArgumentOutOfRangeException(nameof(range), $"{range} lies outside the text of {TextLength}.");
        if (_layout is not { } layout) return;
        if (_restore)
        {
            // Not set out yet: the next arrange shows the page or line holding the position.
            if (_position == range.Start) return;
            _position = range.Start;
            InvalidateArrange();
            PositionChanged?.Invoke(_position);
            return;
        }
        var first = layout.GetLineIndex(new TextPosition(range.Start, CaretAffinity.Downstream));
        if (_mode == ReadingMode.Paged)
        {
            var spread = layout.PageOf(layout.GetLineRange(first).Start) / _pagesPerSpread;
            GoToSpread(spread, animate: false);
            return;
        }
        var top = layout.GetLineBounds(first);
        var last = layout.GetLineBounds(range.End > range.Start ? layout.GetLineIndex(new TextPosition(range.End, CaretAffinity.Upstream)) : first);
        var height = last.Bottom - top.Top;
        var shown = height <= _scroller.ViewportSize.Height ? height : top.Height;
        _scroller.ScrollIntoView(new Rect(0, top.Top + _pageMargins.Top, 1, shown));
    }

    /// <summary>
    /// Fills the parts within <paramref name="start"/> to <paramref name="end"/> of the highlights the text reads
    /// through (those without a foreground), on <paramref name="page"/> or, without one, in the column.
    /// </summary>
    private void DrawHighlights(DrawingContext context, FlowDocumentLayout layout, FlowPage? page, Point origin, int start, int end)
    {
        var highlights = _highlights;
        for (var i = 0; i < highlights.Count; i++)
        {
            var highlight = highlights[i];
            if (highlight.Foreground is not null) continue;
            var from = Math.Max(highlight.Range.Start, start);
            var to = Math.Min(highlight.Range.End, end);
            if (to <= from) continue;
            _rects.Clear();
            if (page is not null) layout.GetSelectionBounds(page, from, to, _rects);
            else layout.GetSelectionBounds(from, to, _rects);
            foreach (var rect in _rects) context.FillRectangle(rect.Offset(origin), highlight.Brush);
        }
    }

    /// <summary>
    /// Draws the parts within <paramref name="start"/> to <paramref name="end"/> of the highlights with a foreground over
    /// the text drawn with <paramref name="paint"/>: each filled, and the text in it drawn again in its foreground; on
    /// <paramref name="page"/> or, without one, in the column from <paramref name="flowTop"/> to
    /// <paramref name="flowBottom"/>.
    /// </summary>
    private void DrawHighlightsOverText(DrawingContext context, FlowDocumentLayout layout, FlowPage? page, Point origin, int start, int end,
        FlowPaint paint, float flowTop, float flowBottom)
    {
        var highlights = _highlights;
        for (var i = 0; i < highlights.Count; i++)
        {
            var highlight = highlights[i];
            if (highlight.Foreground is not { } foreground) continue;
            var from = Math.Max(highlight.Range.Start, start);
            var to = Math.Min(highlight.Range.End, end);
            if (to <= from) continue;
            _rects.Clear();
            if (page is not null) layout.GetSelectionBounds(page, from, to, _rects);
            else layout.GetSelectionBounds(from, to, _rects);
            var again = ForegroundPaint(paint, foreground);
            foreach (var rect in _rects)
            {
                var shown = rect.Offset(origin);
                using (context.PushClip(shown))
                {
                    context.FillRectangle(shown, highlight.Brush);
                    if (page is not null) layout.DrawPage(context, origin, page, again);
                    else layout.Draw(context, origin, MathF.Max(flowTop, rect.Top), MathF.Min(flowBottom, rect.Bottom), again);
                }
            }
        }
    }

    /// <summary>The offsets of the text on page <paramref name="index"/>: from its start to the next page's, or the text's end.</summary>
    private static (int Start, int End) PageRange(FlowDocumentLayout layout, int index) =>
        (layout.Pages[index].Start, index + 1 < layout.Pages.Length ? layout.Pages[index + 1].Start : layout.Document.Text.Length);

    /// <summary>The offsets of the lines of the flow from <paramref name="flowTop"/> to <paramref name="flowBottom"/>.</summary>
    private static (int Start, int End) ColumnRange(FlowDocumentLayout layout, float flowTop, float flowBottom) =>
        (layout.GetLineRange(layout.GetLineAt(flowTop)).Start, layout.GetLineRange(layout.GetLineAt(flowBottom)).End);

    /// <summary>Whether <paramref name="a"/> and <paramref name="b"/> mark the text from <paramref name="start"/> to <paramref name="end"/> alike: the same parts of it, with the same brushes, in the same order.</summary>
    private static bool SameHighlights(IReadOnlyList<TextHighlight> a, IReadOnlyList<TextHighlight> b, int start, int end)
    {
        int i = 0, j = 0;
        while (true)
        {
            var inA = NextWithin(a, ref i, start, end, out var fromA);
            var inB = NextWithin(b, ref j, start, end, out var fromB);
            if (inA != inB) return false;
            if (!inA) return true;
            if (fromA != fromB) return false;
        }
    }

    /// <summary>The next highlight from <paramref name="index"/> on with a part within <paramref name="start"/> to <paramref name="end"/>, cut to that part.</summary>
    private static bool NextWithin(IReadOnlyList<TextHighlight> highlights, ref int index, int start, int end, out TextHighlight part)
    {
        while (index < highlights.Count)
        {
            var highlight = highlights[index++];
            var from = Math.Max(highlight.Range.Start, start);
            var to = Math.Min(highlight.Range.End, end);
            if (to <= from) continue;
            part = highlight with { Range = new TextRange(from, to) };
            return true;
        }
        part = default;
        return false;
    }
}
