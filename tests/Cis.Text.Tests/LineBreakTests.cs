namespace Cis.Text.Tests;

/// <summary>Line break opportunities against the Unicode conformance data, and the cases layout depends on.</summary>
public class LineBreakTests
{
    [Fact]
    public void Every_case_of_the_Unicode_conformance_test_passes()
    {
        var failures = new List<string>();
        var cases = 0;
        foreach (var (number, line) in UnicodeTestData.Lines("LineBreakTest"))
        {
            cases++;
            var (text, expected) = UnicodeTestData.ParseBreaks(line);
            var actual = Opportunities(text);
            if (!actual.SequenceEqual(expected)) failures.Add($"line {number}: {line} gave [{string.Join(", ", actual)}]");
        }
        Assert.True(cases > 19000, $"Only {cases} cases were read.");
        Assert.True(failures.Count == 0, $"{failures.Count} of {cases} cases failed:\n{string.Join('\n', failures.Take(50))}");
    }

    [Theory]
    [InlineData("Hello, world.", new[] { 7, 13 })] // after the space
    [InlineData("co-operate", new[] { 3, 10 })] // after a hyphen
    [InlineData("-5 and 1-2", new[] { 3, 7, 10 })] // a hyphen stays with the number after it (LB25)
    [InlineData("「漢字」です。", new[] { 2, 4, 5, 7 })] // ideographs break between each other, not after opening or before closing punctuation
    [InlineData("$(12.50)", new[] { 8 })] // a number with its currency and brackets is one unit
    [InlineData("a\u00A0b c", new[] { 4, 5 })] // no-break space
    [InlineData("👍🏽👍", new[] { 4, 6 })] // an emoji modifier stays with its base (LB30b)
    [InlineData("🇨🇳🇫🇷", new[] { 4, 8 })] // flags pair regional indicators (LB30a)
    [InlineData("\u0301a", new[] { 2 })] // a mark at the start is a letter (LB10)
    public void Opportunities_in_common_text(string text, int[] expected) => Assert.Equal(expected, Opportunities(text));

    [Fact]
    public void Hard_line_breaks_are_mandatory_and_the_end_is_too()
    {
        var text = "ab cd\r\nef\ngh\u2028";
        var breaks = new LineBreakOpportunity[text.Length + 1];
        LineBreaker.Find(text, breaks);
        Assert.Equal(LineBreakOpportunity.None, breaks[0]);
        Assert.Equal(LineBreakOpportunity.Allowed, breaks[3]);
        Assert.Equal(LineBreakOpportunity.None, breaks[6]); // inside CR LF
        Assert.Equal(LineBreakOpportunity.Mandatory, breaks[7]);
        Assert.Equal(LineBreakOpportunity.Mandatory, breaks[10]);
        Assert.Equal(LineBreakOpportunity.Mandatory, breaks[13]); // after LINE SEPARATOR, which is also the end
        Assert.Equal(LineBreakOpportunity.None, breaks[12]); // never before a hard break
    }

    [Fact]
    public void Lone_surrogates_are_letters()
    {
        // LB1 resolves surrogates (SG) to AL: built here, as theory data with lone surrogates does not survive serialization.
        var text = new string(['a', '\uD800', ' ', '\uDC00', '\u0301']);
        Assert.Equal([3, 5], Opportunities(text));
    }

    [Fact]
    public void Empty_text_has_no_opportunities_and_short_buffers_are_rejected()
    {
        var breaks = new LineBreakOpportunity[1];
        LineBreaker.Find("", breaks);
        Assert.Equal(LineBreakOpportunity.None, breaks[0]);
        Assert.Throws<ArgumentException>(() => LineBreaker.Find("ab", new LineBreakOpportunity[2]));
    }

    /// <summary>The offsets where a line may or must break, as the conformance data lists them.</summary>
    private static List<int> Opportunities(string text)
    {
        var breaks = new LineBreakOpportunity[text.Length + 1];
        LineBreaker.Find(text, breaks);
        var offsets = new List<int>();
        for (var i = 0; i < breaks.Length; i++)
        {
            if (breaks[i] != LineBreakOpportunity.None) offsets.Add(i);
        }
        return offsets;
    }
}
