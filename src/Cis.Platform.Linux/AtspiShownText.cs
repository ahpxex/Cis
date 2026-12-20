using System.Globalization;

namespace Cis.Platform.Linux;

/// <summary>
/// The words a node shows without being editable, read as text (AT-SPI's Text interface), as GTK's labels and combo
/// boxes read: a <see cref="AccessibilityRole.Text"/>'s label, or the choice a pop-up button or a spin button's part
/// shows (its value). A screen reader moves through them by character and word, and reads them in flat review.
/// </summary>
/// <remarks>
/// The node says only where it is drawn, not where each of its characters is: every range is placed at the node, on
/// one line. Words are runs of letters and digits (with the marks and connectors inside them), runs of spaces, and
/// single other characters, which for a label's few words is how Unicode's word boundaries split them.
/// </remarks>
internal sealed class AtspiShownText(IAccessibilityNode node, bool fromValue) : IAccessibilityText
{
    private string Text => (fromValue ? node.Value : node.Label) ?? "";

    public int Length => Text.Length;

    public TextRange Selection => default;

    public string GetText(TextRange range)
    {
        var text = Text;
        var start = Math.Clamp(range.Start, 0, text.Length);
        return text[start..Math.Clamp(range.End, start, text.Length)];
    }

    public Rect GetBounds(TextRange range) => node.Bounds;

    public int GetLineAt(int offset) => 0;

    public TextRange GetLine(int line) => line == 0 ? new TextRange(0, Text.Length) : new TextRange(Text.Length, Text.Length);

    public TextRange GetWord(int offset)
    {
        var text = Text;
        if (offset >= text.Length) return new TextRange(text.Length, text.Length);
        offset = Math.Max(offset, 0);
        var kind = KindOf(text, offset);
        if (kind == Kind.Other) return new TextRange(offset, offset + (char.IsSurrogatePair(text, offset) ? 2 : 1));
        var start = offset;
        while (start > 0 && KindOf(text, start - 1) == kind) start--;
        var end = offset + 1;
        while (end < text.Length && KindOf(text, end) == kind) end++;
        return new TextRange(start, end);
    }

    public int? GetOffsetAt(Point point) => null;

    public void SetSelection(TextRange selection)
    {
    }

    private enum Kind
    {
        Word,
        Space,
        Other,
    }

    private static Kind KindOf(string text, int offset)
    {
        var c = text[offset];
        if (char.IsWhiteSpace(c)) return Kind.Space;
        var category = char.GetUnicodeCategory(text, offset);
        if (char.IsLowSurrogate(c) && offset > 0 && char.IsHighSurrogate(text[offset - 1])) category = char.GetUnicodeCategory(text, offset - 1);
        return category switch
        {
            UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
                or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
                or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber
                or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber
                or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark or UnicodeCategory.ConnectorPunctuation => Kind.Word,
            _ => Kind.Other,
        };
    }
}
