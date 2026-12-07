namespace Cis.Text.Tests;

/// <summary>Extended grapheme clusters against the Unicode conformance data, and the cases layout depends on.</summary>
public class GraphemeTests
{
    [Fact]
    public void Every_case_of_the_Unicode_conformance_test_passes()
    {
        var failures = new List<string>();
        var cases = 0;
        foreach (var (number, line) in UnicodeTestData.Lines("GraphemeBreakTest"))
        {
            cases++;
            var (text, expected) = UnicodeTestData.ParseBreaks(line);
            var actual = Boundaries(text);
            if (!actual.SequenceEqual(expected)) failures.Add($"line {number}: {line} gave [{string.Join(", ", actual)}]");
        }
        Assert.True(cases > 800, $"Only {cases} cases were read.");
        Assert.Empty(failures);
    }

    [Theory]
    [InlineData("éx", new[] { 2, 3 })] // a combining accent stays with its letter
    [InlineData("👍🏽👍", new[] { 4, 6 })] // an emoji modifier sequence
    [InlineData("👨‍👩‍👧", new[] { 8 })] // a ZWJ sequence
    [InlineData("🇨🇳🇫🇷🇩", new[] { 4, 8, 10 })] // flags pair regional indicators; the odd one stands alone
    [InlineData("\r\n\n", new[] { 2, 3 })]
    [InlineData("क्ष", new[] { 3 })] // a Devanagari conjunct: GB9c
    [InlineData("", new int[0])]
    public void Clusters_of_common_text(string text, int[] expected) => Assert.Equal(expected, Boundaries(text));

    [Fact]
    public void Lone_surrogates_are_clusters_of_their_own_that_take_marks()
    {
        // Surrogates are Other for grapheme breaking (not Control), so a mark after one joins it. Built here: theory
        // data with lone surrogates does not survive serialization.
        var text = new string(['\uD800', 'a', '\u0301', '\uDC00', '\u0301']);
        Assert.Equal([1, 3, 5], Boundaries(text));
    }

    [Fact]
    public void A_start_past_the_end_is_the_end() => Assert.Equal(3, Graphemes.NextBoundary("abc", 7));

    private static List<int> Boundaries(string text)
    {
        var boundaries = new List<int>();
        for (var i = 0; i < text.Length;)
        {
            var next = Graphemes.NextBoundary(text, i);
            Assert.True(next > i, $"No progress at {i}.");
            boundaries.Add(next);
            i = next;
        }
        return boundaries;
    }
}
