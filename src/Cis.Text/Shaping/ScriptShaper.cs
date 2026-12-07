namespace Cis.Text;

/// <summary>When the advances of mark glyphs are zeroed.</summary>
internal enum ZeroWidthMarks : byte
{
    /// <summary>Never: the font's GPOS is trusted to place them.</summary>
    None,
    /// <summary>Before GPOS, for glyphs GDEF classes as marks.</summary>
    ByGdefEarly,
    /// <summary>After GPOS, for glyphs GDEF classes as marks.</summary>
    ByGdefLate,
}

/// <summary>
/// What shaping does differently for a script: the features it adds, the masks it sets to apply them to the right
/// glyphs, and its own steps before, between and after the lookups. Ported from HarfBuzz's <c>hb_ot_shaper_t</c>;
/// each script's shaper keeps HarfBuzz's behavior. Shapers are stateless singletons; per-plan data comes from
/// <see cref="CreatePlanData"/>.
/// </summary>
internal abstract class ScriptShaper
{
    /// <summary>The script tag GPOS must have chosen for GPOS to apply (else fallback positioning is used), or 0.</summary>
    public virtual uint GposTag => 0;

    public virtual NormalizationMode NormalizationMode => NormalizationMode.Auto;

    public virtual ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.ByGdefLate;

    /// <summary>Whether marks are placed by their combining class when the font has no GPOS.</summary>
    public virtual bool FallbackPosition => true;

    /// <summary>Adds the script's features and pauses, before the common ones.</summary>
    public virtual void CollectFeatures(ShapePlanBuilder builder)
    {
    }

    /// <summary>Changes features after the common and requested ones are added.</summary>
    public virtual void OverrideFeatures(ShapePlanBuilder builder)
    {
    }

    /// <summary>What the shaper derives from a compiled plan (its masks); kept in <see cref="ShapePlan.Data"/>.</summary>
    public virtual object? CreatePlanData(ShapePlan plan) => null;

    /// <summary>Changes the characters before shaping starts.</summary>
    public virtual void PreprocessText(ShapePlan plan, GlyphBuffer buffer, Typeface typeface)
    {
    }

    /// <summary>Changes the glyphs after shaping ends.</summary>
    public virtual void PostprocessGlyphs(ShapePlan plan, GlyphBuffer buffer, Typeface typeface)
    {
    }

    /// <summary>One step of a character's canonical decomposition, as normalization uses it.</summary>
    public virtual bool Decompose(ShapePlan plan, Typeface typeface, int ab, out int a, out int b) => CharacterData.TryDecompose(ab, out a, out b);

    /// <summary>The composite of two characters, as normalization uses it.</summary>
    public virtual bool Compose(ShapePlan plan, int a, int b, out int ab) => CharacterData.TryCompose(a, b, out ab);

    /// <summary>Sets the masks of the script's features on the glyphs they apply to. Mustn't change the characters.</summary>
    public virtual void SetupMasks(ShapePlan plan, GlyphBuffer buffer, Typeface typeface)
    {
    }

    /// <summary>Reorders the marks from <paramref name="start"/> to <paramref name="end"/>, already sorted by combining class.</summary>
    public virtual void ReorderMarks(ShapePlan plan, GlyphBuffer buffer, int start, int end)
    {
    }

    /// <summary>
    /// The shaper for a run (HarfBuzz's <c>hb_ot_shaper_categorize</c>), given the script tag GSUB chose for it.
    /// Scripts whose shapers aren't ported yet (Indic, the Universal Shaping Engine's, Khmer, Myanmar, Thai and Lao)
    /// use the default shaper.
    /// </summary>
    /// <remarks>
    /// Arabic always gets its shaper, for its fallback forms; Syriac unless the script GSUB chose for it is DFLT, so also
    /// when the font has no GSUB or none of its scripts applies.
    /// Text is laid out horizontally only; vertical Arabic and Syriac would take the default shaper.
    /// </remarks>
    public static ScriptShaper For(Script script, TextDirection direction, uint substitutionScript)
    {
        _ = direction;
        return script switch
        {
            Script.Arabic => ArabicShaper.Instance,
            Script.Syriac when substitutionScript != ScriptTags.DefaultScript => ArabicShaper.Instance,
            Script.Hangul => HangulShaper.Instance,
            Script.Hebrew => HebrewShaper.Instance,
            _ => DefaultShaper.Instance,
        };
    }
}

/// <summary>The shaper of scripts that need nothing beyond the common features: Latin, Greek, Cyrillic, Han and most others.</summary>
internal sealed class DefaultShaper : ScriptShaper
{
    public static readonly DefaultShaper Instance = new();

    private DefaultShaper()
    {
    }
}
