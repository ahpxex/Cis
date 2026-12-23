using System.Globalization;
using System.Text;

namespace Cis.Platform;

/// <summary>
/// Which words of a text a language's dictionary has a say in: those written in its script. The checkers that can't tell
/// a text's language (Windows' and Enchant's) call every word their dictionary doesn't have misspelled, so an English
/// one would mark a whole text in Chinese, Japanese or Russian.
/// </summary>
/// <remarks>
/// Letters of other scripts are given to a checker as spaces, one for each UTF-16 code unit, which keeps every word where
/// it is and still has the English checked in a sentence of Chinese, written with no space around it. Languages are
/// asked in groups of one script: a word is marked when no language written as it is knows it.
/// </remarks>
internal static class SpellingScripts
{
    private const string Latin = "Latn";

    // The blocks the scripts' letters are in, in order; what is between them is of a script no dictionary here is for.
    private static readonly (int First, int Last, string Script)[] s_blocks =
    [
        (0x0041, 0x02FF, Latin), (0x0370, 0x03FF, "Grek"), (0x0400, 0x052F, "Cyrl"), (0x0530, 0x058F, "Armn"), (0x0590, 0x05FF, "Hebr"),
        (0x0600, 0x06FF, "Arab"), (0x0750, 0x077F, "Arab"), (0x0870, 0x08FF, "Arab"), (0x0900, 0x097F, "Deva"), (0x0980, 0x09FF, "Beng"),
        (0x0A00, 0x0A7F, "Guru"), (0x0A80, 0x0AFF, "Gujr"), (0x0B00, 0x0B7F, "Orya"), (0x0B80, 0x0BFF, "Taml"), (0x0C00, 0x0C7F, "Telu"),
        (0x0C80, 0x0CFF, "Knda"), (0x0D00, 0x0D7F, "Mlym"), (0x0D80, 0x0DFF, "Sinh"), (0x0E00, 0x0E7F, "Thai"), (0x0E80, 0x0EFF, "Laoo"),
        (0x0F00, 0x0FFF, "Tibt"), (0x1000, 0x109F, "Mymr"), (0x10A0, 0x10FF, "Geor"), (0x1100, 0x11FF, "Hang"), (0x1200, 0x139F, "Ethi"),
        (0x1780, 0x17FF, "Khmr"), (0x1C80, 0x1C8F, "Cyrl"), (0x1C90, 0x1CBF, "Geor"), (0x1D00, 0x1DBF, Latin), (0x1E00, 0x1EFF, Latin),
        (0x1F00, 0x1FFF, "Grek"), (0x2C60, 0x2C7F, Latin), (0x2D00, 0x2D2F, "Geor"), (0x2D80, 0x2DDF, "Ethi"), (0x2DE0, 0x2DFF, "Cyrl"),
        (0x3130, 0x318F, "Hang"), (0xA640, 0xA69F, "Cyrl"), (0xA720, 0xA7FF, Latin), (0xA8E0, 0xA8FF, "Deva"), (0xA960, 0xA97F, "Hang"),
        (0xAB00, 0xAB2F, "Ethi"), (0xAB30, 0xAB6F, Latin), (0xAC00, 0xD7FF, "Hang"), (0xFB00, 0xFB06, Latin), (0xFB13, 0xFB17, "Armn"),
        (0xFB1D, 0xFB4F, "Hebr"), (0xFB50, 0xFDFF, "Arab"), (0xFE70, 0xFEFE, "Arab"),
    ];

    /// <summary>
    /// The script <paramref name="language"/> ("en-US", "sr_Latn") is written in, by its ISO 15924 code; empty for one of
    /// several at once (Japanese), whose dictionary, where there is one, has a say in any word.
    /// </summary>
    public static string Of(string language)
    {
        ArgumentNullException.ThrowIfNull(language);
        var parts = language.Split('-', '_');
        var named = parts.Skip(1).FirstOrDefault(static part => part.Length == 4 && part.All(char.IsAsciiLetter));
        if (named is not null)
        {
            var script = string.Create(4, named, static (code, name) =>
            {
                name.AsSpan().ToLowerInvariant(code);
                code[0] = char.ToUpperInvariant(code[0]);
            });
            return script switch
            {
                "Hans" or "Hant" or "Hani" or "Jpan" => "",
                "Kore" => "Hang",
                _ => script,
            };
        }
        return parts[0].ToLowerInvariant() switch
        {
            "el" or "grc" => "Grek",
            "ru" or "uk" or "be" or "bg" or "mk" or "sr" or "kk" or "ky" or "tt" or "mn" or "tg" or "ba" or "cv" or "os" or "sah" or "ce" => "Cyrl",
            "hy" or "hyw" => "Armn",
            "he" or "iw" or "yi" => "Hebr",
            "ar" or "fa" or "ur" or "ps" or "ug" or "sd" or "ckb" or "ks" => "Arab",
            "hi" or "mr" or "ne" or "sa" or "kok" or "mai" or "bho" => "Deva",
            "bn" or "as" => "Beng",
            "pa" => "Guru",
            "gu" => "Gujr",
            "or" => "Orya",
            "ta" => "Taml",
            "te" => "Telu",
            "kn" => "Knda",
            "ml" => "Mlym",
            "si" => "Sinh",
            "th" => "Thai",
            "lo" => "Laoo",
            "bo" or "dz" => "Tibt",
            "my" => "Mymr",
            "ka" => "Geor",
            "ko" => "Hang",
            "am" or "ti" => "Ethi",
            "km" => "Khmr",
            "zh" or "yue" or "ja" => "",
            _ => Latin,
        };
    }

    /// <summary>Whether a dictionary for <paramref name="script"/> has a say in <paramref name="word"/>: it has letters, and none of another script.</summary>
    public static bool Covers(string script, string word) => ReferenceEquals(Within(script, word), word);

    /// <summary>
    /// <paramref name="text"/> with every letter of a script other than <paramref name="script"/> a space; the text
    /// itself when there is none, and null when no letter is left to check.
    /// </summary>
    public static string? Within(string script, string text)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(text);
        if (script.Length == 0) return text;
        char[]? kept = null;
        var letters = false;
        for (var i = 0; i < text.Length;)
        {
            _ = Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out var length);
            if (IsLetterOrMark(rune) && ScriptOf(rune) is { } written)
            {
                if (written == script)
                {
                    letters = true;
                }
                else
                {
                    kept ??= text.ToCharArray();
                    kept.AsSpan(i, length).Fill(' ');
                }
            }
            i += length;
        }
        return !letters ? null : kept is null ? text : new string(kept);
    }

    /// <summary>
    /// The words of <paramref name="text"/> marked in <paramref name="languages"/>, in order: <paramref name="check"/>
    /// answers those that none of some languages of one script knows, in the text as they are to see it.
    /// </summary>
    public static List<TextRange> Check(IReadOnlyList<string> languages, string text, Func<IReadOnlyList<string>, string, List<TextRange>> check)
    {
        ArgumentNullException.ThrowIfNull(languages);
        ArgumentNullException.ThrowIfNull(check);
        List<TextRange>? marked = null;
        foreach (var group in languages.GroupBy(Of))
        {
            if (Within(group.Key, text) is not { } seen) continue;
            var words = check([.. group], seen);
            if (marked is null) marked = words;
            else marked.AddRange(words);
        }
        if (marked is null) return [];
        marked.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
        return marked;
    }

    private static bool IsLetterOrMark(Rune rune) =>
        Rune.IsLetter(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    /// <summary>The script a letter or mark is of, empty for one no dictionary here is for; null for one of every script (a combining accent, ℓ).</summary>
    private static string? ScriptOf(Rune rune)
    {
        var value = rune.Value;
        if (value is (>= 0x0300 and <= 0x036F) or (>= 0x1AB0 and <= 0x1AFF) or (>= 0x1DC0 and <= 0x1DFF) or (>= 0x20D0 and <= 0x214F) or (>= 0xFE00 and <= 0xFE2F)) return null;
        var (low, high) = (0, s_blocks.Length - 1);
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var (first, last, script) = s_blocks[middle];
            if (value < first) high = middle - 1;
            else if (value > last) low = middle + 1;
            else return script;
        }
        return "";
    }
}
