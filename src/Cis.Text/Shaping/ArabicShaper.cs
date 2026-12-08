namespace Cis.Text;

/// <summary>
/// Arabic and Syriac (HarfBuzz's <c>hb-ot-shaper-arabic</c>), in horizontal text.
/// <list type="bullet">
/// <item>Cursive joining picks each letter's form (<c>isol</c>, <c>fina</c>, <c>fin2</c>, <c>fin3</c>, <c>medi</c>,
/// <c>med2</c>, <c>init</c>) from the joining types of its neighbors, the run's context included; transparent characters
/// (marks) are skipped.</item>
/// <item>The features apply in the order the specification gives, with pauses between them.</item>
/// <item>For Arabic, forms and ligatures the font lacks in GSUB are made from the presentation forms its cmap has
/// (<see cref="FallbackPlan"/>).</item>
/// <item>The <c>stch</c> feature stretches a glyph sequence over the rest of the word, by repeating its tiles
/// (Syriac abbreviation marks, Arabic subtending marks).</item>
/// <item>Modifier combining marks (UAX #53) move before the other marks of their combining class.</item>
/// </list>
/// Old fonts laid out by Windows-1256 code page (HarfBuzz recognizes them by the glyph ids of five letters) have no
/// presentation forms in their cmap, so the fallback finds nothing to substitute; HarfBuzz gives them a hand-written
/// GSUB table, which isn't ported, so they shape without joining forms.
/// </summary>
internal sealed partial class ArabicShaper : ScriptShaper
{
    public static readonly ArabicShaper Instance = new();

    // What joining does to each glyph (HarfBuzz's arabic_action_t), kept in GlyphInfo.ShaperData: the feature that
    // forms it (an index into s_features), none, or a tile of an stch sequence.
    private const byte Isol = 0, Fina = 1, Fin2 = 2, Fin3 = 3, Medi = 4, Med2 = 5, Init = 6, NoAction = 7, StchFixed = 8, StchRepeating = 9;

    // The joining classes the state machine reads: U, L, R, D (C joins as D), and the Syriac groups; T is skipped.
    private const int NonJoining = 0, LeftJoining = 1, RightJoining = 2, DualJoining = 3, Alaph = 4, DalathRish = 5, Transparent = 6;
    private const int Columns = 6;

    private static readonly uint[] s_features =
    [
        Tags.Make("isol"), Tags.Make("fina"), Tags.Make("fin2"), Tags.Make("fin3"), Tags.Make("medi"), Tags.Make("med2"), Tags.Make("init"),
    ];

    /// <summary>
    /// The joining state machine: for each state and joining class, the action for the previous non-transparent glyph,
    /// the action for this one, and the next state. States: 0 after a non-joining glyph; 1 after R, or ALAPH in its isolated
    /// form; 2 after D or L in its isolated form; 3 after D in its final form; 4 after ALAPH in its final form; 5 after
    /// ALAPH in fin2 or fin3; 6 after DALATH RISH.
    /// </summary>
    private static ReadOnlySpan<byte> States =>
    [
        // U                     L                     R                     D                     ALAPH                 DALATH RISH
        NoAction, NoAction, 0,   NoAction, Isol, 2,    NoAction, Isol, 1,    NoAction, Isol, 2,    NoAction, Isol, 1,    NoAction, Isol, 6,
        NoAction, NoAction, 0,   NoAction, Isol, 2,    NoAction, Isol, 1,    NoAction, Isol, 2,    NoAction, Fin2, 5,    NoAction, Isol, 6,
        NoAction, NoAction, 0,   NoAction, Isol, 2,    Init, Fina, 1,        Init, Fina, 3,        Init, Fina, 4,        Init, Fina, 6,
        NoAction, NoAction, 0,   NoAction, Isol, 2,    Medi, Fina, 1,        Medi, Fina, 3,        Medi, Fina, 4,        Medi, Fina, 6,
        NoAction, NoAction, 0,   NoAction, Isol, 2,    Med2, Isol, 1,        Med2, Isol, 2,        Med2, Fin2, 5,        Med2, Isol, 6,
        NoAction, NoAction, 0,   NoAction, Isol, 2,    Isol, Isol, 1,        Isol, Isol, 2,        Isol, Fin2, 5,        Isol, Isol, 6,
        NoAction, NoAction, 0,   NoAction, Isol, 2,    NoAction, Isol, 1,    NoAction, Isol, 2,    NoAction, Fin3, 5,    NoAction, Isol, 6,
    ];

    /// <summary>The modifier combining marks of UAX #53, which go before the other marks of their combining class.</summary>
    private static ReadOnlySpan<ushort> ModifierCombiningMarks =>
    [
        0x0654, 0x0655, 0x0658, 0x06DC, 0x06E3, 0x06E7, 0x06E8, 0x08CA, 0x08CB, 0x08CD, 0x08CE, 0x08CF, 0x08D3, 0x08F3,
    ];

    private ArabicShaper()
    {
    }

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.ByGdefLate;

    /// <summary>
    /// Adds the features with pauses between them, as the specification orders them: <c>stch</c> (then its glyphs are
    /// recorded), <c>ccmp</c> and <c>locl</c>, each form feature in its own stage, <c>rlig</c> (then the fallback, for
    /// Arabic), <c>calt</c>, then the remaining ligatures. ZWJ isn't skipped in these: in Arabic it also means "don't
    /// ligate". Uniscribe applies <c>rlig</c> and <c>calt</c> together for some scripts but not Arabic, whose fonts
    /// (IranNastaliq's ALLAH) need the pause; <c>rclt</c> shares <c>calt</c>'s stage when the font has it
    /// (https://github.com/harfbuzz/harfbuzz/issues/1573).
    /// </summary>
    public override void CollectFeatures(ShapePlanBuilder builder)
    {
        var arabic = builder.Key.Script == Script.Arabic;
        builder.EnableFeature("stch");
        builder.AddSubstitutionPause(RecordStretches);

        builder.EnableFeature("ccmp", FeatureFlags.ManualZwj);
        builder.EnableFeature("locl", FeatureFlags.ManualZwj);
        builder.AddSubstitutionPause(null);

        for (var i = 0; i < s_features.Length; i++)
        {
            var hasFallback = arabic && !IsSyriacFeature(s_features[i]);
            builder.AddFeature(s_features[i], FeatureFlags.ManualZwj | (hasFallback ? FeatureFlags.HasFallback : FeatureFlags.None));
            builder.AddSubstitutionPause(null);
        }
        // HarfBuzz frees the joining actions here; the stage boundary stays.
        builder.AddSubstitutionPause(null);

        builder.EnableFeature("rlig", FeatureFlags.ManualZwj | FeatureFlags.HasFallback);
        if (arabic) builder.AddSubstitutionPause(ApplyFallback);

        builder.EnableFeature("calt", FeatureFlags.ManualZwj);
        if (!builder.HasFeature(Tags.Make("rclt"))) builder.AddSubstitutionPause(null);

        builder.EnableFeature("liga", FeatureFlags.ManualZwj);
        builder.EnableFeature("clig", FeatureFlags.ManualZwj);
        // cswh is off by default since Windows 8, as the specification now says.
        builder.EnableFeature("mset", FeatureFlags.ManualZwj);
    }

    /// <summary>fin2, fin3 and med2, which only Syriac uses and which have no fallback.</summary>
    private static bool IsSyriacFeature(uint tag) => (byte)tag is (byte)'2' or (byte)'3';

    public override object? CreatePlanData(ShapePlan plan)
    {
        var fallback = plan.Script == Script.Arabic;
        foreach (var feature in s_features) fallback = fallback && (IsSyriacFeature(feature) || plan.NeedsFallback(feature));
        return new PlanData(JoiningMasks(plan), fallback, plan.GetOneMask(Tags.Make("stch")) != 0);
    }

    /// <summary>The mask of the feature that gives each joining action its form, 0 for none, as <see cref="SetupJoiningMasks"/> takes them.</summary>
    internal static uint[] JoiningMasks(ShapePlan plan)
    {
        var masks = new uint[NoAction + 1];
        for (var i = 0; i < s_features.Length; i++) masks[i] = plan.GetOneMask(s_features[i]);
        return masks;
    }

    public override void SetupMasks(ShapePlan plan, GlyphBuffer buffer, Typeface typeface) =>
        SetupJoiningMasks(((PlanData)plan.Data!).Masks, buffer, plan.Script);

    /// <summary>
    /// Runs cursive joining over the buffer and its context and turns each glyph's action into its mask (HarfBuzz's
    /// <c>setup_masks_arabic_plan</c>); <paramref name="masks"/> has one per action, 0 for none.
    /// </summary>
    internal static void SetupJoiningMasks(uint[] masks, GlyphBuffer buffer, Script script)
    {
        Join(buffer);
        if (script == Script.Mongolian) CopyToMongolianVariationSelectors(buffer);
        var info = buffer.Info;
        for (var i = 0; i < buffer.Length; i++) info[i].Mask |= masks[info[i].ShaperData];
    }

    private static int JoiningClass(int u)
    {
        var group = JoiningGroup(u);
        if (group != 0) return group == AlaphGroup ? Alaph : DalathRish;
        // The derived joining type: as ArabicShaping.txt lists it, else transparent for marks and format characters.
        return CharacterData.Get(u).JoiningType switch
        {
            JoiningType.JoinCausing or JoiningType.DualJoining => DualJoining,
            JoiningType.LeftJoining => LeftJoining,
            JoiningType.RightJoining => RightJoining,
            JoiningType.Transparent => Transparent,
            _ => NonJoining,
        };
    }

    private static void Join(GlyphBuffer buffer)
    {
        var info = buffer.Info;
        var count = buffer.Length;
        var states = States;
        var prev = -1;
        var state = 0;

        // The nearest non-transparent character before the text sets the starting state.
        for (var i = 0; i < buffer.PreContextLength; i++)
        {
            var type = JoiningClass(buffer.PreContext(i));
            if (type == Transparent) continue;
            state = states[(((state * Columns) + type) * 3) + 2];
            break;
        }

        for (var i = 0; i < count; i++)
        {
            var type = JoiningClass(info[i].Codepoint);
            if (type == Transparent)
            {
                info[i].ShaperData = NoAction;
                continue;
            }

            var entry = ((state * Columns) + type) * 3;
            var prevAction = states[entry];
            if (prevAction != NoAction && prev >= 0)
            {
                info[prev].ShaperData = prevAction;
                buffer.SafeToInsertTatweel(prev, i + 1);
            }
            else if (prev < 0)
            {
                if (type >= RightJoining) GlyphBuffer.UnsafeToConcatFromOutBuffer(0, i + 1);
            }
            else if (type >= RightJoining || state is >= 2 and <= 5)
            {
                // States 2 to 5 may still change the glyph before.
                GlyphBuffer.UnsafeToConcat(prev, i + 1);
            }

            info[i].ShaperData = states[entry + 1];
            prev = i;
            state = states[entry + 2];
        }

        // The nearest non-transparent character after the text may change the last glyph's form.
        for (var i = 0; i < buffer.PostContextLength; i++)
        {
            var type = JoiningClass(buffer.PostContext(i));
            if (type == Transparent) continue;
            var prevAction = states[((state * Columns) + type) * 3];
            if (prevAction != NoAction && prev >= 0)
            {
                info[prev].ShaperData = prevAction;
                buffer.SafeToInsertTatweel(prev, buffer.Length);
            }
            else if (state is >= 2 and <= 5)
            {
                GlyphBuffer.UnsafeToConcat(prev, buffer.Length);
            }
            break;
        }
    }

    /// <summary>Mongolian free variation selectors take the action of the letter they follow.</summary>
    private static void CopyToMongolianVariationSelectors(GlyphBuffer buffer)
    {
        var info = buffer.Info;
        for (var i = 1; i < buffer.Length; i++)
        {
            if (info[i].Codepoint is (>= 0x180B and <= 0x180D) or 0x180F) info[i].ShaperData = info[i - 1].ShaperData;
        }
    }

    /// <summary>
    /// After <c>stch</c>: marks each glyph it multiplied as a tile, the odd components repeating and the even ones
    /// fixed. (Features applied before it are assumed not to have multiplied anything into five pieces.)
    /// </summary>
    private static bool RecordStretches(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        if (!((PlanData)plan.Data!).HasStretch) return false;
        var buffer = context.Buffer;
        var info = buffer.Info;
        for (var i = 0; i < buffer.Length; i++)
        {
            if (!info[i].IsMultiplied) continue;
            info[i].ShaperData = info[i].LigatureComponent % 2 != 0 ? StchRepeating : StchFixed;
            buffer.Scratch |= ScratchFlags.ArabicHasStretch;
        }
        return false;
    }

    /// <summary>After <c>rlig</c>: substitutes the forms and ligatures the font lacked from its presentation forms.</summary>
    private static bool ApplyFallback(ShapePlan plan, Typeface typeface, ApplyContext context)
    {
        var data = (PlanData)plan.Data!;
        if (!data.DoFallback) return false;
        data.GetFallback(plan, typeface).Apply(context);
        return true;
    }

    public override void PostprocessGlyphs(ShapePlan plan, GlyphBuffer buffer, Typeface typeface) => ApplyStretches(buffer, typeface);

    /// <summary>
    /// Stretches each <c>stch</c> sequence over the rest of its word (the letters, marks, numbers and symbols before it
    /// in visual order): the fixed tiles once, the repeating ones as often as needed to fill the width, overlapping a
    /// little if one more copy fits better, and at most 256 glyphs in all. Measures first, so the buffer grows once.
    /// </summary>
    private static void ApplyStretches(GlyphBuffer buffer, Typeface typeface)
    {
        if ((buffer.Scratch & ScratchFlags.ArabicHasStretch) == 0) return;
        const int MaxGlyphs = 256;
        var rtl = buffer.Direction == TextDirection.RightToLeft;
        if (!rtl) buffer.Reverse();

        long extraGlyphs = 0;
        for (var cut = 0; cut <= 1; cut++)
        {
            // Growing the buffer reallocates its arrays.
            var info = buffer.Info;
            var positions = buffer.Positions;
            var count = buffer.Length;
            var newLength = (int)(count + extraGlyphs);
            var j = newLength;
            for (var i = count; i > 0; i--)
            {
                if (!IsStretchTile(info[i - 1]))
                {
                    if (cut == 1)
                    {
                        --j;
                        info[j] = info[i - 1];
                        positions[j] = positions[i - 1];
                    }
                    continue;
                }

                int widthTotal = 0, widthFixed = 0, widthRepeating = 0, fixedCount = 0, repeatingCount = 0;
                var end = i;
                while (i > 0 && IsStretchTile(info[i - 1]))
                {
                    i--;
                    var width = typeface.GetShapingAdvance(info[i].Codepoint);
                    if (info[i].ShaperData == StchFixed)
                    {
                        widthFixed = Saturating.Add(widthFixed, width);
                        fixedCount++;
                    }
                    else
                    {
                        widthRepeating = Saturating.Add(widthRepeating, width);
                        repeatingCount++;
                    }
                }
                var start = i;
                var context = i;
                while (context > 0 && !IsStretchTile(info[context - 1]) && (info[context - 1].IsDefaultIgnorable || IsWordCategory(info[context - 1].GeneralCategory)))
                {
                    context--;
                    widthTotal = Saturating.Add(widthTotal, positions[context].XAdvance);
                }
                i++; // the loop steps back to start

                // How many more times each repeating tile is drawn; HarfBuzz's unsigned arithmetic, wrapping included.
                var copies = 0u;
                var remainingSigned = (long)widthTotal - widthFixed;
                long repeatingSigned = widthRepeating;
                var remaining = Saturating.Subtract(widthTotal, widthFixed);
                if (remainingSigned > repeatingSigned && repeatingSigned > 0) copies = unchecked((uint)((remainingSigned / repeatingSigned) - 1));

                // One more copy, squeezed in, may fit better.
                var overlap = 0;
                var shortfall = remainingSigned - (repeatingSigned * unchecked(copies + 1));
                if (shortfall > 0 && repeatingCount > 0)
                {
                    copies = unchecked(copies + 1);
                    var excess = (unchecked(copies + 1) * repeatingSigned) - remainingSigned;
                    if (excess > 0)
                    {
                        overlap = (int)Math.Clamp(excess / ((long)copies * repeatingCount), int.MinValue, int.MaxValue);
                        remaining = 0;
                    }
                }

                var maxCopies = 0u;
                if (repeatingCount > 0 && fixedCount + repeatingCount < MaxGlyphs) maxCopies = (uint)((MaxGlyphs - fixedCount - repeatingCount) / repeatingCount);
                copies = Math.Min(copies, maxCopies);

                if (cut == 0)
                {
                    extraGlyphs += (long)copies * repeatingCount;
                    continue;
                }

                buffer.UnsafeToBreak(context, end);
                var xOffset = remaining / 2;
                for (var k = end; k > start; k--)
                {
                    var width = typeface.GetShapingAdvance(info[k - 1].Codepoint);
                    var repeat = info[k - 1].ShaperData == StchRepeating ? 1 + copies : 1u;
                    positions[k - 1].XAdvance = 0;
                    for (var n = 0u; n < repeat; n++)
                    {
                        if (rtl)
                        {
                            xOffset = Saturating.Subtract(xOffset, width);
                            if (n > 0) xOffset = Saturating.Add(xOffset, overlap);
                        }
                        positions[k - 1].XOffset = xOffset;
                        --j;
                        info[j] = info[k - 1];
                        positions[j] = positions[k - 1];
                        if (!rtl)
                        {
                            xOffset = Saturating.Add(xOffset, width);
                            if (n > 0) xOffset = Saturating.Subtract(xOffset, overlap);
                        }
                    }
                }
            }

            if (cut == 0)
            {
                if (count + extraGlyphs > int.MaxValue - 1 || !buffer.EnsureCapacity((int)(count + extraGlyphs))) break;
            }
            else
            {
                buffer.SetLength(newLength);
            }
        }

        if (!rtl) buffer.Reverse();
    }

    private static bool IsStretchTile(in GlyphInfo info) => info.ShaperData is StchFixed or StchRepeating;

    /// <summary>The categories that continue a word a stretch fills (HarfBuzz's <c>HB_ARABIC_GENERAL_CATEGORY_IS_WORD</c>).</summary>
    private static bool IsWordCategory(GeneralCategory category) => category is GeneralCategory.Unassigned or GeneralCategory.PrivateUse
        or GeneralCategory.ModifierLetter or GeneralCategory.OtherLetter or GeneralCategory.SpacingMark or GeneralCategory.EnclosingMark
        or GeneralCategory.NonspacingMark or GeneralCategory.DecimalNumber or GeneralCategory.LetterNumber or GeneralCategory.OtherNumber
        or GeneralCategory.CurrencySymbol or GeneralCategory.ModifierSymbol or GeneralCategory.MathSymbol or GeneralCategory.OtherSymbol;

    /// <summary>
    /// Moves the modifier combining marks of classes 220 and 230 in front of the run's marks (UAX #53), renumbering
    /// those in front to 22 and 26, which sort before every Arabic class and which fallback positioning reads as below
    /// and above. The renumbering keeps the marks sorted, which the normalizer's CGJ handling relies on
    /// (https://github.com/harfbuzz/harfbuzz/issues/554); it can let a sequence such as alef, hamza, madda compose
    /// alef with madda when it shouldn't.
    /// </summary>
    public override void ReorderMarks(ShapePlan plan, GlyphBuffer buffer, int start, int end)
    {
        var info = buffer.Info;
        Span<GlyphInfo> moved = stackalloc GlyphInfo[Normalizer.MaxCombiningMarks];
        var i = start;
        for (var cc = 220; cc <= 230; cc += 10)
        {
            while (i < end && info[i].ModifiedCombiningClass < cc) i++;
            if (i == end) break;
            if (info[i].ModifiedCombiningClass > cc) continue;

            var j = i;
            while (j < end && info[j].ModifiedCombiningClass == cc && ModifierCombiningMarks.Contains((ushort)info[j].Codepoint)) j++;
            if (i == j) continue;

            // Rotate the modifier marks to the front of the run.
            buffer.MergeClusters(start, j);
            var length = j - i;
            info.AsSpan(i, length).CopyTo(moved);
            Array.Copy(info, start, info, start + length, i - start);
            moved[..length].CopyTo(info.AsSpan(start));

            var newStart = start + length;
            var newClass = cc == 220 ? 22 : 26;
            for (; start < newStart; start++) info[start].SetModifiedCombiningClass(newClass);
            i = j;
        }
    }

    /// <summary>The shaper's data for a plan: the masks of the actions, and the fallback plan, made on first use.</summary>
    private sealed class PlanData(uint[] masks, bool doFallback, bool hasStretch)
    {
        private FallbackPlan? _fallback;

        public uint[] Masks { get; } = masks;

        /// <summary>Arabic text whose font lacks the form features in GSUB.</summary>
        public bool DoFallback { get; } = doFallback;

        public bool HasStretch { get; } = hasStretch;

        /// <summary>The fallback plan, made once from the face's cmap; plans are shared by threads, so the first one made wins.</summary>
        public FallbackPlan GetFallback(ShapePlan plan, Typeface typeface)
        {
            if (Volatile.Read(ref _fallback) is { } fallback) return fallback;
            var made = FallbackPlan.Create(plan, typeface);
            return Interlocked.CompareExchange(ref _fallback, made, null) ?? made;
        }
    }
}
