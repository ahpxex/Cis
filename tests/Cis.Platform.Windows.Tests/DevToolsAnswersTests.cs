namespace Cis.Platform.Windows.Tests;

/// <summary>What the engine's DevTools protocol answers, some of which a page wrote.</summary>
public class DevToolsAnswersTests
{
    [Theory]
    [InlineData("""{"result":{"type":"string","value":"42"}}""", "42")]
    [InlineData("""{"result":{"type":"undefined"}}""", null)]
    [InlineData("""{"result":{"type":"number","value":42}}""", null)]
    public void A_scripts_string_is_read(string answer, string? value) => Assert.Equal(value, DevToolsAnswers.ReadScript(answer));

    [Theory]
    [InlineData("""{"exceptionDetails":{"text":"Uncaught","exception":{"description":"Error: no\n    at x"}}}""", "Error: no")]
    [InlineData("""{"exceptionDetails":{"text":"Uncaught","exception":{"value":3}}}""", "3")]
    [InlineData("""{"exceptionDetails":{"text":"Uncaught"}}""", "Uncaught")]
    [InlineData("""{"exceptionDetails":{}}""", "The script failed.")]
    public void What_a_script_threw_is_told_in_its_words(string answer, string message) =>
        Assert.Equal(message, Assert.Throws<WebScriptException>(() => DevToolsAnswers.ReadScript(answer)).Message);

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"result":3}""")]
    [InlineData("""{"result":{"value":"\ud800"}}""")]
    [InlineData("""{"exceptionDetails":3}""")]
    [InlineData("""{"exceptionDetails":{"exception":{"value":"\ud800"}}}""")]
    [InlineData("""{"exceptionDetails":{"exception":{"description":{}}}}""")]
    public void An_answer_a_page_spoilt_is_the_scripts_failure(string answer) => Assert.Throws<WebScriptException>(() => DevToolsAnswers.ReadScript(answer));

    [Theory]
    [InlineData("""{"frameTree":{"frame":{"securityOrigin":"https://example.com"}}}""", "https://example.com")]
    [InlineData("""{"frameTree":{"frame":{"securityOrigin":"://"}}}""", "")]
    [InlineData("""{"frameTree":{"frame":{"securityOrigin":"null"}}}""", "")]
    [InlineData("""{"frameTree":{"frame":{}}}""", null)]
    [InlineData("""{"frameTree":{"frame":{"securityOrigin":3}}}""", null)]
    [InlineData("""{"frameTree":[]}""", null)]
    [InlineData("not json", null)]
    [InlineData(null, null)]
    public void An_origin_the_answer_doesnt_say_is_unknown(string? answer, string? origin) => Assert.Equal(origin, DevToolsAnswers.ReadOrigin(answer));
}
