namespace Cis.Platform.Tests;

/// <summary>Which words of a text a language's dictionary is asked about (<see cref="SpellingScripts"/>).</summary>
public class SpellingScriptsTests
{
    [Theory]
    [InlineData("en-US", "Latn")]
    [InlineData("en_US", "Latn")]
    [InlineData("vi", "Latn")]
    [InlineData("xx", "Latn")]
    [InlineData("ru-RU", "Cyrl")]
    [InlineData("SR", "Cyrl")]
    [InlineData("sr-Latn-RS", "Latn")]
    [InlineData("uz_CYRL_UZ", "Cyrl")]
    [InlineData("pa-Arab-PK", "Arab")]
    [InlineData("ko-KR", "Hang")]
    [InlineData("ko-Kore-KR", "Hang")]
    [InlineData("ja-JP", "")]
    [InlineData("zh-Hans-CN", "")]
    [InlineData("zh", "")]
    public void A_languages_script_is_the_one_its_tag_names_or_the_one_it_is_written_in(string language, string script) =>
        Assert.Equal(script, SpellingScripts.Of(language));

    [Theory]
    // Every letter of another script is a space, code unit for code unit; what isn't a letter stays.
    [InlineData("Latn", "我用helo写,1。", "  helo ,1。")]
    [InlineData("Latn", "Ths привет, 𠮷 tset", "Ths       ,    tset")]
    [InlineData("Latn", "カタカナー ｗｏｒｄ 한국어 ok", "               ok")]
    [InlineData("Cyrl", "Ths привет й", "    привет й")]
    [InlineData("Hang", "한국어 漢字 word", "한국어        ")]
    [InlineData("Thai", "ภาษาไทย is", "ภาษาไทย   ")]
    public void Letters_of_other_scripts_are_spaces_where_they_were(string script, string text, string seen) =>
        Assert.Equal(seen, SpellingScripts.Within(script, text));

    [Theory]
    [InlineData("Latn", "It doesn’t: naïve cafe\u0301, Ǆ ẞ ﬁ 😀")]
    [InlineData("Grek", "ἀρχή, Ελλάδα 3")]
    [InlineData("", "我用helo写")]
    public void A_text_all_in_the_script_is_given_as_it_is(string script, string text) =>
        Assert.Same(text, SpellingScripts.Within(script, text));

    [Theory]
    [InlineData("你好世界")]
    [InlineData("1, 2 — 3 😀")]
    [InlineData("\ud800")]
    [InlineData("")]
    public void A_text_with_no_letter_of_the_script_isnt_checked(string text) => Assert.Null(SpellingScripts.Within("Latn", text));

    [Fact]
    public void A_dictionary_has_a_say_only_in_words_all_in_its_script()
    {
        Assert.True(SpellingScripts.Covers("Latn", "doesn't"));
        Assert.False(SpellingScripts.Covers("Latn", "привет"));
        Assert.False(SpellingScripts.Covers("Latn", "helo写"));
        Assert.True(SpellingScripts.Covers("", "helo写"));
    }

    [Fact]
    public void Languages_are_asked_together_by_script_and_the_words_marked_come_in_order()
    {
        const string Text = "helo првет bonjuor 你好";
        var asked = new List<string>();
        List<TextRange> Check(IReadOnlyList<string> languages, string text)
        {
            asked.Add($"{string.Join('+', languages)}: {text}");
            return languages[0] == "ru" ? [new TextRange(5, 10)] : [new TextRange(0, 4), new TextRange(11, 18)];
        }
        Assert.Equal([new TextRange(0, 4), new TextRange(5, 10), new TextRange(11, 18)], SpellingScripts.Check(["en", "ru", "fr", "el"], Text, Check));
        Assert.Equal(["en+fr: helo       bonjuor   ", "ru:      првет           "], asked);
        asked.Clear();
        Assert.Empty(SpellingScripts.Check(["en", "fr"], "你好世界", Check));
        Assert.Empty(asked);
    }
}
