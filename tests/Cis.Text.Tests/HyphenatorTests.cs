using System.Runtime.CompilerServices;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>Where words break with a hyphen: Liang's algorithm on the TeX patterns, against pyphen's reading of the same patterns.</summary>
public class HyphenatorTests
{
    private static readonly Hyphenator s_english = Hyphenator.ForLanguage("en-US")!;

    private static string Hyphenated(Hyphenator hyphenator, string word)
    {
        var breaks = new bool[word.Length];
        hyphenator.Hyphenate(word, breaks);
        var marked = new System.Text.StringBuilder();
        for (var i = 0; i < word.Length; i++)
        {
            if (breaks[i]) marked.Append('-');
            marked.Append(word[i]);
        }
        return marked.ToString();
    }

    /// <summary>
    /// Some five thousand dictionary words break where pyphen (the hyphen library LibreOffice uses) breaks them with the
    /// same patterns (<c>Hyphenation/make_reference.py</c>).
    /// </summary>
    [Fact]
    public void Words_break_where_an_independent_reading_of_the_same_patterns_breaks_them()
    {
        var lines = File.ReadAllLines(System.IO.Path.Combine(SourceDirectory(), "Hyphenation", "en-us.txt"));
        Assert.True(lines.Length > 5000);
        var wrong = new List<string>();
        foreach (var line in lines)
        {
            var (word, expected) = (line[..line.IndexOf(' ', StringComparison.Ordinal)], line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..]);
            var actual = Hyphenated(s_english, word);
            if (actual != expected) wrong.Add($"{word}: {actual}, not {expected}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(20)));
    }

    [Theory]
    [InlineData("hyphenation", "hy-phen-ation")]
    [InlineData("table", "ta-ble")]
    [InlineData("associate", "as-so-ciate")]
    [InlineData("project", "project")]
    [InlineData("Hyphenation", "Hy-phen-ation")]
    [InlineData("HYPHENATION", "HY-PHEN-ATION")]
    public void The_file_s_exceptions_and_capitals_break_as_the_word_does(string word, string expected) =>
        Assert.Equal(expected, Hyphenated(s_english, word));

    [Theory]
    [InlineData("cats")]
    [InlineData("don't")]
    [InlineData("e-mail")]
    [InlineData("r2d2droid")]
    [InlineData("")]
    public void Short_words_and_words_with_more_than_letters_are_not_broken(string word) =>
        Assert.Equal(word, Hyphenated(s_english, word));

    [Fact]
    public void A_break_leaves_two_letters_before_it_and_three_after()
    {
        foreach (var line in File.ReadLines(System.IO.Path.Combine(SourceDirectory(), "Hyphenation", "en-us.txt")))
        {
            var marked = line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..];
            var parts = marked.Split('-');
            Assert.True(parts[0].Length >= s_english.LeftMin && parts[^1].Length >= s_english.RightMin, marked);
        }
        var longest = new string('a', Hyphenator.MaxWordLength + 1);
        Assert.Equal(longest, Hyphenated(s_english, longest));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("en-GB")]
    [InlineData("EN_us")]
    public void English_of_any_region_has_the_patterns(string language) => Assert.Same(s_english, Hyphenator.ForLanguage(language));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("de")]
    [InlineData("zh-Hans")]
    public void Other_languages_have_none_yet(string? language) => Assert.Null(Hyphenator.ForLanguage(language));

    [Fact]
    public void Finding_breaks_allocates_nothing()
    {
        var breaks = new bool[32];
        void Find()
        {
            s_english.Hyphenate("representation", breaks);
            s_english.Hyphenate("table", breaks);
        }
        Find();
        Assert.Equal(0, Allocations.Measure(Find));
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
