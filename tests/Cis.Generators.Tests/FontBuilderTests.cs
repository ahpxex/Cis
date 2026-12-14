using Cis.Generators.OpenType;

namespace Cis.Generators.Tests;

/// <summary>
/// <see cref="FontBuilder"/> against fonts fontTools built: given the layout tables those fonts have, the files come
/// out byte for byte.
/// </summary>
public class FontBuilderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Indic_test_fonts_are_built_as_fontTools_built_them(bool old)
    {
        var committed = File.ReadAllBytes(Sources.InRepository("tests/Cis.Testing/Fonts/" + (old ? IndicTestFonts.Old : IndicTestFonts.New)));
        var font = Sfnt.Read(committed);
        var builder = IndicTestFonts.Builder(old);
        builder.SetTable("GSUB", font.Table("GSUB")!);
        var os2 = font.Table("OS/2")!;
        builder.MaxContext = os2[94] << 8 | os2[95];
        var built = Sfnt.Read(builder.Build());
        foreach (var (tag, _, data) in font.Tables)
            Assert.True(data.AsSpan().SequenceEqual(built.Table(tag)), tag + " differs");
        Assert.Equal(committed, builder.Build());
    }
}
