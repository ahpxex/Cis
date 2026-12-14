using Cis.Generators.OpenType;

namespace Cis.Generators.Tests;

/// <summary>
/// Every font <see cref="ShapingFonts"/> builds is the committed file, byte for byte: the fonts fontTools first built
/// come out of the C# generators unchanged.
/// </summary>
public class ShapingFontsTests
{
    public static TheoryData<string> Fonts() => [.. ShapingFonts.All().Select(f => f.Name)];

    [Theory]
    [MemberData(nameof(Fonts))]
    public void The_font_is_built_as_committed(string name)
    {
        var committed = File.ReadAllBytes(Sources.InRepository(ShapingFonts.Directory + name));
        var bytes = ShapingFonts.All().Single(f => f.Name == name).Build();
        var font = Sfnt.Read(committed);
        var built = Sfnt.Read(bytes);
        Assert.Equal(font.Tables.Select(t => t.Tag), built.Tables.Select(t => t.Tag));
        foreach (var (tag, _, data) in font.Tables)
            Assert.True(data.AsSpan().SequenceEqual(built.Table(tag)), $"{name}: {tag} differs");
        Assert.Equal(committed, bytes);
    }
}
