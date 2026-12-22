using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using Cis.Text;
using Bitmap = Cis.Graphics.Bitmap;
using CompositeMode = Cis.Graphics.CompositeMode;
using FontVariation = Cis.Graphics.FontVariation;
using GlyphColor = Cis.Graphics.GlyphColor;
using GradientExtend = Cis.Graphics.GradientExtend;
using GradientStop = Cis.Graphics.GradientStop;
using IColorGlyphSink = Cis.Graphics.IColorGlyphSink;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Font discovery through fontconfig, checked against fonts every desktop Linux has (DejaVu, which fontconfig's own
/// configuration names first for sans-serif where nothing else is preferred) and, where installed, fonts that show
/// what the others don't: Noto Sans CJK (a collection, ordered by language), Inter Variable (named instances),
/// WenQuanYi Micro Hei (Chinese family names), Noto Color Emoji (color bitmaps only) and URW's Type 1 fonts. The CI job
/// installs all of them, so nothing is skipped there; on another machine a test that needs a font it lacks says so.
/// </summary>
public class FontTests
{
    private readonly LinuxSystemFonts _fonts = new();

    [Fact]
    public void A_family_is_found_by_any_of_its_names_in_any_case()
    {
        var family = _fonts.GetFamily("dejavu sans");
        var bold = Assert.Single(family, f => f.PostScriptName == "DejaVuSans-Bold");
        Assert.EndsWith("/DejaVuSans-Bold.ttf", bold.Path, StringComparison.Ordinal);
        Assert.Empty(bold.Variations);
        Assert.Contains(family, f => f.PostScriptName == "DejaVuSans");
        Assert.All(family, f => Assert.Equal("DejaVu Sans", f.FamilyName));
        // DejaVu Sans Mono is a family of its own.
        Assert.DoesNotContain(family, f => f.PostScriptName.StartsWith("DejaVuSansMono", StringComparison.Ordinal));

        Assert.Empty(_fonts.GetFamily("No Such Family Anywhere"));
        Assert.Empty(_fonts.GetFamily(""));
        // An alias is the configuration's to resolve when matching, not a family.
        Assert.Empty(_fonts.GetFamily("sans-serif"));
    }

    [Fact]
    public void A_family_is_found_by_its_Chinese_names_and_gives_its_English_one()
    {
        var family = _fonts.GetFamily("WenQuanYi Micro Hei");
        if (family.Count == 0) Assert.Skip("WenQuanYi Micro Hei isn't installed (fonts-wqy-microhei).");
        var english = Assert.Single(family, f => f.PostScriptName == "WenQuanYiMicroHei");
        Assert.Equal("WenQuanYi Micro Hei", english.FamilyName);
        foreach (var name in (string[])["文泉驿微米黑", "文泉驛微米黑"])
        {
            var found = Assert.Single(_fonts.GetFamily(name));
            Assert.Equal((english.Path, english.PostScriptName, english.FamilyName), (found.Path, found.PostScriptName, found.FamilyName));
        }
    }

    [Fact]
    public void A_family_named_for_one_style_finds_that_face_and_gives_the_typographic_family()
    {
        // DejaVu's extra light face names a legacy family of its own as well as DejaVu Sans, as Windows' GDI families do.
        var light = _fonts.GetFamily("DejaVu Sans Light");
        if (light.Count == 0) Assert.Skip("DejaVu Sans ExtraLight isn't installed (fonts-dejavu-extra).");
        Assert.Equal("DejaVuSans-ExtraLight", Assert.Single(light).PostScriptName);
        Assert.Equal("DejaVu Sans", light[0].FamilyName);
        Assert.Contains(_fonts.GetFamily("DejaVu Sans"), f => f.PostScriptName == "DejaVuSans-ExtraLight");
    }

    [Fact]
    public void Every_listed_face_names_an_OpenType_file_and_is_found_by_its_family()
    {
        var fonts = _fonts.GetFonts();
        Assert.Contains(fonts, f => f.PostScriptName == "DejaVuSans" && f.FamilyName == "DejaVu Sans");
        Assert.All(fonts, f =>
        {
            Assert.True(Path.IsPathFullyQualified(f.Path), f.Path);
            Assert.True(File.Exists(f.Path), f.Path);
            Assert.True(IsOpenType(f.Path), f.Path);
            Assert.NotEmpty(f.PostScriptName);
            Assert.NotEmpty(f.FamilyName);
            Assert.All(f.Variations, v => Assert.Equal(4, v.Tag.Length));
        });
        // fontconfig lists URW's fonts as Type 1 as well as OpenType: only the OpenType ones are here.
        Assert.DoesNotContain(fonts, f => f.Path.EndsWith(".t1", StringComparison.Ordinal) || f.Path.EndsWith(".pfb", StringComparison.Ordinal));
        // A variable font's design space as a whole isn't a face: each face has its own PostScript name.
        Assert.Equal(fonts.Count, fonts.Select(f => (f.Path, f.PostScriptName)).Distinct().Count());
        // Layout looks fallback fonts up by the family they give, so each face is in the family it names.
        foreach (var family in fonts.GroupBy(f => f.FamilyName, StringComparer.OrdinalIgnoreCase))
        {
            var found = _fonts.GetFamily(family.Key);
            Assert.All(family, f => Assert.Contains(found, g => g.PostScriptName == f.PostScriptName && g.Path == f.Path));
        }
    }

    [Fact]
    public void Only_named_instances_of_variable_fonts_carry_axis_values()
    {
        var family = _fonts.GetFamily("Inter Variable");
        if (family.Count == 0) Assert.Skip("Inter Variable isn't installed (fonts-inter-variable).");
        // Each file (upright, and italic where the package has it) gives its nine named instances: the default one by
        // the font's own name and without values, the others at their weights. Their names are FreeType's: the
        // instance's own (fvar's PostScript name, which Inter has from 4.1) or, without one, made from the axis values.
        foreach (var file in family.GroupBy(f => f.Path))
        {
            Assert.Equal(9, file.Count());
            Assert.Empty(Assert.Single(file, f => f.PostScriptName is "InterVariable" or "InterVariableItalic").Variations);
            Assert.All(file.Where(f => f.PostScriptName is not ("InterVariable" or "InterVariableItalic")),
                f => Assert.Contains(f.Variations, v => v.Tag == "wght" && v.Value != 400));
        }
        var bold = Assert.Single(family, f => f.Path.EndsWith("/InterVariable.ttf", StringComparison.Ordinal) && f.Variations.Contains(new FontVariation("wght", 700)));
        Assert.Contains(bold.PostScriptName, (string[])["InterVariable-Bold", "InterVariable_700wght"]);
        Assert.Equal([new FontVariation("opsz", 14), new FontVariation("wght", 700)], bold.Variations);
        Assert.All(_fonts.GetFamily("DejaVu Sans"), f => Assert.Empty(f.Variations));
    }

    [Fact]
    public void The_interface_font_is_a_regular_upright_system_file_without_an_optical_size()
    {
        var font = _fonts.GetInterfaceFont();
        Assert.NotNull(font);
        Assert.True(File.Exists(font.Path), font.Path);
        Assert.NotEmpty(font.PostScriptName);
        Assert.DoesNotContain(font.Variations, v => v.Tag == "opsz");
        Assert.Contains(_fonts.GetFamily(font.FamilyName), f => f.PostScriptName == font.PostScriptName);
        Assert.DoesNotContain("Italic", font.PostScriptName, StringComparison.Ordinal);
        Assert.DoesNotContain("Oblique", font.PostScriptName, StringComparison.Ordinal);
        Assert.DoesNotContain("Bold", font.PostScriptName, StringComparison.Ordinal);
        // It is mapped as the rules say its file may be (FontFileRulesTests tests them).
        Assert.Equal(FontFileRules.IsImmutable(font.Path), font.IsImmutable);
        // It is what fontconfig matches for sans-serif, where its command is installed.
        if (Run("fc-match", "-f", "%{file}", "sans-serif:weight=regular:slant=roman") is { } matched && IsOpenType(matched))
            Assert.Equal(matched, font.Path);
    }

    [Fact]
    public void The_fallback_list_puts_the_languages_Han_face_first()
    {
        var dejaVu = Assert.Single(_fonts.GetFamily("DejaVu Sans"), f => f.PostScriptName == "DejaVuSans");
        if (_fonts.GetFamily("Noto Sans CJK SC").Count == 0) Assert.Skip("Noto Sans CJK isn't installed (fonts-noto-cjk).");
        string FirstHan(string language) =>
            _fonts.GetFallbackFonts(dejaVu, language).First(f => f.FamilyName.StartsWith("Noto Sans CJK", StringComparison.Ordinal)).FamilyName;

        Assert.Equal("Noto Sans CJK SC", FirstHan("zh-Hans"));
        Assert.Equal("Noto Sans CJK SC", FirstHan("zh-CN"));
        Assert.Equal("Noto Sans CJK TC", FirstHan("zh-Hant"));
        Assert.Equal("Noto Sans CJK TC", FirstHan("zh-TW"));
        Assert.Equal("Noto Sans CJK HK", FirstHan("zh-HK"));
        Assert.Equal("Noto Sans CJK JP", FirstHan("ja"));
        Assert.Equal("Noto Sans CJK KR", FirstHan("ko-KR"));
    }

    [Fact]
    public void The_fallback_list_is_of_installed_drawable_files_one_face_a_family_and_not_the_fonts_own()
    {
        var font = _fonts.GetInterfaceFont()!;
        foreach (var language in (string[])["", "en-US", "zh-Hans", "ja", "ar", "he"])
        {
            var list = _fonts.GetFallbackFonts(font, language);
            Assert.All(list, f => Assert.True(IsOpenType(f.Path), f.Path));
            Assert.DoesNotContain(list, f => f.FamilyName.Equals(font.FamilyName, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(list.Count, list.Select(f => f.FamilyName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
        // A font the system doesn't list (an app's own, given by its path) falls back as a regular one does.
        var own = new SystemFont("/nowhere/Own.ttf", "Own-Regular", "Own Sans");
        Assert.NotEmpty(_fonts.GetFallbackFonts(own, "en"));
    }

    /// <summary>
    /// Emoji fall back to Noto Color Emoji: it is among the faces layout draws from, in every language's list, and draws
    /// an emoji in color, whichever build the distribution installs: color bitmaps alone (CBDT's PNG images, no outlines:
    /// Debian's, Ubuntu's), or layers of outlines (COLRv1: Fedora's).
    /// </summary>
    [Fact]
    public void Emoji_fall_back_to_the_color_emoji_face_which_draws_them_in_color()
    {
        if (_fonts.GetFamily("Noto Color Emoji").Count == 0) Assert.Skip("Noto Color Emoji isn't installed (fonts-noto-color-emoji).");
        var font = _fonts.GetInterfaceFont()!;
        foreach (var language in (string[])["", "en-US", "zh-Hans", "ja", "ar"])
        {
            Assert.Contains(_fonts.GetFallbackFonts(font, language), f => f.FamilyName == "Noto Color Emoji");
        }
        var emoji = _fonts.GetFallbackFonts(font, "en-US").First(f => f.FamilyName == "Noto Color Emoji");
        var face = FontFile.LoadFace(emoji.Path, emoji.PostScriptName, emoji.FamilyName, emoji.IsImmutable);
        var typeface = new Typeface(face);
        Assert.True(face.TryGetGlyph(0x1F600, out var grin));
        Assert.True(typeface.IsColorGlyph(grin));
        var sink = new ColorSink();
        Assert.True(typeface.TryGetColorGlyph(grin, 32, sink));
        if (face.HasOutlines) Assert.True(sink.Images == 0 && sink.Fills > 1, $"a glyph of outlines is filled a layer at a time: {sink.Fills}, {sink.Images} images");
        else Assert.True(sink.Images == 1 && sink.Fills == 0, $"a bitmap glyph draws only its image: {sink.Images}, {sink.Fills} fills");
        Assert.False(typeface.GetGlyphBounds(grin).IsEmpty);
        Assert.True(typeface.GetAdvanceWidth(grin) > 0);
    }

    [Fact]
    public void Fallback_faces_suit_the_style_of_the_font()
    {
        var bold = Assert.Single(_fonts.GetFamily("DejaVu Sans"), f => f.PostScriptName == "DejaVuSans-Bold");
        if (_fonts.GetFamily("Noto Sans CJK SC").Count == 0) Assert.Skip("Noto Sans CJK isn't installed (fonts-noto-cjk).");
        Assert.Equal("NotoSansCJKsc-Bold", Assert.Single(_fonts.GetFallbackFonts(bold, "zh-Hans"), f => f.FamilyName == "Noto Sans CJK SC").PostScriptName);
    }

    [Theory]
    [InlineData("zh-Hans", "zh-cn")]
    [InlineData("zh-CN", "zh-cn")]
    [InlineData("zh", "zh-cn")]
    [InlineData("zh-Hans-SG", "zh-sg")]
    [InlineData("zh-Hans-HK", "zh-cn")]
    [InlineData("zh-Hant", "zh-tw")]
    [InlineData("zh-TW", "zh-tw")]
    [InlineData("zh-Hant-HK", "zh-hk")]
    [InlineData("zh-HK", "zh-hk")]
    [InlineData("zh_MO", "zh-mo")]
    [InlineData("ja-JP", "ja-jp")]
    [InlineData("KO", "ko")]
    [InlineData("en", "en")]
    [InlineData("en-US", "en-us")]
    [InlineData("sr-Latn-RS", "sr-rs")]
    [InlineData("es-419", "es-419")]
    [InlineData("de-DE-1996", "de-de")]
    [InlineData("x-private", null)]
    [InlineData("i-klingon", null)]
    [InlineData("", null)]
    public void A_language_is_written_as_fontconfig_writes_it(string language, string? tag) =>
        Assert.Equal(tag, LinuxSystemFonts.LanguageTag(language));

    /// <summary>
    /// The text engine reads every face the system lists: each loads (the distribution's files mapped, others read)
    /// and answers for a glyph at its instance, or is one the engine rejects by design (bitmap-only). How each face
    /// was found is checked too: a named instance must be at the axis values reported for it, found by its name where
    /// the font names it. Faces that fail are listed in the test output.
    /// </summary>
    [Fact]
    public void Every_installed_face_loads_as_the_face_the_system_names()
    {
        var fonts = _fonts.GetFonts();
        var failures = new List<string>();
        var guesses = new List<string>();
        var found = new Dictionary<string, int>();
        var stopwatch = Stopwatch.StartNew();
        foreach (var file in fonts.GroupBy(f => f.Path, StringComparer.Ordinal))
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

        // Faces with only color bitmaps (Noto Color Emoji's CBDT) load; only those with only other bitmaps don't.
        Assert.All(failures, f => Assert.Matches(@": The font has only embedded bitmaps \(EBDT\), which are not supported\.$", f));
        Assert.Empty(guesses);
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

    [Fact]
    public void Fonts_can_be_listed_from_several_threads_at_once()
    {
        var expected = _fonts.GetFamily("DejaVu Sans").Count;
        var interfaceFont = _fonts.GetInterfaceFont()!;
        var expectedFallback = _fonts.GetFallbackFonts(interfaceFont, "ja").Count;
        var counts = new (int Family, int Fallback)[8];
        Parallel.For(0, counts.Length, i =>
        {
            var fonts = new LinuxSystemFonts();
            counts[i] = (fonts.GetFamily("DejaVu Sans").Count, fonts.GetFallbackFonts(interfaceFont, "ja").Count);
        });
        Assert.All(counts, count => Assert.Equal((expected, expectedFallback), count));
    }

    /// <summary>
    /// How <see cref="FontFile.LoadFace(string, string, string?, bool)"/> found the face: by its own name, by a named
    /// instance, as the only face, or by family. A face with axis values must be one of its font's named instances, at
    /// the values reported: found by its name where the font names it, else by the values, as FreeType makes up names
    /// for instances the font gives none.
    /// </summary>
    private static string Found(FontFace face, SystemFont font, bool isCollection)
    {
        if (font.Variations.Count > 0)
        {
            var instance = face.NamedInstances.FirstOrDefault(i => i.PostScriptName == font.PostScriptName)
                ?? face.NamedInstances.FirstOrDefault(i => IsAt(i, font));
            Assert.True(instance is not null && IsAt(instance, font), $"{font}: no named instance of the font has the axis values reported.");
            if (face.PostScriptName != font.PostScriptName && instance.PostScriptName == font.PostScriptName) return "instance";
        }
        if (face.PostScriptName == font.PostScriptName) return "name";
        return isCollection ? "family" : "only face";
    }

    /// <summary>Whether the instance has each value reported for the face.</summary>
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

    /// <summary>Counts the images a color glyph draws; any other paint operation is not what a bitmap glyph draws.</summary>
    /// <summary>Counts what a color glyph draws: its images and its fills.</summary>
    private sealed class ColorSink : IColorGlyphSink
    {
        public int Images { get; private set; }

        public int Fills { get; private set; }

        public void DrawImage(Bitmap image, Rect destination)
        {
            Assert.True(image.Width > 0 && image.Height > 0 && !destination.IsEmpty);
            Images++;
        }

        public void PushTransform(Matrix3x2 transform)
        {
        }

        public void PopTransform()
        {
        }

        public void PushClipGlyph(ushort glyphId)
        {
        }

        public void PushClipRect(Rect rect)
        {
        }

        public void PopClip()
        {
        }

        public void PushLayer()
        {
        }

        public void PopLayer(CompositeMode mode)
        {
        }

        public void FillSolid(GlyphColor color) => Fills++;

        public void FillLinearGradient(Point p0, Point p1, Point p2, ReadOnlySpan<GradientStop> stops, GradientExtend extend) => Fills++;

        public void FillRadialGradient(Point c0, float r0, Point c1, float r1, ReadOnlySpan<GradientStop> stops, GradientExtend extend) => Fills++;

        public void FillSweepGradient(Point center, float startAngle, float endAngle, ReadOnlySpan<GradientStop> stops, GradientExtend extend) => Fills++;
    }

    private static bool IsCollection(string path) => Tag(path) == 0x74746366;

    private static bool IsOpenType(string path) => Tag(path) is 0x00010000 or 0x4F54544F or 0x74727565 or 0x74746366;

    private static uint Tag(string path)
    {
        Span<byte> tag = stackalloc byte[4];
        using var stream = File.OpenRead(path);
        return stream.Read(tag) == 4 ? BinaryPrimitives.ReadUInt32BigEndian(tag) : 0;
    }

    /// <summary>What a command prints, trimmed; null if it isn't installed or fails.</summary>
    internal static string? Run(string command, params string[] arguments)
    {
        var start = new ProcessStartInfo(command) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? output.Trim() : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
