using Cis.Graphics;

namespace Cis.Text;

// Setting lines: each line's runs in display order, their glyphs and metrics, objects placed, alignment and justification.
public sealed partial class TextLayout
{
    /// <summary>
    /// Adds the line from <paramref name="start"/> to <paramref name="end"/>, with the separator after it up to
    /// <paramref name="textEnd"/>: its runs in display order (rule L2, with L1's levels), their glyphs, and its metrics;
    /// for a line cut short, with <paramref name="ellipsis"/> after its text, a run of its own at the paragraph's level.
    /// </summary>
    private void AddLine(LayoutContext context, in Paragraph paragraph, int start, int end, int textEnd, ref float top, in Ellipsis ellipsis = default)
    {
        var length = textEnd - start;
        // A run for each unit at most, and the ellipsis.
        context.GrowLine(length + 1);
        var levels = context.LineLevels.AsSpan(0, length);
        if (length > 0)
        {
            var range = paragraph.End - paragraph.Start;
            BidiParagraph.GetLineLevels(_classes.AsSpan(paragraph.Start, range), _trail.AsSpan(paragraph.Start, range),
                _levels.AsSpan(paragraph.Start, range), paragraph.Level, start - paragraph.Start, textEnd - paragraph.Start, levels);
        }

        // Runs in logical order: where the item or the line's level changes, leaving out separators.
        var runCount = 0;
        for (var u = start; u < end;)
        {
            var item = _unitItems[u];
            var level = levels[u - start];
            var v = u + 1;
            while (v < end && _unitItems[v] == item && levels[v - start] == level) v++;
            if (_items[item].Kind != ItemKind.Break) context.LogicalRuns[runCount++] = new LogicalRun(u, v, item, level, 0, 0);
            u = v;
        }
        // The ellipsis, after the text: a neutral at the line's end, so at the paragraph's level.
        if (ellipsis.Count > 0 && !ellipsis.Joined) context.LogicalRuns[runCount++] = new LogicalRun(end, end, -1, paragraph.Level, 0, 0);

        // Glyphs and widths in logical order, so that tabs know how far along the line they start.
        var x = 0f;
        for (var r = 0; r < runCount; r++)
        {
            ref var run = ref context.LogicalRuns[r];
            run.GlyphStart = _glyphCount;
            run.Width = run.Item < 0 ? AddEllipsis(ellipsis, end)
                : ellipsis.Joined && r == runCount - 1 ? AddGlyphsWithEllipsis(context, paragraph, run)
                : _items[run.Item].Kind switch
                {
                    ItemKind.Tab => TabsAdvance(run, x),
                    ItemKind.Object => _objects[_items[run.Item].Object].Width,
                    _ => AddGlyphs(context, run),
                };
            // A line that ends inside a word ends with a hyphen, the last run's last glyph (its first, right to left).
            if (r == runCount - 1 && _lineHyphenated && end == run.End && HyphenAfter(end - 1) is var (hyphen, advance))
            {
                AddHyphen(run, hyphen, advance);
                run.Width += advance;
            }
            x += run.Width;
        }

        // Spaces at the end hang: past the text's end, on the side the paragraph runs to.
        var hangStart = end;
        while (hangStart > start && IsHanging(hangStart - 1)) hangStart--;
        var hang = 0f;
        for (var r = 0; r < runCount; r++)
        {
            ref readonly var run = ref context.LogicalRuns[r];
            if (run.End <= hangStart) continue;
            // A run inside the whitespace hangs whole (a run of tabs is only ever inside it); one that starts before it,
            // text then spaces, hangs the spaces' glyphs.
            if (run.Start >= hangStart)
            {
                hang += run.Width;
                continue;
            }
            for (var g = run.GlyphStart; g < run.GlyphStart + GlyphCountOf(r, runCount, context); g++)
            {
                if (_glyphClusters[g] >= hangStart) hang += _glyphAdvances[g];
            }
        }

        // Display order.
        for (var r = 0; r < runCount; r++) context.RunLevels[r] = context.LogicalRuns[r].Level;
        BidiParagraph.Reorder(context.RunLevels.AsSpan(0, runCount), context.Order);
        Grow(ref _runs, _runCount + runCount);
        var runStart = _runCount;
        var position = (paragraph.Level & 1) == 1 ? -hang : 0f;
        float ascent = 0, descent = 0, gap = 0;
        float objectAscent = 0, objectDescent = 0;
        var any = false;
        for (var k = 0; k < runCount; k++)
        {
            ref readonly var run = ref context.LogicalRuns[context.Order[k]];
            if (run.Item < 0)
            {
                // The ellipsis, drawn as the text before it is.
                var source = ellipsis.Item >= 0 ? _items[ellipsis.Item] : default;
                _runs[_runCount++] = new TextLayoutRun(ellipsis.Typeface, ellipsis.Size, run.GlyphStart, GlyphCountOf(context.Order[k], runCount, context),
                    position, run.Width, run.Start, run.End, run.Level, source.Paint, source.Decoration, source.BaselineShift);
                position += run.Width;
                Extend(ellipsis.Typeface!, ellipsis.Size, source.BaselineShift, ref ascent, ref descent, ref gap, ref any);
                continue;
            }
            var item = _items[run.Item];
            var typeface = item.Kind == ItemKind.Tab ? null : item.Typeface;
            _runs[_runCount++] = new TextLayoutRun(typeface, item.Style.Size, run.GlyphStart,
                GlyphCountOf(context.Order[k], runCount, context), position, run.Width, run.Start, run.End, run.Level, item.Paint, item.Decoration, item.BaselineShift);
            position += run.Width;
            if (item.Kind == ItemKind.Object)
            {
                var o = _objects[item.Object];
                objectAscent = Math.Max(objectAscent, o.Height - o.Descent + item.BaselineShift);
                objectDescent = Math.Max(objectDescent, o.Descent - item.BaselineShift);
            }
            else if (item.Typeface is not null)
            {
                Extend(item.Typeface, item.Style.Size, item.BaselineShift, ref ascent, ref descent, ref gap, ref any);
                // With a line height set, every run's part is as tall as the size says, whatever its font.
                if (_lineHeight == 0 && item.Asked is not null) Extend(item.Asked, item.Style.Size, item.BaselineShift, ref ascent, ref descent, ref gap, ref any);
            }
        }
        // A line with no font of its own (empty, or only a separator or tabs) takes the metrics of its style's first face.
        if (!any)
        {
            var style = _styles[StyleAt(Math.Min(start, Math.Max(_text.Length - 1, 0)))].Style;
            if (Fonts.GetChain(style.Font, style.Language).TryGet(0, out var first))
            {
                Extend(Fonts.GetTypeface(first, style.Font, style.Size), style.Size, 0, ref ascent, ref descent, ref gap, ref any);
            }
        }

        // Objects make the line tall enough for them, standing on its baseline.
        ascent = Math.Max(ascent, objectAscent);
        descent = Math.Max(descent, objectDescent);
        // With a line height set, the gap is in the ascent and descent (see Extend).
        var height = Math.Max(ascent + descent + gap, 0);
        var width = x - hang;
        Grow(ref _lines, _lineCount + 1);
        // Left holds the text's start from the line's runs until Align places the line.
        _lines[_lineCount++] = new TextLine(start, textEnd, top, top + gap / 2 + ascent, height, 0, width, runStart, runCount, paragraph.Level);
        top += height;
        _width = Math.Max(_width, width + IndentOf(start, paragraph));
    }

    /// <summary>The indent of the line starting at <paramref name="start"/>: the first line's, if it starts the paragraph.</summary>
    private float IndentOf(int start, in Paragraph paragraph) => start == paragraph.Start ? _firstLineIndent : 0;

    private int GlyphCountOf(int logical, int runCount, LayoutContext context) =>
        (logical + 1 < runCount ? context.LogicalRuns[logical + 1].GlyphStart : _glyphCount) - context.LogicalRuns[logical].GlyphStart;

    /// <summary>
    /// Makes a line's metrics take in a run's: its font's ascent, descent and line gap, or with a line height set,
    /// its ascent and descent with half the room left in its height above and half below (and no gap), as CSS sets an
    /// inline box; raised by its baseline shift. The first run sets them; later ones only make them larger.
    /// </summary>
    private void Extend(Typeface typeface, float size, float shift, ref float ascent, ref float descent, ref float gap, ref bool any)
    {
        var metrics = typeface.Metrics;
        var scale = size / metrics.UnitsPerEm;
        float runAscent = metrics.Ascent * scale, runDescent = metrics.Descent * scale, runGap = metrics.LineGap * scale;
        if (_lineHeight > 0)
        {
            var leading = (size * _lineHeight) - (runAscent + runDescent);
            runAscent += leading / 2;
            runDescent += leading / 2;
            runGap = 0;
        }
        runAscent += shift;
        runDescent -= shift;
        ascent = any ? Math.Max(ascent, runAscent) : runAscent;
        descent = any ? Math.Max(descent, runDescent) : runDescent;
        gap = any ? Math.Max(gap, runGap) : runGap;
        any = true;
    }

    /// <summary>
    /// Adds a run's glyphs, placed from its origin: cut from its item's where the run starts and ends where breaking is
    /// safe and runs the item's way, else shaped again. Returns the run's advance.
    /// </summary>
    private float AddGlyphs(LayoutContext context, in LogicalRun run)
    {
        ref readonly var item = ref _items[run.Item];
        if (item.Typeface is null) return 0;
        var rightToLeft = (run.Level & 1) == 1;
        var pen = 0f;
        if (!ReshapeEveryRun && rightToLeft == ((item.Level & 1) == 1) &&
            (run.Start == item.Start || IsSafe(run.Start)) && (run.End == item.End || IsSafe(run.End)))
        {
            // The shaper's clusters are monotone, rising left to right and falling right to left, so the run's glyphs
            // are one block of the item's: found by binary search, not by scanning the item, which a paragraph of one
            // item and many lines would otherwise do once a line.
            int lo = item.GlyphStart, hi = item.GlyphStart + item.GlyphCount;
            var from = rightToLeft ? FirstShaped(lo, hi, run.End, true) : FirstShaped(lo, hi, run.Start, false);
            var to = rightToLeft ? FirstShaped(from, hi, run.Start, true) : FirstShaped(from, hi, run.End, false);
            for (var g = from; g < to; g++)
            {
                ref readonly var glyph = ref _shapedGlyphs[g];
                AddGlyph(glyph.Id, pen + glyph.X, glyph.Y, glyph.Advance, glyph.Cluster);
                pen += glyph.Advance;
            }
            return pen;
        }
        var paragraph = ParagraphOf(run.Start);
        var shaper = Run(context, paragraph, item, run.Start, run.End, rightToLeft);
        var glyphs = shaper.Glyphs;
        var positions = shaper.Positions;
        var scale = item.Style.Size / item.Typeface.UnitsPerEm;
        for (var i = 0; i < glyphs.Length; i++)
        {
            var advance = positions[i].XAdvance * scale;
            AddGlyph((ushort)glyphs[i].Codepoint, pen + positions[i].XOffset * scale, -positions[i].YOffset * scale, advance,
                paragraph.Start + glyphs[i].Cluster);
            pen += advance;
        }
        return pen;
    }

    /// <summary>
    /// The first of the shaped glyphs <paramref name="lo"/> to <paramref name="hi"/> (in the shaper's order) whose
    /// cluster has reached <paramref name="cluster"/>: is at or after it when clusters rise, before it when they fall.
    /// </summary>
    private int FirstShaped(int lo, int hi, int cluster, bool falling)
    {
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            var reached = falling ? _shapedGlyphs[mid].Cluster < cluster : _shapedGlyphs[mid].Cluster >= cluster;
            if (reached) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }

    /// <summary>
    /// Adds the hyphen <paramref name="glyph"/> at the end of <paramref name="run"/>, the line's last, whose glyphs are the
    /// last added: after them left to right; before them right to left, which moves them along by its advance. It belongs
    /// to the run's last character's cluster.
    /// </summary>
    private void AddHyphen(in LogicalRun run, ushort glyph, float advance)
    {
        if ((run.Level & 1) == 0)
        {
            var pen = 0f;
            for (var g = run.GlyphStart; g < _glyphCount; g++) pen += _glyphAdvances[g];
            AddGlyph(glyph, pen, 0, advance, run.End - 1);
            return;
        }
        AddGlyph(glyph, 0, 0, advance, run.End - 1);
        var last = _glyphCount - 1;
        for (var g = last; g > run.GlyphStart; g--)
        {
            _glyphs[g] = _glyphs[g - 1] with { X = _glyphs[g - 1].X + advance };
            _glyphAdvances[g] = _glyphAdvances[g - 1];
            _glyphClusters[g] = _glyphClusters[g - 1];
        }
        _glyphs[run.GlyphStart] = new GlyphPlacement(glyph, 0, 0);
        _glyphAdvances[run.GlyphStart] = advance;
        _glyphClusters[run.GlyphStart] = run.End - 1;
    }

    /// <summary>
    /// Adds the glyphs of the line's last run, which ends where the line is cut short, shaped with the ellipsis after it
    /// (see <see cref="ShapedWithEnd"/>); returns their width, the ellipsis's with it.
    /// </summary>
    private float AddGlyphsWithEllipsis(LayoutContext context, in Paragraph paragraph, in LogicalRun run)
    {
        ref readonly var item = ref _items[run.Item];
        var shaper = ShapeEnd(context, paragraph, item, run.Start, run.End, withEllipsis: true);
        var glyphs = shaper.Glyphs;
        var positions = shaper.Positions;
        var scale = item.Style.Size / item.Typeface!.UnitsPerEm;
        var pen = 0f;
        for (var i = 0; i < glyphs.Length; i++)
        {
            var advance = positions[i].XAdvance * scale;
            AddGlyph((ushort)glyphs[i].Codepoint, pen + positions[i].XOffset * scale, -positions[i].YOffset * scale, advance, _endTextStart + glyphs[i].Cluster);
            pen += advance;
        }
        return pen;
    }

    /// <summary>Adds the glyphs of <paramref name="ellipsis"/>, belonging to the text cut away from <paramref name="cut"/>; returns their width.</summary>
    private float AddEllipsis(in Ellipsis ellipsis, int cut)
    {
        for (var i = 0; i < ellipsis.Count; i++) AddGlyph(ellipsis.Glyph, i * ellipsis.Advance, 0, ellipsis.Advance, cut);
        return ellipsis.Width;
    }

    private void AddGlyph(ushort id, float x, float y, float advance, int cluster)
    {
        if (_glyphCount == _glyphs.Length)
        {
            var capacity = Math.Max(16, _glyphCount * 2);
            Array.Resize(ref _glyphs, capacity);
            Array.Resize(ref _glyphAdvances, capacity);
            Array.Resize(ref _glyphClusters, capacity);
        }
        _glyphs[_glyphCount] = new GlyphPlacement(id, x, y);
        _glyphAdvances[_glyphCount] = advance;
        _glyphClusters[_glyphCount] = cluster;
        _glyphCount++;
    }

    /// <summary>Notes where each object's run put it, for <see cref="ObjectPlacements"/>.</summary>
    private void PlaceObjects()
    {
        Grow(ref _placements, _objectCount);
        _placementCount = 0;
        if (_objectCount == 0) return;
        for (var l = 0; l < _lineCount; l++)
        {
            var line = _lines[l];
            for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
            {
                var run = _runs[r];
                ref readonly var item = ref _items[_unitItems[run.Start]];
                if (item.Kind != ItemKind.Object) continue;
                var o = _objects[item.Object];
                var bottom = line.Baseline - run.BaselineShift + o.Descent;
                _placements[item.Object] = new InlineObjectPlacement(item.Object, l, new Rect(run.X, bottom - o.Height, o.Width, o.Height));
                _placementCount++;
            }
        }
    }

    /// <summary>
    /// Places each line between the edges, as the alignment says: inside what the indent leaves of them, for a first
    /// line. Justified lines are widened to fill it first.
    /// </summary>
    private void Align()
    {
        var edge = float.IsFinite(_maxWidth) ? _maxWidth : _width;
        for (var l = 0; l < _lineCount; l++)
        {
            ref var line = ref _lines[l];
            ref readonly var paragraph = ref ParagraphOf(line.Start);
            var indent = IndentOf(line.Start, paragraph);
            // The indent is at the edge the paragraph starts from.
            var boxLeft = line.IsRightToLeft ? 0 : indent;
            var boxRight = line.IsRightToLeft ? edge - indent : edge;
            var alignment = _alignment;
            if (alignment == TextAlignment.Justify)
            {
                // The last line of a paragraph isn't widened, nor one cut short, which ends where the text stops showing.
                var last = line.End == paragraph.End || (line.End > line.Start && _items[_unitItems[line.End - 1]].Kind == ItemKind.Break) ||
                    (_truncated && l == _lineCount - 1);
                alignment = float.IsFinite(_maxWidth) && !last && Justify(ref line, boxRight - boxLeft) ? TextAlignment.Left : TextAlignment.Start;
            }
            alignment = alignment switch
            {
                TextAlignment.Start => line.IsRightToLeft ? TextAlignment.Right : TextAlignment.Left,
                TextAlignment.End => line.IsRightToLeft ? TextAlignment.Left : TextAlignment.Right,
                var other => other,
            };
            var left = alignment switch
            {
                TextAlignment.Right => boxRight - line.Width,
                TextAlignment.Center => boxLeft + ((boxRight - boxLeft - line.Width) / 2),
                _ => boxLeft,
            };
            line = line with { Left = left };
            for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++) _runs[r] = _runs[r] with { X = _runs[r].X + left };
        }
    }

    /// <summary>
    /// Widens a line to <paramref name="width"/>: the clusters it may widen after (spaces between words, and Chinese,
    /// Japanese and Korean characters but the last) each get an equal share of the room left, added to their last
    /// glyph's advance, and what follows them moves along. Only text after the line's last tab widens, so tabs stay at
    /// their stops. False, leaving the line as it is, if it has no such cluster or is already as wide.
    /// </summary>
    private bool Justify(ref TextLine line, float width)
    {
        var room = width - line.Width;
        if (!(room > Tolerance)) return false;
        // The text that doesn't hang, and its last cluster, after which nothing widens.
        var end = line.End;
        while (end > line.Start && IsHanging(end - 1)) end--;
        if (end == line.Start) return false;
        var lastCluster = end - 1;
        while (lastCluster > line.Start && (_flags[lastCluster] & ClusterStart) == 0) lastCluster--;
        var from = line.Start;
        for (var u = end - 1; u >= line.Start; u--)
        {
            if (_items[_unitItems[u]].Kind != ItemKind.Tab) continue;
            from = u + 1;
            break;
        }

        var opportunities = 0;
        for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
        {
            var run = _runs[r];
            for (var g = run.GlyphStart; g < run.GlyphStart + run.GlyphCount; g++)
            {
                if (EndsCluster(run, g) && Widens(_glyphClusters[g], from, lastCluster, end)) opportunities++;
            }
        }
        if (opportunities == 0) return false;
        var share = room / opportunities;
        var shift = 0f;
        for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
        {
            var run = _runs[r];
            var added = 0f;
            for (var g = run.GlyphStart; g < run.GlyphStart + run.GlyphCount; g++)
            {
                _glyphs[g] = _glyphs[g] with { X = _glyphs[g].X + added };
                if (!EndsCluster(run, g) || !Widens(_glyphClusters[g], from, lastCluster, end)) continue;
                _glyphAdvances[g] += share;
                added += share;
            }
            _runs[r] = run with { X = run.X + shift, Width = run.Width + added };
            shift += added;
        }
        line = line with { Width = line.Width + shift };
        return true;
    }

    /// <summary>Whether glyph <paramref name="g"/> of a run is the last, left to right, of its cluster.</summary>
    private bool EndsCluster(in TextLayoutRun run, int g) =>
        g + 1 == run.GlyphStart + run.GlyphCount || _glyphClusters[g + 1] != _glyphClusters[g];

    /// <summary>
    /// Whether a justified line widens after the cluster at <paramref name="cluster"/>: a space between words, or a
    /// character of the scripts written without them, from <paramref name="from"/> on, unless it is the line's last
    /// cluster or hangs.
    /// </summary>
    private bool Widens(int cluster, int from, int lastCluster, int end)
    {
        if (cluster < from || cluster >= end) return false;
        var c = _text.Span[cluster];
        if (c is ' ' or '\u00A0') return cluster != lastCluster;
        if (cluster == lastCluster) return false;
        return CharacterData.Get(Utf16.CodePointAt(_text.Span, cluster, out _)).LineBreakClass is LineBreakClass.ID or LineBreakClass.CJ or
            LineBreakClass.H2 or LineBreakClass.H3 or LineBreakClass.JL or LineBreakClass.JV or LineBreakClass.JT;
    }

    private static void Grow<T>(ref T[] array, int length)
    {
        if (array.Length < length) Array.Resize(ref array, Math.Max(length, array.Length * 2));
    }
}
