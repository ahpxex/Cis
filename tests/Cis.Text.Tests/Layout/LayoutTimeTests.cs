using System.Diagnostics;

namespace Cis.Text.Tests;

/// <summary>
/// Tests that time work, and so must not run alongside others: the collection keeps this assembly's other tests off,
/// and the <c>Category=Timed</c> trait lets a run keep other test assemblies off too (CI times them in a step of
/// their own, one assembly at a time).
/// </summary>
[CollectionDefinition(nameof(Timed), DisableParallelization = true)]
public sealed class Timed;

/// <summary>How layout time grows with the text, timed in optimized builds (unoptimized ones take several times as long).</summary>
[Collection(nameof(Timed))]
[Trait("Category", "Timed")]
public class LayoutTimeTests
{
    /// <summary>
    /// A paragraph of a million characters in one font (one item) wrapped into tens of thousands of lines lays out in
    /// time proportional to its length, in both directions, in about half a second: each line takes its glyphs from the
    /// item's by binary search, where it once scanned them all, which took 16 seconds.
    /// </summary>
    [Theory]
    [InlineData("lorem ipsum dolor ", "")]
    [InlineData("بسم الله رحمن ", "Noto Sans Arabic")]
    public void A_long_paragraph_in_one_font_wraps_into_many_lines_in_linear_time(string words, string family)
    {
#if DEBUG
        Assert.Skip("Layout time is checked in optimized builds: dotnet test -c Release.");
#endif
        var layout = new TextLayout(LayoutFonts.Library) { MaxWidth = 300 };
        var style = family.Length == 0 ? LayoutFonts.Style() : LayoutFonts.Style(16, "", family);
        // Warm the JIT on a short paragraph first.
        layout.SetText(string.Concat(Enumerable.Repeat(words, 100)), style);
        _ = layout.Lines;
        var text = string.Concat(Enumerable.Repeat(words, 1_000_000 / words.Length));
        var watch = Stopwatch.StartNew();
        layout.SetText(text, style);
        var lines = layout.Lines.Length;
        Assert.True(watch.ElapsedMilliseconds < 5000, $"Took {watch.ElapsedMilliseconds} ms for {text.Length} characters in {lines} lines.");
        Assert.True(lines > 20_000, $"Only {lines} lines");
    }
}
