using System.Diagnostics;
using Cis.Text;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// Font discovery through DirectWrite's system font set, checked against fonts every Windows 10 and 11 install has
/// (Segoe UI, Arial, Bahnschrift). Nothing here depends on which other fonts are installed: the East Asian fonts are
/// checked where they are, as Windows Server may leave them out.
/// </summary>
public class FontTests
{
    private static readonly string s_fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
    private static readonly string[] s_languages = ["", "zh-Hans", "zh-TW", "ja", "ko", "en-US"];

    private readonly WinSystemFonts _fonts = new();

    [Fact]
    public void A_family_is_found_by_its_name_in_any_case_or_by_a_localized_name()
    {
        var family = _fonts.GetFamily("segoe ui");
        Assert.Contains(family, f => f.PostScriptName == "SegoeUI");
        var bold = Assert.Single(family, f => f.PostScriptName == "SegoeUI-Bold");
        Assert.Equal(System.IO.Path.Combine(s_fonts, "segoeuib.ttf"), bold.Path, ignoreCase: true);
        Assert.Empty(bold.Variations);
        // Every weight is in the typographic family, which the faces give as theirs.
        Assert.All(family, f => Assert.Equal("Segoe UI", f.FamilyName));
        Assert.Contains(family, f => f.PostScriptName == "SegoeUI-Semibold");

        // The family GDI knows Segoe UI Semibold by finds just its faces, which still give the typographic family.
        var semibold = _fonts.GetFamily("Segoe UI Semibold");
        Assert.Equal(["SegoeUI-Semibold", "SegoeUI-SemiboldItalic"], semibold.Select(f => f.PostScriptName).Order(StringComparer.Ordinal));
        Assert.All(semibold, f => Assert.Equal("Segoe UI", f.FamilyName));

        // Microsoft YaHei by its Chinese name, where it is installed.
        var yaHei = _fonts.GetFamily("Microsoft YaHei");
        Assert.Equal(yaHei.Select(f => f.PostScriptName), _fonts.GetFamily("微软雅黑").Select(f => f.PostScriptName));

        Assert.Empty(_fonts.GetFamily("No Such Family Anywhere"));
        Assert.Empty(_fonts.GetFamily(""));
    }

    [Fact]
    public void Every_listed_face_names_an_existing_file_and_is_found_by_its_family()
    {
        var fonts = _fonts.GetFonts();
        Assert.Contains(fonts, f => f.PostScriptName == "ArialMT" && f.FamilyName == "Arial");
        Assert.All(fonts, f =>
        {
            Assert.True(System.IO.Path.IsPathFullyQualified(f.Path), f.Path);
            Assert.True(File.Exists(f.Path), f.Path);
            Assert.NotEmpty(f.PostScriptName);
            Assert.NotEmpty(f.FamilyName);
            Assert.All(f.Variations, v => Assert.Equal(4, v.Tag.Length));
        });
        // Layout looks fallback fonts up by the family they give, so each face is in the family it names.
        foreach (var family in fonts.GroupBy(f => f.FamilyName, StringComparer.OrdinalIgnoreCase))
        {
            var found = _fonts.GetFamily(family.Key);
            Assert.All(family, f => Assert.Contains(found, g => g.PostScriptName == f.PostScriptName && g.Path.Equals(f.Path, StringComparison.OrdinalIgnoreCase)));
        }
    }

    [Fact]
    public void Only_named_instances_of_variable_fonts_carry_axis_values()
    {
        // Bahnschrift, a variable font every Windows 10 and 11 has, lists its instances by name.
        var family = _fonts.GetFamily("Bahnschrift");
        var instance = Assert.Single(family, f => f.PostScriptName == "Bahnschrift-Bold-SemiCondensed");
        Assert.Equal(["wdth", "wght"], instance.Variations.Select(v => v.Tag));
        Assert.Equal(87.5f, instance.Variations[0].Value);
        Assert.Equal(700f, instance.Variations[1].Value);
        // The instance at the defaults has none, nor has a static font, though DirectWrite gives every face values
        // on the axes it models every font with.
        Assert.Empty(Assert.Single(family, f => f.PostScriptName == "Bahnschrift").Variations);
        Assert.All(_fonts.GetFamily("Arial"), f => Assert.Empty(f.Variations));
    }

    [Fact]
    public void The_interface_font_is_a_system_file_without_an_optical_size()
    {
        var font = _fonts.GetInterfaceFont();
        Assert.NotNull(font);
        Assert.True(File.Exists(font.Path), font.Path);
        Assert.StartsWith(s_fonts, font.Path, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(font.PostScriptName);
        Assert.DoesNotContain(font.Variations, v => v.Tag == "opsz");
        Assert.True(font.IsImmutable);
        // At the regular weight and upright.
        Assert.Contains(_fonts.GetFamily(font.FamilyName), f => f.PostScriptName == font.PostScriptName);
        Assert.DoesNotContain("Italic", font.PostScriptName, StringComparison.Ordinal);
        Assert.DoesNotContain("Bold", font.PostScriptName, StringComparison.Ordinal);
    }

    [Fact]
    public void The_interface_font_falls_back_on_installed_files_with_Han_ordered_by_language()
    {
        var font = _fonts.GetInterfaceFont()!;
        int First(IReadOnlyList<SystemFont> list, string family) => list.ToList().FindIndex(f => f.FamilyName == family);
        void Before(IReadOnlyList<SystemFont> list, string first, string second)
        {
            if (_fonts.GetFamily(first).Count == 0 || _fonts.GetFamily(second).Count == 0) return;
            Assert.InRange(First(list, first), 0, First(list, second) - 1);
        }

        var lists = s_languages.ToDictionary(l => l, l => _fonts.GetFallbackFonts(font, l));
        foreach (var list in lists.Values)
        {
            Assert.True(list.Count > 5, $"{list.Count} fallback fonts");
            Assert.All(list, f => Assert.True(File.Exists(f.Path), f.Path));
            Assert.DoesNotContain(list, f => f.FamilyName == font.FamilyName);
            Assert.Equal(list.Count, list.Select(f => f.FamilyName).Distinct().Count());
            Assert.Contains(list, f => f.FamilyName == "Segoe UI Emoji");
        }
        Before(lists["zh-Hans"], "Microsoft YaHei UI", "Yu Gothic UI");
        Before(lists["zh-TW"], "Microsoft JhengHei UI", "Microsoft YaHei UI");
        Before(lists["ja"], "Yu Gothic UI", "Microsoft YaHei UI");
        Before(lists["ko"], "Malgun Gothic", "Microsoft YaHei UI");
        Before(lists["en-US"], "Microsoft YaHei UI", "Yu Gothic UI");
    }

    [Fact]
    public void Fallback_faces_suit_the_style_of_the_font()
    {
        var bold = Assert.Single(_fonts.GetFamily("Segoe UI"), f => f.PostScriptName == "SegoeUI-Bold");
        var light = Assert.Single(_fonts.GetFamily("Segoe UI"), f => f.PostScriptName == "SegoeUI-Light");
        if (_fonts.GetFamily("Microsoft YaHei UI").Count == 0) return;
        Assert.Equal("MicrosoftYaHeiUI-Bold", Assert.Single(_fonts.GetFallbackFonts(bold, "zh-Hans"), f => f.FamilyName == "Microsoft YaHei UI").PostScriptName);
        Assert.Equal("MicrosoftYaHeiUILight", Assert.Single(_fonts.GetFallbackFonts(light, "zh-Hans"), f => f.FamilyName == "Microsoft YaHei UI").PostScriptName);
    }

    [Theory]
    [InlineData("zh-Hans", "Microsoft YaHei UI")]
    [InlineData("zh-CN", "Microsoft YaHei UI")]
    [InlineData("zh", "Microsoft YaHei UI")]
    [InlineData("zh-Hans-HK", "Microsoft YaHei UI")]
    [InlineData("zh-Hant", "Microsoft JhengHei UI")]
    [InlineData("zh-TW", "Microsoft JhengHei UI")]
    [InlineData("zh-HK", "Microsoft JhengHei UI")]
    [InlineData("zh_MO", "Microsoft JhengHei UI")]
    [InlineData("ja-JP", "Yu Gothic UI")]
    [InlineData("KO", "Malgun Gothic")]
    [InlineData("en", "Microsoft YaHei UI")]
    public void The_language_puts_its_Han_family_first_and_keeps_the_others(string language, string first)
    {
        var families = WinSystemFonts.HanFamilies(language);
        Assert.Equal(first, families[0]);
        Assert.Equal(
            ["Malgun Gothic", "Meiryo UI", "Microsoft JhengHei UI", "Microsoft YaHei UI", "Yu Gothic UI"],
            families.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_face_nearest_the_style_is_chosen()
    {
        static WinSystemFonts.Face Face(string name, int weight, int stretch = 5, int style = 0) =>
            new(new SystemFont(@"C:\f.ttf", name, "F"), weight, stretch, style);
        WinSystemFonts.Face[] faces = [Face("Light", 300), Face("Regular", 400), Face("Medium", 500), Face("Bold", 700), Face("Italic", 400, style: 2), Face("Narrow", 400, stretch: 3)];
        string Pick(int weight, int stretch = 5, int style = 0) => WinSystemFonts.Closest(faces, weight, stretch, style)!.Font.PostScriptName;

        Assert.Equal("Regular", Pick(400));
        Assert.Equal("Bold", Pick(700));
        Assert.Equal("Bold", Pick(800));
        // Equally near: the lighter for normal weights, the heavier for bold ones.
        Assert.Equal("Light", Pick(350));
        Assert.Equal("Bold", Pick(600));
        Assert.Equal("Italic", Pick(700, style: 2));
        // Oblique takes italic before upright.
        Assert.Equal("Italic", Pick(400, style: 1));
        Assert.Equal("Narrow", Pick(400, stretch: 2));
        Assert.Null(WinSystemFonts.Closest([], 400, 5, 0));
    }

    [Fact]
    public void Only_system_files_TrustedInstaller_owns_are_immutable()
    {
        var segoe = System.IO.Path.Combine(s_fonts, "segoeui.ttf");
        Assert.Equal(WinSystemFonts.TrustedInstaller, WinSystemFonts.Owner(segoe));
        Assert.True(WinSystemFonts.IsImmutable(segoe));
        // Spelled another way, the same file.
        Assert.True(WinSystemFonts.IsImmutable(segoe.ToUpperInvariant().Replace(@"\FONTS\", @"\Fonts\..\FONTS\", StringComparison.Ordinal)));
        Assert.True(Assert.Single(_fonts.GetFamily("Segoe UI"), f => f.PostScriptName == "SegoeUI").IsImmutable);

        var temporary = System.IO.Path.GetTempFileName();
        try
        {
            Assert.NotNull(WinSystemFonts.Owner(temporary));
            Assert.NotEqual(WinSystemFonts.TrustedInstaller, WinSystemFonts.Owner(temporary));
            Assert.False(WinSystemFonts.IsImmutable(temporary));
        }
        finally
        {
            File.Delete(temporary);
        }
        // A file TrustedInstaller owns outside the fonts folder doesn't count, nor does one that isn't there.
        Assert.False(WinSystemFonts.IsImmutable(System.IO.Path.Combine(Environment.SystemDirectory, "dwrite.dll")));
        Assert.False(WinSystemFonts.IsImmutable(System.IO.Path.Combine(s_fonts, "no such font.ttf")));
        Assert.Null(WinSystemFonts.Owner(System.IO.Path.Combine(s_fonts, "no such font.ttf")));
    }

    [Fact]
    public void Axis_tags_are_read_with_the_first_letter_in_the_low_byte()
    {
        Assert.Equal("wght", WinSystemFonts.TagName('w' | ((uint)'g' << 8) | ((uint)'h' << 16) | ((uint)'t' << 24)));
    }

    /// <summary>
    /// The text engine reads every face the system lists: each loads (files TrustedInstaller owns mapped, others
    /// read) and answers for a glyph at its instance, or is reported malformed. How each face was found is checked
    /// too: a named instance must have the axis values DirectWrite reports for it, and no font in the system's
    /// fonts folder may be found only by guessing from its family in a collection. Faces that fail are listed in the
    /// test output.
    /// </summary>
    [Fact]
    public void Every_installed_face_loads_as_the_face_the_system_names()
    {
        var fonts = _fonts.GetFonts();
        var failures = new List<string>();
        var guesses = new List<string>();
        var found = new Dictionary<string, int>();
        var stopwatch = Stopwatch.StartNew();
        foreach (var file in fonts.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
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

        Assert.DoesNotContain(failures, f => f.Contains($"({s_fonts}", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(guesses, g => g.Contains($"({s_fonts}", StringComparison.OrdinalIgnoreCase));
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
    /// instance, as the only face, or by family. A face with axis values must be one of its font's named instances,
    /// at the values DirectWrite reports: found by its name where the font names it, else by the values, as
    /// DirectWrite makes up names for instances the font gives none ("Bahnschrift-Bold-SemiCondensed").
    /// </summary>
    private static string Found(FontFace face, SystemFont font, bool isCollection)
    {
        if (font.Variations.Count > 0)
        {
            var instance = face.NamedInstances.FirstOrDefault(i => i.PostScriptName == font.PostScriptName)
                ?? face.NamedInstances.FirstOrDefault(i => IsAt(i, font));
            Assert.True(instance is not null && IsAt(instance, font), $"{font}: no named instance of the font has the axis values DirectWrite reports.");
            if (face.PostScriptName != font.PostScriptName && instance.PostScriptName == font.PostScriptName) return "instance";
        }
        if (face.PostScriptName == font.PostScriptName) return "name";
        return isCollection ? "family" : "only face";
    }

    /// <summary>Whether the instance has each value DirectWrite reports for the face.</summary>
    private static bool IsAt(NamedInstance instance, SystemFont font) =>
        font.Variations.All(reported => instance.Variations.Any(v => v.Tag == reported.Tag && MathF.Abs(v.Value - reported.Value) <= 0.01f));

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
        var expected = _fonts.GetFamily("Segoe UI").Count;
        var counts = new int[4];
        Parallel.For(0, counts.Length, i => counts[i] = new WinSystemFonts().GetFamily("Segoe UI").Count);
        Assert.All(counts, count => Assert.Equal(expected, count));
    }
}
