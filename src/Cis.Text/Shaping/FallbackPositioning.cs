namespace Cis.Text;

/// <summary>
/// What shaping does for fonts that lack what it needs: widths for spaces the font has no glyph for, and marks placed
/// around their base by combining class when the font has no GPOS. Ported from HarfBuzz's
/// <c>hb-ot-shape-fallback.cc</c>.
/// </summary>
internal static class FallbackPositioning
{
    // Unicode canonical combining classes that name positions.
    private const int AttachedBelowLeft = 200;
    private const int AttachedBelow = 202;
    private const int AttachedAbove = 214;
    private const int AttachedAboveRight = 216;
    private const int BelowLeft = 218;
    private const int Below = 220;
    private const int BelowRight = 222;
    private const int AboveLeft = 228;
    private const int Above = 230;
    private const int AboveRight = 232;
    private const int DoubleBelow = 233;
    private const int DoubleAbove = 234;

    /// <summary>Gives nonspacing marks the positional class fallback placement uses (Hebrew, Arabic, Thai, Lao and Tibetan marks have their own).</summary>
    public static void RecategorizeMarks(GlyphBuffer buffer)
    {
        var info = buffer.Info;
        for (var i = 0; i < buffer.Length; i++)
        {
            if (info[i].GeneralCategory != GeneralCategory.NonspacingMark) continue;
            info[i].SetModifiedCombiningClass(Recategorize(info[i].Codepoint, info[i].ModifiedCombiningClass));
        }
    }

    private static int Recategorize(int u, int @class)
    {
        if (@class >= 200) return @class;

        // Thai and Lao need some per-character work.
        if ((u & ~0xFF) == 0x0E00)
        {
            if (@class == 0)
            {
                @class = u switch
                {
                    0x0E31 or 0x0E34 or 0x0E35 or 0x0E36 or 0x0E37 or 0x0E47 or 0x0E4C or 0x0E4D or 0x0E4E => AboveRight,
                    0x0EB1 or 0x0EB4 or 0x0EB5 or 0x0EB6 or 0x0EB7 or 0x0EBB or 0x0ECC or 0x0ECD => Above,
                    0x0EBC => Below,
                    _ => @class,
                };
            }
            else if (u == 0x0E3A)
            {
                // The Thai virama is below right.
                @class = BelowRight;
            }
        }

        return @class switch
        {
            // Hebrew (as modified): sheva, hataf segol, hataf patah, hataf qamats, hiriq, tsere, segol, patah,
            // qamats, qubuts, meteg.
            22 or 15 or 16 or 17 or 23 or 18 or 19 or 20 or 21 or 24 or 25 => Below,
            13 => AttachedAbove, // rafe
            10 => AboveRight, // shin dot
            11 or 14 => AboveLeft, // sin dot; holam
            26 => Above, // point varika
            12 => @class, // dagesh
            // Arabic and Syriac (as modified): fathatan, dammatan, fatha, damma, shadda, sukun, superscript alef and alaph.
            28 or 29 or 31 or 32 or 27 or 34 or 35 or 36 => Above,
            30 or 33 => Below, // kasratan, kasra
            3 => BelowRight, // Thai sara u, sara uu
            107 => AboveRight, // Thai mai
            118 => Below, // Lao sign u, sign uu
            122 => Above, // Lao mai
            129 => Below, // Tibetan sign aa
            132 => Above, // Tibetan sign i
            131 => Below, // Tibetan sign u
            _ => @class,
        };
    }

    /// <summary>Gives the spaces normalization drew with the space glyph the widths they stand for.</summary>
    public static void Spaces(GlyphBuffer buffer, Typeface typeface)
    {
        var info = buffer.Info;
        var positions = buffer.Positions;
        var em = typeface.Face.UnitsPerEm;
        for (var i = 0; i < buffer.Length; i++)
        {
            if (!info[i].IsUnicodeSpace || info[i].IsLigated) continue;
            var type = info[i].SpaceFallback;
            switch (type)
            {
                case SpaceFallback.Em:
                case SpaceFallback.Em2:
                case SpaceFallback.Em3:
                case SpaceFallback.Em4:
                case SpaceFallback.Em5:
                case SpaceFallback.Em6:
                case SpaceFallback.Em16:
                    positions[i].XAdvance = (em + ((int)type / 2)) / (int)type;
                    break;
                case SpaceFallback.Em4Of18:
                    positions[i].XAdvance = em * 4 / 18;
                    break;
                case SpaceFallback.Figure:
                    for (var digit = '0'; digit <= '9'; digit++)
                    {
                        if (typeface.Face.TryGetGlyph(digit, out var glyph))
                        {
                            positions[i].XAdvance = typeface.GetShapingAdvance(glyph);
                            break;
                        }
                    }
                    break;
                case SpaceFallback.Punctuation:
                    if (typeface.Face.TryGetGlyph('.', out var period) || typeface.Face.TryGetGlyph(',', out period))
                        positions[i].XAdvance = typeface.GetShapingAdvance(period);
                    break;
                case SpaceFallback.Narrow:
                    // Half the font's space: Unicode suggests a quarter or fifth of an em, about many fonts' space.
                    positions[i].XAdvance /= 2;
                    break;
                default:
                    break;
            }
        }
    }

    /// <summary>Places marks around their bases by combining class, for fonts without GPOS.</summary>
    public static void Marks(ShapePlan plan, GlyphBuffer buffer, Typeface typeface, bool adjustOffsetsWhenZeroing)
    {
        var info = buffer.Info;
        var start = 0;
        var count = buffer.Length;
        for (var i = 1; i < count; i++)
        {
            if (!info[i].IsUnicodeMark && !info[i].IsHidden && !info[i].IsDefaultIgnorable)
            {
                PositionCluster(plan, buffer, typeface, start, i, adjustOffsetsWhenZeroing);
                start = i;
            }
        }
        PositionCluster(plan, buffer, typeface, start, count, adjustOffsetsWhenZeroing);
    }

    private static void PositionCluster(ShapePlan plan, GlyphBuffer buffer, Typeface typeface, int start, int end, bool adjustOffsetsWhenZeroing)
    {
        if (end - start < 2) return;
        var info = buffer.Info;
        for (var i = start; i < end; i++)
        {
            if (info[i].IsUnicodeMark) continue;
            // The base's marks.
            int j;
            for (j = i + 1; j < end; j++)
            {
                if (info[j].IsHidden || info[j].IsDefaultIgnorable) continue;
                if (!info[j].IsUnicodeMark) break;
            }
            PositionAroundBase(plan, buffer, typeface, i, j, adjustOffsetsWhenZeroing);
            i = j - 1;
        }
    }

    private static void PositionAroundBase(ShapePlan plan, GlyphBuffer buffer, Typeface typeface, int @base, int end, bool adjustOffsetsWhenZeroing)
    {
        buffer.UnsafeToBreak(@base, end);
        var info = buffer.Info;
        var positions = buffer.Positions;
        if (!typeface.TryGetShapingExtents(info[@base].Codepoint, out var baseExtents))
        {
            // Without extents, zero the marks and go home.
            ZeroMarkAdvances(buffer, @base + 1, end, adjustOffsetsWhenZeroing);
            return;
        }
        var box = new Box(
            0, // the advance, not the ink, places marks horizontally; it works for glyphs without ink too
            Saturating.Add(baseExtents.YBearing, positions[@base].YOffset),
            typeface.GetShapingAdvance(info[@base].Codepoint),
            baseExtents.Height);

        var ligatureId = info[@base].LigatureId;
        var componentCount = info[@base].LigatureComponentCount;
        var forward = buffer.Direction == TextDirection.LeftToRight;
        int xOffset = 0, yOffset = 0;
        if (forward)
        {
            xOffset = Saturating.Negate(positions[@base].XAdvance);
            yOffset = Saturating.Negate(positions[@base].YAdvance);
        }

        var componentBox = box;
        var lastComponent = -1;
        var lastClass = 255;
        var clusterBox = box;
        for (var i = @base + 1; i < end; i++)
        {
            var markClass = info[i].ModifiedCombiningClass;
            if (markClass != 0)
            {
                if (componentCount > 1)
                {
                    var component = info[i].LigatureComponent - 1;
                    // Attach to the last component unless the mark belongs to this ligature.
                    if (ligatureId == 0 || ligatureId != info[i].LigatureId || component >= componentCount) component = componentCount - 1;
                    if (lastComponent != component)
                    {
                        lastComponent = component;
                        lastClass = 255;
                        componentBox = box;
                        var leftToRight = plan.Direction == TextDirection.LeftToRight;
                        var slot = leftToRight ? component : componentCount - 1 - component;
                        componentBox.XBearing = Saturating.Clamp(componentBox.XBearing + ((long)slot * componentBox.Width / componentCount));
                        componentBox.Width /= componentCount;
                    }
                }
                if (lastClass != markClass)
                {
                    lastClass = markClass;
                    clusterBox = componentBox;
                }
                PositionMark(buffer, typeface, ref clusterBox, i, markClass);
                ref var p = ref positions[i];
                p.XAdvance = 0;
                p.YAdvance = 0;
                p.XOffset = Saturating.Add(p.XOffset, xOffset);
                p.YOffset = Saturating.Add(p.YOffset, yOffset);
            }
            else if (forward)
            {
                xOffset = Saturating.Subtract(xOffset, positions[i].XAdvance);
                yOffset = Saturating.Subtract(yOffset, positions[i].YAdvance);
            }
            else
            {
                xOffset = Saturating.Add(xOffset, positions[i].XAdvance);
                yOffset = Saturating.Add(yOffset, positions[i].YAdvance);
            }
        }
    }

    private static void PositionMark(GlyphBuffer buffer, Typeface typeface, ref Box box, int i, int markClass)
    {
        if (!typeface.TryGetShapingExtents(buffer.Info[i].Codepoint, out var mark)) return;
        var yGap = typeface.Face.UnitsPerEm / 16;
        ref var p = ref buffer.Positions[i];
        p.XOffset = 0;
        p.YOffset = 0;

        switch (markClass)
        {
            case DoubleBelow or DoubleAbove when buffer.Direction == TextDirection.LeftToRight:
                p.XOffset = Saturating.Clamp((long)box.XBearing + box.Width - (mark.Width / 2) - mark.XBearing);
                break;
            case DoubleBelow or DoubleAbove:
                p.XOffset = Saturating.Clamp((long)box.XBearing - (mark.Width / 2) - mark.XBearing);
                break;
            case AttachedBelowLeft or BelowLeft or AboveLeft:
                p.XOffset = Saturating.Subtract(box.XBearing, mark.XBearing);
                break;
            case AttachedAboveRight or BelowRight or AboveRight:
                p.XOffset = Saturating.Clamp((long)box.XBearing + box.Width - mark.Width - mark.XBearing);
                break;
            default:
                // Centered.
                p.XOffset = Saturating.Clamp((long)box.XBearing + (((long)box.Width - mark.Width) / 2) - mark.XBearing);
                break;
        }

        switch (markClass)
        {
            case DoubleBelow or BelowLeft or Below or BelowRight:
            case AttachedBelowLeft or AttachedBelow:
                if (markClass is DoubleBelow or BelowLeft or Below or BelowRight) box.Height = Saturating.Subtract(box.Height, yGap);
                p.YOffset = Saturating.Clamp((long)box.YBearing + box.Height - mark.YBearing);
                // Never shift a mark below up.
                if ((yGap > 0) == (p.YOffset > 0))
                {
                    box.Height = Saturating.Subtract(box.Height, p.YOffset);
                    p.YOffset = 0;
                }
                box.Height = Saturating.Add(box.Height, mark.Height);
                break;
            case DoubleAbove or AboveLeft or Above or AboveRight:
            case AttachedAbove or AttachedAboveRight:
                if (markClass is DoubleAbove or AboveLeft or Above or AboveRight)
                {
                    box.YBearing = Saturating.Add(box.YBearing, yGap);
                    box.Height = Saturating.Subtract(box.Height, yGap);
                }
                p.YOffset = Saturating.Clamp((long)box.YBearing - mark.YBearing - mark.Height);
                // Don't shift a mark above down too far.
                if ((yGap > 0) != (p.YOffset > 0))
                {
                    var correction = -(p.YOffset / 2);
                    box.YBearing = Saturating.Add(box.YBearing, correction);
                    box.Height = Saturating.Subtract(box.Height, correction);
                    p.YOffset = Saturating.Add(p.YOffset, correction);
                }
                box.YBearing = Saturating.Subtract(box.YBearing, mark.Height);
                box.Height = Saturating.Add(box.Height, mark.Height);
                break;
            default:
                break;
        }
    }

    private static void ZeroMarkAdvances(GlyphBuffer buffer, int start, int end, bool adjustOffsetsWhenZeroing)
    {
        var info = buffer.Info;
        var positions = buffer.Positions;
        for (var i = start; i < end; i++)
        {
            if (info[i].GeneralCategory != GeneralCategory.NonspacingMark) continue;
            if (adjustOffsetsWhenZeroing)
            {
                positions[i].XOffset = Saturating.Subtract(positions[i].XOffset, positions[i].XAdvance);
                positions[i].YOffset = Saturating.Subtract(positions[i].YOffset, positions[i].YAdvance);
            }
            positions[i].XAdvance = 0;
            positions[i].YAdvance = 0;
        }
    }

    /// <summary>The area marks are stacked against, changed as each is placed (HarfBuzz's working extents).</summary>
    private struct Box(int xBearing, int yBearing, int width, int height)
    {
        public int XBearing = xBearing;
        public int YBearing = yBearing;
        public int Width = width;
        public int Height = height;
    }
}
