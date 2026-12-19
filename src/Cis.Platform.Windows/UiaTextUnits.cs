using static Cis.Interop.Windows.UIAutomation;

namespace Cis.Platform.Windows;

/// <summary>
/// Where UI Automation's text units start in a node's text, as its text ranges move and expand by them. Offsets are
/// UTF-16 offsets; every unit's end is the next one's start, and the text's length ends the last.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A character is a code point: a surrogate pair is one.</item>
/// <item>
/// A word is what the text calls one by Unicode's word boundaries (<see cref="IAccessibilityText.GetWord"/>: letters
/// and digits, or a mark of punctuation) with the spaces after it, as UI Automation's words run up to the next one, so
/// that reading by words reads no run of spaces as one. Format has no runs of its own here and moves as words do.
/// </item>
/// <item>A line is a line as laid out (<see cref="IAccessibilityText.GetLine"/>), its break included.</item>
/// <item>A paragraph runs up to and including a line break character.</item>
/// <item>A page is the document: the text is one.</item>
/// </list>
/// <para>
/// The text is read a chunk at a time around where the units are looked for, never whole: a range moved a word on in a
/// book's chapter reads a few hundred characters, not the chapter, on the UI thread at each of a screen reader's keys.
/// </para>
/// </remarks>
internal sealed class UiaTextUnits(IAccessibilityText text)
{
    /// <summary>How many characters are read at once.</summary>
    internal const int ChunkLength = 256;

    private string _chunk = "";
    private int _chunkStart;

    public int Length { get; } = text.Length;

    /// <summary>The units for <paramref name="text"/>.</summary>
    public static UiaTextUnits Of(IAccessibilityText text) => new(text);

    /// <summary>The UTF-16 unit at <paramref name="offset"/> (within the text), read with the chunk around it.</summary>
    private char this[int offset] => At(offset, backward: false);

    /// <summary>
    /// The UTF-16 unit at <paramref name="offset"/>; a chunk read for it reaches mostly before it when the units are
    /// being looked for <paramref name="backward"/>, mostly after it otherwise.
    /// </summary>
    private char At(int offset, bool backward)
    {
        var at = offset - _chunkStart;
        if ((uint)at < (uint)_chunk.Length) return _chunk[at];
        var before = backward ? ChunkLength - (ChunkLength / 4) : ChunkLength / 4;
        _chunkStart = Math.Max(0, Math.Min(offset - before, Length - ChunkLength));
        _chunk = text.GetText(new TextRange(_chunkStart, Math.Min(Length, _chunkStart + ChunkLength)));
        return _chunk[offset - _chunkStart];
    }

    /// <summary>The offset of the first <paramref name="value"/> at or after <paramref name="from"/>, or -1.</summary>
    private int IndexOf(char value, int from)
    {
        for (var i = from; i < Length; i++)
        {
            if (this[i] == value) return i;
        }
        return -1;
    }

    /// <summary>The offset of the last <paramref name="value"/> at or before <paramref name="from"/>, or -1.</summary>
    private int LastIndexOf(char value, int from)
    {
        for (var i = Math.Min(from, Length - 1); i >= 0; i--)
        {
            if (At(i, backward: true) == value) return i;
        }
        return -1;
    }

    /// <summary>Whether a unit of <paramref name="unit"/> starts at <paramref name="offset"/> (which lies within the text).</summary>
    public bool IsStart(int unit, int offset) => offset <= 0 || offset >= Length || unit switch
    {
        TextUnit_Character => !char.IsLowSurrogate(this[offset]) || !char.IsHighSurrogate(this[offset - 1]),
        TextUnit_Format or TextUnit_Word => IsWordStart(offset),
        TextUnit_Line => text.GetLine(text.GetLineAt(offset)).Start == offset,
        TextUnit_Paragraph => this[offset - 1] == '\n',
        _ => false,
    };

    /// <summary>The start of the next unit after <paramref name="offset"/>, or the text's length after the last.</summary>
    public int Next(int unit, int offset)
    {
        if (offset >= Length) return Length;
        switch (unit)
        {
            case TextUnit_Character:
                return Math.Min(Length, offset + (char.IsHighSurrogate(this[offset]) && offset + 1 < Length && char.IsLowSurrogate(this[offset + 1]) ? 2 : 1));
            case TextUnit_Format or TextUnit_Word:
                {
                    var next = WordEnd(offset);
                    while (next < Length && IsSpace(next)) next = WordEnd(next);
                    return next;
                }
            case TextUnit_Line:
                {
                    var end = text.GetLine(text.GetLineAt(offset)).End;
                    return end > offset ? Math.Min(end, Length) : Length;
                }
            case TextUnit_Paragraph:
                {
                    var newline = IndexOf('\n', offset);
                    return newline < 0 ? Length : newline + 1;
                }
            default:
                return Length;
        }
    }

    /// <summary>
    /// The start of the unit holding the character before <paramref name="offset"/>: the one before when a unit starts
    /// at <paramref name="offset"/>, its own start when it lies within one; 0 at the text's start.
    /// </summary>
    public int Previous(int unit, int offset)
    {
        offset = Math.Min(offset, Length);
        if (offset <= 0) return 0;
        var at = offset - 1;
        switch (unit)
        {
            case TextUnit_Character:
                return at > 0 && char.IsLowSurrogate(this[at]) && char.IsHighSurrogate(this[at - 1]) ? at - 1 : at;
            case TextUnit_Format or TextUnit_Word:
                while (true)
                {
                    var start = Math.Min(text.GetWord(at).Start, at);
                    if (start <= 0) return 0;
                    if (!IsSpace(start)) return start;
                    at = start - 1;
                }
            case TextUnit_Line:
                return Math.Min(text.GetLine(text.GetLineAt(at)).Start, at);
            case TextUnit_Paragraph:
                return at == 0 ? 0 : LastIndexOf('\n', at - 1) + 1;
            default:
                return 0;
        }
    }

    /// <summary>The start of the unit <paramref name="offset"/> is in (the last one's at the text's end).</summary>
    public int StartOf(int unit, int offset)
    {
        if (unit is TextUnit_Page or TextUnit_Document) return 0;
        if (offset >= Length) return Length == 0 ? 0 : Previous(unit, Length);
        return IsStart(unit, offset) ? offset : Previous(unit, offset);
    }

    /// <summary>The unit <paramref name="offset"/> is in, as a range.</summary>
    public TextRange Enclosing(int unit, int offset)
    {
        if (unit is TextUnit_Page or TextUnit_Document) return new TextRange(0, Length);
        var start = StartOf(unit, offset);
        return new TextRange(start, Next(unit, start));
    }

    private bool IsWordStart(int offset) => !IsSpace(offset) && text.GetWord(offset).Start == offset;

    private int WordEnd(int offset)
    {
        var word = text.GetWord(offset);
        return word.End > offset ? Math.Min(word.End, Length) : offset + 1;
    }

    /// <summary>Whether the word segment holding <paramref name="offset"/> is spaces.</summary>
    private bool IsSpace(int offset) => offset < Length && char.IsWhiteSpace(this[offset]);
}
