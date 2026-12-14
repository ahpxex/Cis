namespace Cis.Platform.Headless;

/// <summary>
/// A spell checker (<see cref="IPlatform.SpellChecker"/>) that knows the words of
/// <see cref="HeadlessOptions.SpellingWords"/> and those it is taught, in every language of
/// <see cref="HeadlessOptions.SpellingLanguages"/>: a word is a run of letters, with apostrophes between them, and is
/// known whatever its case. A check completes in posted work, as on a real backend; text in a language it doesn't
/// check has no words it doesn't know. What it was asked to check is recorded (<see cref="Checks"/>).
/// </summary>
public sealed class HeadlessSpellChecker : ISpellChecker
{
    private const int MaxSuggestions = 5;

    private readonly HeadlessPlatform _platform;
    private readonly HashSet<string> _words;
    private readonly HashSet<string> _learned = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Text, string? Language)> _checks = new();
    private readonly string[] _languages;

    internal HeadlessSpellChecker(HeadlessPlatform platform, IReadOnlyCollection<string> words)
    {
        _platform = platform;
        _words = new HashSet<string>(words, StringComparer.OrdinalIgnoreCase);
        _languages = [.. platform.Options.SpellingLanguages];
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> Languages => _languages;

    /// <summary>The texts the app had checked, and in which language (null: told by the system), in order.</summary>
    public IReadOnlyList<(string Text, string? Language)> Checks => _checks;

    /// <summary>The words the user taught it (<see cref="Learn"/>), which every app shares.</summary>
    public IReadOnlyCollection<string> Learned => _learned;

    /// <summary>The documents open now (<see cref="OpenDocument"/>, not yet disposed).</summary>
    public int OpenDocuments { get; private set; }

    /// <inheritdoc/>
    public ISpellingDocument OpenDocument()
    {
        _platform.Dispatcher.VerifyAccess();
        OpenDocuments++;
        return new Document(this);
    }

    /// <inheritdoc/>
    public bool HasLearned(string word)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        return _learned.Contains(word);
    }

    /// <inheritdoc/>
    public void Learn(string word)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        _platform.Dispatcher.VerifyAccess();
        _ = _learned.Add(word);
    }

    /// <inheritdoc/>
    public void Unlearn(string word)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        _platform.Dispatcher.VerifyAccess();
        _ = _learned.Remove(word);
    }

    private bool Knows(string word, HashSet<string> ignored) => _words.Contains(word) || _learned.Contains(word) || ignored.Contains(word);

    private bool ChecksLanguage(string? language) => language is null || Array.IndexOf(_languages, language) >= 0;

    private static void ValidateLanguage(string? language)
    {
        if (language is { Length: 0 }) throw new ArgumentException("A language is named, or null for the system to tell it.", nameof(language));
    }

    /// <summary>The words of <paramref name="text"/>: runs of letters, with apostrophes between letters.</summary>
    internal static IEnumerable<TextRange> Words(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (!char.IsLetter(text[i]))
            {
                i++;
                continue;
            }
            var start = i;
            while (i < text.Length && (char.IsLetter(text[i]) || (IsApostrophe(text[i]) && i + 1 < text.Length && char.IsLetter(text[i + 1]))))
            {
                i++;
            }
            yield return new TextRange(start, i);
        }
    }

    private static bool IsApostrophe(char c) => c is '\'' or '’';

    // Edits from one word to the other, whatever the case: a letter added, taken away, changed, or two neighbours
    // swapped (the optimal string alignment distance).
    private static int Distance(string a, string b)
    {
        var beforePrevious = new int[b.Length + 1];
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var same = Same(a[i - 1], b[j - 1]);
                var distance = Math.Min(previous[j - 1] + (same ? 0 : 1), Math.Min(previous[j], current[j - 1]) + 1);
                if (i > 1 && j > 1 && Same(a[i - 1], b[j - 2]) && Same(a[i - 2], b[j - 1])) distance = Math.Min(distance, beforePrevious[j - 2] + 1);
                current[j] = distance;
            }
            (beforePrevious, previous, current) = (previous, current, beforePrevious);
        }
        return previous[b.Length];
    }

    private static bool Same(char a, char b) => char.ToLowerInvariant(a) == char.ToLowerInvariant(b);

    private sealed class Document(HeadlessSpellChecker checker) : ISpellingDocument
    {
        private readonly HashSet<string> _ignored = new(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        public Task<IReadOnlyList<TextRange>> CheckAsync(string text, string? language)
        {
            ArgumentNullException.ThrowIfNull(text);
            ValidateLanguage(language);
            var platform = checker._platform;
            platform.Dispatcher.VerifyAccess();
            if (_disposed) return Task.FromResult<IReadOnlyList<TextRange>>([]);
            checker._checks.Add((text, language));
            var misspelled = new List<TextRange>();
            if (checker.ChecksLanguage(language))
            {
                foreach (var word in Words(text))
                {
                    if (!checker.Knows(text[word.Start..word.End], _ignored)) misspelled.Add(word);
                }
            }
            var result = new TaskCompletionSource<IReadOnlyList<TextRange>>();
            platform.Dispatcher.Post(() => result.SetResult(_disposed ? [] : misspelled));
            return result.Task;
        }

        public IReadOnlyList<string> Suggest(string text, TextRange word, string? language)
        {
            ArgumentNullException.ThrowIfNull(text);
            ValidateLanguage(language);
            if (word.End > text.Length || word.IsEmpty) throw new ArgumentOutOfRangeException(nameof(word), $"{word} is no word of the text of {text.Length}.");
            checker._platform.Dispatcher.VerifyAccess();
            if (_disposed || !checker.ChecksLanguage(language)) return [];
            var misspelled = text[word.Start..word.End];
            var limit = Math.Max(1, misspelled.Length / 3);
            return [.. checker._words.Concat(checker._learned).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(candidate => (Word: candidate, Distance: Distance(misspelled, candidate)))
                .Where(c => c.Distance > 0 && c.Distance <= limit)
                .OrderBy(c => c.Distance)
                .ThenBy(c => c.Word, StringComparer.Ordinal)
                .Take(MaxSuggestions)
                .Select(c => c.Word)];
        }

        public void Ignore(string word)
        {
            ArgumentException.ThrowIfNullOrEmpty(word);
            checker._platform.Dispatcher.VerifyAccess();
            if (!_disposed) _ = _ignored.Add(word);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            checker.OpenDocuments--;
        }
    }
}
