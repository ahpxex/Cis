using Cis.Graphics;

namespace Cis.Text;

// Breaking lines: where each line ends, hyphenating, cutting the last line short with an ellipsis.
public sealed partial class TextLayout
{
    private void BreakLines()
    {
        var context = Context;
        var n = _text.Length;
        TextBuffers.Fit(ref _work, n);
        _advances.AsSpan(0, n).CopyTo(_work);
        KeepDrawnRuns();
        _lineCount = 0;
        _runCount = 0;
        _glyphCount = 0;
        // The lines, runs and glyphs of a much longer text are given up (see TextBuffers) only now: the runs drawn before
        // were just read for reuse, and their counts start over.
        TextBuffers.Trim(ref _lines, n);
        TextBuffers.Trim(ref _runs, n);
        TextBuffers.Trim(ref _glyphs, n);
        TextBuffers.Trim(ref _glyphAdvances, n);
        TextBuffers.Trim(ref _glyphClusters, n);
        _width = 0;
        _truncated = false;
        var top = 0f;
        for (var p = 0; p < _paragraphCount && !_truncated; p++)
        {
            var paragraph = _paragraphs[p];
            // Text that ends with a line separator (or a vertical tab or form feed) has an empty line after it, as one
            // with no text has a line: they hold the paragraph separator, if there is one.
            var emptyLast = paragraph.ContentEnd == paragraph.Start || _items[_unitItems[paragraph.ContentEnd - 1]].Kind == ItemKind.Break;
            var paragraphsAfter = p < _paragraphCount - 1;
            _hyphenatedInRow = 0;
            for (var start = paragraph.Start; start < paragraph.ContentEnd;)
            {
                _lineLimit = Math.Max(0, _maxWidth - IndentOf(start, paragraph));
                var end = FindLineEnd(context, paragraph, start);
                _hyphenatedInRow = _lineHyphenated ? _hyphenatedInRow + 1 : 0;
                if (IsLastLineAllowed && (end < paragraph.ContentEnd || emptyLast || paragraphsAfter))
                {
                    Truncate(context, paragraph, start, ref top);
                    break;
                }
                AddLine(context, paragraph, start, end, end == paragraph.ContentEnd && !emptyLast ? paragraph.End : end, ref top);
                start = end;
            }
            if (emptyLast && !_truncated)
            {
                _lineHyphenated = false;
                if (IsLastLineAllowed && paragraphsAfter)
                {
                    _lineLimit = Math.Max(0, _maxWidth - IndentOf(paragraph.ContentEnd, paragraph));
                    Truncate(context, paragraph, paragraph.ContentEnd, ref top);
                }
                else
                {
                    AddLine(context, paragraph, paragraph.ContentEnd, paragraph.ContentEnd, paragraph.End, ref top);
                }
            }
        }
        _height = top;
        Align();
        PlaceObjects();
        Grow(ref _glyphRuns, _runCount);
        _glyphRuns.AsSpan(0, _runCount).Clear();
    }

    /// <summary>Whether the line about to be added is the last <see cref="MaxLines"/> allows.</summary>
    private bool IsLastLineAllowed => _maxLines > 0 && _lineCount == _maxLines - 1;

    /// <summary>
    /// Adds the line from <paramref name="start"/> as the last one allowed, the text going on after it: as much of the
    /// text from <paramref name="start"/> as fits with an ellipsis after it, cut between grapheme clusters and without
    /// the spaces before the cut, then the ellipsis.
    /// </summary>
    /// <remarks>
    /// The cut is found from the advances of the text's shaping; the end of the text before a cut, from the last place
    /// breaking is safe, is shaped again with nothing after it, or with the ellipsis where that is in the same font and
    /// direction (so a pair kerned against it, as "r…", is), which may make it wider or narrower than the advances say
    /// (see <see cref="Fits"/>): the cut moves back while it doesn't fit, then on while the next does.
    /// </remarks>
    private void Truncate(LayoutContext context, in Paragraph paragraph, int start, ref float top)
    {
        _truncated = true;
        _lineHyphenated = false;
        var contentEnd = paragraph.ContentEnd;
        // The working advances: the text's shaping (finding where the line would have ended may have shaped its end on
        // its own), with the line's start shaped from there where breaking there isn't safe, as a line's start is.
        _advances.AsSpan(start, contentEnd - start).CopyTo(_work.AsSpan(start));
        if (start < contentEnd && !IsSafe(start)) Reshape(context, start, Math.Min(_items[_unitItems[start]].End, contentEnd));

        // The longest text that fits by those advances, with the ellipsis in the style of its last character.
        var text = _text.Span.Slice(0, contentEnd);
        var cut = start;
        var x = 0f;
        var visible = 0f;
        var lastVisible = -1;
        var unit = start;
        var ellipsis = EllipsisBefore(start, start, paragraph);
        for (var boundary = start; boundary < contentEnd;)
        {
            var next = Graphemes.NextBoundary(text, boundary);
            for (; unit < next; unit++)
            {
                x += Advance(unit, x);
                if (IsHanging(unit)) continue;
                visible = x;
                if (lastVisible < 0 || _unitItems[unit] != _unitItems[lastVisible]) ellipsis = EllipsisIn(unit);
                lastVisible = unit;
            }
            if (visible + ellipsis.Width > _lineLimit + Tolerance) break;
            cut = next;
            boundary = next;
        }
        cut = TrimHanging(start, cut);
        while (!Fits(context, paragraph, start, cut)) cut = TrimHanging(start, PreviousGrapheme(start, cut));
        for (var boundary = cut; boundary < contentEnd;)
        {
            boundary = Graphemes.NextBoundary(text, boundary);
            var next = TrimHanging(start, boundary);
            if (next <= cut) continue;
            if (!Fits(context, paragraph, start, next)) break;
            cut = next;
        }

        ellipsis = EllipsisBefore(cut, start, paragraph);
        if (cut > start && ShapedWithEnd(ellipsis, paragraph)) ellipsis = ellipsis with { Joined = true };
        _shownEnd = cut;
        try
        {
            AddLine(context, paragraph, start, cut, cut, ref top, ellipsis);
        }
        finally
        {
            _shownEnd = int.MaxValue;
        }
    }

    /// <summary>
    /// Whether the text from <paramref name="start"/> to <paramref name="cut"/> fits on the line with the ellipsis after
    /// it: up to the last place before the cut where breaking is safe, by the working advances; from there, shaped
    /// again with nothing after it, or with the ellipsis (see <see cref="ShapedWithEnd"/>); by the working advances
    /// alone where the cut itself is safe and the ellipsis is shaped apart. Nothing before the ellipsis always fits,
    /// too wide as the ellipsis may be.
    /// </summary>
    private bool Fits(LayoutContext context, in Paragraph paragraph, int start, int cut)
    {
        if (cut <= start) return true;
        var ellipsis = EllipsisBefore(cut, start, paragraph);
        var joined = ShapedWithEnd(ellipsis, paragraph);
        if (!joined && IsSafe(cut)) return Measure(start, cut) + ellipsis.Width <= _lineLimit + Tolerance;
        ref readonly var item = ref _items[_unitItems[cut - 1]];
        if (item.Kind != ItemKind.Text || item.Typeface is null) return Measure(start, cut) + ellipsis.Width <= _lineLimit + Tolerance;
        // From the last place breaking is safe: what comes before it is shaped as the text is, whatever follows.
        var from = cut - 1;
        var earliest = Math.Max(item.Start, start);
        while (from > earliest && !IsSafe(from)) from--;
        var x = 0f;
        for (var u = start; u < from; u++) x += Advance(u, x);
        var shaper = ShapeEnd(context, paragraph, item, from, cut, joined);
        var scale = item.Style.Size / item.Typeface.UnitsPerEm;
        foreach (var position in shaper.Positions) x += position.XAdvance * scale;
        return x + (joined ? 0 : ellipsis.Width) <= _lineLimit + Tolerance;
    }

    /// <summary>
    /// Whether the ellipsis is shaped with the text before it: in the same font, at the same level, as the text it follows
    /// would be shaped with it (laid out as text, it would be in that text's item).
    /// </summary>
    private bool ShapedWithEnd(in Ellipsis ellipsis, in Paragraph paragraph) =>
        ellipsis.Count == 1 && ellipsis.Item >= 0 && _items[ellipsis.Item] is { Kind: ItemKind.Text } item &&
        ReferenceEquals(item.Typeface, ellipsis.Typeface) && item.Level == paragraph.Level;

    /// <summary>
    /// Shapes the text of <paramref name="item"/> from <paramref name="from"/> to <paramref name="cut"/>, the end of a line
    /// cut short, with the text before it as context and nothing after it but, if <paramref name="withEllipsis"/>, the
    /// ellipsis, shaped with it (its glyphs' clusters are <paramref name="cut"/>). Clusters are offsets in the text.
    /// </summary>
    private TextShaper ShapeEnd(LayoutContext context, in Paragraph paragraph, in Item item, int from, int cut, bool withEllipsis)
    {
        // A few characters before are all the context shaping looks at (HarfBuzz keeps five), whole code points.
        var contextStart = Math.Max(paragraph.Start, from - EndContext);
        if (contextStart > paragraph.Start && char.IsLowSurrogate(_text.Span[contextStart])) contextStart--;
        var length = cut - contextStart + (withEllipsis ? 1 : 0);
        Grow(ref _endText, length);
        _text.Span[contextStart..cut].CopyTo(_endText);
        if (withEllipsis) _endText[cut - contextStart] = EllipsisCharacter;
        var shaper = context.Shaper;
        ShapedUnits += length - (from - contextStart);
        shaper.Shape(item.Typeface!, _endText.AsSpan(0, length), from - contextStart, length - (from - contextStart), item.Script,
            (item.Level & 1) == 1 ? TextDirection.RightToLeft : TextDirection.LeftToRight, item.Style.OpenTypeLanguage, item.Style.FeatureSettings,
            beginningOfText: from == paragraph.Start, endOfText: false, pointSize: item.Style.Size, languageTag: item.Style.LanguageTag);
        _endTextStart = contextStart;
        return shaper;
    }

    /// <summary>How much of the text before the end of a line cut short its shaping sees.</summary>
    private const int EndContext = 8;

    // Where the text ShapeEnd last shaped starts in the layout's text: its clusters are from there.
    private int _endTextStart;

    /// <summary><paramref name="end"/>, less the spaces, tabs and separators before it, down to <paramref name="start"/>.</summary>
    private int TrimHanging(int start, int end)
    {
        while (end > start && IsHanging(end - 1)) end--;
        return end;
    }

    /// <summary>
    /// The ellipsis after a line from <paramref name="start"/> cut at <paramref name="cut"/>: in the style of the
    /// character before the cut; where the line keeps no text, of the line's first character, or of the separator that
    /// ends the paragraph for an empty line.
    /// </summary>
    private Ellipsis EllipsisBefore(int cut, int start, in Paragraph paragraph)
    {
        if (cut > start) return EllipsisIn(cut - 1);
        if (start < paragraph.End) return EllipsisIn(start);
        return EllipsisIn(start > 0 ? start - 1 : -1);
    }

    /// <summary>
    /// The ellipsis in the style of the text at <paramref name="unit"/> (the first style for -1): in the first font of
    /// its chain where that has one, else in the font of the text where that does (as a common character is set,
    /// see <see cref="FontLibrary.FontChain.Find"/>), else in the first font of the chain with one; three full stops
    /// where none has it.
    /// </summary>
    private Ellipsis EllipsisIn(int unit)
    {
        var item = unit >= 0 ? _unitItems[unit] : -1;
        var style = item >= 0 ? _items[item].Style : _styles[0].Style;
        var chain = Fonts.GetChain(style.Font, style.Language);
        Typeface? typeface = null;
        if (chain.TryGet(0, out var first) && first.Face.TryGetGlyph(EllipsisCharacter, out _))
        {
            typeface = Fonts.GetTypeface(first, style.Font, style.Size);
        }
        else if (item >= 0 && _items[item].Typeface is { } own && own.Face.TryGetGlyph(EllipsisCharacter, out _))
        {
            typeface = own;
        }
        else if (chain.TryGet(chain.Find("\u2026", -1), out var entry))
        {
            typeface = Fonts.GetTypeface(entry, style.Font, style.Size);
        }
        if (typeface is null) return new Ellipsis(null, style.Size, 0, 0, 0, item);
        var count = 1;
        if (!typeface.Face.TryGetGlyph(EllipsisCharacter, out var glyph))
        {
            count = typeface.Face.TryGetGlyph('.', out glyph) ? 3 : 1;
        }
        var advance = typeface.GetAdvanceWidth(glyph) * style.Size / typeface.UnitsPerEm;
        return new Ellipsis(typeface, style.Size, glyph, count, advance, item);
    }

    private const char EllipsisCharacter = '\u2026';

    /// <summary>
    /// The ellipsis a line cut short ends with: <paramref name="Count"/> of <paramref name="Glyph"/> (one ellipsis, or
    /// three full stops) in <paramref name="Typeface"/> (none where no font has either), each <paramref name="Advance"/>
    /// wide, drawn as the text of <paramref name="Item"/> is (its color, decoration and baseline); shaped with the end
    /// of that text where <paramref name="Joined"/> (see <see cref="ShapedWithEnd"/>), so its glyph is the last of the
    /// line's last run rather than a run of its own.
    /// </summary>
    private readonly record struct Ellipsis(Typeface? Typeface, float Size, ushort Glyph, int Count, float Advance, int Item, bool Joined = false)
    {
        public float Width => Count * Advance;
    }

    /// <summary>
    /// Keeps the glyph runs drawn since the lines were last broken, so that runs the new lines have unchanged (all of
    /// them when no line's text changes, as for most widths a resizing window passes through, or when only the
    /// alignment does) draw with them rather than new ones. Lines broken again before being drawn keep those drawn
    /// before.
    /// </summary>
    private void KeepDrawnRuns()
    {
        var drawn = 0;
        for (var r = 0; r < _runCount; r++)
        {
            if (_glyphRuns[r] is not null) drawn++;
        }
        if (drawn == 0) return;
        Grow(ref _drawnStarts, drawn);
        Grow(ref _drawnRuns, drawn);
        _drawnRuns.AsSpan(drawn).Clear();
        _drawnCount = 0;
        for (var r = 0; r < _runCount; r++)
        {
            if (_glyphRuns[r] is not { } glyphRun) continue;
            // Runs that draw glyphs hold text, and runs don't overlap, so their starts differ.
            _drawnStarts[_drawnCount] = _runs[r].Start;
            _drawnRuns[_drawnCount++] = glyphRun;
        }
        _drawnStarts.AsSpan(0, _drawnCount).Sort(_drawnRuns.AsSpan(0, _drawnCount));
    }

    /// <summary>
    /// Takes the glyph run drawn before for the text <paramref name="run"/> holds, if its glyphs, and the
    /// <paramref name="text"/> they show through <paramref name="clusters"/>, are the same.
    /// </summary>
    private GlyphRun? TakeDrawnRun(in TextLayoutRun run, ReadOnlySpan<char> text, ReadOnlySpan<int> clusters)
    {
        var i = _drawnStarts.AsSpan(0, _drawnCount).BinarySearch(run.Start);
        if (i < 0 || _drawnRuns[i] is not { } drawn) return null;
        if (!ReferenceEquals(drawn.Typeface, run.Typeface) || drawn.FontSize != run.FontSize ||
            !drawn.Glyphs.SequenceEqual(_glyphs.AsSpan(run.GlyphStart, run.GlyphCount)) ||
            !drawn.Text.SequenceEqual(text) || !drawn.Clusters.SequenceEqual(clusters))
        {
            return null;
        }
        _drawnRuns[i] = null;
        return drawn;
    }

    /// <summary>
    /// Where the line from <paramref name="start"/> ends: at the last break opportunity it fits up to (or a mandatory
    /// one), or, where even the first doesn't fit, after the last grapheme cluster that does (at least one), or with
    /// <see cref="BreakWithinWords"/> off at that first opportunity.
    /// </summary>
    private int FindLineEnd(LayoutContext context, in Paragraph paragraph, int start)
    {
        // A line starting where breaking isn't safe starts with its item's text shaped again from there: in chunks that
        // double, as far as the line reaches, so that a long run with nowhere safe to break costs its lines' lengths.
        var headLimit = IsSafe(start) ? start : _items[_unitItems[start]].End;
        var headEnd = start;

        var limit = paragraph.ContentEnd;
        var end = -1;
        // Where the line ends inside a word, if it does: the hyphen drawn there is part of its width.
        var hyphenAt = -1;
        var x = 0f;
        var visible = 0f;
        // Whether the line's first word runs past the width, kept whole (BreakWithinWords off): it ends at the first
        // opportunity after.
        var overflowing = false;
        for (var e = start + 1; e <= limit; e++)
        {
            if (e - 1 >= headEnd && headEnd < headLimit)
            {
                headEnd = Math.Min(headLimit, start + Math.Max(HeadChunk, 2 * (headEnd - start)));
                Reshape(context, start, headEnd);
            }
            x += Advance(e - 1, x);
            if (!IsHanging(e - 1)) visible = x;
            // Advances aren't negative: once past the width, no opportunity further on fits.
            if (!overflowing && visible > _lineLimit + Tolerance)
            {
                // The word that doesn't fit, broken with a hyphen where it may be and that fits. A word that fits on no
                // line is broken so even after two hyphens in a row: at a place its language allows, not anywhere.
                if (_hyphenation && (_hyphenatedInRow < MaxHyphenatedInRow || end < 0) && Hyphenate(paragraph, start, end < 0 ? start : end, e, x) is > 0 and var at)
                {
                    end = hyphenAt = at;
                }
                else if (end < 0 && _breakWithinWords)
                {
                    end = BreakWithinWord(start, limit);
                    // Spaces after where the word was cut hang at the end of its line, as they do after a word.
                    while (end < limit && IsHanging(end) && _items[_unitItems[end]].Kind != ItemKind.Break) end++;
                }
                else if (end < 0)
                {
                    // Kept whole: the line ends at the first opportunity from here on, this unit's end included (the
                    // text's end, or right after a hyphen).
                    overflowing = true;
                }
                if (!overflowing) break;
            }
            if (e < limit && _breaks[e] == LineBreakOpportunity.None) continue;
            // After a soft hyphen, the line ends with the hyphen it shows, which has to fit too (unless the word already
            // runs past the width); one that starts the line (cut before as a word that fits nowhere was) breaks nothing,
            // and would be a line with only the hyphen.
            if (e < limit && IsSoftHyphen(e - 1) && (e - 1 == start || (!overflowing && visible + HyphenAdvance(e - 1) > _lineLimit + Tolerance))) continue;
            end = e;
            if (overflowing || (e < limit && _breaks[e] == LineBreakOpportunity.Mandatory)) break;
        }

        // Where breaking at the end isn't safe, the line's last item is shaped again up to it, which may make it too
        // wide: then it ends at the opportunity before, or, with none (as in a word broken alone), the grapheme cluster
        // before, down to the first.
        while (!IsSafe(end))
        {
            var fragment = Math.Max(_items[_unitItems[end - 1]].Start, start);
            Reshape(context, fragment, end);
            if (Measure(start, end) + (end == hyphenAt || IsSoftHyphenEnd(end, limit) ? HyphenAdvance(end - 1) : 0) <= _lineLimit + Tolerance) break;
            var earlier = PreviousOpportunity(start, end);
            if (earlier <= start)
            {
                // A word kept whole stays whole, too wide as it is.
                if (!_breakWithinWords) break;
                earlier = PreviousGrapheme(start, end);
                if (earlier <= start) break;
            }
            // The next line starts at the new end, with the item's advances (shaped again first if it starts where
            // breaking isn't safe). Those before it are shaped again, from the line's start, unless it is safe.
            _advances.AsSpan(fragment, end - fragment).CopyTo(_work.AsSpan(fragment));
            end = earlier;
        }
        // The text after the line has its item's advances again, for the next line.
        if (headEnd > end) _advances.AsSpan(end, headEnd - end).CopyTo(_work.AsSpan(end));
        _lineHyphenated = end == hyphenAt || IsSoftHyphenEnd(end, limit);
        return end;
    }

    /// <summary>
    /// The most lines in a row hyphenation ends inside a word, as typesetters keep to; but for words too long for a line
    /// alone, which break where they may rather than anywhere.
    /// </summary>
    private const int MaxHyphenatedInRow = 2;

    /// <summary>
    /// Where the line from <paramref name="start"/> may end inside the word that overflows it at unit
    /// <paramref name="overflow"/> - 1 (its width <paramref name="width"/> up to <paramref name="overflow"/>), with a hyphen
    /// that fits: the last place the word's language lets it break, after the line's start; or -1. The word runs from
    /// the break opportunity at or before <paramref name="from"/> to the next one after the overflow, less what isn't
    /// letters at its ends (quotes, punctuation, spaces).
    /// </summary>
    private int Hyphenate(in Paragraph paragraph, int start, int from, int overflow, float width)
    {
        var text = _text.Span;
        var wordStart = from;
        while (wordStart > paragraph.Start && _breaks[wordStart] == LineBreakOpportunity.None) wordStart--;
        var wordEnd = overflow;
        while (wordEnd < paragraph.ContentEnd && _breaks[wordEnd] == LineBreakOpportunity.None) wordEnd++;
        while (wordStart < wordEnd && !char.IsLetter(text[wordStart])) wordStart++;
        while (wordEnd > wordStart && !char.IsLetter(text[wordEnd - 1])) wordEnd--;
        if (wordEnd - wordStart > Hyphenator.MaxWordLength || overflow <= wordStart) return -1;
        if (Hyphenator.ForLanguage(_styles[StyleAt(wordStart)].Style.Language) is not { } hyphenator) return -1;
        // Words in capitals are names and abbreviations, not broken.
        var word = text[wordStart..wordEnd];
        if (!word.ContainsAnyExcept(s_uppercaseLetters)) return -1;
        Span<bool> breaks = stackalloc bool[Hyphenator.MaxWordLength];
        hyphenator.Hyphenate(word, breaks);

        // Back from the overflow, taking each unit's advance off the width, to the last place that fits with the hyphen.
        for (var u = overflow - 1; u > start && u > wordStart; u--)
        {
            width -= _items[_unitItems[u]].Kind == ItemKind.Tab ? 0 : _work[u];
            // Between two letters, so a grapheme boundary; where it isn't safe to break (in a ligature), the line's end is
            // shaped again and measured once more, as for any break (see FindLineEnd).
            if (u >= wordEnd || !breaks[u - wordStart]) continue;
            if (width + HyphenAdvance(u - 1) <= _lineLimit + Tolerance) return u;
        }
        return -1;
    }

    // Every uppercase ASCII letter, for telling a word in capitals.
    private static readonly System.Buffers.SearchValues<char> s_uppercaseLetters = System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZ");

    private bool IsSoftHyphen(int unit) => _text.Span[unit] == '\u00AD';

    /// <summary>Whether the line ending at <paramref name="end"/> breaks after a soft hyphen (not the paragraph's last).</summary>
    private bool IsSoftHyphenEnd(int end, int limit) => end > 0 && end < limit && IsSoftHyphen(end - 1);

    /// <summary>
    /// The hyphen drawn after unit <paramref name="unit"/> where a line breaks there, in its font: U+2010 HYPHEN if the face
    /// has it, else the hyphen-minus; null for text with no font, or one with neither.
    /// </summary>
    private (ushort Glyph, float Advance)? HyphenAfter(int unit)
    {
        ref readonly var item = ref _items[_unitItems[unit]];
        if (item.Kind != ItemKind.Text || item.Typeface is not { } typeface) return null;
        if (!typeface.Face.TryGetGlyph(0x2010, out var glyph) && !typeface.Face.TryGetGlyph('-', out glyph)) return null;
        return (glyph, typeface.GetAdvanceWidth(glyph) * item.Style.Size / typeface.UnitsPerEm);
    }

    private float HyphenAdvance(int unit) => HyphenAfter(unit)?.Advance ?? 0;

    /// <summary>The last break opportunity after <paramref name="start"/> and before <paramref name="end"/>; <paramref name="start"/> if none.</summary>
    private int PreviousOpportunity(int start, int end)
    {
        var earlier = end - 1;
        while (earlier > start && _breaks[earlier] == LineBreakOpportunity.None) earlier--;
        return earlier;
    }

    /// <summary>The last grapheme cluster boundary after <paramref name="start"/> and before <paramref name="end"/>; <paramref name="start"/> if none.</summary>
    private int PreviousGrapheme(int start, int end)
    {
        var text = _text.Span.Slice(0, end);
        var earlier = start;
        for (var b = Graphemes.NextBoundary(text, start); b < end; b = Graphemes.NextBoundary(text, b)) earlier = b;
        return earlier;
    }

    /// <summary>
    /// The end of the last grapheme cluster from <paramref name="start"/> that fits (at least the first), up to
    /// <paramref name="limit"/>, the end of the paragraph's text.
    /// </summary>
    private int BreakWithinWord(int start, int limit)
    {
        var text = _text.Span.Slice(0, limit);
        var end = -1;
        var x = 0f;
        var visible = 0f;
        var unit = start;
        for (var boundary = start; boundary < limit;)
        {
            var next = Graphemes.NextBoundary(text, boundary);
            for (; unit < next; unit++)
            {
                x += Advance(unit, x);
                if (!IsHanging(unit)) visible = x;
            }
            if (end >= 0 && visible > _lineLimit + Tolerance) break;
            // After a soft hyphen, the line would end with the hyphen it shows; where that doesn't fit, the text is cut
            // elsewhere (the soft hyphen, cut before, starts the next line and shows nothing).
            if (end < 0 || next == limit || !IsSoftHyphen(next - 1) || visible + HyphenAdvance(next - 1) <= _lineLimit + Tolerance) end = next;
            boundary = next;
        }
        return end;
    }

    /// <summary>The width of the text from <paramref name="start"/> to <paramref name="end"/>, without spaces at its end.</summary>
    private float Measure(int start, int end)
    {
        var x = 0f;
        var visible = 0f;
        for (var u = start; u < end; u++)
        {
            x += Advance(u, x);
            if (!IsHanging(u)) visible = x;
        }
        return visible;
    }

    /// <summary>The advance of the cluster starting at <paramref name="unit"/> (0 inside a cluster), a tab's from <paramref name="x"/>.</summary>
    private float Advance(int unit, float x)
    {
        MeasuredUnits++;
        return _items[_unitItems[unit]].Kind == ItemKind.Tab ? TabAdvance(_items[_unitItems[unit]].TabInterval, x) : _work[unit];
    }

    /// <summary>To the next tab stop after <paramref name="x"/>, or the one after it if that is less than half a space away.</summary>
    internal static float TabAdvance(float interval, float x)
    {
        if (!(interval > 0)) return 0;
        var advance = (MathF.Floor(x / interval) + 1) * interval - x;
        return advance < interval / 16 ? advance + interval : advance;
    }

    /// <summary>The advance of a run of tabs from <paramref name="x"/>.</summary>
    private float TabsAdvance(in LogicalRun run, float x)
    {
        var interval = _items[run.Item].TabInterval;
        var width = 0f;
        for (var u = run.Start; u < run.End; u++) width += TabAdvance(interval, x + width);
        return width;
    }

    /// <summary>Whether a unit hangs at the end of a line: whitespace, a tab, or a separator.</summary>
    private bool IsHanging(int unit) =>
        _classes[unit] is BidiClass.WS or BidiClass.S or BidiClass.B || _items[_unitItems[unit]].Kind == ItemKind.Break;

    /// <summary>Shapes part of an item again, writing its clusters' advances over the item's in the line's working copy.</summary>
    private void Reshape(LayoutContext context, int start, int end)
    {
        ref readonly var item = ref _items[_unitItems[start]];
        if (item.Kind != ItemKind.Text || item.Typeface is null)
        {
            _advances.AsSpan(start, end - start).CopyTo(_work.AsSpan(start));
            return;
        }
        _work.AsSpan(start, end - start).Clear();
        var paragraph = ParagraphOf(start);
        var shaper = Run(context, paragraph, item, start, end, (item.Level & 1) == 1);
        var scale = item.Style.Size / item.Typeface.UnitsPerEm;
        var glyphs = shaper.Glyphs;
        var positions = shaper.Positions;
        for (var i = 0; i < glyphs.Length; i++) _work[paragraph.Start + glyphs[i].Cluster] += positions[i].XAdvance * scale;
    }
}
