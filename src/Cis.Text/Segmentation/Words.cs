namespace Cis.Text;

/// <summary>
/// Word boundaries (UAX #29, revision 49 for Unicode 18): the segments that word-wise caret movement, deletion and
/// double-click selection work in. Between two boundaries lies a word, a run of spaces, or a punctuation mark.
/// </summary>
/// <remarks>
/// Each boundary is decided at its offset from the few characters around it (the rules look at most two characters
/// either way, past ignorable ones), so finding the next or previous boundary walks only as far as it is, and nothing
/// is allocated. CJK ideographs are each a segment of their own by these rules; dictionary-based word breaking for
/// Chinese, Japanese and Thai is not done.
/// </remarks>
internal static class Words
{
    /// <summary>The first word boundary after <paramref name="offset"/> (the text's length at its end).</summary>
    public static int NextBoundary(ReadOnlySpan<char> text, int offset)
    {
        if (offset >= text.Length) return text.Length;
        var i = Math.Max(offset, 0);
        while (true)
        {
            _ = Utf16.CodePointAt(text, i, out var length);
            i += length;
            if (i >= text.Length || IsBoundary(text, i)) return Math.Min(i, text.Length);
        }
    }

    /// <summary>The last word boundary before <paramref name="offset"/> (zero at the start).</summary>
    public static int PreviousBoundary(ReadOnlySpan<char> text, int offset)
    {
        var i = Math.Min(offset, text.Length);
        while (i > 0)
        {
            _ = Utf16.CodePointBefore(text, i, out var length);
            i -= length;
            if (i == 0 || IsBoundary(text, i)) return i;
        }
        return 0;
    }

    /// <summary>
    /// Whether the segment from <paramref name="start"/> to <paramref name="end"/> is a word (it holds a letter, a
    /// digit or an ideograph) rather than spaces or punctuation, which word-wise movement passes over.
    /// </summary>
    public static bool IsWord(ReadOnlySpan<char> text, int start, int end)
    {
        for (var i = start; i < end;)
        {
            var properties = CharacterData.Get(Utf16.CodePointAt(text, i, out var length));
            if (properties.WordBreak is WordBreak.ALetter or WordBreak.HebrewLetter or WordBreak.Numeric or WordBreak.Katakana or WordBreak.ExtendNumLet)
            {
                return true;
            }
            // Ideographs, kana and other letters without a word break class of their own.
            if (properties.GeneralCategory is GeneralCategory.OtherLetter or GeneralCategory.LetterNumber or GeneralCategory.DecimalNumber) return true;
            i += length;
        }
        return false;
    }

    /// <summary>Whether the rules put a boundary at <paramref name="index"/>, the start of a code point inside the text.</summary>
    internal static bool IsBoundary(ReadOnlySpan<char> text, int index)
    {
        // WB1, WB2: at the ends of the text.
        if (index <= 0 || index >= text.Length) return true;
        var before = Get(Utf16.CodePointBefore(text, index, out _), out _);
        var after = Get(Utf16.CodePointAt(text, index, out _), out var afterPictographic);

        // WB3, WB3a, WB3b: CR LF stays together; around other line ends there is a boundary.
        if (before == WordBreak.CR && after == WordBreak.LF) return false;
        if (before is WordBreak.Newline or WordBreak.CR or WordBreak.LF) return true;
        if (after is WordBreak.Newline or WordBreak.CR or WordBreak.LF) return true;
        // WB3c: an emoji ZWJ sequence; WB3d: horizontal whitespace stays together.
        if (before == WordBreak.ZWJ && afterPictographic) return false;
        if (before == WordBreak.WSegSpace && after == WordBreak.WSegSpace) return false;
        // WB4: extenders, format characters and ZWJ stay with what they follow, and the rules below skip them.
        if (IsIgnored(after)) return false;

        var a = EffectiveBefore(text, index, out var aStart);
        var z = aStart > 0 ? EffectiveBefore(text, aStart, out _) : (WordBreak?)null;
        var b = after;
        var c = EffectiveAfter(text, index);

        // WB5 to WB7c: letters stay together, also across a mid-word apostrophe or period.
        if (IsAHLetter(a) && IsAHLetter(b)) return false;
        if (IsAHLetter(a) && IsMidLetterQ(b) && c is { } c6 && IsAHLetter(c6)) return false;
        if (z is { } z7 && IsAHLetter(z7) && IsMidLetterQ(a) && IsAHLetter(b)) return false;
        if (a == WordBreak.HebrewLetter && b == WordBreak.SingleQuote) return false;
        if (a == WordBreak.HebrewLetter && b == WordBreak.DoubleQuote && c == WordBreak.HebrewLetter) return false;
        if (z == WordBreak.HebrewLetter && a == WordBreak.DoubleQuote && b == WordBreak.HebrewLetter) return false;
        // WB8 to WB12: numbers, with letters and across separators.
        if (a == WordBreak.Numeric && b == WordBreak.Numeric) return false;
        if (IsAHLetter(a) && b == WordBreak.Numeric) return false;
        if (a == WordBreak.Numeric && IsAHLetter(b)) return false;
        if (z == WordBreak.Numeric && IsMidNumQ(a) && b == WordBreak.Numeric) return false;
        if (a == WordBreak.Numeric && IsMidNumQ(b) && c == WordBreak.Numeric) return false;
        // WB13 to WB13b: katakana, and connectors such as the underscore.
        if (a == WordBreak.Katakana && b == WordBreak.Katakana) return false;
        if (b == WordBreak.ExtendNumLet && a is WordBreak.ALetter or WordBreak.HebrewLetter or WordBreak.Numeric or WordBreak.Katakana or WordBreak.ExtendNumLet)
        {
            return false;
        }
        if (a == WordBreak.ExtendNumLet && b is WordBreak.ALetter or WordBreak.HebrewLetter or WordBreak.Numeric or WordBreak.Katakana) return false;
        // WB15, WB16: regional indicators pair into flags.
        if (a == WordBreak.RegionalIndicator && b == WordBreak.RegionalIndicator) return RegionalIndicatorsBefore(text, index) % 2 == 0;
        // WB999.
        return true;
    }

    private static WordBreak Get(int codePoint, out bool extendedPictographic)
    {
        var properties = CharacterData.Get(codePoint);
        extendedPictographic = properties.IsExtendedPictographic;
        return properties.WordBreak;
    }

    private static bool IsIgnored(WordBreak value) => value is WordBreak.Extend or WordBreak.Format or WordBreak.ZWJ;

    private static bool IsAHLetter(WordBreak value) => value is WordBreak.ALetter or WordBreak.HebrewLetter;

    private static bool IsMidLetterQ(WordBreak value) => value is WordBreak.MidLetter or WordBreak.MidNumLet or WordBreak.SingleQuote;

    private static bool IsMidNumQ(WordBreak value) => value is WordBreak.MidNum or WordBreak.MidNumLet or WordBreak.SingleQuote;

    /// <summary>
    /// The class of the character before <paramref name="index"/> as WB4 sees it: the one the extenders, format
    /// characters and ZWJ before the index follow, unless they follow a line end or the text's start, where the first
    /// of them stands for itself. <paramref name="start"/> is where that character starts.
    /// </summary>
    private static WordBreak EffectiveBefore(ReadOnlySpan<char> text, int index, out int start)
    {
        var i = index;
        while (true)
        {
            var value = Get(Utf16.CodePointBefore(text, i, out var length), out _);
            i -= length;
            if (!IsIgnored(value) || i == 0)
            {
                start = i;
                return value;
            }
            var previous = Get(Utf16.CodePointBefore(text, i, out _), out _);
            if (previous is WordBreak.CR or WordBreak.LF or WordBreak.Newline)
            {
                start = i;
                return value;
            }
        }
    }

    /// <summary>The class of the first character after the one at <paramref name="index"/> that WB4 doesn't skip, or null at the end.</summary>
    private static WordBreak? EffectiveAfter(ReadOnlySpan<char> text, int index)
    {
        _ = Utf16.CodePointAt(text, index, out var length);
        for (var i = index + length; i < text.Length; i += length)
        {
            var value = Get(Utf16.CodePointAt(text, i, out length), out _);
            if (!IsIgnored(value)) return value;
        }
        return null;
    }

    /// <summary>How many regional indicators come right before <paramref name="index"/>, skipping what WB4 skips.</summary>
    private static int RegionalIndicatorsBefore(ReadOnlySpan<char> text, int index)
    {
        var count = 0;
        var i = index;
        while (i > 0)
        {
            var value = EffectiveBefore(text, i, out var start);
            if (value != WordBreak.RegionalIndicator) break;
            count++;
            i = start;
        }
        return count;
    }
}
