namespace Cis.Text;

/// <summary>
/// The Indic scripts of Unicode's first blocks: Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu, Kannada
/// and Malayalam (HarfBuzz's <c>hb-ot-shaper-indic</c>), following Microsoft's specifications
/// (https://docs.microsoft.com/en-us/typography/script-development/devanagari and the others). The text is split into
/// syllables; a broken one gets a dotted circle. Before the basic features, each syllable is put in the order the
/// features expect: its base consonant found, a Ra that becomes a reph marked, the left matras moved before the base,
/// marks kept with what they follow; the masks tell each feature which glyphs to form. The basic features then apply
/// one at a time within each syllable, and after them, from the forms they made, the left matras, the reph and a
/// pre-base-reordering consonant move to their final places. The other features apply all at once.
/// </summary>
/// <remarks>
/// <para>
/// The scripts have two sets of OpenType tags: the old ones (<c>deva</c>), with which some steps follow how old
/// Uniscribe shaped (a halant after the base moves after the last consonant, below-base forms apply after the base
/// only, the font's lookups for a consonant and a virama are matched with their context), and the new ones
/// (<c>dev2</c>). A font made for the third set (<c>dev3</c>) goes to the Universal Shaping Engine.
/// </para>
/// <para>
/// Where a consonant takes a below-base or post-base form is asked of the font, as the specification says: the
/// <c>blwf</c>, <c>vatu</c>, <c>pstf</c> and <c>pref</c> lookups are tried on it with the script's virama, before and
/// after it (some fonts have old-order lookups under new tags). Sequences of vowels that look like another vowel are
/// broken with a dotted circle (<see cref="VowelConstraints"/>).
/// </para>
/// </remarks>
internal sealed class IndicShaper : ScriptShaper
{
    public static readonly IndicShaper Instance = new();

    private static readonly uint s_rphf = Tags.Make("rphf");
    private static readonly uint s_pref = Tags.Make("pref");
    private static readonly uint s_blwf = Tags.Make("blwf");
    private static readonly uint s_abvf = Tags.Make("abvf");
    private static readonly uint s_half = Tags.Make("half");
    private static readonly uint s_pstf = Tags.Make("pstf");
    private static readonly uint s_vatu = Tags.Make("vatu");
    private static readonly uint s_init = Tags.Make("init");

    /// <summary>The basic features, applied in this order, one at a time, after the initial reordering, within each syllable.</summary>
    private static readonly (uint Tag, FeatureFlags Flags)[] s_basicFeatures =
    [
        (Tags.Make("nukt"), FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (Tags.Make("akhn"), FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (s_rphf, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (Tags.Make("rkrf"), FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (s_pref, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (s_blwf, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (s_abvf, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (s_half, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (s_pstf, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (s_vatu, FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (Tags.Make("cjct"), FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
    ];

    /// <summary>
    /// The other features, applied all at once after the final reordering, within each syllable (fonts mix their lookups:
    /// Windows' default Bengali font has lookups of <c>init</c>, <c>pres</c>, <c>abvs</c> and <c>blws</c> interleaved).
    /// </summary>
    private static readonly (uint Tag, FeatureFlags Flags)[] s_otherFeatures =
    [
        (s_init, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (Tags.Make("pres"), FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (Tags.Make("abvs"), FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (Tags.Make("blws"), FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (Tags.Make("psts"), FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (Tags.Make("haln"), FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
    ];

    /// <summary>
    /// The categories of the glyph a syllable is built on. Vowels and placeholders count: they can't be in a consonant
    /// syllable, so treating them as consonants makes vowel and standalone syllables come out right too.
    /// </summary>
    private static readonly uint s_consonantFlags = Flag(IndicCategory.C) | Flag(IndicCategory.CS) | Flag(IndicCategory.Ra) |
        Flag(IndicCategory.CM) | Flag(IndicCategory.V) | Flag(IndicCategory.Placeholder) | Flag(IndicCategory.DottedCircle);

    private static readonly uint s_joinerFlags = Flag(IndicCategory.Zwj) | Flag(IndicCategory.Zwnj);

    private static readonly uint s_matraFlags = Flag(IndicCategory.M) | Flag(IndicCategory.MPst);

    private IndicShaper()
    {
    }

    private enum RephMode : byte
    {
        /// <summary>A reph forms from a Ra and a halant at the start of a syllable.</summary>
        Implicit,
        /// <summary>A reph forms from a Ra, a halant and a ZWJ at the start of a syllable.</summary>
        Explicit,
        /// <summary>The reph is a character of its own, in logical order, and moves.</summary>
        LogicalRepha,
    }

    private enum BlwfMode : byte
    {
        /// <summary>Below-base forms apply to consonants before and after the base.</summary>
        PreAndPost,
        /// <summary>Below-base forms apply to consonants after the base only.</summary>
        PostOnly,
    }

    /// <summary>
    /// What differs between the scripts: whether they have old tags, their virama, where a reph goes (after the main
    /// consonant, before or after the below-base forms, before or after the post-base forms) and how it is written,
    /// and where below-base forms apply.
    /// </summary>
    private sealed record Config(bool HasOldSpec, int Virama, IndicPosition RephPosition, RephMode RephMode, BlwfMode BlwfMode);

    private static readonly Config s_defaultConfig = new(false, 0, IndicPosition.BeforePost, RephMode.Implicit, BlwfMode.PreAndPost);

    private static Config ConfigOf(Script script) => script switch
    {
        Script.Devanagari => new(true, 0x094D, IndicPosition.BeforePost, RephMode.Implicit, BlwfMode.PreAndPost),
        Script.Bengali => new(true, 0x09CD, IndicPosition.AfterSub, RephMode.Implicit, BlwfMode.PreAndPost),
        Script.Gurmukhi => new(true, 0x0A4D, IndicPosition.BeforeSub, RephMode.Implicit, BlwfMode.PreAndPost),
        Script.Gujarati => new(true, 0x0ACD, IndicPosition.BeforePost, RephMode.Implicit, BlwfMode.PreAndPost),
        Script.Oriya => new(true, 0x0B4D, IndicPosition.AfterMain, RephMode.Implicit, BlwfMode.PreAndPost),
        Script.Tamil => new(true, 0x0BCD, IndicPosition.AfterPost, RephMode.Implicit, BlwfMode.PreAndPost),
        Script.Telugu => new(true, 0x0C4D, IndicPosition.AfterPost, RephMode.Explicit, BlwfMode.PostOnly),
        Script.Kannada => new(true, 0x0CCD, IndicPosition.AfterPost, RephMode.Implicit, BlwfMode.PostOnly),
        Script.Malayalam => new(true, 0x0D4D, IndicPosition.AfterMain, RephMode.LogicalRepha, BlwfMode.PreAndPost),
        _ => s_defaultConfig,
    };

    public override NormalizationMode NormalizationMode => NormalizationMode.ComposedDiacriticsNoShortCircuit;

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.None;

    public override bool FallbackPosition => false;

    public override void CollectFeatures(ShapePlanBuilder builder)
    {
        // Before any lookups.
        builder.AddSubstitutionPause(SetupSyllables);

        builder.EnableFeature("locl", FeatureFlags.PerSyllable);
        // The Indic specifications don't ask for ccmp, but where a font uses it, it's typically for the start.
        builder.EnableFeature("ccmp", FeatureFlags.PerSyllable);

        builder.AddSubstitutionPause(InitialReordering);
        foreach (var (tag, flags) in s_basicFeatures)
        {
            builder.AddFeature(tag, flags);
            builder.AddSubstitutionPause(null);
        }
        builder.AddSubstitutionPause(FinalReordering);
        foreach (var (tag, flags) in s_otherFeatures) builder.AddFeature(tag, flags);
    }

    public override void OverrideFeatures(ShapePlanBuilder builder)
    {
        builder.DisableFeature("liga");
        // The syllables aren't needed after this.
        builder.AddSubstitutionPause(null);
    }

    public override object? CreatePlanData(ShapePlan plan)
    {
        var config = ConfigOf(plan.Script);
        var oldSpec = config.HasOldSpec && (plan.ChosenScript[0] & 0xFF) != '2';
        return new PlanData(config, oldSpec,
            // Lookups are matched without their context for the new tags, but with it for the old and for Malayalam, as
            // Windows does: testing shows that both of Malayalam's tags allow context, Bengali's new one doesn't.
            ZeroContext: !oldSpec && plan.Script != Script.Malayalam,
            plan.GetOneMask(s_rphf), plan.GetOneMask(s_pref), plan.GetOneMask(s_blwf), plan.GetOneMask(s_abvf),
            plan.GetOneMask(s_half), plan.GetOneMask(s_pstf), plan.GetOneMask(s_init));
    }

    public override void PreprocessText(ShapePlan plan, GlyphBuffer buffer, Typeface typeface) => VowelConstraints.Apply(buffer);

    /// <summary>
    /// DEVANAGARI LETTER RRA, BENGALI LETTERS RRA and RHA (https://github.com/harfbuzz/harfbuzz/issues/779) and TAMIL
    /// LETTER AU stay whole.
    /// </summary>
    public override bool Decompose(ShapePlan plan, Typeface typeface, int ab, out int a, out int b)
    {
        if (ab is 0x0931 or 0x09DC or 0x09DD or 0x0B94)
        {
            a = b = 0;
            return false;
        }
        return base.Decompose(plan, typeface, ab, out a, out b);
    }

    /// <summary>
    /// A mark composes with nothing, so that split matras stay split; BENGALI LETTER YYA, excluded from composition,
    /// composes from YA and NUKTA.
    /// </summary>
    public override bool Compose(ShapePlan plan, int a, int b, out int ab)
    {
        if (CharacterData.Get(a).GeneralCategory is GeneralCategory.NonspacingMark or GeneralCategory.SpacingMark or GeneralCategory.EnclosingMark)
        {
            ab = 0;
            return false;
        }
        if (a == 0x09AF && b == 0x09BC)
        {
            ab = 0x09DF;
            return true;
        }
        return base.Compose(plan, a, b, out ab);
    }

    /// <summary>Records each character's category and position; the masks are set once the syllables are known, after normalization.</summary>
    public override void SetupMasks(ShapePlan plan, GlyphBuffer buffer, Typeface typeface)
    {
        var info = buffer.Info;
        for (var i = 0; i < buffer.Length; i++)
        {
            var value = IndicCharacters.Get(info[i].Codepoint);
            info[i].ShaperCategory = (byte)value;
            info[i].ShaperData = (byte)(value >> 8);
        }
    }

    private static uint Flag(IndicCategory category) => Flag((int)category);

    /// <summary>The bit of a category or position below 32, or 0 (HarfBuzz's <c>FLAG_UNSAFE</c>).</summary>
    private static uint Flag(int value) => value < 32 ? 1u << value : 0;

    private static IndicCategory CategoryOf(in GlyphInfo info) => (IndicCategory)info.ShaperCategory;

    private static IndicPosition PositionOf(in GlyphInfo info) => (IndicPosition)info.ShaperData;

    // Once a glyph has ligated, all bets are off.
    private static bool IsOneOf(in GlyphInfo info, uint flags) => !info.IsLigated && (Flag(info.ShaperCategory) & flags) != 0;

    private static bool IsConsonant(in GlyphInfo info) => IsOneOf(info, s_consonantFlags);

    private static bool IsJoiner(in GlyphInfo info) => IsOneOf(info, s_joinerFlags);

    private static bool IsHalant(in GlyphInfo info) => IsOneOf(info, Flag(IndicCategory.H));

    /// <summary>The font's glyph for the script's virama, or 0.</summary>
    private static int ViramaGlyph(PlanData data, Typeface typeface) =>
        data.Config.Virama != 0 && typeface.Face.TryGetGlyph(data.Config.Virama, out var glyph) ? glyph : 0;

    private static bool SetupSyllables(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        var buffer = context.Buffer;
        SyllableMachines.Indic.Find(buffer);
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.SyllableEnd(start);
            buffer.UnsafeToBreak(start, end);
            start = end;
        }
        return false;
    }

    private static bool InitialReordering(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        var buffer = context.Buffer;
        var data = (PlanData)plan.Data!;
        UpdateConsonantPositions(plan, data, buffer, ViramaGlyph(data, typeface));
        var changed = SyllabicShaping.InsertDottedCircles(buffer, typeface.Face, (int)IndicSyllableType.BrokenCluster,
            (byte)IndicCategory.DottedCircle, (int)IndicCategory.Repha, (int)IndicPosition.End);
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.SyllableEnd(start);
            // Vowel and standalone syllables, and broken ones with their dotted circle now, are reordered as consonant
            // syllables: their vowel or placeholder counts as a consonant.
            if ((IndicSyllableType)(buffer.Info[start].Syllable & 0x0F) is not (IndicSyllableType.SymbolCluster or IndicSyllableType.NonIndicCluster))
                ReorderConsonantSyllable(plan, data, buffer, start, end);
            start = end;
        }
        return changed;
    }

    /// <summary>Gives each consonant that takes a below-base or post-base form in the font that position.</summary>
    private static void UpdateConsonantPositions(ShapePlan plan, PlanData data, GlyphBuffer buffer, int virama)
    {
        if (virama == 0) return;
        var info = buffer.Info;
        Span<int> glyphs = stackalloc int[3];
        glyphs[0] = glyphs[2] = virama;
        for (var i = 0; i < buffer.Length; i++)
        {
            if (PositionOf(info[i]) != IndicPosition.BaseC) continue;
            glyphs[1] = info[i].Codepoint;
            info[i].ShaperData = (byte)ConsonantPosition(plan, data.ZeroContext, glyphs);
        }
    }

    /// <summary>
    /// Where a consonant goes, from the lookups of the font: below the base if <c>blwf</c> or <c>vatu</c> would
    /// substitute it with a virama, after it if <c>pstf</c> or <c>pref</c> would. The pair is tried both ways
    /// (<paramref name="glyphs"/> is virama, consonant, virama): the old tags put the virama after the consonant, the
    /// new ones before it, but some fonts (FreeSans) kept the old lookups under the new tags, and Uniscribe follows
    /// them. <c>vatu</c> is asked as well for https://github.com/harfbuzz/harfbuzz/issues/1587.
    /// </summary>
    private static IndicPosition ConsonantPosition(ShapePlan plan, bool zeroContext, ReadOnlySpan<int> glyphs)
    {
        if (EitherOrder(plan, s_blwf, glyphs, zeroContext) || EitherOrder(plan, s_vatu, glyphs, zeroContext)) return IndicPosition.BelowC;
        if (EitherOrder(plan, s_pstf, glyphs, zeroContext) || EitherOrder(plan, s_pref, glyphs, zeroContext)) return IndicPosition.PostC;
        return IndicPosition.BaseC;
    }

    private static bool EitherOrder(ShapePlan plan, uint tag, ReadOnlySpan<int> glyphs, bool zeroContext) =>
        plan.WouldSubstitute(tag, glyphs[..2], zeroContext) || plan.WouldSubstitute(tag, glyphs[1..], zeroContext);

    /// <summary>
    /// Finds the base consonant and a reph, gives each glyph its position, sorts the syllable by them, and sets the
    /// masks of the basic features.
    /// </summary>
    private static void ReorderConsonantSyllable(ShapePlan plan, PlanData data, GlyphBuffer buffer, int start, int end)
    {
        var info = buffer.Info;
        var config = data.Config;
        var script = plan.Script;

        // Kannada's Ra, halant, ZWJ behaves as Ra, ZWJ, halant, as it did in legacy use
        // (https://github.com/harfbuzz/harfbuzz/issues/435#issuecomment-335560167).
        if (script == Script.Kannada && start + 3 <= end && IsOneOf(info[start], Flag(IndicCategory.Ra)) &&
            IsOneOf(info[start + 1], Flag(IndicCategory.H)) && IsOneOf(info[start + 2], Flag(IndicCategory.Zwj)))
        {
            buffer.MergeClusters(start + 1, start + 3);
            (info[start + 1], info[start + 2]) = (info[start + 2], info[start + 1]);
        }

        // 1. The base consonant: from the end of the syllable backwards, the first consonant without a below-base or
        // post-base form (post-base forms come after below-base ones), or the first consonant. A Ra and halant the
        // syllable starts with (in a script with a reph) aren't candidates if there is another consonant.
        var baseIndex = end;
        var hasReph = false;
        var limit = start;
        if (data.Rphf != 0 && start + 3 <= end &&
            ((config.RephMode == RephMode.Implicit && !IsJoiner(info[start + 2])) ||
             (config.RephMode == RephMode.Explicit && CategoryOf(info[start + 2]) == IndicCategory.Zwj)))
        {
            // Whether the font forms a reph of them.
            Span<int> glyphs = stackalloc int[3];
            glyphs[0] = info[start].Codepoint;
            glyphs[1] = info[start + 1].Codepoint;
            glyphs[2] = config.RephMode == RephMode.Explicit ? info[start + 2].Codepoint : 0;
            if (plan.WouldSubstitute(s_rphf, glyphs[..2], data.ZeroContext) ||
                (config.RephMode == RephMode.Explicit && plan.WouldSubstitute(s_rphf, glyphs, data.ZeroContext)))
            {
                limit += 2;
                while (limit < end && IsJoiner(info[limit])) limit++;
                baseIndex = start;
                hasReph = true;
            }
        }
        else if (config.RephMode == RephMode.LogicalRepha && CategoryOf(info[start]) == IndicCategory.Repha)
        {
            limit += 1;
            while (limit < end && IsJoiner(info[limit])) limit++;
            baseIndex = start;
            hasReph = true;
        }

        var seenBelow = false;
        var at = end;
        do
        {
            at--;
            if (IsConsonant(info[at]))
            {
                var position = PositionOf(info[at]);
                if (position != IndicPosition.BelowC && (position != IndicPosition.PostC || seenBelow))
                {
                    baseIndex = at;
                    break;
                }
                if (position == IndicPosition.BelowC) seenBelow = true;
                // A pre-base-reordering Ra has the position PostC, so it was passed over above. Else the base is the
                // first consonant.
                baseIndex = at;
            }
            else if (start < at && CategoryOf(info[at]) == IndicCategory.Zwj && CategoryOf(info[at - 1]) == IndicCategory.H)
            {
                // A ZWJ after a halant stops the search and asks for a half form; one before a halant asks for a
                // subjoined form, and the search goes on (Bengali Ra, halant, Ya forms Ya-phalaa by subjoining Ya).
                break;
            }
        }
        while (at > limit);

        // A Ra with no other consonant is the base, and no reph forms.
        if (hasReph && baseIndex == start && limit - baseIndex <= 2) hasReph = false;

        // 2. and 3. Normalization has already decomposed the split matras and put nuktas before halants and vedic
        // signs. Each glyph now gets its position.
        for (var i = start; i < baseIndex; i++) info[i].ShaperData = Math.Min((byte)IndicPosition.PreC, info[i].ShaperData);
        if (baseIndex < end) info[baseIndex].ShaperData = (byte)IndicPosition.BaseC;
        if (hasReph) info[start].ShaperData = (byte)IndicPosition.RaToBecomeReph;

        // With the old tags, the first halant after the base moves after the last consonant, as Uniscribe did; in
        // Kannada only if there isn't a halant there already (https://bugs.freedesktop.org/show_bug.cgi?id=59118; for
        // Malayalam, Bengali and Devanagari see https://github.com/harfbuzz/harfbuzz/issues/1073 and 1071).
        if (data.IsOldSpec)
        {
            var disallowDoubleHalants = script == Script.Kannada;
            for (var i = baseIndex + 1; i < end; i++)
            {
                if (CategoryOf(info[i]) != IndicCategory.H) continue;
                int j;
                for (j = end - 1; j > i; j--)
                {
                    if (IsConsonant(info[j]) || (disallowDoubleHalants && CategoryOf(info[j]) == IndicCategory.H)) break;
                }
                if (CategoryOf(info[j]) != IndicCategory.H && j > i)
                {
                    var halant = info[i];
                    Array.Copy(info, i + 1, info, i, j - i);
                    info[j] = halant;
                }
                break;
            }
        }

        // Joiners, nuktas, register shifters, consonant medials and halants move with what they follow.
        var lastPosition = (byte)IndicPosition.Start;
        var attached = s_joinerFlags | Flag(IndicCategory.N) | Flag(IndicCategory.RS) | Flag(IndicCategory.CM) | Flag(IndicCategory.H);
        for (var i = start; i < end; i++)
        {
            if ((Flag(info[i].ShaperCategory) & attached) != 0)
            {
                info[i].ShaperData = lastPosition;
                if (CategoryOf(info[i]) == IndicCategory.H && PositionOf(info[i]) == IndicPosition.PreM)
                {
                    // Uniscribe doesn't move a halant with a left matra (U+092B U+093F U+094D), and neither does this.
                    for (var j = i; j > start; j--)
                    {
                        if (PositionOf(info[j - 1]) == IndicPosition.PreM) continue;
                        info[i].ShaperData = info[j - 1].ShaperData;
                        break;
                    }
                }
            }
            else if (PositionOf(info[i]) != IndicPosition.SmVd)
            {
                if (CategoryOf(info[i]) == IndicCategory.MPst && i > start && CategoryOf(info[i - 1]) == IndicCategory.SM)
                    info[i - 1].ShaperData = info[i].ShaperData;
                lastPosition = info[i].ShaperData;
            }
        }

        // A post-base consonant owns what comes before it since the last consonant or matra.
        var last = baseIndex;
        for (var i = baseIndex + 1; i < end; i++)
        {
            if (IsConsonant(info[i]))
            {
                for (var j = last + 1; j < i; j++)
                {
                    if (PositionOf(info[j]) < IndicPosition.SmVd) info[j].ShaperData = info[i].ShaperData;
                }
                last = i;
            }
            else if ((Flag(info[i].ShaperCategory) & s_matraFlags) != 0)
            {
                last = i;
            }
        }

        // Sort, keeping each glyph's index before the sort in its syllable byte.
        var syllable = info[start].Syllable;
        for (var i = start; i < end; i++) info[i].Syllable = unchecked((byte)(i - start));
        SortByPosition(info, start, end);

        // The base again; the left matras come out in reverse order, so put them back, each with the nuktas and such
        // after it (https://github.com/harfbuzz/harfbuzz/issues/3863). Their clusters are merged in the final reordering.
        int firstLeftMatra = end, lastLeftMatra = end;
        baseIndex = end;
        for (var i = start; i < end; i++)
        {
            var position = PositionOf(info[i]);
            if (position == IndicPosition.BaseC)
            {
                baseIndex = i;
                break;
            }
            if (position == IndicPosition.PreM)
            {
                if (firstLeftMatra == end) firstLeftMatra = i;
                lastLeftMatra = i;
            }
        }
        if (firstLeftMatra < lastLeftMatra)
        {
            buffer.ReverseRange(firstLeftMatra, lastLeftMatra + 1);
            var k = firstLeftMatra;
            for (var j = k; j <= lastLeftMatra; j++)
            {
                if ((Flag(info[j].ShaperCategory) & s_matraFlags) == 0) continue;
                buffer.ReverseRange(k, j + 1);
                k = j + 1;
            }
        }

        // What follows the base may have been shuffled about. With the old tags halants moved, so all of it is merged;
        // otherwise the clusters of each cycle of the sort's permutation are, from the base on. What moved before the
        // base is merged in the final reordering, up to the base, so that the two merges interlock
        // (https://github.com/harfbuzz/harfbuzz/issues/2272). Merging all that moved, as GlyphBuffer.Sort does, would
        // merge a pre-base consonant with a left matra the final reordering brings back next to the base.
        if (data.IsOldSpec || end - start > 127)
        {
            buffer.MergeClusters(baseIndex, end);
        }
        else
        {
            for (var i = baseIndex; i < end; i++)
            {
                if (info[i].Syllable == 255) continue;
                int min = i, max = i;
                var j = start + info[i].Syllable;
                while (j != i)
                {
                    min = Math.Min(min, j);
                    max = Math.Max(max, j);
                    var next = start + info[j].Syllable;
                    info[j].Syllable = 255; // done
                    j = next;
                }
                buffer.MergeClusters(Math.Max(baseIndex, min), max + 1);
            }
        }
        for (var i = start; i < end; i++) info[i].Syllable = syllable;

        // The masks: the reph, half forms (and below-base forms with the new tags where they apply before the base)
        // before the base, below-, above- and post-base forms after it.
        for (var i = start; i < end && PositionOf(info[i]) == IndicPosition.RaToBecomeReph; i++) info[i].Mask |= data.Rphf;
        var preBase = data.Half;
        if (!data.IsOldSpec && config.BlwfMode == BlwfMode.PreAndPost) preBase |= data.Blwf;
        for (var i = start; i < baseIndex; i++) info[i].Mask |= preBase;
        var postBase = data.Blwf | data.Abvf | data.Pstf;
        for (var i = baseIndex + 1; i < end; i++) info[i].Mask |= postBase;

        // With Devanagari's old tags, a Ra and halant before the base, as in U+0924 U+094D U+0930 U+094D U+0915, take
        // the below-base form too (the specification excepts vattu), unless a ZWJ asks for the eyelash Ra.
        if (data.IsOldSpec && script == Script.Devanagari)
        {
            for (var i = start; i + 1 < baseIndex; i++)
            {
                if (CategoryOf(info[i]) == IndicCategory.Ra && CategoryOf(info[i + 1]) == IndicCategory.H &&
                    (i + 2 == baseIndex || CategoryOf(info[i + 2]) != IndicCategory.Zwj))
                {
                    info[i].Mask |= data.Blwf;
                    info[i + 1].Mask |= data.Blwf;
                }
            }
        }

        // The first pair after the base the font forms a pre-base-reordering form of (a halant and Ra).
        if (data.Pref != 0 && baseIndex + 2 < end)
        {
            Span<int> pair = stackalloc int[2];
            for (var i = baseIndex + 1; i + 1 < end; i++)
            {
                pair[0] = info[i].Codepoint;
                pair[1] = info[i + 1].Codepoint;
                if (!plan.WouldSubstitute(s_pref, pair, data.ZeroContext)) continue;
                info[i].Mask |= data.Pref;
                info[i + 1].Mask |= data.Pref;
                break;
            }
        }

        // A ZWNJ stops half forms back to the consonant before it. (Joiners stop cjct by being there: it doesn't skip them.)
        for (var i = start + 1; i < end; i++)
        {
            if (!IsJoiner(info[i]) || CategoryOf(info[i]) != IndicCategory.Zwnj) continue;
            var j = i;
            do
            {
                j--;
                info[j].Mask &= ~data.Half;
            }
            while (j > start && !IsConsonant(info[j]));
        }
    }

    /// <summary>A stable sort by position (insertion sort; syllables are short), without merging clusters.</summary>
    private static void SortByPosition(GlyphInfo[] info, int start, int end)
    {
        for (var i = start + 1; i < end; i++)
        {
            var j = i;
            while (j > start && info[j - 1].ShaperData > info[i].ShaperData) j--;
            if (j == i) continue;
            var t = info[i];
            Array.Copy(info, j, info, j + 1, i - j);
            info[j] = t;
        }
    }

    private static bool FinalReordering(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        var buffer = context.Buffer;
        if (buffer.Length == 0) return false;
        var data = (PlanData)plan.Data!;
        var virama = ViramaGlyph(data, typeface);
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.SyllableEnd(start);
            FinalReorderSyllable(plan, data, buffer, virama, start, end);
            start = end;
        }
        return false;
    }

    /// <summary>
    /// After the basic features: moves left matras next to the base past the half forms, the reph to its place, and a
    /// pre-base-reordering consonant the font formed before the base, and marks a left matra at the start of a word
    /// for <c>init</c>.
    /// </summary>
    private static void FinalReorderSyllable(ShapePlan plan, PlanData data, GlyphBuffer buffer, int virama, int start, int end)
    {
        var info = buffer.Info;
        var script = plan.Script;

        // This relies on halants, but ligatures and multiple substitutions may have lost them their category: a
        // virama glyph that was ligated and multiplied (decomposed by a ligature, say) is a halant again.
        if (virama != 0)
        {
            for (var i = start; i < end; i++)
            {
                if (info[i].Codepoint != virama || !info[i].IsLigated || !info[i].IsMultiplied) continue;
                info[i].ShaperCategory = (byte)IndicCategory.H;
                info[i].ClearLigatedAndMultiplied();
            }
        }

        // 4. The base again.
        var tryPref = data.Pref != 0;
        int baseIndex;
        for (baseIndex = start; baseIndex < end; baseIndex++)
        {
            if (PositionOf(info[baseIndex]) < IndicPosition.BaseC) continue;
            if (tryPref && baseIndex + 1 < end)
            {
                for (var i = baseIndex + 1; i < end; i++)
                {
                    if ((info[i].Mask & data.Pref) == 0) continue;
                    if (!(info[i].IsSubstituted && info[i].IsLigatedAndDidntMultiply))
                    {
                        // A pre-base-reordering candidate that didn't form: the base is around here.
                        baseIndex = i;
                        while (baseIndex < end && IsHalant(info[baseIndex])) baseIndex++;
                        if (baseIndex < end) info[baseIndex].ShaperData = (byte)IndicPosition.BaseC;
                        tryPref = false;
                    }
                    break;
                }
                if (baseIndex == end) break;
            }
            // In Malayalam, below-base forms (but not post-base ones) that didn't form are passed over.
            if (script == Script.Malayalam)
            {
                for (var i = baseIndex + 1; i < end; i++)
                {
                    while (i < end && IsJoiner(info[i])) i++;
                    if (i == end || !IsHalant(info[i])) break;
                    i++; // the halant
                    while (i < end && IsJoiner(info[i])) i++;
                    if (i < end && IsConsonant(info[i]) && PositionOf(info[i]) == IndicPosition.BelowC)
                    {
                        baseIndex = i;
                        info[baseIndex].ShaperData = (byte)IndicPosition.BaseC;
                    }
                }
            }
            if (start < baseIndex && PositionOf(info[baseIndex]) > IndicPosition.BaseC) baseIndex--;
            break;
        }
        if (baseIndex == end && start < baseIndex && IsOneOf(info[baseIndex - 1], Flag(IndicCategory.Zwj))) baseIndex--;
        if (baseIndex < end)
        {
            while (start < baseIndex && IsOneOf(info[baseIndex], Flag(IndicCategory.N) | Flag(IndicCategory.H))) baseIndex--;
        }

        // Left matras move closer to the base: after the last halant glyph that stands alone (a half form didn't
        // take it) before the base. Windows 7 shows a halant followed by ZWJ isn't such a place, while one followed by
        // ZWNJ ends a syllable in the syllable machine (https://github.com/harfbuzz/harfbuzz/issues/1070). Malayalam
        // and Tamil have no half forms: what 'half' forms there are chillus and ligated viramas, and the matras go
        // after them.
        if (start + 1 < end && start < baseIndex)
        {
            // Without a base, before the last glyph.
            var newPosition = baseIndex == end ? baseIndex - 2 : baseIndex - 1;
            if (script is not (Script.Malayalam or Script.Tamil))
            {
                while (true)
                {
                    while (newPosition > start && !IsOneOf(info[newPosition], s_matraFlags | Flag(IndicCategory.H))) newPosition--;
                    // A halant, unless it is the matra's own.
                    if (IsHalant(info[newPosition]) && PositionOf(info[newPosition]) != IndicPosition.PreM)
                    {
                        if (newPosition + 1 < end && CategoryOf(info[newPosition + 1]) == IndicCategory.Zwj && newPosition > start)
                        {
                            newPosition--;
                            continue;
                        }
                    }
                    else
                    {
                        newPosition = start; // no move
                    }
                    break;
                }
            }

            if (start < newPosition && PositionOf(info[newPosition]) != IndicPosition.PreM)
            {
                for (var i = newPosition; i > start; i--)
                {
                    if (PositionOf(info[i - 1]) != IndicPosition.PreM) continue;
                    var oldPosition = i - 1;
                    if (oldPosition < baseIndex && baseIndex <= newPosition) baseIndex--; // shouldn't happen
                    var matra = info[oldPosition];
                    Array.Copy(info, oldPosition + 1, info, oldPosition, newPosition - oldPosition);
                    info[newPosition] = matra;
                    // After the move, not before: matras are merged with what they passed up to the base.
                    buffer.MergeClusters(newPosition, Math.Min(end, baseIndex + 1));
                    newPosition--;
                }
            }
            else
            {
                for (var i = start; i < baseIndex; i++)
                {
                    if (PositionOf(info[i]) != IndicPosition.PreM) continue;
                    buffer.MergeClusters(i, Math.Min(end, baseIndex + 1));
                    break;
                }
            }
        }

        // The reph, still at the start, moves to its place: one made of a Ra and halant (and ZWJ) only if they
        // ligated into it, a repha character only if it didn't ligate (if it did, the font has placed it itself).
        if (start + 1 < end && PositionOf(info[start]) == IndicPosition.RaToBecomeReph &&
            ((CategoryOf(info[start]) == IndicCategory.Repha) ^ info[start].IsLigatedAndDidntMultiply))
        {
            var newRephPosition = RephTarget(info, data.Config.RephPosition, start, end, baseIndex);
            buffer.MergeClusters(start, newRephPosition + 1);
            var reph = info[start];
            Array.Copy(info, start + 1, info, start, newRephPosition - start);
            info[newRephPosition] = reph;
            if (start < baseIndex && baseIndex <= newRephPosition) baseIndex--;
        }

        // A pre-base-reordering consonant moves before the base, only if the font substituted it (in pref or not;
        // a font may block the form in some contexts), to where a left matra would go, or else just before the base.
        if (tryPref && baseIndex + 1 < end)
        {
            for (var i = baseIndex + 1; i < end; i++)
            {
                if ((info[i].Mask & data.Pref) == 0) continue;
                if (info[i].IsLigatedAndDidntMultiply)
                {
                    var newPosition = baseIndex;
                    if (script is not (Script.Malayalam or Script.Tamil))
                    {
                        while (newPosition > start && !IsOneOf(info[newPosition - 1], s_matraFlags | Flag(IndicCategory.H))) newPosition--;
                    }
                    // After a ZWJ or ZWNJ that follows the halant.
                    if (newPosition > start && IsHalant(info[newPosition - 1]) && newPosition < end && IsJoiner(info[newPosition])) newPosition++;

                    buffer.MergeClusters(newPosition, i + 1);
                    var consonant = info[i];
                    Array.Copy(info, newPosition, info, newPosition + 1, i - newPosition);
                    info[newPosition] = consonant;
                }
                break;
            }
        }

        // A left matra at the start of a word takes 'init'.
        if (PositionOf(info[start]) == IndicPosition.PreM)
        {
            if (start == 0 || info[start - 1].GeneralCategory is not (>= GeneralCategory.Format and <= GeneralCategory.NonspacingMark))
                info[start].Mask |= data.Init;
            else
                buffer.UnsafeToBreak(start - 1, start + 1);
        }
    }

    /// <summary>
    /// Where the reph goes (Microsoft's steps 1 to 6): after the first halant glyph before the base that stands alone
    /// (and a joiner after it), then by the script's reph position after the main consonant or before the
    /// post-base forms, else at the end, before the syllable modifiers and vedic signs.
    /// </summary>
    private static int RephTarget(GlyphInfo[] info, IndicPosition rephPosition, int start, int end, int baseIndex)
    {
        // 1. A reph that goes after the post-base forms skips to step 5.
        if (rephPosition != IndicPosition.AfterPost)
        {
            // 2. After the first halant glyph between the first consonant after the reph and the last main one. (With
            // fonts of the old implementation, where the engine fixed the classes, this never finds a place.)
            var afterHalant = AfterStandaloneHalant(info, start, baseIndex);
            if (afterHalant >= 0) return afterHalant;

            // 3. After the main consonant: past the first consonant not ligated with it, or not a potential
            // pre-base-reordering Ra.
            if (rephPosition == IndicPosition.AfterMain)
            {
                var position = baseIndex;
                while (position + 1 < end && PositionOf(info[position + 1]) <= IndicPosition.AfterMain) position++;
                if (position < end) return position;
            }

            // 4. Before the post-base forms: before the first post-base consonant, or the first matra, syllable
            // modifier or vedic sign. (What the specification says here is HarfBuzz's reading of it.)
            if (rephPosition == IndicPosition.AfterSub)
            {
                var stop = Flag((int)IndicPosition.PostC) | Flag((int)IndicPosition.AfterPost) | Flag((int)IndicPosition.SmVd);
                var position = baseIndex;
                while (position + 1 < end && (Flag(info[position + 1].ShaperData) & stop) == 0) position++;
                if (position < end) return position;
            }
        }

        // 5. Before the first post-base matra, syllable modifier or vedic sign whose position is after the reph's:
        // found as in step 2 (https://github.com/harfbuzz/harfbuzz/issues/2298#issuecomment-615318654).
        var afterHalant5 = AfterStandaloneHalant(info, start, baseIndex);
        if (afterHalant5 >= 0) return afterHalant5;

        // 6. The end of the syllable, before the syllable modifiers and vedic signs; and before a halant that ends
        // it after a matra, so that the reph can interact with the matra (but not after a consonant: Uniscribe
        // doesn't, U+0930 U+094D U+0915 U+094B U+094D).
        var end6 = end - 1;
        while (end6 > start && PositionOf(info[end6]) == IndicPosition.SmVd) end6--;
        if (IsHalant(info[end6]))
        {
            for (var i = baseIndex + 1; i < end6; i++)
            {
                if ((Flag(info[i].ShaperCategory) & s_matraFlags) != 0) end6--;
            }
        }
        return end6;
    }

    /// <summary>After the first halant between the reph and the base, and a joiner after it; or -1.</summary>
    private static int AfterStandaloneHalant(GlyphInfo[] info, int start, int baseIndex)
    {
        var position = start + 1;
        while (position < baseIndex && !IsHalant(info[position])) position++;
        if (position >= baseIndex) return -1;
        if (position + 1 < baseIndex && IsJoiner(info[position + 1])) position++;
        return position;
    }

    /// <summary>
    /// What the shaper derives from a plan: the script's configuration, whether the font has the old tags, whether
    /// lookups are asked without context, and the masks of the features it sets per glyph.
    /// </summary>
    private sealed record PlanData(Config Config, bool IsOldSpec, bool ZeroContext, uint Rphf, uint Pref, uint Blwf, uint Abvf, uint Half, uint Pstf, uint Init);
}
