namespace Cis.Text;

/// <summary>
/// Hangul (HarfBuzz's <c>hb-ot-shaper-hangul</c>): composes jamo sequences into precomposed syllables the font has,
/// otherwise decomposes syllables into jamo and applies the <c>ljmo</c>, <c>vjmo</c> and <c>tjmo</c> features to
/// them; moves a tone mark in front of its syllable. No normalization and no mark zeroing.
/// </summary>
internal sealed class HangulShaper : ScriptShaper
{
    public static readonly HangulShaper Instance = new();

    // The jamo feature each glyph gets, kept in GlyphInfo.ShaperData; 0 is none.
    private const byte None = 0, Leading = 1, Vowel = 2, Trailing = 3;

    private static readonly uint[] s_features = [0, Tags.Make("ljmo"), Tags.Make("vjmo"), Tags.Make("tjmo")];

    // Algorithmic syllable composition (Unicode chapter 3.12).
    private const int LBase = 0x1100, VBase = 0x1161, TBase = 0x11A7, SBase = 0xAC00;
    private const int LCount = 19, VCount = 21, TCount = 28, NCount = VCount * TCount, SCount = LCount * NCount;

    private HangulShaper()
    {
    }

    public override NormalizationMode NormalizationMode => NormalizationMode.None;

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.None;

    public override void CollectFeatures(ShapePlanBuilder builder)
    {
        for (var i = Leading; i <= Trailing; i++) builder.AddFeature(s_features[i]);
    }

    /// <summary>
    /// Gives <c>calt</c> its own mask, so it can be kept off jamo: Uniscribe doesn't apply it to Hangul, and fonts such
    /// as Noto Sans CJK put jamo lookups in it (https://github.com/harfbuzz/harfbuzz/discussions/4853).
    /// </summary>
    public override void OverrideFeatures(ShapePlanBuilder builder) => builder.AddFeature("calt");

    public override object? CreatePlanData(ShapePlan plan)
    {
        var masks = new uint[s_features.Length];
        for (var i = Leading; i <= Trailing; i++) masks[i] = plan.GetOneMask(s_features[i]);
        return new PlanData(masks, plan.GetOneMask(Tags.Make("calt")));
    }

    private static bool IsCombiningL(int u) => u is >= LBase and < LBase + LCount;

    private static bool IsCombiningV(int u) => u is >= VBase and < VBase + VCount;

    private static bool IsCombiningT(int u) => u is > TBase and < TBase + TCount;

    private static bool IsCombinedS(int u) => u is >= SBase and < SBase + SCount;

    private static bool IsL(int u) => u is (>= 0x1100 and <= 0x115F) or (>= 0xA960 and <= 0xA97C);

    private static bool IsV(int u) => u is (>= 0x1160 and <= 0x11A7) or (>= 0xD7B0 and <= 0xD7C6);

    private static bool IsT(int u) => u is (>= 0x11A8 and <= 0x11FF) or (>= 0xD7CB and <= 0xD7FB);

    private static bool IsTone(int u) => u is 0x302E or 0x302F;

    private static bool HasGlyph(Typeface typeface, int u) => typeface.Face.TryGetGlyph(u, out _);

    private static bool IsZeroWidth(Typeface typeface, int u) => typeface.Face.TryGetGlyph(u, out var glyph) && typeface.GetShapingAdvance(glyph) == 0;

    /// <summary>
    /// Composes or decomposes each syllable: a whole syllable the font has precomposed stays (or becomes) one glyph,
    /// anything else becomes jamo marked for the jamo features. A tone mark after a syllable moves in front of it unless
    /// its glyph has no width (it's then drawn over the syllable); a tone mark without one gets a dotted circle.
    /// </summary>
    public override void PreprocessText(ShapePlan plan, GlyphBuffer buffer, Typeface typeface)
    {
        buffer.ClearOutput();
        // The extent of the last syllable in the output; valid only when start < end.
        int start = 0, end = 0;
        var count = buffer.Length;
        Span<int> glyphs = stackalloc int[3];
        buffer.Index = 0;
        while (buffer.Index < count && buffer.Successful)
        {
            var u = buffer.Current.Codepoint;
            if (IsTone(u))
            {
                if (start < end && end == buffer.OutLength)
                {
                    // The tone mark follows a syllable: move it in front, unless it has no width.
                    buffer.UnsafeToBreakFromOutBuffer(start, buffer.Index);
                    if (!buffer.NextGlyph()) break;
                    if (!IsZeroWidth(typeface, u))
                    {
                        buffer.MergeOutClusters(start, end + 1);
                        var info = buffer.OutInfo;
                        var tone = info[end];
                        Array.Copy(info, start, info, start + 1, end - start);
                        info[start] = tone;
                    }
                }
                else if (HasGlyph(typeface, 0x25CC))
                {
                    // No syllable to carry it: give it a dotted circle, before or after as it has width or not.
                    var zeroWidth = IsZeroWidth(typeface, u);
                    glyphs[0] = zeroWidth ? 0x25CC : u;
                    glyphs[1] = zeroWidth ? u : 0x25CC;
                    buffer.ReplaceGlyphs(1, glyphs[..2]);
                }
                else
                {
                    buffer.NextGlyph();
                }
                start = end = buffer.OutLength;
                continue;
            }

            // A possible syllable start; used only if end moves past it.
            start = buffer.OutLength;

            if (IsL(u) && buffer.Index + 1 < count)
            {
                var l = u;
                var v = buffer.Info[buffer.Index + 1].Codepoint;
                if (IsV(v))
                {
                    // <L,V> or <L,V,T>.
                    var t = 0;
                    var tIndex = 0;
                    if (buffer.Index + 2 < count)
                    {
                        t = buffer.Info[buffer.Index + 2].Codepoint;
                        if (IsT(t)) tIndex = t - TBase; // used only when t is a combining T
                        else t = 0;
                    }
                    buffer.UnsafeToBreak(buffer.Index, buffer.Index + (t != 0 ? 3 : 2));

                    if (IsCombiningL(l) && IsCombiningV(v) && (t == 0 || IsCombiningT(t)))
                    {
                        var s = SBase + ((l - LBase) * NCount) + ((v - VBase) * TCount) + tIndex;
                        if (HasGlyph(typeface, s))
                        {
                            glyphs[0] = s;
                            buffer.ReplaceGlyphs(t != 0 ? 3 : 2, glyphs[..1]);
                            end = start + 1;
                            continue;
                        }
                    }

                    // Old Hangul without a precomposed character, or a font without the syllable: shape the jamo.
                    buffer.Current.ShaperData = Leading;
                    buffer.NextGlyph();
                    buffer.Current.ShaperData = Vowel;
                    buffer.NextGlyph();
                    if (t != 0)
                    {
                        buffer.Current.ShaperData = Trailing;
                        buffer.NextGlyph();
                        end = start + 3;
                    }
                    else
                    {
                        end = start + 2;
                    }
                    if (!buffer.Successful) break;
                    buffer.MergeOutClusters(start, end);
                    continue;
                }
            }
            else if (IsCombinedS(u))
            {
                // <LV>, <LVT> or <LV,T>.
                var s = u;
                var hasGlyph = HasGlyph(typeface, s);
                var lIndex = (s - SBase) / NCount;
                var nIndex = (s - SBase) % NCount;
                var vIndex = nIndex / TCount;
                var tIndex = nIndex % TCount;

                if (tIndex == 0 && buffer.Index + 1 < count && IsCombiningT(buffer.Info[buffer.Index + 1].Codepoint))
                {
                    // <LV,T>: compose if the font has the whole syllable.
                    var composed = s + (buffer.Info[buffer.Index + 1].Codepoint - TBase);
                    if (HasGlyph(typeface, composed))
                    {
                        glyphs[0] = composed;
                        buffer.ReplaceGlyphs(2, glyphs[..1]);
                        end = start + 1;
                        continue;
                    }
                    buffer.UnsafeToBreak(buffer.Index, buffer.Index + 2);
                }

                // Decompose a syllable the font lacks, or an <LV> before a T that doesn't combine with it.
                var tFollows = tIndex == 0 && buffer.Index + 1 < count && IsT(buffer.Info[buffer.Index + 1].Codepoint);
                if (!hasGlyph || tFollows)
                {
                    glyphs[0] = LBase + lIndex;
                    glyphs[1] = VBase + vIndex;
                    glyphs[2] = TBase + tIndex;
                    if (HasGlyph(typeface, glyphs[0]) && HasGlyph(typeface, glyphs[1]) && (tIndex == 0 || HasGlyph(typeface, glyphs[2])))
                    {
                        var length = tIndex != 0 ? 3 : 2;
                        buffer.ReplaceGlyphs(1, glyphs[..length]);
                        // An <LV> decomposed because of the T after it takes that T into the syllable.
                        if (hasGlyph && tIndex == 0)
                        {
                            buffer.NextGlyph();
                            length++;
                        }
                        if (!buffer.Successful) break;

                        var info = buffer.OutInfo;
                        end = start + length;
                        var i = start;
                        info[i++].ShaperData = Leading;
                        info[i++].ShaperData = Vowel;
                        if (i < end) info[i].ShaperData = Trailing;
                        buffer.MergeOutClusters(start, end);
                        continue;
                    }
                    if (tFollows) buffer.UnsafeToBreak(buffer.Index, buffer.Index + 2);
                }

                // A syllable kept whole.
                if (hasGlyph) end = start + 1;
            }

            // Not a syllable (or one kept whole): end stays at or before start unless set above, so no tone mark moves.
            buffer.NextGlyph();
        }
        buffer.Sync();
    }

    public override void SetupMasks(ShapePlan plan, GlyphBuffer buffer, Typeface typeface)
    {
        var data = (PlanData)plan.Data!;
        var info = buffer.Info;
        for (var i = 0; i < buffer.Length; i++)
        {
            info[i].Mask |= data.Masks[info[i].ShaperData];
            // Keep calt away from jamo (see OverrideFeatures).
            var u = info[i].Codepoint;
            if (IsL(u) || IsV(u) || IsT(u)) info[i].Mask &= ~data.CaltMask;
            info[i].ShaperData = None;
        }
    }

    private sealed record PlanData(uint[] Masks, uint CaltMask);
}
