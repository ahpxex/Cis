namespace Cis.Text;

/// <summary>
/// Finds where a word may break across lines with a hyphen, by Liang's algorithm and the TeX hyphenation project's
/// patterns for its language (see <see cref="ForLanguage"/>), as TeX and browsers do.
/// </summary>
/// <remarks>
/// <para>
/// Each pattern is a few letters with weights between them; every pattern found in the word (with a dot at each end
/// for its edges) weighs the gaps it covers, each gap taking the largest weight given it, and the word may break at
/// the gaps whose weight is odd. A few words the patterns get wrong are listed with their breaks instead.
/// </para>
/// <para>
/// A break leaves at least <see cref="LeftMin"/> letters before it and <see cref="RightMin"/> after. Letters are compared
/// lowercased; a word with anything but letters in it, or longer than <see cref="MaxWordLength"/>, isn't broken. The
/// patterns are read on first use and shared by every thread; finding breaks allocates nothing.
/// </para>
/// </remarks>
public sealed class Hyphenator
{
    /// <summary>The longest word broken: longer ones are not words the patterns know (a URL, a chemical name).</summary>
    public const int MaxWordLength = 64;

    private static readonly Lazy<Hyphenator> s_english = new(() =>
        new Hyphenator(HyphenationPatterns.EnglishUs, HyphenationPatterns.EnglishUsExceptions, leftMin: 2, rightMin: 3));

    // The weights of each pattern's gaps, found by its letters (dots included); and the exceptions' breaks, by word.
    private readonly Dictionary<string, byte[]> _patterns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool[]> _exceptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]>.AlternateLookup<ReadOnlySpan<char>> _patternsBySpan;
    private readonly Dictionary<string, bool[]>.AlternateLookup<ReadOnlySpan<char>> _exceptionsBySpan;
    private readonly int _longestPattern;

    private Hyphenator(string patterns, string exceptions, int leftMin, int rightMin)
    {
        LeftMin = leftMin;
        RightMin = rightMin;
        foreach (var pattern in patterns.Split(' '))
        {
            var letters = new char[pattern.Length];
            var weights = new byte[pattern.Length + 1];
            var count = 0;
            foreach (var c in pattern)
            {
                if (c is >= '0' and <= '9') weights[count] = (byte)(c - '0');
                else letters[count++] = c;
            }
            _patterns.Add(new string(letters, 0, count), weights[..(count + 1)]);
            _longestPattern = Math.Max(_longestPattern, count);
        }
        foreach (var exception in exceptions.Split(' '))
        {
            var word = exception.Replace("-", "", StringComparison.Ordinal);
            var breaks = new bool[word.Length];
            var at = 0;
            foreach (var c in exception)
            {
                if (c == '-') breaks[at] = true;
                else at++;
            }
            _exceptions.Add(word, breaks);
        }
        _patternsBySpan = _patterns.GetAlternateLookup<ReadOnlySpan<char>>();
        _exceptionsBySpan = _exceptions.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    /// <summary>The fewest letters left before a break.</summary>
    public int LeftMin { get; }

    /// <summary>The fewest letters carried after a break.</summary>
    public int RightMin { get; }

    /// <summary>
    /// The hyphenator for text in <paramref name="language"/> (a BCP 47 tag), or null for a language without patterns
    /// here. English, whatever its region, has the American patterns.
    /// </summary>
    public static Hyphenator? ForLanguage(string? language)
    {
        if (string.IsNullOrEmpty(language)) return null;
        var primary = language.AsSpan();
        var dash = primary.IndexOfAny('-', '_');
        if (dash >= 0) primary = primary[..dash];
        return primary.Equals("en", StringComparison.OrdinalIgnoreCase) ? s_english.Value : null;
    }

    /// <summary>
    /// Sets <c>breaks[i]</c> to whether <paramref name="word"/> may break before its character <c>i</c>, with a hyphen
    /// after the part before; all false for a word that isn't broken (too short or long, or not all letters).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="breaks"/> is shorter than the word.</exception>
    public void Hyphenate(ReadOnlySpan<char> word, Span<bool> breaks)
    {
        if (breaks.Length < word.Length) throw new ArgumentException("There is a place for each of the word's characters.", nameof(breaks));
        breaks[..word.Length].Clear();
        var n = word.Length;
        if (n < LeftMin + RightMin || n > MaxWordLength) return;

        // The word lowercased, between dots for its edges.
        Span<char> dotted = stackalloc char[MaxWordLength + 2];
        dotted[0] = '.';
        for (var i = 0; i < n; i++)
        {
            if (!char.IsLetter(word[i])) return;
            dotted[i + 1] = char.ToLowerInvariant(word[i]);
        }
        dotted[n + 1] = '.';
        var letters = dotted.Slice(1, n);

        if (_exceptionsBySpan.TryGetValue(letters, out var listed))
        {
            for (var i = LeftMin; i <= n - RightMin; i++) breaks[i] = listed[i];
            return;
        }

        // weights[k] is the gap before dotted[k]: before the word's character k - 1.
        Span<byte> weights = stackalloc byte[MaxWordLength + 3];
        weights[..(n + 3)].Clear();
        var length = n + 2;
        for (var start = 0; start < length; start++)
        {
            var longest = Math.Min(_longestPattern, length - start);
            for (var count = 1; count <= longest; count++)
            {
                if (!_patternsBySpan.TryGetValue(dotted.Slice(start, count), out var pattern)) continue;
                for (var k = 0; k < pattern.Length; k++) weights[start + k] = Math.Max(weights[start + k], pattern[k]);
            }
        }
        for (var i = LeftMin; i <= n - RightMin; i++) breaks[i] = (weights[i + 1] & 1) == 1;
    }
}
