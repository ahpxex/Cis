using System.Runtime.InteropServices;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;
using Cis.Threading;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Spell checking through Enchant (<see cref="LinuxSpellChecker"/>), on a UI thread of the tests' own, against the
/// English dictionary installed (Hunspell's or Aspell's, whichever <c>enchant.ordering</c> puts first) and a Hunspell
/// dictionary each test writes of a language of its own ("xx"); every test gives Enchant a configuration folder of its
/// own (<c>ENCHANT_CONFIG_DIR</c>, and Aspell's home, <c>ASPELL_CONF</c>, set in the C library's environment, which they
/// read), holding that dictionary and the words the test teaches, so the user's own words are never read or changed.
/// </summary>
/// <remarks>
/// Where Enchant or its English dictionary isn't installed, the tests needing them are skipped, unless
/// <c>CIS_REQUIRE_ENCHANT=1</c> (CI's Linux job, which installs them) makes them fail.
/// </remarks>
public sealed partial class SpellCheckerTests : IDisposable
{
    private const string English = "en_US";
    private const string Own = "xx";

    private readonly DirectoryInfo _config = Directory.CreateTempSubdirectory("cis-enchant-");
    private readonly UiThread _ui = new();
    private ExclusiveWorker<EnchantDictionaries>? _worker;

    public void Dispose()
    {
        _ui.Dispose();
        _worker?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _config.Delete(recursive: true);
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int setenv(string name, string value, int overwrite);

    // ---- the user's languages ----------------------------------------------------------------------------------

    private static List<string> LanguagesOf(params (string Name, string Value)[] variables) =>
        LinuxSpellChecker.UserLanguages(name => variables.FirstOrDefault(v => v.Name == name).Value);

    [Fact]
    public void The_users_languages_are_LANGUAGEs_list_then_the_messages_locale_without_codeset_or_modifier()
    {
        Assert.Equal(["en_US"], LanguagesOf(("LANG", "en_US.UTF-8")));
        Assert.Equal(["de_DE", "en", "en_GB"], LanguagesOf(("LANGUAGE", "de_DE:en::en_GB"), ("LANG", "en_GB.UTF-8")));
        Assert.Equal(["fr_FR"], LanguagesOf(("LC_ALL", "fr_FR.UTF-8@euro"), ("LC_MESSAGES", "de_DE.UTF-8"), ("LANG", "en_US.UTF-8")));
        Assert.Equal(["de_DE"], LanguagesOf(("LC_MESSAGES", "de_DE.UTF-8"), ("LANG", "en_US.UTF-8")));
        // gettext heeds LANGUAGE only when a locale is set, and C names no language.
        Assert.Empty(LanguagesOf(("LANGUAGE", "de"), ("LANG", "C.UTF-8")));
        Assert.Empty(LanguagesOf(("LANGUAGE", "de")));
        Assert.Empty(LanguagesOf(("LANG", "POSIX")));
        Assert.Equal(["en_GB"], LanguagesOf(("LANGUAGE", "C:en_GB"), ("LANG", "en_GB.UTF-8")));
    }

    // ---- languages ---------------------------------------------------------------------------------------------

    [Fact]
    public void Its_languages_are_the_users_that_have_a_dictionary_a_territory_checked_with_its_language_alone()
    {
        RequireEnglish();
        WriteOwnDictionary();
        var checker = Create("xx_YY", "qq_QQ", English);
        Assert.Equal([Own, English], checker.Languages);
    }

    [Fact]
    public void Where_none_of_the_users_languages_has_a_dictionary_American_English_is_checked()
    {
        RequireEnglish();
        var checker = Create("qq_QQ");
        Assert.Equal([English], checker.Languages);
    }

    // ---- checking ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_words_it_doesnt_know_are_ranges_of_UTF16_code_units_without_the_sentences_punctuation()
    {
        RequireEnglish();
        var checker = Create(English);
        const string Text = "😀 Ths house, said “Qwzx”, has a tset.\nIt doesn't and doesn’t: 3.14 and 1,000 aren't words.";
        var marked = await Check(checker, Text, null);
        Assert.Equal(["Ths", "Qwzx", "tset"], marked.Select(range => Text[range.Start..range.End]));
        Assert.Equal(new TextRange(3, 6), marked[0]);
        Assert.Equal(marked, await Check(checker, Text, English));
        Assert.Empty(await Check(checker, "", null));
    }

    [Fact]
    public async Task With_no_language_given_a_word_is_marked_only_where_none_of_the_users_languages_knows_it()
    {
        RequireEnglish();
        WriteOwnDictionary();
        var checker = Create(English, Own);
        const string Text = "the chat said bonjour to the flarn, qwzx";
        Assert.Equal(["qwzx"], Words(Text, await Check(checker, Text, null)));
        Assert.Equal(["bonjour", "flarn", "qwzx"], Words(Text, await Check(checker, Text, English)));
        Assert.Equal(["the", "said", "to", "the", "qwzx"], Words(Text, await Check(checker, Text, Own)));
        // A language Enchant has no dictionary of checks nothing.
        Assert.Empty(await Check(checker, Text, "qq_QQ"));
    }

    [Theory]
    [InlineData("今日はいい天気ですね。")]
    [InlineData("你好，世界")]
    [InlineData("Привет, мир")]
    [InlineData("한국어 ภาษาไทย العربية")]
    public async Task A_text_in_another_script_is_none_of_the_languages_words(string text)
    {
        RequireEnglish();
        var checker = Create(English);
        Assert.Empty(await Check(checker, text, null));
        Assert.Empty(await Check(checker, text, English));
    }

    [Fact]
    public async Task Words_of_a_language_in_a_text_of_another_script_are_still_checked()
    {
        RequireEnglish();
        WriteOwnDictionary();
        var checker = Create(English, Own);
        const string Text = "我用tset写house，再写bonjour和flrn。";
        Assert.Equal(["tset", "flrn"], Words(Text, await Check(checker, Text, null)));
        Assert.Equal(["tset", "bonjour", "flrn"], Words(Text, await Check(checker, Text, English)));
    }

    [Fact]
    public async Task A_word_in_another_script_has_no_suggestions_and_is_taught_to_no_language()
    {
        RequireEnglish();
        var checker = Create(English);
        await _ui.Run(() => checker.Learn("привет"));
        Assert.False(checker.HasLearned("привет"));
        Assert.Empty(await _ui.Run(() =>
        {
            using var document = checker.OpenDocument();
            return document.Suggest("привет", new TextRange(0, 6), null);
        }));
    }

    [Fact]
    public async Task Suggestions_come_from_the_language_given_or_the_first_of_the_users_that_doesnt_know_the_word()
    {
        RequireEnglish();
        WriteOwnDictionary();
        var checker = Create(Own, English);
        var (document, suggestions) = await _ui.Run(() =>
        {
            var document = checker.OpenDocument();
            return (document, new[]
            {
                document.Suggest("le bonjuor", new TextRange(3, 10), null),
                document.Suggest("Ths house", new TextRange(0, 3), English),
                document.Suggest("Ths house", new TextRange(0, 3), null),
                document.Suggest("chat", new TextRange(0, 4), Own),
                document.Suggest("chat", new TextRange(0, 4), "qq_QQ"),
            });
        });
        Assert.Equal("bonjour", suggestions[0][0]);
        Assert.Contains("This", suggestions[1]);
        // "Ths" is the own language's first, which knows no word near it; English's suggestions are no help there.
        Assert.DoesNotContain("This", suggestions[2]);
        // A word spelled right has none.
        Assert.Empty(suggestions[3]);
        Assert.Empty(suggestions[4]);
        await _ui.Run(document.Dispose);
        Assert.Empty(await _ui.Run(() => document.Suggest("bonjuor", new TextRange(0, 7), null)));
    }

    [Fact]
    public async Task A_documents_ignored_words_are_its_own_whatever_their_case_and_a_disposed_one_marks_nothing()
    {
        RequireEnglish();
        var checker = Create(English);
        const string Text = "Qwzx and qwzx and tset";
        var (first, second) = await _ui.Run(() => (checker.OpenDocument(), checker.OpenDocument()));
        await _ui.Run(() => first.Ignore("QWZX"));
        Assert.Equal(["tset"], Words(Text, await _ui.Run(() => first.CheckAsync(Text, null))));
        Assert.Equal(["Qwzx", "qwzx", "tset"], Words(Text, await _ui.Run(() => second.CheckAsync(Text, null))));
        Task<IReadOnlyList<TextRange>>? pending = null;
        await _ui.Run(() =>
        {
            pending = first.CheckAsync(Text, null);
            first.Dispose();
        });
        Assert.Empty(await pending!.Within());
        Assert.Empty(await _ui.Run(() => first.CheckAsync(Text, null)));
    }

    // ---- the user's words --------------------------------------------------------------------------------------

    [Fact]
    public async Task A_word_learned_is_known_in_every_document_written_to_the_users_words_and_unlearned_again()
    {
        RequireEnglish();
        WriteOwnDictionary();
        var checker = Create(English, Own);
        const string Text = "Cisframework rocks";
        Assert.Equal(["Cisframework"], Words(Text, await Check(checker, Text, null)));
        Assert.False(checker.HasLearned("Cisframework"));

        await _ui.Run(() => checker.Learn("Cisframework"));
        Assert.True(checker.HasLearned("Cisframework"));
        Assert.Empty(await Check(checker, Text, null));
        Assert.Contains("Cisframework", File.ReadAllLines(Path.Combine(_config.FullName, English + ".dic")));
        Assert.Contains("Cisframework", File.ReadAllLines(Path.Combine(_config.FullName, Own + ".dic")));

        await _ui.Run(() => checker.Unlearn("Cisframework"));
        Assert.False(checker.HasLearned("Cisframework"));
        Assert.Equal(["Cisframework"], Words(Text, await Check(checker, Text, null)));
        Assert.DoesNotContain("Cisframework", File.ReadAllLines(Path.Combine(_config.FullName, English + ".dic")));
    }

    [Fact]
    public async Task A_word_a_language_knows_is_learned_only_in_those_that_dont_and_one_they_all_know_nowhere()
    {
        RequireEnglish();
        WriteOwnDictionary();
        var checker = Create(English, Own);
        await _ui.Run(() => checker.Learn("bonjour"));
        Assert.True(checker.HasLearned("bonjour"));
        Assert.Contains("bonjour", File.ReadAllLines(Path.Combine(_config.FullName, English + ".dic")));
        Assert.False(File.Exists(Path.Combine(_config.FullName, Own + ".dic")) && File.ReadAllLines(Path.Combine(_config.FullName, Own + ".dic")).Contains("bonjour"));

        // Both know "chat": there is nothing to teach.
        await _ui.Run(() => checker.Learn("chat"));
        Assert.False(checker.HasLearned("chat"));

        // Unlearning a word the user never taught changes nothing: the dictionaries' own words stay known.
        await _ui.Run(() => checker.Unlearn("chat"));
        Assert.Empty(await Check(checker, "chat", null));
        Assert.Empty(await Check(checker, "chat", English));
    }

    [Fact]
    public async Task A_typographic_apostrophe_is_learned_and_checked_as_the_ASCII_one()
    {
        RequireEnglish();
        var checker = Create(English);
        await _ui.Run(() => checker.Learn("Qwzx’s"));
        Assert.True(checker.HasLearned("Qwzx's"));
        Assert.Empty(await Check(checker, "Qwzx's and Qwzx’s", null));
    }

    [Fact]
    public async Task Words_another_app_teaches_are_known_once_the_file_changes()
    {
        RequireEnglish();
        var checker = Create(English);
        Assert.Equal(["Zyxtra"], Words("Zyxtra", await Check(checker, "Zyxtra", null)));
        var words = Path.Combine(_config.FullName, English + ".dic");
        await File.AppendAllTextAsync(words, "Zyxtra\n", TestContext.Current.CancellationToken);
        // Enchant notices a change by the file's time, in whole seconds.
        File.SetLastWriteTimeUtc(words, DateTime.UtcNow.AddSeconds(2));
        Assert.Empty(await Check(checker, "Zyxtra", null));
        Assert.True(checker.HasLearned("Zyxtra"));
    }

    // ---- the tests' own ----------------------------------------------------------------------------------------

    /// <summary>A spell checker of the user's <paramref name="languages"/>, on a worker and Enchant configuration of the test's own.</summary>
    private LinuxSpellChecker Create(params string[] languages)
    {
        UseOwnConfiguration();
        _worker = new ExclusiveWorker<EnchantDictionaries>(new EnchantDictionaries(languages));
        return LinuxSpellChecker.TryCreate(() => _ui.Dispatcher, _worker, out var why) ?? throw new InvalidOperationException(why);
    }

    /// <summary>
    /// Points Enchant at the test's configuration folder, and Aspell (whose provider also adds a learned word to
    /// Aspell's own list, <c>~/.aspell.&lt;language&gt;.pws</c>) at the same folder as its home: both read the C
    /// library's environment, which .NET's own doesn't change.
    /// </summary>
    private void UseOwnConfiguration()
    {
        Assert.Equal(0, setenv("ENCHANT_CONFIG_DIR", _config.FullName, 1));
        Assert.Equal(0, setenv("ASPELL_CONF", $"home-dir {_config.FullName}", 1));
    }

    private Task<IReadOnlyList<TextRange>> Check(LinuxSpellChecker checker, string text, string? language) => _ui.Run(async () =>
    {
        using var document = checker.OpenDocument();
        return await document.CheckAsync(text, language);
    });

    private static string[] Words(string text, IReadOnlyList<TextRange> ranges) => [.. ranges.Select(range => text[range.Start..range.End])];

    /// <summary>
    /// A Hunspell dictionary of the language "xx" in the test's configuration folder, which Enchant's Hunspell provider
    /// reads from its <c>hunspell</c> folder: a few words, one of them English too ("chat"), the others not.
    /// </summary>
    private void WriteOwnDictionary()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_config.FullName, "hunspell"));
        File.WriteAllText(Path.Combine(folder.FullName, Own + ".aff"), "SET UTF-8\nTRY esianrtolcdugmphbyfvkwz\n");
        File.WriteAllText(Path.Combine(folder.FullName, Own + ".dic"), "4\nbonjour\nflarn\nchat\nle\n");
    }

    /// <summary>Skips the test where Enchant or an American English dictionary isn't installed (unless they are required).</summary>
    private void RequireEnglish()
    {
        if (!Enchant.TryLoad()) Missing($"Enchant isn't installed: {Enchant.Library} can't be loaded");
        UseOwnConfiguration();
        using var dictionaries = new EnchantDictionaries([English]);
        if (dictionaries.Unavailable is { } why) Missing(why);
        if (!dictionaries.Languages.Contains(English)) Missing("Enchant has no American English dictionary (hunspell-en-us) installed");
    }

    private static void Missing(string what)
    {
        if (Environment.GetEnvironmentVariable("CIS_REQUIRE_ENCHANT") == "1") Assert.Fail($"{what}, and CIS_REQUIRE_ENCHANT is set.");
        Assert.Skip($"{what}.");
    }
}
