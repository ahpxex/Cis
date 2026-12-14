using Cis.Generators.OpenType;
using Cis.Generators.OpenType.Layout;

namespace Cis.Generators.Tests;

/// <summary>
/// The feature compiler makes the layout tables fontTools' feaLib made for the committed test fonts, byte for byte.
/// </summary>
public class FeatureCompilerTests
{
    private const string FontDirectory = "tests/Cis.Testing/Fonts/";

    private static readonly GlyphMap s_aatGlyphs = new(AatTestFonts.Glyphs);

    [Fact]
    public void The_AAT_base_fonts_GDEF_is_feaLibs()
    {
        var name = AatTestFonts.KernFonts().First(f => !f.Gpos).Name;
        var tables = FeatureCompiler.Compile(AatTestFonts.GdefFea, s_aatGlyphs, ["GSUB", "GPOS", "GDEF"]);
        Assert.Null(tables["GSUB"]);
        Assert.Null(tables["GPOS"]);
        AssertTable(name, "GDEF", tables["GDEF"], s_aatGlyphs);
    }

    [Fact]
    public void The_AAT_base_fonts_GPOS_is_feaLibs()
    {
        var name = AatTestFonts.KernFonts().First(f => f.Gpos).Name;
        var tables = FeatureCompiler.Compile(AatTestFonts.GposFea, s_aatGlyphs, ["GSUB", "GPOS", "GDEF"]);
        Assert.Null(tables["GSUB"]);
        AssertTable(name, "GPOS", tables["GPOS"], s_aatGlyphs);
        AssertTable(name, "GDEF", tables["GDEF"], s_aatGlyphs);
    }

    [Fact]
    public void The_AAT_GSUB_is_feaLibs()
    {
        var name = AatTestFonts.KerxFonts().First(f => f.Gsub).Name;
        var tables = FeatureCompiler.Compile(AatTestFonts.GsubFea, s_aatGlyphs, ["GSUB"]);
        AssertTable(name, "GSUB", tables["GSUB"], s_aatGlyphs);
    }

    [Fact]
    public void The_AAT_morx_GSUB_is_feaLibs()
    {
        var name = AatTestFonts.MorxFonts().First(f => f.Gsub && f.Pad is null).Name;
        var tables = FeatureCompiler.Compile(AatTestFonts.MorxGsubFea, s_aatGlyphs, ["GSUB"]);
        AssertTable(name, "GSUB", tables["GSUB"], s_aatGlyphs);
    }

    [Fact]
    public void The_AAT_GDEF_fonts_tables_are_feaLibs()
    {
        var name = AatTestFonts.GdefFonts().First(f => f.Pad is null).Name;
        var tables = FeatureCompiler.Compile(AatTestFonts.GdefXMarkFea, s_aatGlyphs, ["GDEF", "GSUB"]);
        AssertTable(name, "GSUB", tables["GSUB"], s_aatGlyphs);
        AssertTable(name, "GDEF", tables["GDEF"], s_aatGlyphs);
    }

    private static void AssertTable(string name, string tag, LayoutTable? table, GlyphMap glyphs)
    {
        Assert.True(table is not null, $"no {tag} was made for {name}");
        var expected = Sfnt.Read(Sources.InRepository(FontDirectory + name)).Table(tag) ?? throw new Xunit.Sdk.XunitException($"{name} has no {tag}");
        var actual = table.Compile(glyphs);
        var first = 0;
        while (first < actual.Length && first < expected.Length && actual[first] == expected[first]) first++;
        Assert.True(
            actual.Length == expected.Length && first == actual.Length,
            $"{name}'s {tag} ({expected.Length} bytes) and the one compiled ({actual.Length} bytes) differ from byte {first}");
    }
}
