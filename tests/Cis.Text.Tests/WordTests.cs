namespace Cis.Text.Tests;

/// <summary>Word boundaries against the Unicode conformance data, both ways, and which segments are words.</summary>
public class WordTests
{
    [Fact]
    public void Every_case_of_the_Unicode_conformance_test_passes_forward_and_backward()
    {
        var failures = new List<string>();
        var cases = 0;
        foreach (var (number, line) in UnicodeTestData.Lines("WordBreakTest"))
        {
            cases++;
            var (text, expected) = UnicodeTestData.ParseBreaks(line);
            var forward = Forward(text);
            if (!forward.SequenceEqual(expected)) failures.Add($"line {number}: {line} gave [{string.Join(", ", forward)}] forward");
            var backward = Backward(text);
            var expectedBackward = expected.Take(expected.Count - 1).Prepend(0).Reverse().ToList();
            if (text.Length > 0 && !backward.SequenceEqual(expectedBackward)) failures.Add($"line {number}: {line} gave [{string.Join(", ", backward)}] backward");
        }
        Assert.True(cases > 1800, $"Only {cases} cases were read.");
        Assert.Empty(failures);
    }

    [Theory]
    [InlineData("can't stop", new[] { 5, 6, 10 })] // an apostrophe inside a word
    [InlineData("3.14 is pi", new[] { 4, 5, 7, 8, 10 })] // a decimal point inside a number
    [InlineData("snake_case  x", new[] { 10, 12, 13 })] // the underscore joins; spaces stay together
    [InlineData("中文字", new[] { 1, 2, 3 })] // each ideograph is a segment
    [InlineData("a\r\nb", new[] { 1, 3, 4 })]
    [InlineData("🇨🇳🇫🇷", new[] { 4, 8 })]
    public void Segments_of_common_text(string text, int[] expected) => Assert.Equal(expected, Forward(text));

    [Theory]
    [InlineData("hello", true)]
    [InlineData("42", true)]
    [InlineData("字", true)]
    [InlineData("  ", false)]
    [InlineData(",", false)]
    [InlineData("😀", false)]
    public void Words_hold_letters_digits_or_ideographs(string segment, bool isWord) => Assert.Equal(isWord, Words.IsWord(segment, 0, segment.Length));

    [Fact]
    public void Offsets_outside_the_text_go_to_its_ends()
    {
        Assert.Equal(3, Words.NextBoundary("abc", 9));
        Assert.Equal(0, Words.PreviousBoundary("abc", 0));
        Assert.Equal(0, Words.PreviousBoundary("abc", 9));
    }

    private static List<int> Forward(string text)
    {
        var boundaries = new List<int>();
        for (var i = 0; i < text.Length;)
        {
            var next = Words.NextBoundary(text, i);
            Assert.True(next > i, $"No progress at {i}.");
            boundaries.Add(next);
            i = next;
        }
        return boundaries;
    }

    private static List<int> Backward(string text)
    {
        var boundaries = new List<int>();
        for (var i = text.Length; i > 0;)
        {
            var previous = Words.PreviousBoundary(text, i);
            Assert.True(previous < i, $"No progress at {i}.");
            boundaries.Add(previous);
            i = previous;
        }
        return boundaries;
    }
}
