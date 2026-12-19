using System.Text;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// Whether the user taught the spell checker a word, as read from the dictionary's files, here written in a folder of
/// the test's own as Windows writes them (UTF-16 with a byte order mark, a word a line); the checking itself runs in the
/// window tests, against the system's checker.
/// </summary>
public sealed class SpellCheckerTests : IDisposable
{
    private static readonly string[] s_languages = ["en-US", "fr-FR"];
    private readonly string _folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-spelling-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private void Write(string file, params string[] words)
    {
        var path = System.IO.Path.Combine(_folder, file);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Concat(words.Select(word => word + "\r\n")), Encoding.Unicode);
    }

    [Fact]
    public void A_word_added_for_every_language_is_learned_until_one_of_the_users_languages_excludes_it()
    {
        Write(@"neutral\default.dic", "Zorp", "Cis");
        Assert.True(WinSpellChecker.HasLearned(_folder, "Zorp", s_languages));
        Assert.True(WinSpellChecker.HasLearned(_folder, "Cis", s_languages));
        Assert.False(WinSpellChecker.HasLearned(_folder, "zorp", s_languages));
        Assert.False(WinSpellChecker.HasLearned(_folder, "Zor", s_languages));

        Write(@"fr-FR\default.exc", "Cis");
        Assert.False(WinSpellChecker.HasLearned(_folder, "Cis", s_languages));
        Assert.True(WinSpellChecker.HasLearned(_folder, "Cis", ["en-US"]));
    }

    [Fact]
    public void A_word_added_for_one_language_as_Windows_8_kept_them_is_learned_too()
    {
        Write(@"en-US\default.dic", "Zorp");
        Assert.True(WinSpellChecker.HasLearned(_folder, "Zorp", s_languages));
        Assert.False(WinSpellChecker.HasLearned(_folder, "Zorp", ["fr-FR"]));
    }

    [Fact]
    public void No_dictionary_has_no_words()
    {
        Assert.False(WinSpellChecker.HasLearned(_folder, "Zorp", s_languages));
        Write(@"neutral\default.dic");
        Assert.False(WinSpellChecker.HasLearned(_folder, "Zorp", s_languages));
    }
}
