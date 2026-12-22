namespace Cis.Text;

// Shaping: the text split into paragraphs and items, each shaped with its font, and its advances measured.
public sealed partial class TextLayout
{
    private void Shape()
    {
        var context = Context;
        var text = _text.Span;
        var n = text.Length;
        // Sized for this text; buffers a much longer text left (see TextBuffers) are given up. Paragraphs, items and
        // glyphs number at most about one per unit; their counts start over here, so nothing reads the old ones.
        TextBuffers.Fit(ref _classes, n);
        TextBuffers.Fit(ref _trail, n);
        TextBuffers.Fit(ref _levels, n);
        TextBuffers.Fit(ref _breaks, n + 1);
        TextBuffers.Fit(ref _unitItems, n);
        TextBuffers.Fit(ref _advances, n);
        TextBuffers.Fit(ref _flags, n);
        context.GrowUnits(n);
        _advances.AsSpan(0, n).Clear();
        _flags.AsSpan(0, n).Clear();
        LineBreaker.Find(text, _breaks.AsSpan(0, n + 1));
        _paragraphCount = 0;
        _itemCount = 0;
        _shapedCount = 0;
        TextBuffers.Trim(ref _paragraphs, n);
        TextBuffers.Trim(ref _items, n);
        TextBuffers.Trim(ref _shapedGlyphs, n);

        var direction = _direction switch
        {
            ParagraphDirection.LeftToRight => BidiDirection.LeftToRight,
            ParagraphDirection.RightToLeft => BidiDirection.RightToLeft,
            _ => BidiDirection.Auto,
        };
        for (var start = 0; start < n;)
        {
            var end = start + BidiParagraph.ParagraphLength(text[start..]);
            var bidi = context.Bidi;
            bidi.Resolve(text[start..end], direction);
            bidi.Classes.CopyTo(_classes.AsSpan(start));
            bidi.Trail.CopyTo(_trail.AsSpan(start));
            bidi.Levels.CopyTo(_levels.AsSpan(start));
            var contentEnd = end;
            if (_classes[end - 1] == BidiClass.B) contentEnd = end >= start + 2 && text[end - 2] == '\r' && text[end - 1] == '\n' ? end - 2 : end - 1;
            var paragraph = new Paragraph(start, contentEnd, end, bidi.ParagraphLevel);
            Itemize(context, paragraph);
            Grow(ref _paragraphs, _paragraphCount + 1);
            _paragraphs[_paragraphCount++] = paragraph;
            start = end;
        }
        // Empty text, or text ending with a separator, ends with an empty paragraph, for a caret: in the direction set,
        // or else in the paragraph before's.
        if (n == 0 || _classes[n - 1] == BidiClass.B)
        {
            var level = _direction switch
            {
                ParagraphDirection.LeftToRight => (byte)0,
                ParagraphDirection.RightToLeft => (byte)1,
                _ => _paragraphCount > 0 ? _paragraphs[_paragraphCount - 1].Level : (byte)0,
            };
            Grow(ref _paragraphs, _paragraphCount + 1);
            _paragraphs[_paragraphCount++] = new Paragraph(n, n, n, level);
        }

        for (var i = 0; i < _itemCount; i++) ShapeItem(context, i);
    }

    /// <summary>
    /// Splits a paragraph into items, each of one script, bidi level, style and face: the face from the style's chain
    /// for each grapheme cluster. Separators and tabs are items of their own, which aren't shaped.
    /// </summary>
    private void Itemize(LayoutContext context, in Paragraph paragraph)
    {
        var text = _text.Span.Slice(paragraph.Start, paragraph.End - paragraph.Start);
        var styles = Styles;
        var style = StyleAt(paragraph.Start);
        FontLibrary.FontChain? chain = null;
        var chainStyle = -1;
        var previous = -1;
        for (var g = 0; g < text.Length;)
        {
            var end = Graphemes.NextBoundary(text, g);
            var unit = paragraph.Start + g;
            while (style + 1 < styles.Length && styles[style + 1].Start <= unit) style++;
            if (style != chainStyle)
            {
                chain = Fonts.GetChain(styles[style].Style.Font, styles[style].Style.Language);
                chainStyle = style;
                previous = -1;
            }
            var properties = CharacterData.Get(Utf16.CodePointAt(text, g, out _));
            ItemKind kind;
            int face;
            if (properties.LineBreakClass is LineBreakClass.BK or LineBreakClass.CR or LineBreakClass.LF or LineBreakClass.NL ||
                properties.BidiClass == BidiClass.B)
            {
                kind = ItemKind.Break;
                face = Math.Max(previous, 0);
            }
            else if (text[g] == '\t')
            {
                kind = ItemKind.Tab;
                face = Math.Max(previous, 0);
            }
            else if (text[g] == '\uFFFC' && ObjectAt(unit) is >= 0 and var at)
            {
                // An item of its own: a unit with the object's index for a face.
                kind = ItemKind.Object;
                face = at;
            }
            else
            {
                kind = ItemKind.Text;
                face = previous = chain!.Find(text[g..end], previous);
            }
            for (var u = g; u < end; u++)
            {
                context.UnitKinds[u] = kind;
                context.UnitFaces[u] = face;
                context.UnitStyles[u] = style;
            }
            g = end;
        }

        Span<ScriptRuns.OpenBracket> brackets = stackalloc ScriptRuns.OpenBracket[ScriptRuns.BracketStackSize];
        var scripts = new ScriptRuns(text, brackets);
        while (scripts.MoveNext(out var runStart, out var runEnd, out var script))
        {
            for (var i = runStart; i < runEnd;)
            {
                var j = i + 1;
                var level = _levels[paragraph.Start + i];
                while (j < runEnd && _levels[paragraph.Start + j] == level && context.UnitKinds[j] == context.UnitKinds[i] &&
                    context.UnitKinds[j] != ItemKind.Break && context.UnitFaces[j] == context.UnitFaces[i] &&
                    context.UnitStyles[j] == context.UnitStyles[i])
                {
                    j++;
                }
                var itemStyle = styles[context.UnitStyles[i]].Style;
                var isObject = context.UnitKinds[i] == ItemKind.Object;
                var typeface = !isObject && context.UnitFaces[i] >= 0 && Fonts.GetChain(itemStyle.Font, itemStyle.Language).TryGet(context.UnitFaces[i], out var entry)
                    ? Fonts.GetTypeface(entry, itemStyle.Font, itemStyle.Size)
                    : null;
                // Text in a fallback face stands on a line of the font it was asked in (Extend).
                var asked = context.UnitKinds[i] == ItemKind.Text && context.UnitFaces[i] > 0 &&
                    Fonts.GetChain(itemStyle.Font, itemStyle.Language).TryGet(0, out var first)
                    ? Fonts.GetTypeface(first, itemStyle.Font, itemStyle.Size)
                    : null;
                Grow(ref _items, _itemCount + 1);
                var styleRun = styles[context.UnitStyles[i]];
                _items[_itemCount] = new Item(paragraph.Start + i, paragraph.Start + j, script, level, itemStyle, typeface,
                    context.UnitKinds[i], TabInterval(typeface, itemStyle.Size), 0, 0, styleRun.Paint, styleRun.Decoration, styleRun.BaselineShift,
                    isObject ? context.UnitFaces[i] : -1, asked);
                _unitItems.AsSpan(paragraph.Start + i, j - i).Fill(_itemCount);
                _itemCount++;
                i = j;
            }
        }
    }

    /// <summary>The index of the object at <paramref name="offset"/>; -1 if none is.</summary>
    private int ObjectAt(int offset)
    {
        var low = 0;
        var high = _objectCount - 1;
        while (low <= high)
        {
            var middle = (low + high) >>> 1;
            var at = _objects[middle].Offset;
            if (at == offset) return middle;
            if (at < offset) low = middle + 1;
            else high = middle - 1;
        }
        return -1;
    }

    /// <summary>The index of the style the text at <paramref name="offset"/> is in.</summary>
    private int StyleAt(int offset)
    {
        var low = 0;
        var high = _styleCount - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_styles[middle].Start <= offset) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    /// <summary>Eight spaces of the typeface; 0 without one.</summary>
    private static float TabInterval(Typeface? typeface, float size) =>
        typeface is not null && typeface.Face.TryGetGlyph(' ', out var space) ? 8 * typeface.GetAdvanceWidth(space) * size / typeface.UnitsPerEm : 0;

    /// <summary>Shapes an item, keeping its glyphs, and each cluster's advance and whether breaking before it is safe.</summary>
    private void ShapeItem(LayoutContext context, int index)
    {
        ref var item = ref _items[index];
        item.GlyphStart = _shapedCount;
        if (item.Kind != ItemKind.Text || item.Typeface is null)
        {
            // Nothing shaped: each unit stands alone, an object as wide as it is.
            _flags.AsSpan(item.Start, item.End - item.Start).Fill(ClusterStart);
            if (item.Kind == ItemKind.Object) _advances[item.Start] = _objects[item.Object].Width;
            return;
        }
        var paragraph = ParagraphOf(item.Start);
        var shaper = Run(context, paragraph, item, item.Start, item.End, (item.Level & 1) == 1);
        var glyphs = shaper.Glyphs;
        var positions = shaper.Positions;
        var scale = item.Style.Size / item.Typeface.UnitsPerEm;
        Grow(ref _shapedGlyphs, _shapedCount + glyphs.Length);
        for (var i = 0; i < glyphs.Length; i++)
        {
            var cluster = paragraph.Start + glyphs[i].Cluster;
            var advance = positions[i].XAdvance * scale;
            _shapedGlyphs[_shapedCount++] = new ShapedGlyph((ushort)glyphs[i].Codepoint, cluster, advance,
                positions[i].XOffset * scale, -positions[i].YOffset * scale);
            _advances[cluster] += advance;
            _flags[cluster] |= ClusterStart;
            if ((glyphs[i].Mask & GlyphFlags.UnsafeToBreak) != 0) _flags[cluster] |= UnsafeToBreak;
        }
        item.GlyphCount = _shapedCount - item.GlyphStart;
    }

    /// <summary>Shapes <paramref name="start"/> to <paramref name="end"/> of an item, with the rest of its paragraph as context.</summary>
    private TextShaper Run(LayoutContext context, in Paragraph paragraph, in Item item, int start, int end, bool rightToLeft)
    {
        // The shaper sees the paragraph around the text as context, but none past where a line cut short stops.
        var text = _text.Span.Slice(paragraph.Start, Math.Min(paragraph.End, _shownEnd) - paragraph.Start);
        var shaper = context.Shaper;
        ShapedUnits += end - start;
        shaper.Shape(item.Typeface!, text, start - paragraph.Start, end - start, item.Script,
            rightToLeft ? TextDirection.RightToLeft : TextDirection.LeftToRight, item.Style.OpenTypeLanguage, item.Style.FeatureSettings,
            beginningOfText: start == paragraph.Start, endOfText: end == paragraph.ContentEnd, pointSize: item.Style.Size,
            languageTag: item.Style.LanguageTag);
        return shaper;
    }

    private ref readonly Paragraph ParagraphOf(int offset)
    {
        var low = 0;
        var high = _paragraphCount - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_paragraphs[middle].Start <= offset) low = middle;
            else high = middle - 1;
        }
        return ref _paragraphs[low];
    }

    /// <summary>Whether a line may end before <paramref name="offset"/> without shaping the text on either side again.</summary>
    private bool IsSafe(int offset) =>
        offset <= 0 || offset >= _text.Length || _unitItems[offset] != _unitItems[offset - 1] ||
        (_flags[offset] & (ClusterStart | UnsafeToBreak)) == ClusterStart;
}
