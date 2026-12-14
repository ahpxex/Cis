using Cis.Generators.OpenType;

namespace Cis.Generators.Tests;

/// <summary>
/// <see cref="SfntWriter"/> lays out a font as fontTools saved the test fonts: each font fontTools wrote, taken apart
/// into its tables and written again, comes out byte for byte the same (table order, padding, directory, checksums).
/// </summary>
public class SfntWriterTests
{
    public static TheoryData<string> FontsToolsWrote { get; } =
        new(Directory.GetFiles(Sources.InRepository("tests/Cis.Testing/Fonts"))
            .Select(Path.GetFileName)
            .Where(n => n!.EndsWith(".ttf", StringComparison.Ordinal) && !n.EndsWith("-Subset.ttf", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)!);

    [Theory]
    [MemberData(nameof(FontsToolsWrote))]
    public void A_font_written_again_from_its_tables_is_unchanged(string name)
    {
        var file = File.ReadAllBytes(Sources.InRepository("tests/Cis.Testing/Fonts/" + name));
        var font = Sfnt.Read(file);
        Assert.Equal(file, SfntWriter.Write(font.Tables.Select(t => (t.Tag, t.Data)), font.Version));
    }
}
