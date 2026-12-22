using Cis.Graphics;
using Cis.Testing;
using Cis.Text;

namespace Cis.Pdf.Tests;

/// <summary>Text laid out by <see cref="TextLayout"/> in the repository's test fonts, as the framework sets it.</summary>
internal static class Layouts
{
    public static FontLibrary Library { get; } = new(new Fonts());

    /// <summary>A page of <paramref name="size"/> with <paramref name="text"/> set from its top-left corner.</summary>
    public static Scene Page(string text, Size size, float fontSize = 16, string language = "", Brush? brush = null)
    {
        var layout = new TextLayout(Library) { MaxWidth = size.Width - 16 };
        layout.SetText(text, new TextStyle(FontDescription.Default, fontSize, language));
        return TestScenes.Record(ctx => layout.Draw(ctx, new Point(8, 8), brush ?? Colors.Black), Colors.White);
    }

    private static FontLocation Location(string file, string family) =>
        new(TestFonts.Font(file), FontFile.Load(TestFonts.Font(file)).Faces[0].PostScriptName, family);

    /// <summary>Noto Sans, falling back to Noto Sans Arabic, Hebrew, CJK SC and Color Emoji.</summary>
    private sealed class Fonts : IFontSource
    {
        private readonly FontLocation _sans = Location("NotoSans-Subset.ttf", "Noto Sans");
        private readonly FontLocation[] _fallback =
        [
            Location("NotoSansArabic-Subset.ttf", "Noto Sans Arabic"),
            Location("NotoSansHebrew-Subset.ttf", "Noto Sans Hebrew"),
            Location("NotoSansCJKsc-Subset.otf", "Noto Sans CJK SC"),
            Location("NotoColorEmoji-Subset.ttf", "Noto Color Emoji"),
        ];

        public IReadOnlyList<FontLocation> GetFamily(string familyName) =>
            string.Equals(familyName, "Noto Sans", StringComparison.OrdinalIgnoreCase) ? [_sans] : [];

        public IReadOnlyList<string> GetFamilyNames() => ["Noto Sans"];

        public FontLocation? GetDefault() => _sans;

        public IReadOnlyList<FontLocation> GetFallback(FontLocation font, string language) => _fallback;
    }
}
