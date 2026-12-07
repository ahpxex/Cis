namespace Cis.Text;

/// <summary>
/// The character properties shaping uses, as HarfBuzz defines them where it departs from the UCD: which characters
/// are default ignorable, the combining classes marks are reordered by, and how a missing space is substituted.
/// </summary>
internal static class ShapingCharacters
{
    public const int Zwnj = 0x200C;
    public const int Zwj = 0x200D;
    public const int CombiningGraphemeJoiner = 0x034F;
    public const int DottedCircle = 0x25CC;
    public const int FractionSlash = 0x2044;

    /// <summary>
    /// The combining classes marks are sorted by: Hebrew, Arabic and Syriac points in the order fonts expect, and a
    /// few Thai, Lao, Telugu and Tibetan classes moved (HarfBuzz's <c>_hb_modified_combining_class</c>).
    /// </summary>
    private static readonly byte[] s_modifiedClasses = BuildModifiedClasses();

    /// <summary>
    /// Whether the character is default ignorable for shaping: HarfBuzz's subset of Default_Ignorable_Code_Point, which
    /// leaves out the Hangul fillers and U+115F/1160 (they have glyphs) and keeps U+180E out.
    /// </summary>
    public static bool IsDefaultIgnorable(int c)
    {
        var plane = c >> 16;
        if (plane == 0)
        {
            return (c >> 8) switch
            {
                0x00 => c == 0x00AD,
                0x03 => c == 0x034F,
                0x06 => c == 0x061C,
                0x17 => c is >= 0x17B4 and <= 0x17B5,
                0x18 => c is >= 0x180B and <= 0x180F,
                0x20 => c is (>= 0x200B and <= 0x200F) or (>= 0x202A and <= 0x202E) or (>= 0x2060 and <= 0x206F),
                0xFE => c is (>= 0xFE00 and <= 0xFE0F) or 0xFEFF,
                0xFF => c is >= 0xFFF0 and <= 0xFFF8,
                _ => false,
            };
        }
        return plane switch
        {
            0x01 => c is >= 0x1D173 and <= 0x1D17A,
            0x0E => c is >= 0xE0000 and <= 0xE0FFF,
            _ => false,
        };
    }

    /// <summary>The variation selectors the normalizer maps with the font's format 14 cmap (Mongolian ones are the Arabic shaper's).</summary>
    public static bool IsVariationSelector(int c) => c is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF);

    public static bool IsRegionalIndicator(int c) => c is >= 0x1F1E6 and <= 0x1F1FF;

    /// <summary>The class a mark is reordered by.</summary>
    public static int ModifiedCombiningClass(int c) => c switch
    {
        // SAKOT after any tone marks.
        0x1A60 => 254,
        // PADMA after any vowel marks.
        0x0FC6 => 254,
        // TSA -PHRU before U+0F74.
        0x0F39 => 127,
        _ => s_modifiedClasses[CharacterData.Get(c).CombiningClass],
    };

    /// <summary>The bidi mirror of the character, or the character itself.</summary>
    public static int Mirror(int c)
    {
        var mirrored = CharacterData.MirroredGlyph(c);
        return mirrored < 0 ? c : mirrored;
    }

    /// <summary>How a space separator the font lacks is drawn with its space glyph.</summary>
    public static SpaceFallback SpaceFallbackOf(int c) => c switch
    {
        0x0020 or 0x00A0 => SpaceFallback.Space,
        0x2000 or 0x2002 => SpaceFallback.Em2,
        0x2001 or 0x2003 or 0x3000 => SpaceFallback.Em,
        0x2004 => SpaceFallback.Em3,
        0x2005 => SpaceFallback.Em4,
        0x2006 => SpaceFallback.Em6,
        0x2007 => SpaceFallback.Figure,
        0x2008 => SpaceFallback.Punctuation,
        0x2009 => SpaceFallback.Em5,
        0x200A => SpaceFallback.Em16,
        0x202F => SpaceFallback.Narrow,
        0x205F => SpaceFallback.Em4Of18,
        // U+1680 OGHAM SPACE MARK is inked.
        _ => SpaceFallback.NotSpace,
    };

    /// <summary>
    /// Sets the glyph's Unicode properties from its code point (HarfBuzz's <c>_hb_glyph_info_set_unicode_props</c>),
    /// noting in the buffer's scratch flags what later steps need to look for.
    /// </summary>
    public static void SetUnicodeProps(ref GlyphInfo info, GlyphBuffer buffer)
    {
        var c = info.Codepoint;
        var category = CharacterData.Get(c).GeneralCategory;
        var props = (int)category;
        if (c >= 0x80)
        {
            if (IsDefaultIgnorable(c))
            {
                buffer.Scratch |= ScratchFlags.HasDefaultIgnorables;
                props |= UnicodeProps.Ignorable;
                if (c == Zwnj)
                {
                    props |= UnicodeProps.Zwnj;
                }
                else if (c == Zwj)
                {
                    props |= UnicodeProps.Zwj;
                }
                else if (c is (>= 0x180B and <= 0x180D) or 0x180F or (>= 0xE0020 and <= 0xE007F))
                {
                    // Mongolian free variation selectors and tags are hidden like ignorables but take part in shaping.
                    props |= UnicodeProps.Hidden;
                }
                else if (c == CombiningGraphemeJoiner)
                {
                    // Not skipped by GSUB either, unless it turns out not to block reordering.
                    buffer.Scratch |= ScratchFlags.HasCgj;
                    props |= UnicodeProps.Hidden;
                }
            }
            if (category is GeneralCategory.SpacingMark or GeneralCategory.EnclosingMark or GeneralCategory.NonspacingMark)
            {
                buffer.Scratch |= ScratchFlags.HasContinuations;
                props |= UnicodeProps.Continuation;
                props |= ModifiedCombiningClass(c) << 8;
            }
        }
        info.UnicodeProps = (ushort)props;
    }

    private static byte[] BuildModifiedClasses()
    {
        var classes = new byte[256];
        for (var i = 0; i < 256; i++) classes[i] = (byte)i;
        // Hebrew points (classes 10-26), from sheva to point varika.
        ReadOnlySpan<byte> hebrew = [22, 15, 16, 17, 23, 18, 19, 20, 21, 14, 24, 12, 25, 13, 10, 11, 26];
        for (var i = 0; i < hebrew.Length; i++) classes[10 + i] = hebrew[i];
        // Arabic marks (classes 27-35): shadda sorts before the vowel marks.
        ReadOnlySpan<byte> arabic = [28, 29, 30, 31, 32, 33, 27, 34, 35];
        for (var i = 0; i < arabic.Length; i++) classes[27 + i] = arabic[i];
        // Telugu length marks.
        classes[84] = 4;
        classes[91] = 5;
        // Thai sara u and sara uu.
        classes[103] = 3;
        // Tibetan sign i and sign u.
        classes[130] = 132;
        classes[132] = 131;
        return classes;
    }
}
