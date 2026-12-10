using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.Text;

namespace Cis.UI.Testing;

/// <summary>The repository's test fonts, as the system fonts a headless platform is given.</summary>
public static class TestSystemFonts
{
    /// <summary>Noto Sans, one weight, in a subset of Latin, Greek and Cyrillic.</summary>
    public static readonly SystemFont Sans = Font("NotoSans-Subset.ttf", "Noto Sans");

    /// <summary>Noto Sans with every weight, in fewer characters (ASCII and Latin-1): for text of more than one weight.</summary>
    public static readonly SystemFont SansWeights = Font("NotoSans-VF-Subset.ttf", "Noto Sans");

    /// <summary>Noto Sans Arabic, in a subset.</summary>
    public static readonly SystemFont Arabic = Font("NotoSansArabic-Subset.ttf", "Noto Sans Arabic");

    /// <summary>Noto Sans CJK SC, in a subset.</summary>
    public static readonly SystemFont Cjk = Font("NotoSansCJKsc-Subset.otf", "Noto Sans CJK SC");

    /// <summary>
    /// <paramref name="options"/> with <paramref name="interfaceFont"/> (<see cref="Sans"/> unless given) as the
    /// interface font, falling back to <paramref name="fallbacks"/> (Arabic and CJK unless given), all of them installed.
    /// </summary>
    public static HeadlessOptions With(HeadlessOptions options, SystemFont? interfaceFont = null, IReadOnlyList<SystemFont>? fallbacks = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var sans = interfaceFont ?? Sans;
        var others = fallbacks ?? [Arabic, Cjk];
        return options with { Fonts = [sans, .. others], InterfaceFont = sans, FallbackFonts = others };
    }

    private static SystemFont Font(string file, string family) =>
        new(TestFonts.Font(file), FontFile.Load(TestFonts.Font(file)).Faces[0].PostScriptName, family);
}
