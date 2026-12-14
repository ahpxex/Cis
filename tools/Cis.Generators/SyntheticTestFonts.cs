using System.Buffers.Binary;
using Cis.Generators.OpenType;
using Cis.Generators.OpenType.Layout;

namespace Cis.Generators;

/// <summary>
/// The shaping test fonts made from Noto subsets in <c>tests/Cis.Testing/Fonts</c>: NotoSans-Synthetic.ttf is
/// NotoSans-Subset.ttf with its layout tables compiled from <c>synthetic.fea</c> in place of its own;
/// NotoSansArabic-Synthetic.ttf and NotoSansMyanmar-Synthetic.ttf replace only the GSUB of their subsets, from
/// <c>synthetic-arabic.fea</c> and <c>synthetic-myanmar.fea</c> (in <c>tests/Cis.Text.Tests/Shaping</c>); and
/// NotoSansThai-Pua.ttf is NotoSansThai-Subset.ttf without GSUB and with the private-use characters of
/// <see cref="s_thaiPua"/>.
/// </summary>
/// <remarks>
/// They were first made by loading the subset with fontTools 4.63, changing it and saving it, which rewrites only the
/// tables it changed: the other tables keep their bytes here, the changed ones are compiled as fontTools compiles them,
/// and the file is laid out by <see cref="SfntWriter"/> as fontTools saves one.
/// </remarks>
internal static class SyntheticTestFonts
{
    private const string FeatureFiles = "tests/Cis.Text.Tests/Shaping/";

    // The private-use characters NotoSansThai-Pua.ttf maps, for the Thai shaper's fallback to them, with the letters
    // whose glyphs it maps them to so that each shows: Windows' for shifting marks down and left, the Mac's for shifting
    // them down-left and for consonants without descenders (whose Windows code points it leaves out, as old Mac fonts
    // do).
    private static readonly (int Character, char Letter)[] s_thaiPua =
    [
        (0xF70A, 'A'), (0xF70B, 'B'), (0xF70C, 'C'), (0xF70D, 'D'), (0xF70E, 'E'), (0xF718, 'F'), (0xF719, 'G'), (0xF71A, 'H'), // down
        (0xF713, 'I'), (0xF714, 'J'), (0xF715, 'K'), (0xF716, 'L'), (0xF717, 'M'), (0xF710, 'N'), (0xF701, 'O'), (0xF702, 'P'), // left
        (0xF703, 'Q'), (0xF704, 'R'), (0xF712, 'S'), (0xF711, 'T'),
        (0xF88C, 'a'), (0xF88F, 'b'), (0xF892, 'c'), (0xF895, 'd'), (0xF898, 'e'), // down-left, Mac
        (0xF89A, 'f'), (0xF89E, 'g'), // without descender, Mac
    ];

    public static IEnumerable<(string Name, Func<byte[]> Build)> Fonts() =>
    [
        (ShapingCases.Synthetic, () => Compile("NotoSans-Subset.ttf", "synthetic.fea", ["GSUB", "GPOS", "GDEF"])),
        (ShapingCases.SyntheticArabic, () => Compile("NotoSansArabic-Subset.ttf", "synthetic-arabic.fea", ["GSUB"])),
        (ShapingCases.SyntheticMyanmar, () => Compile("NotoSansMyanmar-Subset.ttf", "synthetic-myanmar.fea", ["GSUB"])),
        (ShapingCases.ThaiPua, ThaiPua),
    ];

    /// <summary>
    /// <paramref name="source"/> with <paramref name="tables"/> compiled from <paramref name="featureFile"/>, as
    /// <c>addOpenTypeFeatures</c> compiles them onto the font with those tables deleted, GPOS 7 written for context
    /// positioning without backtrack or look ahead: a table the file makes nothing for is left out, and OS/2's
    /// usMaxContext is that of the GSUB and GPOS the font ends up with.
    /// </summary>
    private static byte[] Compile(string source, string featureFile, string[] tables)
    {
        var font = Sfnt.Read(Sources.InRepository(ShapingFonts.Directory + source));
        var glyphs = new GlyphMap(font.GlyphOrder());
        var fea = File.ReadAllText(Sources.InRepository(FeatureFiles + featureFile));
        var compiled = FeatureCompiler.Compile(fea, glyphs, tables, writeGpos7: true);
        var result = font.Tables.Where(t => !tables.Contains(t.Tag)).ToDictionary(t => t.Tag, t => t.Data, StringComparer.Ordinal);
        foreach (var (tag, table) in compiled)
        {
            if (table is not null) result[tag] = table.Compile(glyphs);
        }
        if ((result.ContainsKey("GSUB") || result.ContainsKey("GPOS")) && result.TryGetValue("OS/2", out var os2))
        {
            if (BinaryPrimitives.ReadUInt16BigEndian(os2) < 2) throw new GeneratorException($"{source}'s OS/2 is older than version 2, without usMaxContext");
            os2 = (byte[])os2.Clone();
            BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(94), (ushort)MaxContext.Of(result.GetValueOrDefault("GSUB"), result.GetValueOrDefault("GPOS")));
            result["OS/2"] = os2;
        }
        return SfntWriter.Write(result.Select(p => (p.Key, p.Value)), font.Version);
    }

    /// <summary>
    /// NotoSansThai-Subset.ttf without GSUB, so that the shaper falls back to the private-use glyphs, and with every
    /// Unicode subtable of its cmap mapping the characters of <see cref="s_thaiPua"/> as well, each to the glyph its
    /// letter has in the best subtable.
    /// </summary>
    private static byte[] ThaiPua()
    {
        var font = Sfnt.Read(Sources.InRepository(ShapingFonts.Directory + "NotoSansThai-Subset.ttf"));
        var best = font.BestCmapGlyphs();
        var subtables = new List<(int Platform, int Encoding, byte[] Data)>();
        foreach (var (platform, encoding, offset) in font.CmapSubtables())
        {
            if (platform != 0 && !(platform == 3 && encoding is 0 or 1 or 10)) throw new GeneratorException("a cmap subtable that isn't Unicode, which is kept as it is");
            var map = new Dictionary<int, int>(font.CmapSubtable(offset));
            foreach (var (character, letter) in s_thaiPua) map[character] = best[letter];
            subtables.Add((platform, encoding, FontBuilder.CmapFormat4(map)));
        }
        var result = font.Tables.Where(t => t.Tag != "GSUB").ToDictionary(t => t.Tag, t => t.Data, StringComparer.Ordinal);
        result["cmap"] = FontBuilder.CmapTable(subtables);
        return SfntWriter.Write(result.Select(p => (p.Key, p.Value)), font.Version);
    }
}
