using System.Buffers;
using System.Globalization;
using System.Text;

namespace Cis.Books.Reading;

/// <summary>
/// Text as a search in a book compares it: what a reader takes for the same words is made the same characters, so a
/// search is an exact search of folded text, and the library's index (which holds folded text) can't pass over a part
/// the search would find something in.
/// </summary>
/// <remarks>
/// Folding, character by character:
/// <list type="bullet">
/// <item>Compatibility forms become their plain letters (NFKD): full-width and half-width forms, ligatures, circled and
/// superscript digits; letters with accents come apart into the letter and the accent.</item>
/// <item>The accents of Latin, Greek and Cyrillic letters go, as their readers type without them; marks in other
/// scripts are part of the letter, and stay.</item>
/// <item>Characters that show nothing (the soft hyphen, zero-width spaces and joiners, the byte order mark) go: books
/// put them inside words.</item>
/// <item>Letters become lower case, and katakana becomes hiragana.</item>
/// </list>
/// </remarks>
internal static class TextFolding
{
    // The longest compatibility decomposition of one code point is 18 characters (U+FDFA).
    private const int MaxDecomposition = 32;

    /// <summary><paramref name="text"/> folded.</summary>
    public static string Fold(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Fold(text, null);
    }

    /// <summary><paramref name="text"/> folded, with where in it each folded character came from.</summary>
    /// <param name="map">For each character of the folded text, the offset in <paramref name="text"/> of the character it came from.</param>
    public static string Fold(string text, out int[] map)
    {
        ArgumentNullException.ThrowIfNull(text);
        var offsets = new List<int>(text.Length);
        var folded = Fold(text, offsets);
        map = [.. offsets];
        return folded;
    }

    /// <summary>
    /// Where in the original text a match of the folded text from <paramref name="start"/> to <paramref name="end"/>
    /// lies: from the character its first came from, up to the next character kept after it (so an accent or soft
    /// hyphen at its end is in it, and a ligature it ends inside is whole).
    /// </summary>
    public static (int Start, int End) Original(string text, int[] map, int start, int end)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(map);
        var last = map[end - 1];
        var afterLast = last + (char.IsHighSurrogate(text[last]) && last + 1 < text.Length && char.IsLowSurrogate(text[last + 1]) ? 2 : 1);
        var next = end < map.Length ? map[end] : text.Length;
        return (map[start], Math.Max(afterLast, next));
    }

    /// <summary>How many characters (code points) <paramref name="text"/> has.</summary>
    public static int CodePoints(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var count = 0;
        foreach (var _ in text.EnumerateRunes()) count++;
        return count;
    }

    private static string Fold(string text, List<int>? map)
    {
        var folded = new StringBuilder(text.Length);
        Span<char> decomposed = stackalloc char[MaxDecomposition];
        Span<char> units = stackalloc char[2];
        var lastKept = 0;
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (char.IsAscii(c))
            {
                folded.Append(char.ToLowerInvariant(c));
                map?.Add(i);
                lastKept = c;
                i++;
                continue;
            }
            var width = char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
            var unit = text.AsSpan(i, width);
            // A lone surrogate isn't text to normalize: it becomes a replacement character, one for one.
            var parts = !char.IsSurrogate(c) || width == 2
                ? unit.TryNormalize(decomposed, out var written, NormalizationForm.FormKD) ? decomposed[..written] : unit
                : unit;
            for (var j = 0; j < parts.Length;)
            {
                if (Rune.DecodeFromUtf16(parts[j..], out var rune, out var used) != OperationStatus.Done) rune = Rune.ReplacementChar;
                j += Math.Max(1, used);
                if (Ignored(rune.Value)) continue;
                if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark && lastKept < 0x0530) continue;
                var lower = Rune.ToLowerInvariant(rune);
                if (lower.Value is >= 0x30A1 and <= 0x30F6) lower = new Rune(lower.Value - 0x60);
                var count = lower.EncodeToUtf16(units);
                for (var k = 0; k < count; k++)
                {
                    folded.Append(units[k]);
                    map?.Add(i);
                }
                lastKept = lower.Value;
            }
            i += width;
        }
        return folded.ToString();
    }

    /// <summary>Whether a character shows nothing, and so is left out: those books put inside words.</summary>
    private static bool Ignored(int c) => c is 0x00AD or 0x034F or (>= 0x200B and <= 0x200D) or 0x2060 or 0xFEFF;
}
