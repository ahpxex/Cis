using Cis.Generators.OpenType;

namespace Cis.Generators.Tests;

/// <summary>
/// Every font <see cref="SyntheticFonts"/> builds is the committed file, byte for byte, and every font in the directory
/// is one it builds or one of its <see cref="SyntheticFonts.Frozen"/> fonts.
/// </summary>
public class SyntheticFontsTests
{
    public static TheoryData<string> Fonts() => [.. SyntheticFonts.All().Select(f => f.Name)];

    [Theory]
    [MemberData(nameof(Fonts))]
    public void The_font_is_built_as_committed(string name)
    {
        var committed = File.ReadAllBytes(Sources.InRepository(SyntheticFonts.Directory + name));
        var bytes = SyntheticFonts.All().Single(f => f.Name == name).Build();
        if (!name.EndsWith(".ttc", StringComparison.Ordinal))
        {
            var font = Sfnt.Read(committed);
            var built = Sfnt.Read(bytes);
            Assert.Equal(font.Tables.Select(t => t.Tag), built.Tables.Select(t => t.Tag));
            foreach (var (tag, _, data) in font.Tables)
                Assert.True(data.AsSpan().SequenceEqual(built.Table(tag)), $"{name}: {tag} differs");
        }
        Assert.Equal(committed, bytes);
    }

    [Fact]
    public void Every_font_in_the_directory_is_built_or_kept_as_committed()
    {
        var files = Directory.GetFiles(Sources.InRepository(SyntheticFonts.Directory))
            .Select(Path.GetFileName)
            .Where(f => f!.EndsWith(".ttf", StringComparison.Ordinal) || f.EndsWith(".otf", StringComparison.Ordinal) || f.EndsWith(".ttc", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        var known = SyntheticFonts.All().Select(f => f.Name).Concat(SyntheticFonts.Frozen).Order(StringComparer.Ordinal);
        Assert.Equal(files, known);
    }
}
