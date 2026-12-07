using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.Text;

namespace Cis.UI.Tests;

/// <summary>The system's fonts as a font source: what each call asks the platform, and the typefaces they lead to.</summary>
public class SystemFontSourceTests
{
    private static SystemFont Font(string file, string family, bool immutable = false) =>
        new(TestFonts.Font(file), FontFile.Load(TestFonts.Font(file)).Faces[0].PostScriptName, family, isImmutable: immutable);

    private static readonly SystemFont s_notoSans = Font("NotoSans-Subset.ttf", "Noto Sans", immutable: true);
    private static readonly SystemFont s_notoSansVariable = Font("NotoSans-VF-Subset.ttf", "Noto Sans");
    private static readonly SystemFont s_arabic = Font("NotoSansArabic-Subset.ttf", "Noto Sans Arabic");
    private static readonly SystemFont s_cjk = Font("NotoSansCJKsc-Subset.otf", "Noto Sans CJK SC");

    private static HeadlessPlatform Platform() => new(new HeadlessOptions
    {
        Fonts = [s_notoSans, s_notoSansVariable, s_arabic, s_cjk],
        InterfaceFont = s_notoSans,
        FallbackFonts = [s_arabic, s_cjk],
    });

    [Fact]
    public void Families_the_default_and_fallback_lists_are_the_systems()
    {
        var source = new SystemFontSource(Platform().Fonts);
        var family = source.GetFamily("noto sans");
        Assert.Equal([s_notoSans.Path, s_notoSansVariable.Path], family.Select(l => l.Path));
        Assert.All(family, l => Assert.Equal("NotoSans-Regular", l.PostScriptName));
        Assert.Equal("Noto Sans", family[0].FamilyName);
        // Only files on the system's read-only volume are mapped.
        Assert.Equal([true, false], family.Select(l => l.CanMap));
        Assert.Empty(source.GetFamily("Missing"));
        Assert.Equal(new FontLocation(s_notoSans.Path, "NotoSans-Regular", "Noto Sans", canMap: true), source.GetDefault());
        Assert.Equal([s_arabic.Path, s_cjk.Path], source.GetFallback(source.GetDefault()!, "ar").Select(l => l.Path));
        Assert.Null(new SystemFontSource(new HeadlessPlatform().Fonts).GetDefault());
    }

    [Fact]
    public void A_font_is_given_back_to_the_system_as_it_listed_it_and_one_in_memory_falls_back_as_the_interface_font()
    {
        var fonts = new RecordingFonts(s_notoSans);
        var source = new SystemFontSource(fonts);
        _ = source.GetFallback(new FontLocation(s_arabic.Path, s_arabic.PostScriptName, "Noto Sans Arabic", canMap: true), "fa");
        var (font, language) = Assert.Single(fonts.Asked);
        Assert.Equal((s_arabic.Path, s_arabic.PostScriptName, "Noto Sans Arabic", true, "fa"), (font.Path, font.PostScriptName, font.FamilyName, font.IsImmutable, language));
        _ = source.GetFallback(new FontLocation(File.ReadAllBytes(s_cjk.Path), s_cjk.PostScriptName), "ja");
        Assert.Same(s_notoSans, fonts.Asked[^1].Font);
        Assert.Equal("ja", fonts.Asked[^1].Language);
        // With no interface font, such a font has no fallback.
        Assert.Empty(new SystemFontSource(new RecordingFonts(null)).GetFallback(new FontLocation(new byte[4], "X"), ""));
    }

    [Fact]
    public void A_library_over_the_system_chooses_its_faces()
    {
        var library = new FontLibrary(new SystemFontSource(Platform().Fonts));
        var regular = library.GetTypeface(FontDescription.Default, 14)!;
        Assert.Equal(s_notoSans.PostScriptName, regular.Face.PostScriptName);
        Assert.False(regular.Face.Axes.Count > 0);
        // The variable face reaches 600; the static one stops at 400.
        var semibold = library.GetTypeface(new FontDescription(["Noto Sans"], weight: 600), 14)!;
        Assert.True(semibold.IsVariationInstance);
        Assert.Same(regular, library.GetTypeface(new FontDescription(["Missing"]), 14));
    }

    private sealed class RecordingFonts(SystemFont? interfaceFont) : ISystemFonts
    {
        public List<(SystemFont Font, string Language)> Asked { get; } = [];

        public IReadOnlyList<SystemFont> GetFonts() => [];

        public IReadOnlyList<SystemFont> GetFamily(string familyName) => [];

        public SystemFont? GetInterfaceFont() => interfaceFont;

        public IReadOnlyList<SystemFont> GetFallbackFonts(SystemFont font, string language)
        {
            Asked.Add((font, language));
            return [];
        }
    }
}
