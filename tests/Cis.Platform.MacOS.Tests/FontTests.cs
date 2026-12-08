using System.Diagnostics;
using Cis.Text;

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
    public void The_interface_font_falls_back_on_real_files_ordered_by_language()
    {
        var font = _fonts.GetInterfaceFont()!;
        int First(IReadOnlyList<SystemFont> list, string family) => list.ToList().FindIndex(f => f.FamilyName.StartsWith(family, StringComparison.Ordinal));

        var chinese = _fonts.GetFallbackFonts(font, "zh-Hans");
        var japanese = _fonts.GetFallbackFonts(font, "ja");
        foreach (var list in new[] { chinese, japanese, _fonts.GetFallbackFonts(font, "") })
        {
            // Made from the face's file, not as CoreText's virtual system font, whose cascade has no files.
            Assert.True(list.Count > 10, $"{list.Count} fallback fonts");
            Assert.All(list, f =>
            {
                Assert.True(File.Exists(f.Path), f.Path);
                Assert.NotEqual("LastResort", f.PostScriptName);
            });
        }
        // Unified Han characters fall back by language: Chinese fonts first for Chinese, Japanese for Japanese.
        Assert.InRange(First(chinese, "PingFang SC"), 0, First(chinese, "Hiragino Sans") < 0 ? int.MaxValue : First(chinese, "Hiragino Sans") - 1);
        Assert.InRange(First(japanese, "Hiragino Sans"), 0, First(japanese, "PingFang") - 1);
        // Any face works, not only the interface font's.
        var helvetica = Assert.Single(_fonts.GetFamily("Helvetica"), f => f.PostScriptName == "Helvetica");
        Assert.Contains(_fonts.GetFallbackFonts(helvetica, "zh-Hans"), f => f.FamilyName == "PingFang SC");
    }

    [Fact]
    public void Only_files_on_the_read_only_system_volume_are_immutable()
    {
        Assert.True(MacSystemFonts.IsOnSystemVolume(Helvetica));
        Assert.True(Assert.Single(_fonts.GetFamily("Helvetica"), f => f.PostScriptName == "Helvetica").IsImmutable);

        var temporary = System.IO.Path.GetTempFileName();
        try
        {
            Assert.False(MacSystemFonts.IsOnSystemVolume(temporary));
        }
        finally
        {
            File.Delete(temporary);
        }
        Assert.False(MacSystemFonts.IsOnSystemVolume("/no/such/file.ttf"));
    }

    [Fact]
    public void Files_System_Integrity_Protection_guards_on_the_data_volume_are_immutable_too()
    {
        // Where macOS keeps the fonts it downloads as assets: restricted, on the data volume.
        const string Assets = "/System/Library/AssetsV2";
        Assert.True(MacSystemFonts.IsSystemProtected(Assets));
        Assert.False(MacSystemFonts.IsOnSystemVolume(Assets));
        Assert.True(MacSystemFonts.IsImmutable(Assets));
        // The sealed volume's files carry no such flag, and needn't.
        Assert.False(MacSystemFonts.IsSystemProtected(Helvetica));
        Assert.True(MacSystemFonts.IsImmutable(Helvetica));

        var temporary = System.IO.Path.GetTempFileName();
        try
        {
            Assert.False(MacSystemFonts.IsSystemProtected(temporary));
            Assert.False(MacSystemFonts.IsImmutable(temporary));
        }
        finally
        {
            File.Delete(temporary);
        }
        Assert.False(MacSystemFonts.IsSystemProtected("/no/such/file.ttf"));

        // PingFang, the CJK fallback, is such an asset where the system downloaded it: it is mapped, not copied.
        foreach (var font in _fonts.GetFamily("PingFang SC").Where(f => f.Path.StartsWith(Assets, StringComparison.Ordinal)))
        {
            Assert.True(font.IsImmutable, font.Path);
        }
    }

    /// <summary>
    /// The text engine reads every face the system lists: each loads (files on the read-only system volume mapped,
    /// others read) and answers for a glyph at its instance, or is reported malformed. How each face was found is
    /// checked too: a named instance must have the axis values CoreText reports for it, and no system font may be
    /// found only by guessing from its family in a collection. Faces that fail are listed in the test output.
    /// </summary>
    [Fact]
    public void Every_installed_face_loads_as_the_face_the_system_names()
    {
        var fonts = _fonts.GetFonts();
        var failures = new List<string>();
        var guesses = new List<string>();
        var found = new Dictionary<string, int>();
        var stopwatch = Stopwatch.StartNew();
        foreach (var file in fonts.GroupBy(f => f.Path))
        {
            var data = file.First().IsImmutable ? default : File.ReadAllBytes(file.Key);
            var isCollection = IsCollection(file.Key);
            foreach (var font in file)
            {
                try
                {
                    var face = font.IsImmutable
                        ? FontFile.LoadFace(font.Path, font.PostScriptName, font.FamilyName, mapped: true)
                        : FontFile.LoadFace(data, font.PostScriptName, font.FamilyName);
                    var how = Found(face, font, isCollection);
                    found[how] = found.GetValueOrDefault(how) + 1;
                    if (how == "family") guesses.Add(font.ToString());
                    Draw(face, font);
                }
                catch (InvalidFontException ex)
                {
                    failures.Add($"{font}: {ex.Message}");
                }
            }
        }
        var output = TestContext.Current.TestOutputHelper;
        output?.WriteLine($"{fonts.Count - failures.Count} of {fonts.Count} faces loaded in {stopwatch.ElapsedMilliseconds} ms, found by "
            + string.Join(", ", found.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}: {p.Value}")) + ".");
        foreach (var failure in failures) output?.WriteLine(failure);
        foreach (var guess in guesses) output?.WriteLine($"Found by family only: {guess}");

        // Every face of the fonts macOS ships in /System/Library/Fonts is one the engine reads, except bitmap-only
        // fonts (embedded bitmaps are not drawn, so loading one would map characters to glyphs that draw nothing).
        Assert.All(failures.Where(f => f.Contains("(/System/Library/Fonts/", StringComparison.Ordinal)),
            f => Assert.EndsWith(": The font has only embedded bitmaps (bhed), which are not supported.", f, StringComparison.Ordinal));
        Assert.DoesNotContain(guesses, g => g.Contains("(/System/Library/", StringComparison.Ordinal));
    }

    [Fact]
    public void The_interface_font_loads_by_its_own_name_and_draws()
    {
        var font = _fonts.GetInterfaceFont()!;
        var face = FontFile.LoadFace(font.Path, font.PostScriptName, font.FamilyName, font.IsImmutable);
        Assert.Equal(font.PostScriptName, face.PostScriptName);
        var typeface = new Typeface(face, [.. font.Variations]);
        Assert.True(face.TryGetGlyph('A', out var glyph));
        Assert.False(typeface.GetGlyphBounds(glyph).IsEmpty);
        Assert.True(typeface.GetAdvanceWidth(glyph) > 0);
    }

    /// <summary>
    /// How <see cref="FontFile.LoadFace(string, string, string?, bool)"/> found the face: by its own name, by a named
    /// instance (whose axis values must be the ones CoreText reports), as the only face, or by family.
    /// </summary>
    private static string Found(FontFace face, SystemFont font, bool isCollection)
    {
        if (face.PostScriptName == font.PostScriptName) return "name";
        if (face.NamedInstances.FirstOrDefault(i => i.PostScriptName == font.PostScriptName) is { } instance)
        {
            foreach (var reported in font.Variations)
            {
                var value = Assert.Single(instance.Variations, v => v.Tag == reported.Tag).Value;
                Assert.True(MathF.Abs(value - reported.Value) <= 0.01f, $"{font}: {reported.Tag} is {value} in the font and {reported.Value} in CoreText.");
            }
            return "instance";
        }
        return isCollection ? "family" : "only face";
    }

    private static void Draw(FontFace face, SystemFont font)
    {
        var typeface = new Typeface(face, [.. font.Variations]);
        Assert.True(float.IsFinite(typeface.Metrics.Ascent));
        if (face.TryGetGlyph('A', out var glyph) || face.TryGetGlyph(0x6C38, out glyph))
        {
            _ = typeface.GetGlyphBounds(glyph);
            _ = typeface.GetAdvanceWidth(glyph);
        }
    }

    private static bool IsCollection(string path)
    {
        Span<byte> tag = stackalloc byte[4];
        using var stream = File.OpenRead(path);
        return stream.Read(tag) == 4 && tag.SequenceEqual("ttcf"u8);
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
