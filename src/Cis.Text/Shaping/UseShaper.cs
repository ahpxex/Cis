namespace Cis.Text;

/// <summary>
/// The Universal Shaping Engine (HarfBuzz's <c>hb-ot-shaper-use</c>), which shapes the many scripts written in syllables
/// that have no shaper of their own, and the Indic scripts in fonts made for their third version of tags. It splits the
/// text into syllables by each character's category (<see cref="UseCharacters"/>), skipping joiners and variation
/// selectors; marks the first glyphs of each syllable for the reph form, and gives the syllables the forms of their
/// place in a word (or, in scripts that join like Arabic, the Arabic shaper's joining forms); and applies the features
/// in Microsoft's groups: the preprocessing ones, the reph and pre-base forms (recording which glyphs took them), the
/// orthographic unit ones, then, after reordering, the topographical and presentation ones.
/// </summary>
/// <remarks>
/// Reordering gives a broken syllable a dotted circle (after its repha), moves a repha to just before the first glyph
/// after the base (or to the end), and moves a pre-base vowel or vowel modifier (or a glyph that took the pre-base form)
/// back to the start of the syllable, or to just after the last halant before it. Split vowels are decomposed by
/// Unicode's decompositions only and aren't composed again; vowel sequences that should be one independent vowel get a
/// dotted circle first (<see cref="VowelConstraints"/>).
/// </remarks>
internal sealed class UseShaper : ScriptShaper
{
    public static readonly UseShaper Instance = new();

    private static readonly uint s_rphf = Tags.Make("rphf");

    // The basic features, applied all at once before reordering, within each syllable.
    private static readonly uint[] s_basicFeatures =
    [
        Tags.Make("rkrf"), Tags.Make("abvf"), Tags.Make("blwf"), Tags.Make("half"), Tags.Make("pstf"), Tags.Make("vatu"), Tags.Make("cjct"),
    ];

    // The topographical features, in the order of the forms below.
    private static readonly uint[] s_topographicalFeatures = [Tags.Make("isol"), Tags.Make("init"), Tags.Make("medi"), Tags.Make("fina")];

    private const int Isol = 0, Init = 1, Medi = 2, Fina = 3, NoForm = 4;

    // The other features, applied all at once after reordering.
    private static readonly uint[] s_otherFeatures = [Tags.Make("abvs"), Tags.Make("blws"), Tags.Make("haln"), Tags.Make("pres"), Tags.Make("psts")];

    /// <summary>The categories of glyphs that go after the base, before which a repha moves (as 1 &lt;&lt; category).</summary>
    private const ulong PostBase =
        (1UL << (int)UseCategory.FAbv) | (1UL << (int)UseCategory.FBlw) | (1UL << (int)UseCategory.FPst) |
        (1UL << (int)UseCategory.FMAbv) | (1UL << (int)UseCategory.FMBlw) | (1UL << (int)UseCategory.FMPst) |
        (1UL << (int)UseCategory.MAbv) | (1UL << (int)UseCategory.MBlw) | (1UL << (int)UseCategory.MPst) | (1UL << (int)UseCategory.MPre) |
        (1UL << (int)UseCategory.VAbv) | (1UL << (int)UseCategory.VBlw) | (1UL << (int)UseCategory.VPst) | (1UL << (int)UseCategory.VPre) |
        (1UL << (int)UseCategory.VMAbv) | (1UL << (int)UseCategory.VMBlw) | (1UL << (int)UseCategory.VMPst) | (1UL << (int)UseCategory.VMPre);

    private UseShaper()
    {
    }

    public override NormalizationMode NormalizationMode => NormalizationMode.ComposedDiacriticsNoShortCircuit;

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.ByGdefEarly;

    public override bool FallbackPosition => false;

    public override void CollectFeatures(ShapePlanBuilder builder)
    {
        // Before any lookups.
        builder.AddSubstitutionPause(SetupSyllables);

        // Default glyph pre-processing group.
        builder.EnableFeature("locl", FeatureFlags.PerSyllable);
        builder.EnableFeature("ccmp", FeatureFlags.PerSyllable);
        builder.EnableFeature("nukt", FeatureFlags.PerSyllable);
        builder.EnableFeature("akhn", FeatureFlags.ManualZwj | FeatureFlags.PerSyllable);

        // Reordering group.
        builder.AddSubstitutionPause(ClearSubstituted);
        builder.AddFeature(s_rphf, FeatureFlags.ManualZwj | FeatureFlags.PerSyllable);
        builder.AddSubstitutionPause(RecordRphf);
        builder.AddSubstitutionPause(ClearSubstituted);
        builder.EnableFeature("pref", FeatureFlags.ManualZwj | FeatureFlags.PerSyllable);
        builder.AddSubstitutionPause(RecordPref);

        // Orthographic unit shaping group.
        foreach (var tag in s_basicFeatures) builder.EnableFeature(tag, FeatureFlags.ManualZwj | FeatureFlags.PerSyllable);

        builder.AddSubstitutionPause(Reorder);
        // HarfBuzz frees the syllables here; the stage boundary stays.
        builder.AddSubstitutionPause(null);

        // Topographical features.
        foreach (var tag in s_topographicalFeatures) builder.AddFeature(tag);
        builder.AddSubstitutionPause(null);

        // Standard typographic presentation.
        foreach (var tag in s_otherFeatures) builder.EnableFeature(tag, FeatureFlags.ManualZwj);
    }

    public override object? CreatePlanData(ShapePlan plan)
    {
        var forms = new uint[NoForm];
        for (var i = 0; i < forms.Length; i++)
        {
            // A feature on everywhere tells no form from another.
            var mask = plan.GetOneMask(s_topographicalFeatures[i]);
            forms[i] = mask == plan.GlobalMask ? 0 : mask;
        }
        return new PlanData(plan.GetOneMask(s_rphf), ArabicShaper.HasJoining(plan.Script) ? ArabicShaper.JoiningMasks(plan) : null, forms);
    }

    public override void PreprocessText(ShapePlan plan, GlyphBuffer buffer, Typeface typeface) => VowelConstraints.Apply(buffer);

    /// <summary>A mark composes with nothing, so that split vowels stay split.</summary>
    public override bool Compose(ShapePlan plan, int a, int b, out int ab)
    {
        if (CharacterData.Get(a).GeneralCategory is GeneralCategory.NonspacingMark or GeneralCategory.SpacingMark or GeneralCategory.EnclosingMark)
        {
            ab = 0;
            return false;
        }
        return base.Compose(plan, a, b, out ab);
    }

    /// <summary>
    /// Joins the scripts that join like Arabic, and records each character's category; the other masks are set once
    /// the syllables are known, after normalization.
    /// </summary>
    public override void SetupMasks(ShapePlan plan, GlyphBuffer buffer, Typeface typeface)
    {
        var joiningMasks = ((PlanData)plan.Data!).JoiningMasks;
        if (joiningMasks is not null) ArabicShaper.SetupJoiningMasks(joiningMasks, buffer, plan.Script);
        var info = buffer.Info;
        for (var i = 0; i < buffer.Length; i++) info[i].ShaperCategory = (byte)UseCharacters.CategoryOf(info[i].Codepoint);
    }

    private static UseCategory Category(in GlyphInfo info) => (UseCategory)info.ShaperCategory;

    private static bool SetupSyllables(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        var buffer = context.Buffer;
        FindSyllables(buffer);
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.SyllableEnd(start);
            buffer.UnsafeToBreak(start, end);
            start = end;
        }
        var data = (PlanData)plan.Data!;
        SetupRphfMask(data.RphfMask, buffer);
        SetupTopographicalMasks(data, buffer);
        return false;
    }

    /// <summary>
    /// Runs the machine over the glyphs but for the joiners and variation selectors (<see cref="UseCategory.Cgj"/>),
    /// which join the syllable before them, and a ZWNJ followed by a mark, which the machine would take for the end of
    /// a syllable.
    /// </summary>
    private static void FindSyllables(GlyphBuffer buffer)
    {
        var info = buffer.Info;
        var length = buffer.Length;
        var positions = buffer.ScratchIndices(length);
        var count = 0;
        for (var i = 0; i < length; i++)
        {
            var category = Category(info[i]);
            if (category == UseCategory.Cgj) continue;
            if (category == UseCategory.Zwnj)
            {
                var next = i + 1;
                while (next < length && Category(info[next]) == UseCategory.Cgj) next++;
                if (next < length && info[next].IsUnicodeMark) continue;
            }
            positions[count++] = i;
        }
        SyllableMachines.Use.Find(buffer, positions[..count]);
    }

    /// <summary>Marks a syllable's repha, or the first three glyphs of it, for the reph form.</summary>
    private static void SetupRphfMask(uint mask, GlyphBuffer buffer)
    {
        if (mask == 0) return;
        var info = buffer.Info;
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.SyllableEnd(start);
            var limit = Category(info[start]) == UseCategory.R ? 1 : Math.Min(3, end - start);
            for (var i = start; i < start + limit; i++) info[i].Mask |= mask;
            start = end;
        }
    }

    /// <summary>
    /// Gives each syllable the form of its place in a run of syllables that join: isolated alone, initial, medial or
    /// final in a run. Hieroglyphs and the glyphs outside syllables don't join and end a run. The scripts that join like
    /// Arabic have their forms already.
    /// </summary>
    private static void SetupTopographicalMasks(PlanData data, GlyphBuffer buffer)
    {
        if (data.JoiningMasks is not null) return;
        var masks = data.FormMasks;
        var all = masks[Isol] | masks[Init] | masks[Medi] | masks[Fina];
        if (all == 0) return;
        var others = ~all;

        var info = buffer.Info;
        var lastStart = 0;
        var lastForm = NoForm;
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.SyllableEnd(start);
            if ((UseSyllableType)(info[start].Syllable & 0x0F) is UseSyllableType.HieroglyphCluster or UseSyllableType.NonCluster)
            {
                lastForm = NoForm;
            }
            else
            {
                var join = lastForm is Fina or Isol;
                if (join)
                {
                    // The syllable before joins this one.
                    lastForm = lastForm == Fina ? Medi : Init;
                    for (var i = lastStart; i < start; i++) info[i].Mask = (info[i].Mask & others) | masks[lastForm];
                }
                lastForm = join ? Fina : Isol;
                for (var i = start; i < end; i++) info[i].Mask = (info[i].Mask & others) | masks[lastForm];
            }
            lastStart = start;
            start = end;
        }
    }

    /// <summary>Forgets which glyphs were substituted, so that the next pause sees those its feature substitutes.</summary>
    private static bool ClearSubstituted(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        var buffer = context.Buffer;
        var info = buffer.Info;
        for (var i = 0; i < buffer.Length; i++) info[i].ClearSubstituted();
        return false;
    }

    /// <summary>Makes a glyph that took the reph form a repha, among those of each syllable marked for it.</summary>
    private static bool RecordRphf(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        var mask = ((PlanData)plan.Data!).RphfMask;
        if (mask == 0) return false;
        var buffer = context.Buffer;
        var info = buffer.Info;
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.SyllableEnd(start);
            for (var i = start; i < end && (info[i].Mask & mask) != 0; i++)
            {
                if (!info[i].IsSubstituted) continue;
                info[i].ShaperCategory = (byte)UseCategory.R;
                break;
            }
            start = end;
        }
        return false;
    }

    /// <summary>Makes the first glyph of each syllable that took the pre-base form a pre-base vowel, which moves the same way.</summary>
    private static bool RecordPref(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        var buffer = context.Buffer;
        var info = buffer.Info;
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.SyllableEnd(start);
            for (var i = start; i < end; i++)
            {
                if (!info[i].IsSubstituted) continue;
                info[i].ShaperCategory = (byte)UseCategory.VPre;
                break;
            }
            start = end;
        }
        return false;
    }

    private static bool Reorder(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        var buffer = context.Buffer;
        var changed = SyllabicShaping.InsertDottedCircles(buffer, typeface.Face, (int)UseSyllableType.BrokenCluster, (byte)UseCategory.B, (int)UseCategory.R);
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.SyllableEnd(start);
            ReorderSyllable(buffer, start, end);
            start = end;
        }
        return changed;
    }

    /// <summary>A halant, or another glyph that kills a vowel or stacks, that no ligature has taken in.</summary>
    private static bool IsHalant(in GlyphInfo info) =>
        Category(info) is UseCategory.H or UseCategory.HVM or UseCategory.IS && !info.IsLigated;

    private static void ReorderSyllable(GlyphBuffer buffer, int start, int end)
    {
        var info = buffer.Info;
        // Only the syllables that can have a repha or a pre-base glyph.
        if ((UseSyllableType)(info[start].Syllable & 0x0F) is not (UseSyllableType.ViramaTerminatedCluster or UseSyllableType.SakotTerminatedCluster
            or UseSyllableType.StandardCluster or UseSyllableType.SymbolCluster or UseSyllableType.BrokenCluster))
        {
            return;
        }

        // A repha moves forward, to just before the first glyph after the base, or to the end.
        if (Category(info[start]) == UseCategory.R && end - start > 1)
        {
            for (var i = start + 1; i < end; i++)
            {
                var postBase = (PostBase & (1UL << info[i].ShaperCategory)) != 0 || IsHalant(info[i]);
                if (!postBase && i != end - 1) continue;
                if (postBase) i--;
                buffer.MergeClusters(start, i + 1);
                var repha = info[start];
                Array.Copy(info, start + 1, info, start, i - start);
                info[i] = repha;
                break;
            }
        }

        // A pre-base glyph moves back, to the start or to just after the last halant before it. Of the glyphs a
        // multiple substitution makes, only the first moves.
        var j = start;
        for (var i = start; i < end; i++)
        {
            if (IsHalant(info[i]))
            {
                j = i + 1;
            }
            else if (Category(info[i]) is UseCategory.VPre or UseCategory.VMPre && info[i].LigatureComponent == 0 && j < i)
            {
                buffer.MergeClusters(j, i + 1);
                var glyph = info[i];
                Array.Copy(info, j, info, j + 1, i - j);
                info[j] = glyph;
            }
        }
    }

    /// <param name="RphfMask">The mask of <c>rphf</c>, 0 if the font hasn't it.</param>
    /// <param name="JoiningMasks">The Arabic shaper's joining masks, for the scripts that join like Arabic; else null.</param>
    /// <param name="FormMasks">The masks of the topographical features, by form; 0 for one the font hasn't.</param>
    private sealed record PlanData(uint RphfMask, uint[]? JoiningMasks, uint[] FormMasks);
}
