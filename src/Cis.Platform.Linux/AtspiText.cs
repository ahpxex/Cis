namespace Cis.Platform.Linux;

/// <summary>
/// A node's text as AT-SPI reads it: a copy of it, kept until it changes, and the units assistive technology reads by.
/// AT-SPI counts offsets in characters (code points), the node in UTF-16 units: a surrogate pair is one character, and
/// the copy knows where its pairs are, so offsets convert both ways without reading the text again.
/// </summary>
/// <remarks>
/// <para>
/// The copy is read when the node is first met and again when the handler says its text changed: what changed is then
/// told as AT-SPI asks, a deletion and an insertion at the first character that differs (<see cref="Update"/>). A screen
/// reader moving through a book's chapter by words, at each key, reads the copy, not the chapter.
/// </para>
/// <para>Units, as AT-SPI's granularities read them:</para>
/// <list type="bullet">
/// <item>A character is a code point.</item>
/// <item>
/// A word runs from its start to the next word's (ATK's word granularity): what the text calls one by Unicode's word
/// boundaries (<see cref="IAccessibilityText.GetWord"/>: letters and digits, or a mark of punctuation) with the spaces
/// after it. Spaces before the first word are a unit of their own.
/// </item>
/// <item>
/// A sentence ends after a full stop, question or exclamation mark (and the quotes and brackets closing it) followed by
/// a space, which it takes, or after an ideographic one; a paragraph's end ends one too. Unicode's sentence boundaries
/// (UAX #29) in the cases that matter for reading prose aloud; abbreviations such as "e.g. this" end one there too.
/// </item>
/// <item>A line is a line as laid out (<see cref="IAccessibilityText.GetLine"/>), its break included.</item>
/// <item>A paragraph runs up to and including a line or paragraph break character.</item>
/// </list>
/// </remarks>
internal sealed class AtspiText
{
    private readonly IAccessibilityText _source;
    private string _text = "";
    // The UTF-16 offset of each surrogate pair's first unit, ascending.
    private int[] _pairs = [];

    public AtspiText(IAccessibilityText source)
    {
        _source = source;
        Read();
    }

    /// <summary>The node's text, as last read.</summary>
    public string Value => _text;

    public IAccessibilityText Source => _source;

    /// <summary>How many characters (code points) the text has.</summary>
    public int CharacterCount => _text.Length - _pairs.Length;

    /// <summary>
    /// Reads the text again, if its length says it changed without a notice (a notice reads it with <see cref="Update"/>).
    /// </summary>
    public void EnsureCurrent()
    {
        if (_source.Length != _text.Length) Read();
    }

    private void Read()
    {
        var length = Math.Max(0, _source.Length);
        _text = length == 0 ? "" : _source.GetText(new TextRange(0, length));
        _pairs = PairsOf(_text);
    }

    private static int[] PairsOf(string text)
    {
        var count = 0;
        for (var i = 0; i + 1 < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && char.IsLowSurrogate(text[i + 1]))
            {
                count++;
                i++;
            }
        }
        if (count == 0) return [];
        var pairs = new int[count];
        count = 0;
        for (var i = 0; i + 1 < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && char.IsLowSurrogate(text[i + 1]))
            {
                pairs[count++] = i;
                i++;
            }
        }
        return pairs;
    }

    /// <summary>
    /// Reads the text again and works out what changed since it was last read: the characters removed and inserted at
    /// <paramref name="offset"/> (in characters, the same in the old text and the new). False when nothing did.
    /// </summary>
    public bool Update(out int offset, out string removed, out int removedLength, out string inserted, out int insertedLength)
    {
        var oldText = _text;
        var oldPairs = _pairs;
        Read();
        var newText = _text;
        var prefix = 0;
        var shorter = Math.Min(oldText.Length, newText.Length);
        while (prefix < shorter && oldText[prefix] == newText[prefix]) prefix++;
        // Not between the two halves of a pair.
        if (prefix > 0 && prefix < shorter && char.IsHighSurrogate(oldText[prefix - 1])) prefix--;
        var suffix = 0;
        while (suffix < shorter - prefix && oldText[^(suffix + 1)] == newText[^(suffix + 1)]) suffix++;
        if (suffix > 0 && suffix < oldText.Length && char.IsLowSurrogate(oldText[^suffix])) suffix--;
        removed = oldText[prefix..(oldText.Length - suffix)];
        inserted = newText[prefix..(newText.Length - suffix)];
        offset = ToChars(oldPairs, prefix);
        removedLength = CountCharacters(removed);
        insertedLength = CountCharacters(inserted);
        return removed.Length > 0 || inserted.Length > 0;
    }

    private static int CountCharacters(string text)
    {
        var count = text.Length;
        for (var i = 0; i + 1 < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && char.IsLowSurrogate(text[i + 1]))
            {
                count--;
                i++;
            }
        }
        return count;
    }

    // ---- offsets -----------------------------------------------------------------------------------------

    /// <summary>The character offset of the UTF-16 <paramref name="offset"/>, kept within the text; within a pair, the pair's.</summary>
    public int ToChars(int offset) => ToChars(_pairs, Math.Clamp(offset, 0, _text.Length));

    private static int ToChars(int[] pairs, int offset)
    {
        var before = LowerBound(pairs, offset);
        // Between a pair's two units: at the pair.
        if (before > 0 && pairs[before - 1] == offset - 1) return offset - 1 - (before - 1);
        return offset - before;
    }

    /// <summary>The UTF-16 offset of character <paramref name="chars"/>, kept within the text.</summary>
    public int ToUtf16(int chars)
    {
        chars = Math.Clamp(chars, 0, CharacterCount);
        // The pairs starting before character `chars`: pair i starts at character pairs[i] - i, which increases with i.
        int low = 0, high = _pairs.Length;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (_pairs[middle] - middle < chars) low = middle + 1;
            else high = middle;
        }
        return chars + low;
    }

    /// <summary>The UTF-16 range of the characters from <paramref name="start"/> to <paramref name="end"/>, each kept within the text.</summary>
    public TextRange ToUtf16(int start, int end)
    {
        var from = ToUtf16(start);
        var to = ToUtf16(end);
        return new TextRange(Math.Min(from, to), Math.Max(from, to));
    }

    /// <summary>How many of <paramref name="pairs"/> start before <paramref name="offset"/>.</summary>
    private static int LowerBound(int[] pairs, int offset)
    {
        int low = 0, high = pairs.Length;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (pairs[middle] < offset) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    /// <summary>The text of the UTF-16 <paramref name="range"/>.</summary>
    public string Slice(TextRange range) => _text[range.Start..range.End];

    // ---- units --------------------------------------------------------------------------------------------

    /// <summary>The unit of <paramref name="granularity"/> that UTF-16 <paramref name="offset"/> is in (at the text's end, the last).</summary>
    public TextRange UnitAt(AtspiGranularity granularity, int offset)
    {
        offset = Math.Clamp(offset, 0, _text.Length);
        return granularity switch
        {
            AtspiGranularity.Char => CharAt(offset),
            AtspiGranularity.Word => WordAt(offset),
            AtspiGranularity.Sentence => SentenceAt(offset),
            AtspiGranularity.Line => LineAt(offset),
            AtspiGranularity.Paragraph => ParagraphAt(offset),
            _ => new TextRange(offset, offset),
        };
    }

    /// <summary>
    /// The unit of <paramref name="boundary"/> UTF-16 <paramref name="offset"/> is in, as ATK's boundaries read: a
    /// <c>*_START</c> unit runs from a unit's start to the next's (as <see cref="UnitAt"/>), an <c>*_END</c> unit from
    /// the end of a unit's words (its spaces and break left out) to the end of the next's.
    /// </summary>
    public TextRange BoundaryAt(AtspiBoundary boundary, int offset)
    {
        offset = Math.Clamp(offset, 0, _text.Length);
        return boundary switch
        {
            AtspiBoundary.Char => CharAt(offset),
            AtspiBoundary.WordStart => WordAt(offset),
            AtspiBoundary.WordEnd => EndUnitAt(AtspiGranularity.Word, offset),
            AtspiBoundary.SentenceStart => SentenceAt(offset),
            AtspiBoundary.SentenceEnd => EndUnitAt(AtspiGranularity.Sentence, offset),
            AtspiBoundary.LineStart => LineAt(offset),
            AtspiBoundary.LineEnd => EndUnitAt(AtspiGranularity.Line, offset),
            _ => new TextRange(offset, offset),
        };
    }

    /// <summary>The unit of <paramref name="boundary"/> before the one UTF-16 <paramref name="offset"/> is in; empty at the start.</summary>
    public TextRange BoundaryBefore(AtspiBoundary boundary, int offset)
    {
        var unit = BoundaryAt(boundary, offset);
        return unit.Start <= 0 ? new TextRange(0, 0) : BoundaryAt(boundary, unit.Start - 1);
    }

    /// <summary>The unit of <paramref name="boundary"/> after the one UTF-16 <paramref name="offset"/> is in; empty at the end.</summary>
    public TextRange BoundaryAfter(AtspiBoundary boundary, int offset)
    {
        var unit = BoundaryAt(boundary, offset);
        return unit.End >= _text.Length ? new TextRange(_text.Length, _text.Length) : BoundaryAt(boundary, unit.End);
    }

    private TextRange EndUnitAt(AtspiGranularity granularity, int offset)
    {
        var unit = UnitAt(granularity, offset);
        var end = WordsEnd(unit);
        if (offset >= end && unit.End < _text.Length) return new TextRange(end, WordsEnd(UnitAt(granularity, unit.End)));
        var start = unit.Start > 0 ? WordsEnd(UnitAt(granularity, unit.Start - 1)) : 0;
        return new TextRange(Math.Min(start, end), end);
    }

    /// <summary>Where <paramref name="unit"/>'s words end: before the spaces and line break it ends with.</summary>
    private int WordsEnd(TextRange unit)
    {
        var end = unit.End;
        while (end > unit.Start && char.IsWhiteSpace(_text[end - 1])) end--;
        return end;
    }

    private TextRange CharAt(int offset)
    {
        if (offset >= _text.Length) return new TextRange(_text.Length, _text.Length);
        if (offset > 0 && char.IsLowSurrogate(_text[offset]) && char.IsHighSurrogate(_text[offset - 1])) offset--;
        var length = offset + 1 < _text.Length && char.IsHighSurrogate(_text[offset]) && char.IsLowSurrogate(_text[offset + 1]) ? 2 : 1;
        return new TextRange(offset, offset + length);
    }

    private TextRange WordAt(int offset)
    {
        var length = _text.Length;
        if (length == 0) return new TextRange(0, 0);
        var at = Math.Min(offset, length - 1);
        var segment = Segment(at);
        // On spaces: the word before them, which they belong to; before the first word, the spaces alone.
        while (IsSpace(segment))
        {
            if (segment.Start == 0) return new TextRange(0, SpacesEnd(segment.End));
            segment = Segment(segment.Start - 1);
        }
        return new TextRange(segment.Start, SpacesEnd(segment.End));
    }

    /// <summary>The word segment holding <paramref name="offset"/> (within the text), never empty.</summary>
    private TextRange Segment(int offset)
    {
        var word = _source.GetWord(offset);
        var start = Math.Clamp(word.Start, 0, offset);
        var end = Math.Clamp(word.End, offset + 1, _text.Length);
        return new TextRange(start, end);
    }

    private bool IsSpace(TextRange segment) => char.IsWhiteSpace(_text[segment.Start]) && !IsBreak(_text[segment.Start]);

    /// <summary>The end of the spaces from <paramref name="offset"/> on (a line break isn't one: it ends the word).</summary>
    private int SpacesEnd(int offset)
    {
        while (offset < _text.Length && char.IsWhiteSpace(_text[offset]) && !IsBreak(_text[offset])) offset++;
        return offset;
    }

    private TextRange LineAt(int offset)
    {
        var line = _source.GetLine(_source.GetLineAt(offset));
        var start = Math.Clamp(line.Start, 0, _text.Length);
        return new TextRange(start, Math.Clamp(line.End, start, _text.Length));
    }

    private TextRange ParagraphAt(int offset)
    {
        var length = _text.Length;
        var start = offset;
        while (start > 0 && !IsBreak(_text[start - 1])) start--;
        if (offset == length && length > 0 && !IsBreak(_text[length - 1]))
        {
            // At the end of a paragraph the text ends with: that paragraph.
            return new TextRange(start, length);
        }
        var end = offset;
        while (end < length && !IsBreak(_text[end])) end++;
        if (end < length) end++;
        return new TextRange(start, end);
    }

    private TextRange SentenceAt(int offset)
    {
        var paragraph = ParagraphAt(offset);
        var start = paragraph.Start;
        while (true)
        {
            var end = SentenceEnd(start, paragraph.End);
            if (offset < end || end >= paragraph.End) return new TextRange(start, end);
            start = end;
        }
    }

    /// <summary>Where the sentence starting at <paramref name="start"/> ends, at <paramref name="limit"/> (its paragraph's end) at the latest.</summary>
    private int SentenceEnd(int start, int limit)
    {
        for (var i = start; i < limit; i++)
        {
            var c = _text[i];
            if (!IsTerminator(c)) continue;
            var j = i + 1;
            while (j < limit && (IsTerminator(_text[j]) || IsCloser(_text[j]))) j++;
            if (j >= limit) return limit;
            if (IsIdeographicTerminator(c) || char.IsWhiteSpace(_text[j]))
            {
                while (j < limit && char.IsWhiteSpace(_text[j])) j++;
                return j;
            }
            // A stop within a word or number ("3.14", "example.com") ends nothing.
            i = j - 1;
        }
        return limit;
    }

    private static bool IsBreak(char c) => c is '\n' or '\r' or '\u2029' or '\u2028' or '\u0085';

    private static bool IsTerminator(char c) => c is '.' or '!' or '?' or '\u203C' or '\u2047' or '\u2048' or '\u2049' or '\u2026' ||
        IsIdeographicTerminator(c);

    private static bool IsIdeographicTerminator(char c) => c is '\u3002' or '\uFF01' or '\uFF1F' or '\uFF0E' or '\uFF61';

    private static bool IsCloser(char c) => c is '"' or '\'' or ')' or ']' or '}' or '\u2019' or '\u201D' or '\u00BB' or '\u300D' or
        '\u300F' or '\uFF09' or '\u3011';

    // ---- links --------------------------------------------------------------------------------------------

    /// <summary>
    /// Where in the text the link child <paramref name="link"/> is: its words, at the place drawn where the link is
    /// (the node says only where it is drawn and what it reads, not its offsets); null when its words aren't there.
    /// </summary>
    public TextRange? FindLink(IAccessibilityNode link)
    {
        var words = AtspiRoles.NameOf(link);
        if (words.Length == 0) return null;
        var bounds = link.Bounds;
        TextRange? only = null;
        var found = 0;
        for (var at = _text.IndexOf(words, StringComparison.Ordinal); at >= 0; at = _text.IndexOf(words, at + 1, StringComparison.Ordinal))
        {
            var range = new TextRange(at, at + words.Length);
            if (Overlaps(_source.GetBounds(range), bounds)) return range;
            only = range;
            found++;
        }
        return found == 1 ? only : null;
    }

    private static bool Overlaps(Rect a, Rect b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;
}
