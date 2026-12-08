namespace Cis.Text;

/// <summary>
/// Khmer (HarfBuzz's <c>hb-ot-shaper-khmer</c>): splits the text into syllables, gives a broken one a dotted circle,
/// moves a COENG RO (U+17D2 U+179A) and a pre-base vowel to the start of their syllable, and applies the basic
/// features within each syllable before the others. Split vowels are decomposed into their pre-base part (U+17C1)
/// and themselves, and the parts aren't composed again.
/// </summary>
/// <remarks>
/// The basic features apply all at once, without pauses between them, as Uniscribe does
/// (https://github.com/harfbuzz/harfbuzz/issues/974); the syllables aren't needed after them
/// (https://github.com/harfbuzz/harfbuzz/issues/3531).
/// </remarks>
internal sealed class KhmerShaper : ScriptShaper
{
    public static readonly KhmerShaper Instance = new();

    // The basic features, applied within each syllable, in this order in PlanData.Masks.
    private const int Pref = 0, Blwf = 1, Abvf = 2, Pstf = 3, Cfar = 4;

    private static readonly uint[] s_basicFeatures = [Tags.Make("pref"), Tags.Make("blwf"), Tags.Make("abvf"), Tags.Make("pstf"), Tags.Make("cfar")];

    // The other features, applied to all the text after the syllables.
    private static readonly uint[] s_otherFeatures = [Tags.Make("pres"), Tags.Make("abvs"), Tags.Make("blws"), Tags.Make("psts")];

    private KhmerShaper()
    {
    }

    public override NormalizationMode NormalizationMode => NormalizationMode.ComposedDiacriticsNoShortCircuit;

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.None;

    public override bool FallbackPosition => false;

    public override void CollectFeatures(ShapePlanBuilder builder)
    {
        // Before any lookups.
        builder.AddSubstitutionPause(SetupSyllables);
        builder.AddSubstitutionPause(Reorder);

        builder.EnableFeature("locl", FeatureFlags.PerSyllable);
        builder.EnableFeature("ccmp", FeatureFlags.PerSyllable);
        foreach (var tag in s_basicFeatures) builder.AddFeature(tag, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable);
        builder.AddSubstitutionPause(null);
        foreach (var tag in s_otherFeatures) builder.AddFeature(tag, FeatureFlags.GlobalManualJoiners);
    }

    /// <summary>The Khmer specification counts <c>clig</c> among the required features; <c>liga</c> is off.</summary>
    public override void OverrideFeatures(ShapePlanBuilder builder)
    {
        builder.EnableFeature("clig");
        builder.DisableFeature("liga");
    }

    public override object? CreatePlanData(ShapePlan plan)
    {
        var masks = new uint[s_basicFeatures.Length];
        for (var i = 0; i < masks.Length; i++) masks[i] = plan.GetOneMask(s_basicFeatures[i]);
        return new PlanData(masks);
    }

    /// <summary>Records each character's category; the masks are set once the syllables are known, after normalization.</summary>
    public override void SetupMasks(ShapePlan plan, GlyphBuffer buffer, Typeface typeface)
    {
        var info = buffer.Info;
        for (var i = 0; i < buffer.Length; i++) info[i].ShaperCategory = (byte)IndicCharacters.CategoryOf(info[i].Codepoint);
    }

    /// <summary>The split vowels, which Unicode doesn't decompose, decompose into U+17C1 and themselves.</summary>
    public override bool Decompose(ShapePlan plan, Typeface typeface, int ab, out int a, out int b)
    {
        if (ab is 0x17BE or 0x17BF or 0x17C0 or 0x17C4 or 0x17C5)
        {
            a = 0x17C1;
            b = ab;
            return true;
        }
        return base.Decompose(plan, typeface, ab, out a, out b);
    }

    /// <summary>A mark composes with nothing, so that the split vowels stay split.</summary>
    public override bool Compose(ShapePlan plan, int a, int b, out int ab)
    {
        if (CharacterData.Get(a).GeneralCategory is GeneralCategory.NonspacingMark or GeneralCategory.SpacingMark or GeneralCategory.EnclosingMark)
        {
            ab = 0;
            return false;
        }
        return base.Compose(plan, a, b, out ab);
    }

    private static bool SetupSyllables(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        var buffer = context.Buffer;
        SyllableMachines.Khmer.Find(buffer);
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.SyllableEnd(start);
            buffer.UnsafeToBreak(start, end);
            start = end;
        }
        return false;
    }

    private static bool Reorder(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        var buffer = context.Buffer;
        var changed = SyllabicShaping.InsertDottedCircles(buffer, typeface.Face, (int)KhmerSyllableType.BrokenCluster, (byte)IndicCategory.DottedCircle);
        var masks = ((PlanData)plan.Data!).Masks;
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.SyllableEnd(start);
            // A broken syllable has its dotted circle now, and is reordered as a consonant syllable.
            if ((KhmerSyllableType)(buffer.Info[start].Syllable & 0x0F) != KhmerSyllableType.NonKhmerCluster)
                ReorderConsonantSyllable(buffer, masks, start, end);
            start = end;
        }
        return changed;
    }

    /// <summary>
    /// Marks what follows the base for the below-, above- and post-base forms, and moves a COENG RO (among the first
    /// three COENGs) to the start for the pre-base form, marking what follows it for <c>cfar</c>, and a pre-base vowel
    /// to the start (https://docs.microsoft.com/en-us/typography/script-development/devanagari).
    /// </summary>
    private static void ReorderConsonantSyllable(GlyphBuffer buffer, uint[] masks, int start, int end)
    {
        var info = buffer.Info;
        var postBase = masks[Blwf] | masks[Abvf] | masks[Pstf];
        for (var i = start + 1; i < end; i++) info[i].Mask |= postBase;

        var coengs = 0;
        for (var i = start + 1; i < end; i++)
        {
            var category = (IndicCategory)info[i].ShaperCategory;
            if (category == IndicCategory.H && coengs <= 2 && i + 1 < end)
            {
                coengs++;
                if ((IndicCategory)info[i + 1].ShaperCategory != IndicCategory.Ra) continue;

                // Subscript type 2: the COENG RO moves to just before the base and takes the pre-base form.
                info[i].Mask |= masks[Pref];
                info[i + 1].Mask |= masks[Pref];
                buffer.MergeClusters(start, i + 2);
                var coeng = info[i];
                var ro = info[i + 1];
                Array.Copy(info, start, info, start + 2, i - start);
                info[start] = coeng;
                info[start + 1] = ro;

                // What follows takes 'cfar', which tells U+1784 U+17D2 U+179A U+17D2 U+1782 from U+1784 U+17D2 U+1782
                // U+17D2 U+179A in Microsoft's Khmer fonts.
                if (masks[Cfar] != 0)
                {
                    for (var j = i + 2; j < end; j++) info[j].Mask |= masks[Cfar];
                }
                coengs = 2; // done
            }
            else if (category == IndicCategory.VPre)
            {
                // The left part of a vowel moves to the start.
                buffer.MergeClusters(start, i + 1);
                var vowel = info[i];
                Array.Copy(info, start, info, start + 1, i - start);
                info[start] = vowel;
            }
        }
    }

    private sealed record PlanData(uint[] Masks);
}
