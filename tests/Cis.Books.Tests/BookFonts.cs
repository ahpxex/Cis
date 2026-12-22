using Cis.Testing;
using Cis.Text;

namespace Cis.Books.Tests;

/// <summary>Fonts to lay chapters out with, without the system's: Noto Sans for every role.</summary>
internal static class BookFonts
{
    public static FontLibrary Library { get; } = new(new Source());

    private sealed class Source : IFontSource
    {
        private readonly FontLocation _notoSans = new(TestFonts.Font("NotoSans-Subset.ttf"), FontFile.Load(TestFonts.Font("NotoSans-Subset.ttf")).Faces[0].PostScriptName, "Noto Sans");

        public IReadOnlyList<FontLocation> GetFamily(string familyName) => familyName.Equals("Noto Sans", StringComparison.OrdinalIgnoreCase) ? [_notoSans] : [];

        public IReadOnlyList<string> GetFamilyNames() => ["Noto Sans"];

        public FontLocation? GetDefault() => _notoSans;

        public IReadOnlyList<FontLocation> GetFallback(FontLocation font, string language) => [];
    }
}
