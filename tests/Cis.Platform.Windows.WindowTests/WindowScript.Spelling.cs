namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The system's spell checker: its languages are the user's it checks, a text is checked in English and in the user's
/// languages, a word repeated isn't a misspelling, suggestions, a word ignored in one document and still marked in
/// another, a language it doesn't check, a text in a script the language isn't written in. Teaching it a word changes the user's dictionary, which every app shares, so
/// that part runs only where asked (<c>CIS_TEST_USER_DICTIONARY=1</c>, on a machine of its own, as the VM): it teaches
/// a word no dictionary has, sees it marked nowhere and unlearned, and puts the dictionary's files back as they were.
/// </summary>
internal sealed partial class WindowScript
{
    private const string SpellingText = "Ths sentence has a mispelled word, and and a word twice.";

    private async Task Spelling()
    {
        Step("spelling");
        if (_platform!.SpellChecker is not { } checker)
        {
            Check(false, "Windows has a spell checker");
            return;
        }
        var languages = checker.Languages;
        var english = languages.FirstOrDefault(l => l.StartsWith("en", StringComparison.OrdinalIgnoreCase));
        if (english is null)
        {
            NotChecked($"checking English: none of the user's languages is English with a checker ({string.Join(", ", languages)})");
            return;
        }
        string Words(IReadOnlyList<TextRange> ranges) => string.Join(" ", ranges.Select(r => SpellingText[r.Start..r.End]));
        using (var document = checker.OpenDocument())
        {
            var check = document.CheckAsync(SpellingText, english);
            Check(!check.IsCompleted, "the text is checked off the UI thread");
            var misspelled = await check;
            Check(Words(misspelled) == "Ths mispelled", $"the words the checker doesn't know, in {english}, and not the word twice: {Words(misspelled)}");
            var told = await document.CheckAsync(SpellingText, null);
            Check(Words(told) == "Ths mispelled", $"the same in the user's languages ({string.Join(", ", languages)}): {Words(told)}");
            if (misspelled.Count == 2)
            {
                var guesses = document.Suggest(SpellingText, misspelled[1], english);
                Check(guesses.Contains("misspelled"), $"what the word may be meant as: {string.Join(", ", guesses)}");
                var toldGuesses = document.Suggest(SpellingText, misspelled[1], null);
                Check(toldGuesses.Contains("misspelled"), $"and in the user's languages: {string.Join(", ", toldGuesses)}");
            }
            // The system's English checker marks every word of these by itself.
            foreach (var foreign in (string[])["今日はいい天気ですね。", "你好，世界", "Привет, мир"])
            {
                var marked = await document.CheckAsync(foreign, english);
                Check(marked.Count == 0, $"English marks nothing in a text of another script, {foreign}: {string.Join(", ", marked)}");
            }
            const string Mixed = "我用helo写house。";
            var mixed = await document.CheckAsync(Mixed, english);
            Check(mixed.Count == 1 && mixed[0] == new TextRange(2, 6), $"but the English in it is checked: {string.Join(", ", mixed)}");
            document.Ignore("ths");
            var ignored = await document.CheckAsync(SpellingText, english);
            Check(Words(ignored) == "mispelled", $"an ignored word, whatever its case, is no longer marked in its document: {Words(ignored)}");
            using var other = checker.OpenDocument();
            var elsewhere = await other.CheckAsync(SpellingText, english);
            Check(Words(elsewhere) == "Ths mispelled", $"but still is in another: {Words(elsewhere)}");
            var unknown = await other.CheckAsync(SpellingText, "xx-no-such-language");
            Check(unknown.Count == 0, "a language the system doesn't check marks nothing");
            Check(other.Suggest(SpellingText, misspelled.FirstOrDefault(new TextRange(0, 3)), "xx-no-such-language").Count == 0, "nor suggests anything");
            var disposed = other.CheckAsync(SpellingText, english);
            other.Dispose();
            Check((await disposed).Count == 0, "a check its document is disposed during finds nothing");
        }
        Check(!checker.HasLearned("Ths"), "ignoring a word didn't teach it to the user's dictionary");
        if (Environment.GetEnvironmentVariable("CIS_TEST_USER_DICTIONARY") == "1") await LearningSpelling(checker, english);
        else NotChecked("teaching the user's dictionary a word: it is the user's, every app's (CIS_TEST_USER_DICTIONARY=1 on a machine of its own)");
    }

    private async Task LearningSpelling(ISpellChecker checker, string english)
    {
        var folder = WinSpellChecker.DictionariesFolder;
        // The dictionary's files as they are, to put back byte for byte.
        var saved = Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(file => file, File.ReadAllBytes)
            : [];
        // Letters alone: the checker passes over words with digits. A word of each run's own: the renderers' runs share
        // the process, and the files are put back behind the system's back after each.
        var word = "Cisqz" + string.Concat($"{Environment.ProcessId % 1000:000}".Select(digit => (char)('j' + digit - '0'))) + (software ? "s" : "d") + "word";
        var text = $"A {word} here.";
        var range = new TextRange(2, 2 + word.Length);
        try
        {
            using var document = checker.OpenDocument();
            Check((await document.CheckAsync(text, english)).Contains(range), $"\"{word}\" is marked before it is taught");
            Check(!checker.HasLearned(word), "and isn't learned");
            checker.Learn(word);
            Check(checker.HasLearned(word), "taught, it is learned");
            Check(!(await document.CheckAsync(text, english)).Contains(range), "and no longer marked at once, in the document that saw it marked");
            using var other = checker.OpenDocument();
            Check(!(await other.CheckAsync(text, null)).Contains(range), "nor in another, in the user's languages");
            checker.Unlearn(word);
            Check(!checker.HasLearned(word), "unlearned, it isn't learned");
            Check((await document.CheckAsync(text, english)).Contains(range), "and is marked again");
            checker.Learn(word);
            Check(checker.HasLearned(word), "taught again, it is learned again");
            Check(!(await document.CheckAsync(text, english)).Contains(range), "and isn't marked");
            checker.Unlearn(word);
            Check(!checker.HasLearned(word), "and unlearned once more");
            checker.Unlearn("sentence");
            Check(!(await document.CheckAsync("A sentence.", english)).Any(), "unlearning a word the user never taught leaves the language's own word alone");
        }
        finally
        {
            foreach (var file in Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories) : [])
            {
                if (!saved.ContainsKey(file)) File.Delete(file);
            }
            foreach (var (file, bytes) in saved) await File.WriteAllBytesAsync(file, bytes);
        }
    }
}
