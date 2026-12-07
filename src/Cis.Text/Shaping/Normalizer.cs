namespace Cis.Text;

/// <summary>How a script's shaper wants characters normalized before they map to glyphs.</summary>
internal enum NormalizationMode : byte
{
    /// <summary>Only characters the font lacks are decomposed; nothing is recomposed.</summary>
    None,
    /// <summary>Every character is decomposed as far as the font supports.</summary>
    Decomposed,
    /// <summary>Characters the font has stay; marks compose with their base where the font has the composite.</summary>
    ComposedDiacritics,
    /// <summary>As <see cref="ComposedDiacritics"/>, but even supported characters are decomposed first.</summary>
    ComposedDiacriticsNoShortCircuit,
    /// <summary>The default: <see cref="ComposedDiacritics"/>.</summary>
    Auto,
}

/// <summary>
/// Normalizes the characters of a run against the font, mapping each to its glyph as it goes: a character the font
/// lacks is replaced by its canonical decomposition when the font has that, marks are sorted by combining class, and
/// marks compose with their base where the font has the composite. Unlike Unicode normalization it only changes text
/// toward what the font can show. Ported from HarfBuzz's <c>hb-ot-shape-normalize.cc</c>.
/// </summary>
internal static class Normalizer
{
    /// <summary>Longer runs of marks than this aren't reordered (sorting is quadratic).</summary>
    public const int MaxCombiningMarks = 32;

    public static void Normalize(ShapePlan plan, GlyphBuffer buffer, Typeface typeface)
    {
        if (buffer.Length == 0) return;
        var shaper = plan.Shaper;
        var mode = shaper.NormalizationMode;
        if (mode == NormalizationMode.Auto) mode = NormalizationMode.ComposedDiacritics;
        var context = new Context(plan, buffer, typeface);

        var alwaysShortCircuit = mode == NormalizationMode.None;
        var mightShortCircuit = alwaysShortCircuit ||
            (mode != NormalizationMode.Decomposed && mode != NormalizationMode.ComposedDiacriticsNoShortCircuit);

        // First round: decompose.
        var allSimple = true;
        buffer.ClearOutput();
        var count = buffer.Length;
        buffer.Index = 0;
        do
        {
            int end;
            for (end = buffer.Index + 1; end < count; end++)
            {
                if (buffer.Info[end].IsUnicodeMark) break;
            }
            // Leave one base for the marks to cluster with.
            if (end < count) end--;

            // From the current position to end are simple clusters.
            if (mightShortCircuit)
            {
                var done = 0;
                var info = buffer.Info;
                for (var i = buffer.Index; i < end; i++)
                {
                    if (!typeface.Face.TryGetGlyph(info[i].Codepoint, out var glyph)) break;
                    info[i].NormalizedGlyph = glyph;
                    done++;
                }
                if (!buffer.NextGlyphs(done)) break;
            }
            while (buffer.Index < end && buffer.Successful) DecomposeCurrentCharacter(context, mightShortCircuit);

            if (buffer.Index == count || !buffer.Successful) break;
            allSimple = false;

            // Find all the marks now.
            for (end = buffer.Index + 1; end < count; end++)
            {
                if (!buffer.Info[end].IsUnicodeMark) break;
            }
            // From the current position to end is one cluster with marks.
            DecomposeMultiCharacterCluster(context, end, alwaysShortCircuit);
        }
        while (buffer.Index < count && buffer.Successful);
        buffer.Sync();

        // Second round: reorder marks, in place.
        if (!allSimple)
        {
            count = buffer.Length;
            var info = buffer.Info;
            for (var i = 0; i < count; i++)
            {
                if (info[i].ModifiedCombiningClass == 0) continue;
                int end;
                for (end = i + 1; end < count; end++)
                {
                    if (info[end].ModifiedCombiningClass == 0) break;
                }
                if (end - i > MaxCombiningMarks)
                {
                    i = end;
                    continue;
                }
                buffer.Sort(i, end, static (a, b) => a.ModifiedCombiningClass.CompareTo(b.ModifiedCombiningClass));
                shaper.ReorderMarks(plan, buffer, i, end);
                i = end;
            }
        }
        if ((buffer.Scratch & ScratchFlags.HasCgj) != 0)
        {
            // A combining grapheme joiner that didn't block any reordering is skippable after all.
            count = buffer.Length;
            var info = buffer.Info;
            for (var i = 1; i + 1 < count; i++)
            {
                if (info[i].Codepoint == ShapingCharacters.CombiningGraphemeJoiner &&
                    (info[i + 1].ModifiedCombiningClass == 0 || info[i - 1].ModifiedCombiningClass <= info[i + 1].ModifiedCombiningClass))
                {
                    info[i].Unhide();
                }
            }
        }

        // Third round: recompose. A character that isn't a mark never composes with the starter before it: an
        // optimization, and what Hangul fonts need (they aren't designed to mix precomposed syllables and jamo).
        if (allSimple || !buffer.Successful ||
            mode is not (NormalizationMode.ComposedDiacritics or NormalizationMode.ComposedDiacriticsNoShortCircuit))
        {
            return;
        }

        buffer.ClearOutput();
        count = buffer.Length;
        var starter = 0;
        buffer.NextGlyph();
        while (buffer.Index < count)
        {
            ref var current = ref buffer.Current;
            if (current.IsUnicodeMark)
            {
                var outInfo = buffer.OutInfo;
                // Anything between the starter and this mark must have a lower class than it.
                if ((starter == buffer.OutLength - 1 || buffer.Previous.ModifiedCombiningClass < current.ModifiedCombiningClass) &&
                    shaper.Compose(plan, outInfo[starter].Codepoint, current.Codepoint, out var composed) &&
                    typeface.Face.TryGetGlyph(composed, out var glyph))
                {
                    if (!buffer.NextGlyph()) break;
                    buffer.MergeOutClusters(starter, buffer.OutLength);
                    buffer.RemoveLastOutput(); // drop the mark
                    outInfo = buffer.OutInfo;
                    outInfo[starter].Codepoint = composed;
                    outInfo[starter].NormalizedGlyph = glyph;
                    ShapingCharacters.SetUnicodeProps(ref outInfo[starter], buffer);
                    continue;
                }
            }
            // Blocked, or doesn't compose.
            if (!buffer.NextGlyph()) break;
            if (buffer.Previous.ModifiedCombiningClass == 0) starter = buffer.OutLength - 1;
        }
        buffer.Sync();
    }

    private static void DecomposeCurrentCharacter(in Context c, bool shortest)
    {
        var buffer = c.Buffer;
        var face = c.Typeface.Face;
        var u = buffer.Current.Codepoint;
        ushort glyph = 0;

        if (shortest && face.TryGetGlyph(u, out glyph))
        {
            NextCharacter(buffer, glyph);
            return;
        }
        if (Decompose(c, shortest, u) > 0)
        {
            buffer.SkipGlyph();
            return;
        }
        if (!shortest && face.TryGetGlyph(u, out glyph))
        {
            NextCharacter(buffer, glyph);
            return;
        }
        if (buffer.Current.IsUnicodeSpace)
        {
            var type = ShapingCharacters.SpaceFallbackOf(u);
            if (type != SpaceFallback.NotSpace && face.TryGetGlyph(0x0020, out var space))
            {
                buffer.Current.SetSpaceFallback(type);
                NextCharacter(buffer, space);
                buffer.Scratch |= ScratchFlags.HasSpaceFallback;
                return;
            }
        }
        // U+2011 is the one no-break variant of a character that isn't a space.
        if (u == 0x2011 && face.TryGetGlyph(0x2010, out var hyphen))
        {
            NextCharacter(buffer, hyphen);
            return;
        }
        NextCharacter(buffer, glyph);
    }

    /// <summary>
    /// Outputs the decomposition of <paramref name="ab"/> that the font supports (the shortest one when
    /// <paramref name="shortest"/>, else the full one) and returns how many characters it has, or 0 when there is none.
    /// </summary>
    private static int Decompose(in Context c, bool shortest, int ab)
    {
        var buffer = c.Buffer;
        var face = c.Typeface.Face;
        ushort bGlyph = 0;
        if (!c.Plan.Shaper.Decompose(c.Plan, c.Typeface, ab, out var a, out var b) || (b != 0 && !face.TryGetGlyph(b, out bGlyph))) return 0;

        var hasA = face.TryGetGlyph(a, out var aGlyph);
        if (shortest && hasA)
        {
            OutputCharacter(buffer, a, aGlyph);
            if (b == 0) return 1;
            OutputCharacter(buffer, b, bGlyph);
            return 2;
        }
        var deeper = Decompose(c, shortest, a);
        if (deeper > 0)
        {
            if (b == 0) return deeper;
            OutputCharacter(buffer, b, bGlyph);
            return deeper + 1;
        }
        if (hasA)
        {
            OutputCharacter(buffer, a, aGlyph);
            if (b == 0) return 1;
            OutputCharacter(buffer, b, bGlyph);
            return 2;
        }
        return 0;
    }

    private static void DecomposeMultiCharacterCluster(in Context c, int end, bool shortCircuit)
    {
        var buffer = c.Buffer;
        for (var i = buffer.Index; i < end && buffer.Successful; i++)
        {
            if (ShapingCharacters.IsVariationSelector(buffer.Info[i].Codepoint))
            {
                HandleVariationSelectorCluster(c, end);
                return;
            }
        }
        while (buffer.Index < end && buffer.Successful) DecomposeCurrentCharacter(c, shortCircuit);
    }

    /// <summary>A cluster with a variation selector isn't normalized: the pair maps through the font's variation table if it can.</summary>
    private static void HandleVariationSelectorCluster(in Context c, int end)
    {
        var buffer = c.Buffer;
        var face = c.Typeface.Face;
        while (buffer.Index < end - 1 && buffer.Successful)
        {
            var info = buffer.Info;
            var index = buffer.Index;
            if (ShapingCharacters.IsVariationSelector(info[index + 1].Codepoint))
            {
                if (face.TryGetVariationGlyph(info[index].Codepoint, info[index + 1].Codepoint, out var variant))
                {
                    info[index].NormalizedGlyph = variant;
                    buffer.ReplaceGlyphs(2, [info[index].Codepoint]);
                }
                else
                {
                    // Pass the two characters on separately and let GSUB handle them.
                    SetGlyph(ref buffer.Current, face);
                    buffer.NextGlyph();
                    buffer.Scratch |= ScratchFlags.HasVariationSelectorFallback;
                    buffer.Current.SetVariationSelector(true);
                    SetGlyph(ref buffer.Current, face);
                    buffer.NextGlyph();
                }
                // Skip any further variation selectors.
                while (buffer.Index < end && buffer.Successful && ShapingCharacters.IsVariationSelector(buffer.Current.Codepoint))
                {
                    SetGlyph(ref buffer.Current, face);
                    buffer.NextGlyph();
                }
            }
            else
            {
                SetGlyph(ref buffer.Current, face);
                buffer.NextGlyph();
            }
        }
        if (buffer.Index < end)
        {
            SetGlyph(ref buffer.Current, face);
            buffer.NextGlyph();
        }
    }

    private static void SetGlyph(ref GlyphInfo info, FontFace face)
    {
        face.TryGetGlyph(info.Codepoint, out var glyph);
        info.NormalizedGlyph = glyph;
    }

    /// <summary>Outputs <paramref name="unicode"/> in place of the current character (whose cluster it takes), mapped to <paramref name="glyph"/>.</summary>
    private static void OutputCharacter(GlyphBuffer buffer, int unicode, int glyph)
    {
        // The glyph goes on the current character first: the output copies it.
        buffer.Current.NormalizedGlyph = glyph;
        buffer.OutputGlyph(unicode);
        ShapingCharacters.SetUnicodeProps(ref buffer.Previous, buffer);
    }

    private static void NextCharacter(GlyphBuffer buffer, int glyph)
    {
        buffer.Current.NormalizedGlyph = glyph;
        buffer.NextGlyph();
    }

    private readonly record struct Context(ShapePlan Plan, GlyphBuffer Buffer, Typeface Typeface);
}
