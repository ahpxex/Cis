using Cis.Graphics;
using Cis.Text;

namespace Cis.Testing;

/// <summary>
/// Typefaces from <see cref="TestFonts"/> and glyph runs laid out from their advances alone (no shaping, kerning or
/// fallback yet), for scenes that draw real text.
/// </summary>
public static class TextSamples
{
    private static readonly Lazy<FontFace> s_notoSans = new(() => Load(TestFonts.NotoSansVariable));
    private static readonly Lazy<FontFace> s_sourceSans = new(() => Load(TestFonts.SourceSans));
    private static readonly Lazy<FontFace> s_cjk = new(() => Load(TestFonts.NotoSansCjk));
    private static readonly Lazy<FontFace> s_cjkVariable = new(() => Load(TestFonts.NotoSansCjkVariable));
    private static readonly Lazy<FontFace> s_emoji = new(() => Load(TestFonts.NotoColorEmoji));

    /// <summary>Noto Sans (TrueType, variable) at its default instance: regular weight and width.</summary>
    public static Typeface NotoSans { get; } = new(s_notoSans.Value);

    /// <summary>Noto Sans at its heaviest weight.</summary>
    public static Typeface NotoSansBlack { get; } = new(s_notoSans.Value, new FontVariation("wght", 900));

    /// <summary>Noto Sans light and condensed: two axes away from their defaults.</summary>
    public static Typeface NotoSansLightCondensed { get; } = new(s_notoSans.Value, new FontVariation("wght", 300), new FontVariation("wdth", 62.5f));

    /// <summary>Source Sans 3 (name-keyed CFF).</summary>
    public static Typeface SourceSans { get; } = new(s_sourceSans.Value);

    /// <summary>Noto Sans CJK SC (CID-keyed CFF).</summary>
    public static Typeface NotoSansCjk { get; } = new(s_cjk.Value);

    /// <summary>Noto Sans CJK SC variable (CFF2) at its default instance, the lightest weight.</summary>
    public static Typeface NotoSansCjkThin { get; } = new(s_cjkVariable.Value);

    /// <summary>Noto Sans CJK SC variable (CFF2) at its heaviest weight.</summary>
    public static Typeface NotoSansCjkBlack { get; } = new(s_cjkVariable.Value, new FontVariation("wght", 900));

    /// <summary>Noto Color Emoji (COLR version 1).</summary>
    public static Typeface NotoColorEmoji { get; } = new(s_emoji.Value);

    /// <summary>
    /// Lays out <paramref name="text"/> on one line from each glyph's advance: one glyph per code point, the missing
    /// glyph where the face has none. The run says which text it shows, each glyph its code point's.
    /// </summary>
    public static GlyphRun Run(Typeface typeface, float fontSize, string text)
    {
        var scale = fontSize / typeface.UnitsPerEm;
        var glyphs = new List<GlyphPlacement>();
        var clusters = new List<int>();
        var x = 0f;
        var offset = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            typeface.Face.TryGetGlyph(rune.Value, out var glyph);
            glyphs.Add(new GlyphPlacement(glyph, x, 0));
            clusters.Add(offset);
            x += typeface.GetAdvanceWidth(glyph) * scale;
            offset += rune.Utf16SequenceLength;
        }
        return new GlyphRun(typeface, fontSize, [.. glyphs], text, [.. clusters]);
    }

    private static FontFace Load(string path) => FontFile.Load(path).Faces[0];
}
