namespace Cis.Text;

/// <summary>Reads code points out of UTF-16 text without allocating.</summary>
/// <remarks>
/// A lone surrogate reads as itself rather than as U+FFFD: the character tables give surrogates their own
/// properties (general category Cs, line break class SG), so malformed text still segments the way the Unicode
/// algorithms specify, and every code unit stays accounted for.
/// </remarks>
internal static class Utf16
{
    /// <summary>The code point at <paramref name="index"/> and how many code units it takes (1 or 2).</summary>
    public static int CodePointAt(ReadOnlySpan<char> text, int index, out int length)
    {
        var c = text[index];
        if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            length = 2;
            return char.ConvertToUtf32(c, text[index + 1]);
        }
        length = 1;
        return c;
    }

    /// <summary>The code point that ends just before <paramref name="index"/> and how many code units it takes.</summary>
    public static int CodePointBefore(ReadOnlySpan<char> text, int index, out int length)
    {
        var c = text[index - 1];
        if (char.IsLowSurrogate(c) && index >= 2 && char.IsHighSurrogate(text[index - 2]))
        {
            length = 2;
            return char.ConvertToUtf32(text[index - 2], c);
        }
        length = 1;
        return c;
    }
}
