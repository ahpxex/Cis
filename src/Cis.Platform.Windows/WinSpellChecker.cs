using Cis.Interop.Windows;
using Cis.Threading;
using SystemChecker = Cis.Interop.Windows.ISpellChecker;

namespace Cis.Platform.Windows;

/// <summary>
/// The system's spell checker (<see cref="ISpellChecker"/>): the Spell Checking API's checker of each of the user's
/// languages, the one Windows' own text boxes use, with the user's dictionary every app checking spelling shares.
/// </summary>
/// <remarks>
/// <para>
/// Its languages are the user's (Settings' language list, <c>GlobalizationPreferences.Languages</c>, in its order) that
/// the system has a checker of, as BCP 47 tags ("en-US"). Windows doesn't tell the language of a text, so where none is
/// given a word is marked when every one of the user's languages written in its script marks it: a word any of them
/// knows, as in a sentence mixing two, is left alone, much as macOS checks a text in the languages it tells in it.
/// Suggestions then come from the first of them that doesn't know the word. The checkers themselves mark whatever they
/// don't know, whole sentences of Chinese in English, so each sees only the text in its language's script
/// (<see cref="SpellingScripts"/>), whether the language is given or not. A word repeated is reported by the checker
/// too, as something to delete: no misspelling, and not marked.
/// </para>
/// <para>
/// The checkers live on a thread of their own in the multithreaded apartment (one for the process: the checkers and the
/// dictionary are the user's, not a window's), where text is checked off the UI thread, one check at a time, the task
/// completing on the UI thread; suggesting, learning and the languages wait for it there, behind a check under way (a
/// few milliseconds). A checker's ignored words are its own, so a document doesn't use the system's
/// (<c>ISpellChecker::Ignore</c>), which every document checked by the same checker would share: it drops its ignored
/// words from what the checker marks itself, whatever their case, as the system's ignoring does.
/// </para>
/// <para>
/// The user's dictionary is files the checkers read as they are made (<c>%APPDATA%\Microsoft\Spelling</c>): the words
/// added, for every language (<c>neutral\default.dic</c>), and each language's excluded words, marked even where its
/// own dictionary has them (<c>&lt;language&gt;\default.exc</c>). A checker follows other processes' changes to them a
/// moment later (some 200 ms on the VM), but never its own, so learning goes through checkers made for it, and the
/// checkers are made again afterwards, once the files have the change (the system writes them a moment after it
/// returns): the next check marks the word no more, here and in every other document. Learning
/// adds the word with each language's checker, which also takes it off that language's excluded words; unlearning
/// removes it with each (<c>ISpellChecker2::Remove</c>), which takes it out of the added words and excludes it in that
/// language, so only a word the user taught is unlearned: removing any other would exclude a word of the language's own
/// dictionary. Whether the user taught a word the API doesn't say; it is read from the files: added and excluded in none
/// of the user's languages.
/// </para>
/// </remarks>
internal sealed class WinSpellChecker(WinPlatform platform) : ISpellChecker
{
    private static readonly Lazy<ExclusiveWorker<SystemSpellCheckers>> s_worker = new(() => new(new SystemSpellCheckers()));

    private static ExclusiveWorker<SystemSpellCheckers> Worker => s_worker.Value;

    /// <summary>The folder of the user's dictionaries.</summary>
    internal static string DictionariesFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Spelling");

    /// <summary>Whether the system has a spell checker (it may be left out of a stripped-down Windows).</summary>
    internal static bool IsAvailable => Wait(Worker.Run(checkers => checkers.IsAvailable));

    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static void Wait(Task task) => task.GetAwaiter().GetResult();

    public IReadOnlyList<string> Languages => Wait(Worker.Run(checkers => checkers.Languages()));

    public ISpellingDocument OpenDocument()
    {
        platform.Dispatcher.VerifyAccess();
        return new Document(platform.Dispatcher);
    }

    public bool HasLearned(string word)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        return HasLearned(DictionariesFolder, word, Languages);
    }

    /// <summary>
    /// Whether the dictionaries in <paramref name="folder"/> have <paramref name="word"/> added (for every language, or
    /// for one, as Windows 8 kept them) and excluded in none of <paramref name="languages"/>. A file that can't be read
    /// has no words.
    /// </summary>
    internal static bool HasLearned(string folder, string word, IReadOnlyList<string> languages)
    {
        var added = Holds(Path.Combine(folder, "neutral", "default.dic"), word);
        foreach (var language in languages)
        {
            if (Holds(Path.Combine(folder, language, "default.exc"), word)) return false;
            added |= Holds(Path.Combine(folder, language, "default.dic"), word);
        }
        return added;
    }

    // A word list: UTF-16 with a byte order mark, a word a line.
    private static bool Holds(string file, string word)
    {
        try
        {
            foreach (var line in File.ReadLines(file))
            {
                if (line == word) return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return false;
    }

    public void Learn(string word)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        platform.Dispatcher.VerifyAccess();
        Wait(Worker.Run(checkers => checkers.Learn(word)));
    }

    public void Unlearn(string word)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        platform.Dispatcher.VerifyAccess();
        if (!HasLearned(word)) return;
        Wait(Worker.Run(checkers => checkers.Unlearn(word)));
    }

    private static void ValidateLanguage(string? language)
    {
        if (language is { Length: 0 }) throw new ArgumentException("A language is named, or null for the system to tell it.", nameof(language));
    }

    private sealed class Document(Dispatcher dispatcher) : ISpellingDocument
    {
        private readonly HashSet<string> _ignored = new(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        public Task<IReadOnlyList<TextRange>> CheckAsync(string text, string? language)
        {
            ArgumentNullException.ThrowIfNull(text);
            ValidateLanguage(language);
            dispatcher.VerifyAccess();
            if (_disposed || text.Length == 0) return Task.FromResult<IReadOnlyList<TextRange>>([]);
            return dispatcher.Complete(Worker.Run(checkers => checkers.Check(text, language)), IReadOnlyList<TextRange> (ranges) => Kept(text, ranges));
        }

        // What the checker marked, less the words ignored since (the check ran meanwhile): nothing once disposed.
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
            return Wait(Worker.Run(checkers => checkers.Suggest(spelled, language)));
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
/// The system's spell checker factory and a checker of each language asked for, used on the worker's thread alone,
/// which it puts in the multithreaded apartment as the work begins (<see cref="WinSpellChecker"/>).
/// </summary>
internal sealed unsafe class SystemSpellCheckers : IDisposable
{
    private readonly Dictionary<string, nint> _checkers = new(StringComparer.OrdinalIgnoreCase);
    private bool _started;
    private bool _comInitialized;
    private ISpellCheckerFactory* _factory;
    private IGlobalizationPreferencesStatics* _preferences;

    private void Start()
    {
        if (_started) return;
        _started = true;
        _comInitialized = SpellChecking.CoInitializeEx(null, SpellChecking.COINIT_MULTITHREADED) >= 0;
        var clsid = SpellChecking.CLSID_SpellCheckerFactory;
        var iid = ISpellCheckerFactory.IID;
        ISpellCheckerFactory* factory = null;
        if (Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&factory) >= 0) _factory = factory;
        try
        {
            _preferences = Toasts.Factory<IGlobalizationPreferencesStatics>(SpellChecking.GlobalizationPreferencesClass, IGlobalizationPreferencesStatics.IID);
        }
        catch (WindowsException)
        {
            // No Windows Runtime class of the user's languages: then no language is the user's.
        }
    }

    public bool IsAvailable
    {
        get
        {
            Start();
            return _factory is not null;
        }
    }

    /// <summary>The user's languages the system has a checker of, in the user's order.</summary>
    public List<string> Languages()
    {
        Start();
        var languages = new List<string>();
        if (_factory is null || _preferences is null) return languages;
        IVectorViewOfString* list = null;
        if (_preferences->GetLanguages(&list) < 0 || list is null) return languages;
        try
        {
            uint count;
            if (list->GetSize(&count) < 0) return languages;
            for (var i = 0u; i < count; i++)
            {
                nint tag;
                if (list->GetAt(i, &tag) < 0) continue;
                var language = Toasts.TakeString(tag);
                if (language.Length > 0 && IsSupported(language) && !languages.Contains(language, StringComparer.OrdinalIgnoreCase)) languages.Add(language);
            }
            return languages;
        }
        finally
        {
            Com.Release(ref list);
        }
    }

    private bool IsSupported(string language)
    {
        var supported = 0;
        fixed (char* tag = language)
            return _factory->IsSupported(tag, &supported) >= 0 && supported != 0;
    }

    /// <summary>A checker of <paramref name="language"/> made now, which the caller owns; null for a language the system doesn't check.</summary>
    private SystemChecker* Make(string language)
    {
        Start();
        if (_factory is null || !IsSupported(language)) return null;
        SystemChecker* checker = null;
        fixed (char* tag = language)
            return _factory->CreateSpellChecker(tag, &checker) >= 0 ? checker : null;
    }

    /// <summary>The checker of <paramref name="language"/> kept for checking, made as first asked for; null for a language the system doesn't check.</summary>
    private SystemChecker* Checker(string language)
    {
        if (_checkers.TryGetValue(language, out var kept)) return (SystemChecker*)kept;
        var checker = Make(language);
        if (checker is not null) _checkers[language] = (nint)checker;
        return checker;
    }

    /// <summary>The words of <paramref name="text"/> (not empty) marked in <paramref name="language"/>, or in all the user's languages for null.</summary>
    public List<TextRange> Check(string text, string? language) =>
        SpellingScripts.Check(language is null ? Languages() : [language], text, Marked);

    /// <summary>The words of <paramref name="text"/> each of <paramref name="languages"/> marks.</summary>
    private List<TextRange> Marked(IReadOnlyList<string> languages, string text)
    {
        List<TextRange>? marked = null;
        foreach (var each in languages)
        {
            var checker = Checker(each);
            if (checker is null) continue;
            var errors = Errors(checker, text);
            if (marked is null) marked = errors;
            else marked.RemoveAll(range => !errors.Contains(range));
            if (marked.Count == 0) break;
        }
        return marked ?? [];
    }

    private static List<TextRange> Errors(SystemChecker* checker, string text)
    {
        var ranges = new List<TextRange>();
        IEnumSpellingError* errors = null;
        fixed (char* chars = text)
            Com.ThrowIfFailed(checker->Check(chars, &errors), "ISpellChecker::Check");
        try
        {
            while (true)
            {
                ISpellingError* error = null;
                if (errors->Next(&error) != Ole32.NOERROR || error is null) break;
                uint start = 0, length = 0;
                var action = 0;
                var read = error->GetStartIndex(&start) >= 0 && error->GetLength(&length) >= 0 && error->GetCorrectiveAction(&action) >= 0;
                Com.Release(ref error);
                // A word repeated is to be deleted, not misspelled.
                if (!read || action == SpellChecking.CORRECTIVE_ACTION_DELETE || length == 0 || (ulong)start + length > (ulong)text.Length) continue;
                ranges.Add(new TextRange((int)start, (int)(start + length)));
            }
            return ranges;
        }
        finally
        {
            Com.Release(ref errors);
        }
    }

    /// <summary>What <paramref name="word"/> may be meant as in <paramref name="language"/>, or in the first of the user's languages that doesn't know it.</summary>
    public List<string> Suggest(string word, string? language)
    {
        if (language is not null)
        {
            var checker = Checker(language);
            return checker is null ? [] : Suggestions(checker, word) ?? [];
        }
        foreach (var each in Languages())
        {
            if (!SpellingScripts.Covers(SpellingScripts.Of(each), word)) continue;
            var checker = Checker(each);
            if (checker is not null && Suggestions(checker, word) is { } suggestions) return suggestions;
        }
        return [];
    }

    // What the checker suggests for the word; null where it spells it right (S_FALSE).
    private static List<string>? Suggestions(SystemChecker* checker, string word)
    {
        IEnumString* strings = null;
        int hr;
        fixed (char* chars = word)
            hr = checker->Suggest(chars, &strings);
        if (hr < 0 || hr == Ole32.FALSE_RESULT)
        {
            Com.Release(ref strings);
            return hr < 0 ? [] : null;
        }
        var suggestions = new List<string>();
        try
        {
            while (strings is not null)
            {
                char* each = null;
                uint fetched;
                if (strings->Next(1, &each, &fetched) != Ole32.NOERROR || fetched == 0) break;
                suggestions.Add(new string(each));
                Ole32.CoTaskMemFree(each);
            }
            return suggestions;
        }
        finally
        {
            Com.Release(ref strings);
        }
    }

    /// <summary>
    /// Adds <paramref name="word"/> to the user's dictionary with a new checker of each of the user's languages (of any
    /// the system checks where it checks none of theirs: the added words are every language's), then makes the kept
    /// checkers again, as none follows its own changes.
    /// </summary>
    public void Learn(string word)
    {
        var languages = Languages();
        if (languages.Count == 0 && FirstSupported() is { } any) languages.Add(any);
        foreach (var language in languages)
        {
            var checker = Make(language);
            if (checker is null) continue;
            int hr;
            fixed (char* chars = word)
                hr = checker->Add(chars);
            Com.Release(ref checker);
            Com.ThrowIfFailed(hr, "ISpellChecker::Add");
        }
        AwaitFiles(word, learned: true);
        Forget();
    }

    /// <summary>Removes <paramref name="word"/> with a new checker of each of the user's languages, then makes the kept checkers again.</summary>
    public void Unlearn(string word)
    {
        foreach (var language in Languages())
        {
            var checker = Make(language);
            if (checker is null) continue;
            ISpellChecker2* second = null;
            var iid = ISpellChecker2.IID;
            var hr = ((IUnknown*)checker)->QueryInterface(&iid, (void**)&second);
            Com.Release(ref checker);
            // Windows 10 on: before it, nothing takes a word out again.
            if (hr < 0 || second is null) continue;
            fixed (char* chars = word)
                hr = second->Remove(chars);
            Com.Release(ref second);
            Com.ThrowIfFailed(hr, "ISpellChecker2::Remove");
        }
        AwaitFiles(word, learned: false);
        Forget();
    }

    /// <summary>
    /// Waits, a while at most, for the user's dictionary files to say <paramref name="word"/> is <paramref name="learned"/>
    /// or not: the system writes them a moment after <c>Add</c> and <c>Remove</c> return (up to some 20 ms on the VM), and
    /// both the checkers made next and <see cref="WinSpellChecker.HasLearned(string)"/> read them. Should they not change
    /// (a file that can't be written), the checkers are made again all the same.
    /// </summary>
    private void AwaitFiles(string word, bool learned)
    {
        var languages = Languages();
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (WinSpellChecker.HasLearned(WinSpellChecker.DictionariesFolder, word, languages) != learned && waited.Elapsed < TimeSpan.FromSeconds(2))
        {
            Thread.Sleep(5);
        }
    }

    private string? FirstSupported()
    {
        Start();
        if (_factory is null) return null;
        IEnumString* strings = null;
        if (_factory->GetSupportedLanguages(&strings) < 0 || strings is null) return null;
        try
        {
            char* first = null;
            uint fetched;
            if (strings->Next(1, &first, &fetched) != Ole32.NOERROR || fetched == 0) return null;
            var language = new string(first);
            Ole32.CoTaskMemFree(first);
            return language;
        }
        finally
        {
            Com.Release(ref strings);
        }
    }

    // Lets the kept checkers go: the next check makes them again, reading the dictionary as it is now.
    private void Forget()
    {
        foreach (var checker in _checkers.Values)
        {
            var held = (SystemChecker*)checker;
            Com.Release(ref held);
        }
        _checkers.Clear();
    }

    public void Dispose()
    {
        Forget();
        Com.Release(ref _factory);
        Com.Release(ref _preferences);
        if (_comInitialized) SpellChecking.CoUninitialize();
        _comInitialized = false;
    }
}
