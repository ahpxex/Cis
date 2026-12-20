using System.Runtime.CompilerServices;

namespace Cis.Testing;

/// <summary>
/// Real font files for tests, subset to what the tests draw so they stay small. Each is under its own license (the
/// SIL Open Font License; see the license files beside them in <c>tests/Cis.Testing/Fonts</c>), except the
/// <c>AatTest-*.ttf</c>, <c>VariationTest-*.ttf</c>, <c>IndicTest-*.ttf</c> and <c>UseTest*.ttf</c> fonts, which are made
/// from nothing for the shaping tests and are under this repository's.
/// </summary>
/// <remarks>
/// Made with fontTools' <c>pyftsubset</c> (keeping every layout feature) from the upstream releases:
/// <list type="bullet">
/// <item><see cref="NotoSansVariable"/>: Noto Sans [wdth,wght] (google/fonts), Latin-1 plus common punctuation.</item>
/// <item><see cref="SourceSans"/>: Source Sans 3 Regular OTF (adobe-fonts/source-sans), the same characters.</item>
/// <item><see cref="NotoSansCjk"/>: Noto Sans CJK SC Regular OTF (notofonts/noto-cjk), ASCII plus
/// <see cref="CjkSample"/>.</item>
/// <item><see cref="NotoSansCjkVariable"/>: Noto Sans CJK SC VF OTF (CFF2), the same characters.</item>
/// <item><see cref="NotoColorEmoji"/>: Noto Color Emoji COLRv1 (googlefonts/noto-emoji), <see cref="EmojiSample"/>
/// with the variation selector and skin tone modifier they use.</item>
/// <item><see cref="NotoColorEmojiBitmaps"/>: Noto Color Emoji with CBDT bitmaps and no outlines, as Linux
/// distributions install it (2.047, from Ubuntu 24.04's <c>fonts-noto-color-emoji</c>), the same characters.</item>
/// </list>
/// The shaping tests (<c>tests/Cis.Text.Tests/Shaping</c>) use static Regular instances (fontTools' <c>varLib.instancer</c>
/// at the default weight and width, then <c>pyftsubset</c>) of the variable fonts in google/fonts:
/// <list type="bullet">
/// <item><c>NotoSans-Subset.ttf</c>: Noto Sans; ASCII, Latin-1, Latin Extended-A, combining marks (U+0300–036F and the
/// supplements), basic Greek and Cyrillic, general punctuation and spaces, U+25CC.</item>
/// <item><c>NotoSansArabic-Subset.ttf</c>: Noto Sans Arabic; Arabic, Arabic Supplement, part of Extended-A, the
/// presentation forms B, and the ligatures of the presentation forms A that Arabic fallback shaping makes.</item>
/// <item><c>NotoSansHebrew-Subset.ttf</c>: Noto Sans Hebrew; Hebrew and its presentation forms.</item>
/// <item><c>NotoSansSyriac-Subset.ttf</c>: Noto Sans Syriac; Syriac, Syriac Supplement and the Arabic marks it uses.</item>
/// <item><c>NotoSansKR-Subset.ttf</c>: Noto Sans KR; modern and some old jamo, a few precomposed syllables, tone marks.</item>
/// <item><c>NotoSansThai-Subset.ttf</c>, <c>NotoSansLao-Subset.ttf</c>, <c>NotoSansKhmer-Subset.ttf</c>,
/// <c>NotoSansMyanmar-Subset.ttf</c>: Noto Sans Thai, Lao, Khmer and Myanmar; their blocks (Khmer's with Khmer Symbols,
/// Myanmar's with its extensions A and B, a variation selector and the placeholders the Myanmar specification names),
/// ASCII, the joiners and U+25CC.</item>
/// <item><c>NotoSansDevanagari-Subset.ttf</c>, <c>NotoSansBengali-Subset.ttf</c>, <c>NotoSansGurmukhi-Subset.ttf</c>,
/// <c>NotoSansOriya-Subset.ttf</c>, <c>NotoSansTamil-Subset.ttf</c>, <c>NotoSansTelugu-Subset.ttf</c>,
/// <c>NotoSansKannada-Subset.ttf</c>, <c>NotoSansMalayalam-Subset.ttf</c>: Noto Sans Devanagari, Bengali, Gurmukhi,
/// Oriya, Tamil, Telugu, Kannada and Malayalam; their blocks, the dandas, ASCII, the joiners and U+25CC.</item>
/// <item><c>NotoSansNewa-Subset.ttf</c>, <c>NotoSansSinhala-Subset.ttf</c>, <c>NotoSansMongolian-Subset.ttf</c>: Noto Sans
/// Newa, Sinhala (its variable font instanced at the default axes first) and Mongolian, for the Universal Shaping
/// Engine and for joining in it; their blocks (Sinhala's with Sinhala Archaic Numbers and the dandas, Mongolian's with
/// the Mongolian Supplement and U+202F), ASCII, U+00A0, the joiners and U+25CC.</item>
/// <item><c>NotoSansDevanagari-Old.ttf</c>, <c>NotoSansMalayalam-Old.ttf</c>, <c>NotoSansKannada-Old.ttf</c>: those
/// fonts with only the old Indic script tags (<c>deva</c>, <c>mlym</c>; Kannada's <c>knd2</c> renamed <c>knda</c>, the
/// script records sorted again), then <c>pyftsubset</c> to the characters of their texts in the shaping reference's
/// cases, U+0020 and U+25CC (keeping every layout feature and script, without hinting).</item>
/// <item><c>NotoSansThai-Pua.ttf</c>: <c>NotoSansThai-Subset.ttf</c> without GSUB, mapping the private-use characters of
/// old Thai fonts to Latin letters (<c>Cis.Generators shaping-fonts</c>, from <c>SyntheticTestFonts</c>).</item>
/// <item><c>NotoSans-Synthetic.ttf</c>: <c>NotoSans-Subset.ttf</c> with its layout tables replaced by ones compiled from
/// <c>tests/Cis.Text.Tests/Shaping/synthetic.fea</c> (<c>Cis.Generators shaping-fonts</c>, from
/// <c>SyntheticTestFonts</c>, as are the two below).</item>
/// <item><c>NotoSansArabic-Synthetic.ttf</c>: <c>NotoSansArabic-Subset.ttf</c> with its GSUB replaced by one compiled from
/// <c>synthetic-arabic.fea</c>, which checks the order of the Arabic shaper's stages.</item>
/// <item><c>NotoSansMyanmar-Synthetic.ttf</c>: <c>NotoSansMyanmar-Subset.ttf</c> with its GSUB replaced by one compiled
/// from <c>synthetic-myanmar.fea</c>, which checks the order of the Myanmar shaper's stages.</item>
/// <item><c>AatTest-*.ttf</c>: rectangles for ASCII letters, a few punctuation marks and three combining marks, with GDEF
/// and in some a GPOS that attaches the marks (and a GSUB), plus legacy <c>kern</c> tables and Apple's <c>kerx</c>,
/// <c>ankr</c>, <c>morx</c>, <c>mort</c>, <c>feat</c> and <c>trak</c> tables (with <c>STAT</c>) assembled byte by byte in
/// each form and subtable type, some malformed on purpose, and two with a GDEF that classes a letter a mark, one padded
/// to lengths that HarfBuzz ignores such a GDEF by (<c>Cis.Generators shaping-fonts</c>, from <c>AatTestFonts</c>).</item>
/// <item><c>VariationTest-*.ttf</c>: the same glyphs with two variation axes, and GSUB and GPOS whose feature variations
/// fontTools can't write, assembled byte by byte (<c>Cis.Generators shaping-fonts</c>, from
/// <c>VariationTestFonts</c>).</item>
/// <item><c>IndicTest-New.ttf</c>, <c>IndicTest-Old.ttf</c>: rectangles for a few letters and signs of each script of
/// the Indic shaper, with a GSUB (under the new script tags in one, the old in the other) whose lookups reach the
/// shaper's steps that real fonts leave alone (<c>Cis.Generators shaping-fonts</c>, from <c>IndicTestFonts</c>).</item>
/// <item><c>UseTest.ttf</c>, <c>UseTest-Dev3.ttf</c>: rectangles for some Devanagari and Malayalam letters and a character
/// of each category of the Universal Shaping Engine's that those scripts lack, with a GSUB and GPOS under the third
/// version of the Indic tags (with and without <c>dev2</c> beside <c>dev3</c>), whose lookups reach the shaper's steps
/// that real fonts leave alone (<c>Cis.Generators shaping-fonts</c>, from <c>UseTestFonts</c>).</item>
/// </list>
/// </remarks>
public static class TestFonts
{
    /// <summary>The CJK text the CJK fonts cover (beyond ASCII).</summary>
    public const string CjkSample = "汉字排版测试中文日本語한국어，。、「」永国体";

    /// <summary>The emoji the emoji font covers.</summary>
    public const string EmojiSample = "😀👍🏽❤️🎉🌈🔥✨";

    public static string Directory { get; } = System.IO.Path.Combine(SourceDirectory(), "Fonts");

    /// <summary>TrueType outlines with gvar, HVAR, MVAR and avar; axes wght 100–900 and wdth 62.5–100.</summary>
    public static string NotoSansVariable => Font("NotoSans-VF-Subset.ttf");

    /// <summary>Name-keyed CFF outlines.</summary>
    public static string SourceSans => Font("SourceSans3-Subset.otf");

    /// <summary>CID-keyed CFF outlines with several font dicts.</summary>
    public static string NotoSansCjk => Font("NotoSansCJKsc-Subset.otf");

    /// <summary>CFF2 outlines with blends, HVAR and avar; axis wght 100–900 (default 100).</summary>
    public static string NotoSansCjkVariable => Font("NotoSansCJKsc-VF-Subset.otf");

    /// <summary>COLRv1 color glyphs with CPAL palettes.</summary>
    public static string NotoColorEmoji => Font("NotoColorEmoji-Subset.ttf");

    /// <summary>CBLC and CBDT color bitmap glyphs (PNG images in one strike, 109 pixels per em), and no outlines.</summary>
    public static string NotoColorEmojiBitmaps => Font("NotoColorEmojiCbdt-Subset.ttf");

    /// <summary>Every font file, for tests that run over all of them.</summary>
    public static IReadOnlyList<string> All { get; } =
        [NotoSansVariable, SourceSans, NotoSansCjk, NotoSansCjkVariable, NotoColorEmoji, NotoColorEmojiBitmaps];

    public static string Font(string fileName) => System.IO.Path.Combine(Directory, fileName);

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
