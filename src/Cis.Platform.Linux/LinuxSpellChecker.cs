using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// The system's spell checker (<see cref="ISpellChecker"/>): Enchant 2, the spelling library GNOME's and GTK's apps
/// check with (through gspell), in front of the dictionaries the user installed (Hunspell's, Nuspell's, Aspell's and
/// others, in the order <c>enchant.ordering</c> gives per language), with the user's own words every app using it
/// shares.
/// </summary>
/// <remarks>
/// <para>
/// Its languages are the user's, in their order (<see cref="UserLanguages"/>: <c>LANGUAGE</c>'s list, then the
/// messages' locale), each as the tag of the dictionary Enchant has for it: the language's own, or its language alone
/// where Enchant has no dictionary of the territory ("en_GB" checked with "en"). Where none of them has a dictionary,
/// "en_US" is checked, or else the first dictionary there is, as gspell does; where Enchant has no dictionary at all
/// the platform has no spell checker. Enchant doesn't tell the language of a text, so where none is given a word is
/// marked when none of the user's languages written in its script knows it: a word any of them knows, as in a sentence
/// mixing two, is left alone, as on Windows. Suggestions then come from the first of them that doesn't know it. A
/// dictionary knows nothing of other scripts, so each sees only the text in its language's (<see cref="SpellingScripts"/>):
/// English marks no Chinese.
/// </para>
/// <para>
/// Enchant finds no words in a text itself; the words are found as its own tool (<c>enchant-2 -l</c>) finds them and
/// as its documentation says to, by the dictionary's word characters (<c>enchant_dict_is_word_character</c>: one that
/// may start a word, those that may continue it, back to the last that may end it), so a dictionary's apostrophes,
/// hyphens and digits stay in its words ("doesn't", "e-mail"). Punctuation the dictionary takes at a word's edges is
/// the sentence's as much as the word's (Hunspell's English takes the period, for "e.g."): a word is known if the
/// dictionary knows it with that punctuation or without, and is marked without it. A word without a letter (a number,
/// "3.14") isn't checked, nor is it in gspell. A typographic apostrophe (’, ʼ) is checked as the ASCII one the
/// dictionaries are written with, as gspell does, and a word is learned and looked up so.
/// </para>
/// <para>
/// A broker and its dictionaries are used by one thread at a time, so they live on a worker thread of their own (one
/// for the process: the dictionaries and the user's words are the user's, not a window's), where text is checked off
/// the UI thread, one check at a time, the task completing on the UI thread; suggesting, learning and the languages
/// wait for it there, behind a check under way. A document's ignored words are its own: it drops them from what the
/// dictionaries mark, whatever their case (Enchant's session words would be every document's).
/// </para>
/// <para>
/// The user's own words are Enchant's, kept per dictionary tag (<c>~/.config/enchant/&lt;tag&gt;.dic</c>), which
/// Enchant reads again whenever another app changes them. Learning adds the word in each of the user's languages whose
/// dictionary doesn't know it (a word every one of them knows is learned nowhere: there is nothing to teach); unlearning
/// takes it out of each where it was added, which also excludes it there (<c>&lt;tag&gt;.exc</c>), harmless as that
/// dictionary didn't know it. Whether the user taught a word is whether one of their languages has it among the words
/// added. Where Enchant's Aspell provider holds a language's dictionary, Aspell keeps the word in its own list as well
/// (<c>~/.aspell.&lt;language&gt;.pws</c>, or the home directory <c>ASPELL_CONF</c> names), as it does for every app.
/// </para>
/// </remarks>
internal sealed class LinuxSpellChecker : ISpellChecker
{
    private static readonly Lazy<ExclusiveWorker<EnchantDictionaries>> s_worker =
        new(() => new(new EnchantDictionaries(UserLanguages(Environment.GetEnvironmentVariable))));

    // What names the locale of messages, the first set of them.
    private static readonly string[] s_localeVariables = ["LC_ALL", "LC_MESSAGES", "LANG"];

    private readonly Func<Dispatcher> _dispatcher;
    private readonly ExclusiveWorker<EnchantDictionaries> _worker;

    internal LinuxSpellChecker(Func<Dispatcher> dispatcher, ExclusiveWorker<EnchantDictionaries> worker)
    {
        _dispatcher = dispatcher;
        _worker = worker;
    }

    /// <summary>
    /// The spell checker of the process's Enchant, its dispatcher the UI thread's; null where Enchant isn't installed
    /// or has no dictionary, saying which in <paramref name="why"/>.
    /// </summary>
    public static LinuxSpellChecker? TryCreate(Func<Dispatcher> dispatcher, out string? why) => TryCreate(dispatcher, s_worker.Value, out why);

    /// <summary>A spell checker of <paramref name="worker"/>'s dictionaries; null where they can't check, saying why.</summary>
    internal static LinuxSpellChecker? TryCreate(Func<Dispatcher> dispatcher, ExclusiveWorker<EnchantDictionaries> worker, out string? why)
    {
        why = Wait(worker.Run(dictionaries => dictionaries.Unavailable));
        return why is null ? new LinuxSpellChecker(dispatcher, worker) : null;
    }

    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    /// <summary>
    /// The user's languages, in their order of preference, as the C library's locale names them without the codeset
    /// and modifier ("en_US"): <c>LANGUAGE</c>'s list (which gettext heeds only when a locale is set), then the
    /// messages' locale (<c>LC_ALL</c>, else <c>LC_MESSAGES</c>, else <c>LANG</c>); never "C" or "POSIX".
    /// </summary>
    internal static List<string> UserLanguages(Func<string, string?> environment)
    {
        var locale = s_localeVariables.Select(environment).FirstOrDefault(value => !string.IsNullOrEmpty(value));
        var names = new List<string>();
        if (locale is null || IsPlain(Base(locale))) return names;
        if (environment("LANGUAGE") is { Length: > 0 } list) names.AddRange(list.Split(':'));
        names.Add(locale);
        var languages = new List<string>();
        foreach (var name in names)
        {
            var language = Base(name);
            if (language.Length > 0 && !IsPlain(language) && !languages.Contains(language, StringComparer.Ordinal)) languages.Add(language);
        }
        return languages;

        // "en_US.UTF-8@euro": "en_US".
        static string Base(string name)
        {
            var end = name.IndexOfAny(['.', '@']);
            return end < 0 ? name : name[..end];
        }

        static bool IsPlain(string name) => name is "C" or "POSIX";
    }

    public IReadOnlyList<string> Languages => Wait(_worker.Run(dictionaries => dictionaries.Languages));

    public ISpellingDocument OpenDocument()
    {
        var dispatcher = _dispatcher();
        dispatcher.VerifyAccess();
        return new Document(dispatcher, _worker);
    }

    public bool HasLearned(string word)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        return Wait(_worker.Run(dictionaries => dictionaries.HasLearned(word)));
    }

    public void Learn(string word)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        _dispatcher().VerifyAccess();
        _ = Wait(_worker.Run(dictionaries => dictionaries.Learn(word)));
    }

    public void Unlearn(string word)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        _dispatcher().VerifyAccess();
        _ = Wait(_worker.Run(dictionaries => dictionaries.Unlearn(word)));
    }

    private static void ValidateLanguage(string? language)
    {
        if (language is { Length: 0 }) throw new ArgumentException("A language is named, or null for the system to tell it.", nameof(language));
    }

    private sealed class Document(Dispatcher dispatcher, ExclusiveWorker<EnchantDictionaries> worker) : ISpellingDocument
    {
        private readonly HashSet<string> _ignored = new(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        public Task<IReadOnlyList<TextRange>> CheckAsync(string text, string? language)
        {
            ArgumentNullException.ThrowIfNull(text);
            ValidateLanguage(language);
            dispatcher.VerifyAccess();
            if (_disposed || text.Length == 0) return Task.FromResult<IReadOnlyList<TextRange>>([]);
            return dispatcher.Complete(worker.Run(dictionaries => dictionaries.Check(text, language)), IReadOnlyList<TextRange> (ranges) => Kept(text, ranges));
        }

        // What the dictionaries marked, less the words ignored since (the check ran meanwhile): nothing once disposed.
        private List<TextRange> Kept(string text, List<TextRange> ranges)
        {
            if (_disposed) return [];
            if (_ignored.Count > 0) ranges.RemoveAll(range => _ignored.Contains(text[range.Start..range.End]));
            return ranges;
        }

        public IReadOnlyList<string> Suggest(string text, TextRange word, string? language)
        {
            ArgumentNullException.ThrowIfNull(text);
            ValidateLanguage(language);
            if (word.End > text.Length || word.IsEmpty) throw new ArgumentOutOfRangeException(nameof(word), $"{word} is no word of the text of {text.Length}.");
            dispatcher.VerifyAccess();
            if (_disposed) return [];
            var spelled = text[word.Start..word.End];
            return Wait(worker.Run(dictionaries => dictionaries.Suggest(spelled, language)));
        }

        public void Ignore(string word)
        {
            ArgumentException.ThrowIfNullOrEmpty(word);
            dispatcher.VerifyAccess();
            if (!_disposed) _ = _ignored.Add(word);
        }

        public void Dispose()
        {
            _disposed = true;
            _ignored.Clear();
        }
    }
}

/// <summary>
/// Enchant's broker and the dictionaries of the user's languages, and of any other asked for, used on the worker's
/// thread alone (<see cref="LinuxSpellChecker"/>); the broker is made as the first work runs.
/// </summary>
internal sealed unsafe class EnchantDictionaries(IReadOnlyList<string> userLanguages) : IDisposable
{
    private const string FallbackLanguage = "en_US";

    // The dictionaries requested, by the tag asked for (0 for one Enchant doesn't have), and by the tag each describes
    // itself with; each requested once, and freed with the broker.
    private readonly Dictionary<string, nint> _requested = new(StringComparer.Ordinal);
    private readonly Dictionary<string, nint> _byTag = new(StringComparer.Ordinal);
    private readonly List<string> _languages = [];
    private bool _started;
    private nint _broker;
    private string? _unavailable;

    private void Start()
    {
        if (_started) return;
        _started = true;
        if (!Enchant.TryLoad())
        {
            _unavailable = $"Enchant isn't installed: {Enchant.Library} can't be loaded";
            return;
        }
        _broker = Enchant.enchant_broker_init();
        if (_broker == 0)
        {
            _unavailable = "Enchant's broker couldn't be made";
            return;
        }
        foreach (var language in userLanguages)
        {
            if (Exists(language) && TagOf(language) is { } tag && !_languages.Contains(tag)) _languages.Add(tag);
        }
        if (_languages.Count > 0) return;
        var listed = ListedTags();
        var fallback = Exists(FallbackLanguage) ? FallbackLanguage : listed.Order(StringComparer.Ordinal).FirstOrDefault();
        if (fallback is not null && TagOf(fallback) is { } fallbackTag) _languages.Add(fallbackTag);
        else _unavailable = "Enchant has no dictionary of any language installed";
    }

    /// <summary>Why the dictionaries can't check (Enchant isn't installed, or has no dictionary); null where they can.</summary>
    public string? Unavailable
    {
        get
        {
            Start();
            return _unavailable;
        }
    }

    /// <summary>The tags of the user's languages' dictionaries, in the user's order.</summary>
    public List<string> Languages
    {
        get
        {
            Start();
            return [.. _languages];
        }
    }

    private bool Exists(string tag)
    {
        var bytes = Utf8(tag);
        fixed (byte* pointer = bytes)
            return Enchant.enchant_broker_dict_exists(_broker, pointer) != 0;
    }

    /// <summary>The dictionary Enchant gives for <paramref name="tag"/>'s language, requested once; 0 where it has none.</summary>
    private nint Request(string tag)
    {
        Start();
        if (_broker == 0) return 0;
        if (_requested.TryGetValue(tag, out var kept)) return kept;
        var bytes = Utf8(tag);
        nint dict;
        fixed (byte* pointer = bytes)
            dict = Enchant.enchant_broker_request_dict(_broker, pointer);
        if (dict != 0)
        {
            // A tag falling back to its language alone gives the dictionary another tag already gave.
            var described = Describe(dict) ?? tag;
            if (_byTag.TryGetValue(described, out var same))
            {
                Enchant.enchant_broker_free_dict(_broker, dict);
                dict = same;
            }
            else
            {
                _byTag[described] = dict;
            }
        }
        _requested[tag] = dict;
        return dict;
    }

    /// <summary>The tag of the dictionary Enchant gives for <paramref name="tag"/>; null where it has none.</summary>
    private string? TagOf(string tag)
    {
        var dict = Request(tag);
        return dict == 0 ? null : _byTag.First(each => each.Value == dict).Key;
    }

    private static string? Describe(nint dict)
    {
        var tag = new List<string>();
        var handle = GCHandle.Alloc(tag);
        try
        {
            Enchant.enchant_dict_describe(dict, &Described, (void*)GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return tag.Count > 0 ? tag[0] : null;
    }

    private List<string> ListedTags()
    {
        var tags = new List<string>();
        var handle = GCHandle.Alloc(tags);
        try
        {
            Enchant.enchant_broker_list_dicts(_broker, &Described, (void*)GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return tags;
    }

    [UnmanagedCallersOnly]
    private static void Described(byte* tag, byte* providerName, byte* providerDescription, byte* providerFile, void* userData)
    {
        try
        {
            if (tag is not null && Marshal.PtrToStringUTF8((nint)tag) is { Length: > 0 } text)
                ((List<string>)GCHandle.FromIntPtr((nint)userData).Target!).Add(text);
        }
        catch (Exception e)
        {
            LinuxPlatform.ReportFailure(e);
        }
    }

    /// <summary>The dictionaries of <paramref name="languages"/> there are, in order.</summary>
    private List<nint> DictionariesOf(IEnumerable<string> languages) => [.. languages.Select(Request).Where(static dict => dict != 0)];

    /// <summary>The dictionaries of the user's languages that have a say in <paramref name="word"/>, written in its script, in order.</summary>
    private List<nint> DictionariesFor(string word) => DictionariesOf(Languages.Where(tag => SpellingScripts.Covers(SpellingScripts.Of(tag), word)));

    /// <summary>
    /// The words of <paramref name="text"/> none of the dictionaries of <paramref name="language"/> (or of the user's
    /// languages, for null) knows.
    /// </summary>
    public List<TextRange> Check(string text, string? language) =>
        SpellingScripts.Check(language is null ? Languages : [language], text, Unknown);

    /// <summary>
    /// The words of <paramref name="text"/> none of the dictionaries of <paramref name="languages"/> knows, found by the
    /// first one's word characters.
    /// </summary>
    private List<TextRange> Unknown(IReadOnlyList<string> languages, string text)
    {
        var dictionaries = DictionariesOf(languages);
        var marked = new List<TextRange>();
        if (dictionaries.Count == 0) return marked;
        foreach (var (token, core) in Words(dictionaries[0], text))
        {
            var word = text[token.Start..token.End];
            var bare = text[core.Start..core.End];
            if (!dictionaries.Any(dict => Knows(dict, word) || (core != token && Knows(dict, bare)))) marked.Add(core);
        }
        return marked;
    }

    /// <summary>
    /// The words of <paramref name="text"/> by <paramref name="dict"/>'s word characters, each with its core: the word
    /// less the punctuation at its edges, which has a letter (words without one aren't checked).
    /// </summary>
    internal static List<(TextRange Token, TextRange Core)> Words(nint dict, string text)
    {
        var words = new List<(TextRange, TextRange)>();
        var i = 0;
        while (i < text.Length)
        {
            var (first, length) = RuneAt(text, i);
            if (first is not { } start || !IsWordCharacter(dict, start, 0))
            {
                i += length;
                continue;
            }
            var begin = i;
            i += length;
            var end = i;
            // Those that continue it, then back to the last that may end it.
            var lastEnd = IsWordCharacter(dict, start, 2) ? end : begin;
            while (i < text.Length)
            {
                var (next, nextLength) = RuneAt(text, i);
                if (next is not { } rune || !IsWordCharacter(dict, rune, 1)) break;
                i += nextLength;
                if (IsWordCharacter(dict, rune, 2)) lastEnd = i;
            }
            end = lastEnd;
            if (end <= begin) continue;
            var core = Core(text, begin, end);
            if (core.IsEmpty || !HasLetter(text, core)) continue;
            words.Add((new TextRange(begin, end), core));
        }
        return words;
    }

    // The code point at the index and its length in UTF-16 code units; null for a lone surrogate, never in a word.
    private static (Rune? Rune, int Length) RuneAt(string text, int index) =>
        Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var length) == System.Buffers.OperationStatus.Done ? (rune, length) : (null, Math.Max(1, length));

    private static bool IsWordCharacter(nint dict, Rune rune, nuint position) => Enchant.enchant_dict_is_word_character(dict, (uint)rune.Value, position) != 0;

    // The word less the punctuation at its edges.
    private static TextRange Core(string text, int start, int end)
    {
        while (start < end && IsPunctuation(text, start, out var length)) start += length;
        while (end > start && IsPunctuationBefore(text, end, out var length)) end -= length;
        return new TextRange(start, end);
    }

    private static bool IsPunctuation(string text, int index, out int length)
    {
        var (rune, runeLength) = RuneAt(text, index);
        length = runeLength;
        return rune is { } r && Rune.IsPunctuation(r);
    }

    private static bool IsPunctuationBefore(string text, int end, out int length)
    {
        var status = Rune.DecodeLastFromUtf16(text.AsSpan(0, end), out var rune, out length);
        length = Math.Max(1, length);
        return status == System.Buffers.OperationStatus.Done && Rune.IsPunctuation(rune);
    }

    private static bool HasLetter(string text, TextRange range)
    {
        foreach (var rune in text.AsSpan(range.Start, range.Length).EnumerateRunes())
        {
            if (Rune.IsLetter(rune)) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether <paramref name="dict"/> knows <paramref name="word"/> (its own words or the user's); an error
    /// (a word it can't take) marks nothing, as gspell does.
    /// </summary>
    private static bool Knows(nint dict, string word)
    {
        var bytes = Utf8(Spelled(word));
        fixed (byte* pointer = bytes)
            return Enchant.enchant_dict_check(dict, pointer, bytes.Length - 1) <= 0;
    }

    /// <summary>
    /// What <paramref name="word"/> may be meant as in <paramref name="language"/>, or in the first of the user's
    /// languages that doesn't know it; nothing for a word spelled right.
    /// </summary>
    public List<string> Suggest(string word, string? language)
    {
        foreach (var dict in language is null ? DictionariesFor(word) : DictionariesOf([language]))
        {
            if (Knows(dict, word)) continue;
            return Suggestions(dict, word);
        }
        return [];
    }

    private static List<string> Suggestions(nint dict, string word)
    {
        var bytes = Utf8(Spelled(word));
        nuint count = 0;
        byte** list;
        fixed (byte* pointer = bytes)
            list = Enchant.enchant_dict_suggest(dict, pointer, bytes.Length - 1, &count);
        var suggestions = new List<string>();
        if (list is null) return suggestions;
        try
        {
            for (nuint i = 0; i < count; i++)
            {
                if (list[i] is not null && Marshal.PtrToStringUTF8((nint)list[i]) is { Length: > 0 } suggestion && !suggestions.Contains(suggestion))
                    suggestions.Add(suggestion);
            }
        }
        finally
        {
            Enchant.enchant_dict_free_string_list(dict, list);
        }
        return suggestions;
    }

    /// <summary>Whether one of the user's languages has <paramref name="word"/> among the words the user added.</summary>
    public bool HasLearned(string word)
    {
        var bytes = Utf8(Spelled(word));
        fixed (byte* pointer = bytes)
        {
            foreach (var dict in DictionariesOf(Languages))
            {
                if (Enchant.enchant_dict_is_added(dict, pointer, bytes.Length - 1) != 0) return true;
            }
        }
        return false;
    }

    /// <summary>Adds <paramref name="word"/> in each of the user's languages of its script whose dictionary doesn't know it; whether any did.</summary>
    public bool Learn(string word)
    {
        var bytes = Utf8(Spelled(word));
        var added = false;
        foreach (var dict in DictionariesFor(word))
        {
            if (Knows(dict, word)) continue;
            fixed (byte* pointer = bytes)
                Enchant.enchant_dict_add(dict, pointer, bytes.Length - 1);
            added = true;
        }
        return added;
    }

    /// <summary>Takes <paramref name="word"/> out of each of the user's languages it was added in; whether any had it.</summary>
    public bool Unlearn(string word)
    {
        var bytes = Utf8(Spelled(word));
        var removed = false;
        foreach (var dict in DictionariesOf(Languages))
        {
            fixed (byte* pointer = bytes)
            {
                if (Enchant.enchant_dict_is_added(dict, pointer, bytes.Length - 1) == 0) continue;
                Enchant.enchant_dict_remove(dict, pointer, bytes.Length - 1);
            }
            removed = true;
        }
        return removed;
    }

    // A typographic apostrophe is checked as the ASCII one the dictionaries are written with.
    private static string Spelled(string word) => word.Replace('\u2019', '\'').Replace('\u02BC', '\'');

    // The text in UTF-8 ending in a zero byte, which a word's length leaves out.
    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + "\0");

    public void Dispose()
    {
        foreach (var dict in _byTag.Values) Enchant.enchant_broker_free_dict(_broker, dict);
        _byTag.Clear();
        _requested.Clear();
        if (_broker != 0) Enchant.enchant_broker_free(_broker);
        _broker = 0;
    }
}
