using System.Globalization;
using Cis.Testing;

namespace Cis.UI.Tests;

/// <summary>Putting text together in a kept buffer: formatted as interpolated strings are, weighted in parts, without allocating.</summary>
public class TextBuilderTests
{
    // Read from fields, not constants, so the compiler formats them at run time as the app's values are.
    private static readonly int[] s_pages = [1, 12, 97, 1234567];
    private static readonly double s_fraction = 1234.5;
    private static readonly DateTime s_day = new(2026, 12, 10, 9, 30, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public void Values_are_written_as_an_interpolated_string_writes_them_in_the_current_culture(string culture)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var text = new TextBuilder();
            var page = s_pages[3];
            text.Append($"Page {page:N0} · {s_fraction} · {s_day:d} · {s_fraction,10:F2} · {(string?)null}|{"x".AsSpan()}|{'c'}|{Guid.Empty}");
            Assert.Equal($"Page {page:N0} · {s_fraction} · {s_day:d} · {s_fraction,10:F2} · {(string?)null}|{"x"}|{'c'}|{Guid.Empty}", new string(text.Span));
            text.Clear();
            text.Append(page).Append(' ').Append(s_fraction).Append(" & ").Append("words").Append('!');
            Assert.Equal($"{page} {s_fraction} & words!", new string(text.Span));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Parts_given_a_weight_keep_it_and_weights_next_to_each_other_merge()
    {
        var text = new TextBuilder();
        Assert.False(text.HasWeights);
        text.Append("…before ").Append("match", 700).Append(" after").Append("", 700).Append("bold", 700).Append("er", 700).Append('.');
        Assert.Equal("…before match afterbolder.", new string(text.Span));
        Assert.True(text.HasWeights);
        Assert.Equal([new WeightRun(0, float.NaN), new WeightRun(8, 700), new WeightRun(13, float.NaN), new WeightRun(19, 700), new WeightRun(25, float.NaN)],
            text.Weights.ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => text.Append("x", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => text.Append("x", float.NaN));

        // The same text and weights are the same content; the same text in other weights isn't.
        var same = new TextBuilder().Append("…before ").Append("match", 700).Append(" after").Append("bolder", 700).Append(".");
        Assert.True(text.ContentEquals(same));
        var plain = new TextBuilder().Append("…before match afterbolder.");
        Assert.False(text.ContentEquals(plain));

        // Starting over leaves no weight behind.
        text.Clear();
        text.Append("bold", 700);
        Assert.Equal([new WeightRun(0, 700)], text.Weights.ToArray());
        text.Clear();
        Assert.False(text.HasWeights);
        Assert.Equal(0, text.Length);
    }

    [Fact]
    public void Writing_numbers_and_words_again_allocates_nothing()
    {
        var text = new TextBuilder();
        void Write(int round)
        {
            for (var i = 0; i < 20; i++)
            {
                text.Clear();
                var page = s_pages[(round + i) % 3];
                text.Append($"Page {page} of {s_pages[2]} · {s_pages[2] - page} pages left in this chapter");
                text.Append(" · ").Append(s_fraction).Append(page).Append("bold", 700).Append('.');
            }
        }
        Write(0);
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() => Write(1)));
    }
}
