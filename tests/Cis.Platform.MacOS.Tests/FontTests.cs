namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// Font discovery through CoreText, checked against fonts every macOS install has. Nothing here depends on which
/// other fonts are installed.
/// </summary>
public class FontTests
{
    private const string Helvetica = "/System/Library/Fonts/Helvetica.ttc";

    private readonly MacSystemFonts _fonts = new();

    [Fact]
    public void A_family_is_found_by_its_name_in_any_case_or_by_a_localized_name()
    {
        var family = _fonts.GetFamily("helvetica");
        Assert.Contains(family, f => f.PostScriptName == "Helvetica");
        var bold = Assert.Single(family, f => f.PostScriptName == "Helvetica-Bold");
        Assert.Equal(Helvetica, bold.Path);
        Assert.Equal("Helvetica", bold.FamilyName);
        Assert.Empty(bold.Variations);
        Assert.All(family, f => Assert.Equal("Helvetica", f.FamilyName));

        // Hiragino Sans by its Japanese name; the faces still give the family's own name.
        var localized = _fonts.GetFamily("ヒラギノ角ゴシック");
        Assert.NotEmpty(localized);
        Assert.All(localized, f => Assert.Equal("Hiragino Sans", f.FamilyName));
        Assert.Equal(localized.Count, _fonts.GetFamily("Hiragino Sans").Count);

        Assert.Empty(_fonts.GetFamily("No Such Family Anywhere"));
        Assert.Empty(_fonts.GetFamily(""));
    }

    [Fact]
    public void Every_listed_face_names_an_existing_file()
    {
        var fonts = _fonts.GetFonts();
        Assert.Contains(fonts, f => f.PostScriptName == "Helvetica-Bold" && f.Path == Helvetica);
        Assert.All(fonts, f =>
        {
            Assert.True(System.IO.Path.IsPathFullyQualified(f.Path), f.Path);
            Assert.True(File.Exists(f.Path), f.Path);
            Assert.NotEmpty(f.PostScriptName);
            Assert.All(f.Variations, v => Assert.Equal(4, v.Tag.Length));
        });
    }

    [Fact]
    public void Named_instances_of_a_variable_font_carry_their_axis_values()
    {
        // Skia, a variable font macOS has shipped since the first variable fonts, lists its instances by name.
        var bold = Assert.Single(_fonts.GetFamily("Skia"), f => f.PostScriptName == "Skia-Regular_Bold");
        var weight = Assert.Single(bold.Variations, v => v.Tag == "wght");
        Assert.InRange(weight.Value, 1.9f, 2f);
        var lightCondensed = Assert.Single(_fonts.GetFamily("Skia"), f => f.PostScriptName == "Skia-Regular_Light-Condensed");
        Assert.Equal(["wdth", "wght"], lightCondensed.Variations.Select(v => v.Tag));
    }

    [Fact]
    public void The_interface_font_is_a_system_file_without_an_optical_size()
    {
        var font = _fonts.GetInterfaceFont();
        Assert.NotNull(font);
        Assert.True(File.Exists(font.Path), font.Path);
        Assert.StartsWith("/System/Library/Fonts/", font.Path, StringComparison.Ordinal);
        Assert.NotEmpty(font.PostScriptName);
        Assert.DoesNotContain(font.Variations, v => v.Tag == "opsz");
        Assert.True(font.IsImmutable);
    }

    [Fact]
    public void Only_files_on_a_read_only_volume_are_immutable()
    {
        Assert.True(MacSystemFonts.IsOnReadOnlyVolume(Helvetica));
        Assert.True(Assert.Single(_fonts.GetFamily("Helvetica"), f => f.PostScriptName == "Helvetica").IsImmutable);

        var temporary = System.IO.Path.GetTempFileName();
        try
        {
            Assert.False(MacSystemFonts.IsOnReadOnlyVolume(temporary));
        }
        finally
        {
            File.Delete(temporary);
        }
        Assert.False(MacSystemFonts.IsOnReadOnlyVolume("/no/such/file.ttf"));
    }

    [Fact]
    public void Fonts_can_be_listed_from_several_threads_at_once()
    {
        var expected = _fonts.GetFamily("Helvetica").Count;
        var counts = new int[4];
        Parallel.For(0, counts.Length, i => counts[i] = new MacSystemFonts().GetFamily("Helvetica").Count);
        Assert.All(counts, count => Assert.Equal(expected, count));
    }
}
