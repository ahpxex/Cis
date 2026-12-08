using System.Globalization;
using System.Text;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>The font library layout tests set text with: Noto Sans first, then Arabic, Hebrew, CJK and emoji fonts.</summary>
internal static class LayoutFonts
{
    public static FontLocation Location(string file, string family) =>
        new(TestFonts.Font(file), FontFile.Load(TestFonts.Font(file)).Faces[0].PostScriptName, family);

    public static FontLocation Synthetic(string file, string family) =>
        new(System.IO.Path.Combine(SyntheticTests.Directory, file), FontFile.Load(System.IO.Path.Combine(SyntheticTests.Directory, file)).Faces[0].PostScriptName, family);

    public static FontLibrary Library { get; } = new(Source());

    public static TextStyle Style(float size = 16, string language = "", params string[] families) =>
        new(new FontDescription(families), size, language);

    public static TestFontSource Source()
    {
        var notoSans = Location("NotoSans-Subset.ttf", "Noto Sans");
        var arabic = Location("NotoSansArabic-Subset.ttf", "Noto Sans Arabic");
        var hebrew = Location("NotoSansHebrew-Subset.ttf", "Noto Sans Hebrew");
        var cjk = Location("NotoSansCJKsc-Subset.otf", "Noto Sans CJK SC");
        var emoji = Location("NotoColorEmoji-Subset.ttf", "Noto Color Emoji");
        var source = new TestFontSource { Default = notoSans };
        source.Add("Noto Sans", [notoSans]);
        source.Add("Noto Sans Arabic", [arabic]);
        source.Add("Noto Sans Hebrew", [hebrew]);
        source.Add("Noto Sans CJK SC", [cjk]);
        source.Add("Noto Color Emoji", [emoji]);
        source.Add("AatTest Trak", [Location("AatTest-Trak.ttf", "AatTest Trak")]);
        source.Add("AatTest Ltag", [Location("AatTest-MorxLtag.ttf", "AatTest Ltag")]);
        source.Add("Cis Match Variable", [Synthetic("match-variable.ttf", "Cis Match Variable")]);
        source.Fallback.AddRange([arabic, hebrew, cjk, emoji]);
        return source;
    }

    /// <summary>A layout as text: each line, its runs, and their glyphs, to two decimals.</summary>
    /// <param name="byCluster">
    /// Whether to give each cluster's glyphs as a set, with the cluster's place and advance, rather than each glyph's
    /// place. A cluster's glyphs can come in either order: in a left-to-right run of a right-to-left script, HarfBuzz
    /// shapes the text reversed unless it holds digits and no letters, so the base and the zero-width ZWJ of "(ZWJ" swap
    /// places between "(ZWJ" shaped alone and "(ZWJ123" (both drawing the same).
    /// </param>
    public static string Dump(TextLayout layout, bool byCluster = false)
    {
        var builder = new StringBuilder();
        var glyphs = layout.Glyphs;
        var clusters = layout.GlyphClusters;
        var advances = layout.GlyphAdvances;
        foreach (var line in layout.Lines)
        {
            builder.Append(CultureInfo.InvariantCulture,
                $"line {line.Start}-{line.End} top {line.Top:0.##} baseline {line.Baseline:0.##} height {line.Height:0.##} left {line.Left:0.##} width {line.Width:0.##} level {line.ParagraphLevel}\n");
            foreach (var run in layout.Runs.Slice(line.RunStart, line.RunCount))
            {
                builder.Append(CultureInfo.InvariantCulture,
                    $"  run {run.Start}-{run.End} level {run.BidiLevel} {run.Typeface?.Face.PostScriptName ?? "-"} {run.FontSize} x {run.X:0.##} width {run.Width:0.##}:");
                var end = run.GlyphStart + run.GlyphCount;
                var pen = 0f;
                for (var g = run.GlyphStart; g < end;)
                {
                    if (!byCluster)
                    {
                        builder.Append(CultureInfo.InvariantCulture, $" {glyphs[g].GlyphId}@{glyphs[g].X:0.##}");
                        if (glyphs[g].Y != 0) builder.Append(CultureInfo.InvariantCulture, $",{glyphs[g].Y:0.##}");
                        builder.Append(CultureInfo.InvariantCulture, $"[{clusters[g]}]");
                        g++;
                        continue;
                    }
                    var next = g;
                    var advance = 0f;
                    var ids = new List<string>();
                    for (; next < end && clusters[next] == clusters[g]; next++)
                    {
                        advance += advances[next];
                        ids.Add(string.Create(CultureInfo.InvariantCulture, $"{glyphs[next].GlyphId},{glyphs[next].Y:0.##}"));
                    }
                    ids.Sort(StringComparer.Ordinal);
                    builder.Append(CultureInfo.InvariantCulture, $" [{clusters[g]}]@{pen:0.##}+{advance:0.##}:{string.Join('|', ids)}");
                    pen += advance;
                    g = next;
                }
                builder.Append('\n');
            }
        }
        return builder.ToString();
    }
}
