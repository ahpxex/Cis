namespace Cis.Text;

/// <summary>
/// Myanmar (HarfBuzz's <c>hb-ot-shaper-myanmar</c>): splits the text into syllables, gives a broken one a dotted
/// circle, and sorts each syllable into the visual order of Microsoft's Myanmar specification
/// (https://docs.microsoft.com/en-us/typography/script-development/myanmar): a kinzi (RA ASAT VIRAMA) after the base,
/// the medial RA and pre-base vowels before it. The basic features then apply one at a time within each syllable,
/// the others all at once.
/// </summary>
/// <remarks>
/// Text written for fonts of the Zawgyi encoding, which HarfBuzz shapes without any of this when asked for its
/// private script, is shaped as Myanmar: Cis takes scripts from the text, which can't tell Zawgyi apart.
/// </remarks>
internal sealed class MyanmarShaper : ScriptShaper
{
    public static readonly MyanmarShaper Instance = new();

    private static readonly uint[] s_basicFeatures = [Tags.Make("rphf"), Tags.Make("pref"), Tags.Make("blwf"), Tags.Make("pstf")];

    private static readonly uint[] s_otherFeatures = [Tags.Make("pres"), Tags.Make("abvs"), Tags.Make("blws"), Tags.Make("psts")];

    /// <summary>
    /// The categories of the glyph a syllable is built on (vowels and placeholders count: they can't be in a consonant
    /// syllable, so treating them as consonants makes a vowel syllable come out right too).
    /// </summary>
    private const uint ConsonantFlags = (1u << (int)IndicCategory.C) | (1u << (int)IndicCategory.CS) | (1u << (int)IndicCategory.Ra) |
        (1u << (int)IndicCategory.IV) | (1u << (int)IndicCategory.GB) | (1u << (int)IndicCategory.DottedCircle);

    private static readonly Comparison<GlyphInfo> s_byPosition = static (a, b) => a.ShaperData - b.ShaperData;

    private MyanmarShaper()
    {
    }

    public override NormalizationMode NormalizationMode => NormalizationMode.ComposedDiacriticsNoShortCircuit;

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.ByGdefEarly;

    public override bool FallbackPosition => false;

    public override void CollectFeatures(ShapePlanBuilder builder)
    {
        // Before any lookups.
        builder.AddSubstitutionPause(SetupSyllables);

        builder.EnableFeature("locl", FeatureFlags.PerSyllable);
        // The Indic specifications don't ask for ccmp, but where a font uses it, it's typically for the start.
        builder.EnableFeature("ccmp", FeatureFlags.PerSyllable);

        builder.AddSubstitutionPause(Reorder);

        foreach (var tag in s_basicFeatures)
        {
            builder.EnableFeature(tag, FeatureFlags.ManualZwj | FeatureFlags.PerSyllable);
            builder.AddSubstitutionPause(null);
        }
        // The syllables aren't needed after this.
        builder.AddSubstitutionPause(null);

        foreach (var tag in s_otherFeatures) builder.EnableFeature(tag, FeatureFlags.ManualZwj);
    }

    /// <summary>Records each character's category; positions are given once the syllables are known.</summary>
    public override void SetupMasks(ShapePlan plan, GlyphBuffer buffer, Typeface typeface)
    {
        var info = buffer.Info;
        for (var i = 0; i < buffer.Length; i++) info[i].ShaperCategory = (byte)IndicCharacters.CategoryOf(info[i].Codepoint);
    }

    private static bool SetupSyllables(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        var buffer = context.Buffer;
        SyllableMachines.Myanmar.Find(buffer);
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
        var changed = SyllabicShaping.InsertDottedCircles(buffer, typeface.Face, (int)MyanmarSyllableType.BrokenCluster, (byte)IndicCategory.DottedCircle);
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.SyllableEnd(start);
            // A broken syllable has its dotted circle now, and is reordered as a consonant syllable.
            if ((MyanmarSyllableType)(buffer.Info[start].Syllable & 0x0F) != MyanmarSyllableType.NonMyanmarCluster)
                ReorderConsonantSyllable(buffer, start, end);
            start = end;
        }
        return changed;
    }

    private static bool IsConsonant(in GlyphInfo info) =>
        // Once a glyph has ligated, all bets are off.
        !info.IsLigated && info.ShaperCategory < 32 && ((1u << info.ShaperCategory) & ConsonantFlags) != 0;

    /// <summary>Gives each glyph of the syllable its position and sorts the syllable by them.</summary>
    private static void ReorderConsonantSyllable(GlyphBuffer buffer, int start, int end)
    {
        var info = buffer.Info;

        // The base: the first consonant, after a kinzi if the syllable starts with one.
        var baseIndex = end;
        var hasKinzi = false;
        var limit = start;
        if (start + 3 <= end && (IndicCategory)info[start].ShaperCategory == IndicCategory.Ra &&
            (IndicCategory)info[start + 1].ShaperCategory == IndicCategory.As && (IndicCategory)info[start + 2].ShaperCategory == IndicCategory.H)
        {
            limit += 3;
            baseIndex = start;
            hasKinzi = true;
        }
        if (!hasKinzi) baseIndex = limit;
        for (var i = limit; i < end; i++)
        {
            if (IsConsonant(info[i]))
            {
                baseIndex = i;
                break;
            }
        }

        // Positions: the kinzi after the base, what precedes the base before it, and what follows it by its category.
        var j = start;
        for (; j < start + (hasKinzi ? 3 : 0); j++) info[j].ShaperData = (byte)IndicPosition.AfterMain;
        for (; j < baseIndex; j++) info[j].ShaperData = (byte)IndicPosition.PreC;
        if (j < end) info[j++].ShaperData = (byte)IndicPosition.BaseC;
        var position = IndicPosition.AfterMain;
        for (; j < end; j++)
        {
            var category = (IndicCategory)info[j].ShaperCategory;
            if (category == IndicCategory.MR)
            {
                // The medial RA goes before the base.
                info[j].ShaperData = (byte)IndicPosition.PreC;
            }
            else if (category == IndicCategory.VPre)
            {
                info[j].ShaperData = (byte)IndicPosition.PreM;
            }
            else if (category == IndicCategory.VS)
            {
                info[j].ShaperData = info[j - 1].ShaperData;
            }
            else if (position == IndicPosition.AfterMain && category == IndicCategory.VBlw)
            {
                position = IndicPosition.BelowC;
                info[j].ShaperData = (byte)position;
            }
            else if (position == IndicPosition.BelowC && category == IndicCategory.A)
            {
                info[j].ShaperData = (byte)IndicPosition.BeforeSub;
            }
            else if (position == IndicPosition.BelowC && category == IndicCategory.VBlw)
            {
                info[j].ShaperData = (byte)position;
            }
            else if (position == IndicPosition.BelowC)
            {
                position = IndicPosition.AfterSub;
                info[j].ShaperData = (byte)position;
            }
            else
            {
                info[j].ShaperData = (byte)position;
            }
        }

        buffer.Sort(start, end, s_byPosition);

        // Pre-base vowels come out in reverse order; put them back, each with the selectors and such after it
        // (https://github.com/harfbuzz/harfbuzz/issues/3863).
        int firstLeftMatra = end, lastLeftMatra = end;
        for (var i = start; i < end; i++)
        {
            if ((IndicPosition)info[i].ShaperData != IndicPosition.PreM) continue;
            if (firstLeftMatra == end) firstLeftMatra = i;
            lastLeftMatra = i;
        }
        if (firstLeftMatra < lastLeftMatra)
        {
            buffer.ReverseRange(firstLeftMatra, lastLeftMatra + 1);
            var k = firstLeftMatra;
            for (var i = k; i <= lastLeftMatra; i++)
            {
                if ((IndicCategory)info[i].ShaperCategory != IndicCategory.VPre) continue;
                buffer.ReverseRange(k, i + 1);
                k = i + 1;
            }
        }
    }
}
