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
/// </remarks>
internal readonly struct UiaTextUnits(IAccessibilityText text, string all)
{
    public int Length => all.Length;

    public string All => all;

    /// <summary>The units for <paramref name="text"/>, reading its whole text once.</summary>
    public static UiaTextUnits Of(IAccessibilityText text) => new(text, text.GetText(new TextRange(0, text.Length)));

    /// <summary>Whether a unit of <paramref name="unit"/> starts at <paramref name="offset"/> (which lies within the text).</summary>
    public bool IsStart(int unit, int offset) => offset <= 0 || offset >= Length || unit switch
    {
        TextUnit_Character => !char.IsLowSurrogate(all[offset]) || !char.IsHighSurrogate(all[offset - 1]),
        TextUnit_Format or TextUnit_Word => IsWordStart(offset),
        TextUnit_Line => text.GetLine(text.GetLineAt(offset)).Start == offset,
        TextUnit_Paragraph => all[offset - 1] == '\n',
        _ => false,
    };

    /// <summary>The start of the next unit after <paramref name="offset"/>, or the text's length after the last.</summary>
    public int Next(int unit, int offset)
    {
        if (offset >= Length) return Length;
        switch (unit)
        {
            case TextUnit_Character:
                return Math.Min(Length, offset + (char.IsHighSurrogate(all[offset]) && offset + 1 < Length && char.IsLowSurrogate(all[offset + 1]) ? 2 : 1));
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
                    var newline = all.IndexOf('\n', offset);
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
                return at > 0 && char.IsLowSurrogate(all[at]) && char.IsHighSurrogate(all[at - 1]) ? at - 1 : at;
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
                return at == 0 ? 0 : all.LastIndexOf('\n', at - 1) + 1;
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
    private bool IsSpace(int offset) => offset < Length && char.IsWhiteSpace(all[offset]);
}
