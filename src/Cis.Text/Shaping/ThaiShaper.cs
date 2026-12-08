namespace Cis.Text;

/// <summary>
/// Thai and Lao (HarfBuzz's <c>hb-ot-shaper-thai</c>): SARA AM is decomposed into NIKHAHIT and SARA AA, and the
/// NIKHAHIT moved before the above-base marks it follows, as Uniscribe does. For Thai in a font without a Thai script
/// in GSUB, marks are then shaped by the private-use glyphs old Windows and Mac fonts draw shifted marks and consonants
/// without descenders with (https://linux.thai.net/~thep/th-otf/shaping.html).
/// </summary>
/// <remarks>
/// Uniscribe also puts PHINTHU (U+0E3A) after SARA U and SARA UU; that is done by its modified combining class
/// (<see cref="ShapingCharacters.ModifiedCombiningClass"/>). Lao has no such mark.
/// </remarks>
internal sealed class ThaiShaper : ScriptShaper
{
    public static readonly ThaiShaper Instance = new();

    private ThaiShaper()
    {
    }

    private enum ConsonantType
    {
        Normal,
        Ascender,
        RemovableDescender,
        StrictDescender,
        NotConsonant,
    }

    private enum MarkType
    {
        AboveVowel,
        BelowVowel,
        Tone,
        NotMark,
    }

    private enum Action : byte
    {
        None,
        /// <summary>Shift the mark down.</summary>
        ShiftDown,
        /// <summary>Shift the mark left.</summary>
        ShiftLeft,
        /// <summary>Shift the mark down and left.</summary>
        ShiftDownLeft,
        /// <summary>Remove the base's descender.</summary>
        RemoveDescender,
    }

    // The clusters above (T0 to T3, the higher the less room) and below (B0 no descender, B1 a removable one, B2 a strict
    // one) the base: where each consonant type starts, then the action and next state for each mark type.
    private static ReadOnlySpan<byte> AboveStart => [0, 1, 0, 0, 3];
    private static ReadOnlySpan<byte> BelowStart => [0, 0, 1, 2, 2];

    private static readonly (Action Action, byte Next)[] s_above =
    [
        /* T0 */ (Action.None, 3), (Action.None, 0), (Action.ShiftDown, 3),
        /* T1 */ (Action.ShiftLeft, 2), (Action.None, 1), (Action.ShiftDownLeft, 2),
        /* T2 */ (Action.None, 3), (Action.None, 2), (Action.ShiftLeft, 3),
        /* T3 */ (Action.None, 3), (Action.None, 3), (Action.None, 3),
    ];

    private static readonly (Action Action, byte Next)[] s_below =
    [
        /* B0 */ (Action.None, 0), (Action.None, 2), (Action.None, 0),
        /* B1 */ (Action.None, 1), (Action.RemoveDescender, 2), (Action.None, 1),
        /* B2 */ (Action.None, 2), (Action.ShiftDown, 2), (Action.None, 2),
    ];

    // The private-use glyphs for each action: character, Windows code point, Mac code point.
    private static readonly (ushort Char, ushort Windows, ushort Mac)[] s_shiftDown =
    [
        (0x0E48, 0xF70A, 0xF88B), // MAI EK
        (0x0E49, 0xF70B, 0xF88E), // MAI THO
        (0x0E4A, 0xF70C, 0xF891), // MAI TRI
        (0x0E4B, 0xF70D, 0xF894), // MAI CHATTAWA
        (0x0E4C, 0xF70E, 0xF897), // THANTHAKHAT
        (0x0E38, 0xF718, 0xF89B), // SARA U
        (0x0E39, 0xF719, 0xF89C), // SARA UU
        (0x0E3A, 0xF71A, 0xF89D), // PHINTHU
    ];

    private static readonly (ushort Char, ushort Windows, ushort Mac)[] s_shiftDownLeft =
    [
        (0x0E48, 0xF705, 0xF88C), // MAI EK
        (0x0E49, 0xF706, 0xF88F), // MAI THO
        (0x0E4A, 0xF707, 0xF892), // MAI TRI
        (0x0E4B, 0xF708, 0xF895), // MAI CHATTAWA
        (0x0E4C, 0xF709, 0xF898), // THANTHAKHAT
    ];

    private static readonly (ushort Char, ushort Windows, ushort Mac)[] s_shiftLeft =
    [
        (0x0E48, 0xF713, 0xF88A), // MAI EK
        (0x0E49, 0xF714, 0xF88D), // MAI THO
        (0x0E4A, 0xF715, 0xF890), // MAI TRI
        (0x0E4B, 0xF716, 0xF893), // MAI CHATTAWA
        (0x0E4C, 0xF717, 0xF896), // THANTHAKHAT
        (0x0E31, 0xF710, 0xF884), // MAI HAN-AKAT
        (0x0E34, 0xF701, 0xF885), // SARA I
        (0x0E35, 0xF702, 0xF886), // SARA II
        (0x0E36, 0xF703, 0xF887), // SARA UE
        (0x0E37, 0xF704, 0xF888), // SARA UEE
        (0x0E47, 0xF712, 0xF889), // MAITAIKHU
        (0x0E4D, 0xF711, 0xF899), // NIKHAHIT
    ];

    private static readonly (ushort Char, ushort Windows, ushort Mac)[] s_removeDescender =
    [
        (0x0E0D, 0xF70F, 0xF89A), // YO YING
        (0x0E10, 0xF700, 0xF89E), // THO THAN
    ];

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.ByGdefLate;

    public override bool FallbackPosition => false;

    public override void PreprocessText(ShapePlan plan, GlyphBuffer buffer, Typeface typeface)
    {
        DecomposeSaraAm(buffer);
        // A font with Thai GSUB does the rest itself.
        if (buffer.Script == Script.Thai && !plan.FoundScript[0]) ShapeWithPrivateUse(buffer, typeface.Face);
    }

    /// <summary>
    /// Decomposes each SARA AM (U+0E33, Lao U+0EB3) into NIKHAHIT and SARA AA and moves the NIKHAHIT before the
    /// above-base marks right before it: <c>0E14 0E4B 0E33</c> becomes <c>0E14 0E4D 0E4B 0E32</c>. Only a NIKHAHIT from
    /// a SARA AM moves. It joins the cluster before it, and takes the general category of a nonspacing mark so that
    /// its width is zeroed as a mark's.
    /// </summary>
    private static void DecomposeSaraAm(GlyphBuffer buffer)
    {
        // The Lao characters are the Thai ones plus 0x80.
        static bool IsSaraAm(int u) => (u & ~0x80) == 0x0E33;
        static bool IsAboveBaseMark(int u)
        {
            u &= ~0x80;
            return u is (>= 0x0E34 and <= 0x0E37) or (>= 0x0E47 and <= 0x0E4E) or 0x0E31 or 0x0E3B;
        }

        buffer.ClearOutput();
        var count = buffer.Length;
        while (buffer.Index < count)
        {
            var u = buffer.Current.Codepoint;
            if (!IsSaraAm(u))
            {
                if (!buffer.NextGlyph()) break;
                continue;
            }

            if (!buffer.OutputGlyph(u - 0x0E33 + 0x0E4D)) break;
            buffer.OutInfo[buffer.OutLength - 1].SetContinuation();
            if (!buffer.ReplaceGlyph(u - 1)) break;

            var end = buffer.OutLength;
            var output = buffer.OutInfo;
            output[end - 2].SetGeneralCategory(GeneralCategory.NonspacingMark);

            var start = end - 2;
            while (start > 0 && IsAboveBaseMark(output[start - 1].Codepoint)) start--;
            if (start + 2 < end)
            {
                // Move the NIKHAHIT (at end - 2) to the start.
                buffer.MergeOutClusters(start, end);
                var nikhahit = output[end - 2];
                Array.Copy(output, start, output, start + 1, end - start - 2);
                output[start] = nikhahit;
            }

            // NIKHAHIT is combining, so the decomposition joins the cluster before it.
            if (start > 0) buffer.MergeOutClusters(start - 1, end);
        }
        _ = buffer.Sync();
    }

    /// <summary>
    /// Replaces marks that would collide, and consonants whose descender a below mark would hit, with the private-use
    /// glyphs that draw them shifted or without the descender, Windows' if the font has them, else the Mac's.
    /// </summary>
    private static void ShapeWithPrivateUse(GlyphBuffer buffer, FontFace face)
    {
        int above = AboveStart[(int)ConsonantType.NotConsonant];
        int below = BelowStart[(int)ConsonantType.NotConsonant];
        var baseIndex = 0;
        var info = buffer.Info;
        for (var i = 0; i < buffer.Length; i++)
        {
            var markType = MarkTypeOf(info[i].Codepoint);
            if (markType == MarkType.NotMark)
            {
                var consonantType = (int)ConsonantTypeOf(info[i].Codepoint);
                above = AboveStart[consonantType];
                below = BelowStart[consonantType];
                baseIndex = i;
                continue;
            }

            var aboveEdge = s_above[(above * 3) + (int)markType];
            var belowEdge = s_below[(below * 3) + (int)markType];
            above = aboveEdge.Next;
            below = belowEdge.Next;

            // At least one of the two actions is none.
            var action = aboveEdge.Action != Action.None ? aboveEdge.Action : belowEdge.Action;
            buffer.UnsafeToBreak(baseIndex, i);
            if (action == Action.RemoveDescender) info[baseIndex].Codepoint = PrivateUse(info[baseIndex].Codepoint, action, face);
            else info[i].Codepoint = PrivateUse(info[i].Codepoint, action, face);
        }
    }

    private static ConsonantType ConsonantTypeOf(int u) => u switch
    {
        0x0E1B or 0x0E1D or 0x0E1F => ConsonantType.Ascender,
        0x0E0D or 0x0E10 => ConsonantType.RemovableDescender,
        0x0E0E or 0x0E0F => ConsonantType.StrictDescender,
        >= 0x0E01 and <= 0x0E2E => ConsonantType.Normal,
        _ => ConsonantType.NotConsonant,
    };

    private static MarkType MarkTypeOf(int u) => u switch
    {
        0x0E31 or (>= 0x0E34 and <= 0x0E37) or 0x0E47 or 0x0E4D or 0x0E4E => MarkType.AboveVowel,
        >= 0x0E38 and <= 0x0E3A => MarkType.BelowVowel,
        >= 0x0E48 and <= 0x0E4C => MarkType.Tone,
        _ => MarkType.NotMark,
    };

    /// <summary>The private-use character for <paramref name="u"/> under <paramref name="action"/> that the font has, else <paramref name="u"/>.</summary>
    private static int PrivateUse(int u, Action action, FontFace face)
    {
        var mappings = action switch
        {
            Action.ShiftDown => s_shiftDown,
            Action.ShiftDownLeft => s_shiftDownLeft,
            Action.ShiftLeft => s_shiftLeft,
            Action.RemoveDescender => s_removeDescender,
            _ => null,
        };
        if (mappings is null) return u;
        foreach (var (c, windows, mac) in mappings)
        {
            if (c != u) continue;
            if (face.TryGetGlyph(windows, out _)) return windows;
            if (face.TryGetGlyph(mac, out _)) return mac;
            break;
        }
        return u;
    }
}
