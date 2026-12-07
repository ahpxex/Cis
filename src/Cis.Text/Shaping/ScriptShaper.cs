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
    /// get an <see cref="UnportedShaper"/>, which shapes as the default shaper does but answers the planner as theirs
    /// would.
    /// </summary>
    /// <remarks>
    /// Arabic always gets its shaper, for its fallback forms; Syriac unless the script GSUB chose for it is DFLT, so also
    /// when the font has no GSUB or none of its scripts applies. The Indic scripts, Myanmar and the Universal Shaping
    /// Engine's take the default shaper when GSUB chose DFLT or latn for them (the font wasn't made for the script).
    /// Text is laid out horizontally only; vertical Arabic and Syriac would take the default shaper.
    /// </remarks>
    public static ScriptShaper For(Script script, TextDirection direction, uint substitutionScript)
    {
        _ = direction;
        var generic = substitutionScript == ScriptTags.DefaultScript || substitutionScript == ScriptTags.Latin;
        switch (script)
        {
            case Script.Arabic:
                return ArabicShaper.Instance;
            case Script.Syriac:
                return substitutionScript != ScriptTags.DefaultScript ? ArabicShaper.Instance : DefaultShaper.Instance;
            case Script.Thai:
            case Script.Lao:
                return UnportedShaper.Thai;
            case Script.Hangul:
                return HangulShaper.Instance;
            case Script.Hebrew:
                return HebrewShaper.Instance;
            case Script.Bengali:
            case Script.Devanagari:
            case Script.Gujarati:
            case Script.Gurmukhi:
            case Script.Kannada:
            case Script.Malayalam:
            case Script.Oriya:
            case Script.Tamil:
            case Script.Telugu:
                // A font made for the script's third version of tags goes to the Universal Shaping Engine.
                return generic ? DefaultShaper.Instance : (substitutionScript & 0xFF) == '3' ? UnportedShaper.Use : UnportedShaper.Indic;
            case Script.Khmer:
                return UnportedShaper.Khmer;
            case Script.Myanmar:
                // mymr is the tag from before Myanmar had a shaping specification.
                return generic || substitutionScript == ScriptTags.MyanmarOld ? DefaultShaper.Instance : UnportedShaper.Myanmar;
            default:
                return s_universal.Contains(script) && !generic ? UnportedShaper.Use : DefaultShaper.Instance;
        }
    }

    /// <summary>The scripts HarfBuzz gives the Universal Shaping Engine (when the font was made for them).</summary>
    private static readonly HashSet<Script> s_universal =
    [
        Script.Tibetan, Script.Mongolian, Script.Sinhala, Script.Buhid, Script.Hanunoo, Script.Tagalog, Script.Tagbanwa,
        Script.Limbu, Script.TaiLe, Script.Buginese, Script.Kharoshthi, Script.SylotiNagri, Script.Tifinagh, Script.Balinese,
        Script.Nko, Script.PhagsPa, Script.Cham, Script.KayahLi, Script.Lepcha, Script.Rejang, Script.Saurashtra,
        Script.Sundanese, Script.EgyptianHieroglyphs, Script.Javanese, Script.Kaithi, Script.MeeteiMayek, Script.TaiTham,
        Script.TaiViet, Script.Batak, Script.Brahmi, Script.Mandaic, Script.Chakma, Script.Miao, Script.Sharada,
        Script.Takri, Script.Duployan, Script.Grantha, Script.Khojki, Script.Khudawadi, Script.Mahajani, Script.Manichaean,
        Script.Modi, Script.PahawhHmong, Script.PsalterPahlavi, Script.Siddham, Script.Tirhuta, Script.Ahom, Script.Multani,
        Script.Adlam, Script.Bhaiksuki, Script.Marchen, Script.Newa, Script.MasaramGondi, Script.Soyombo,
        Script.ZanabazarSquare, Script.Dogra, Script.GunjalaGondi, Script.HanifiRohingya, Script.Makasar,
        Script.Medefaidrin, Script.OldSogdian, Script.Sogdian, Script.Elymaic, Script.Nandinagari,
        Script.NyiakengPuachueHmong, Script.Wancho, Script.Chorasmian, Script.DivesAkuru, Script.KhitanSmallScript,
        Script.Yezidi, Script.CyproMinoan, Script.OldUyghur, Script.Tangsa, Script.Toto, Script.Vithkuqi, Script.Kawi,
        Script.NagMundari, Script.Garay, Script.GurungKhema, Script.KiratRai, Script.OlOnal, Script.Sunuwar, Script.Todhri,
        Script.TuluTigalari, Script.BeriaErfe, Script.Sidetic, Script.TaiYo, Script.TolongSiki, Script.Jurchen,
        Script.ProtoCuneiform, Script.Seal,
    ];
}

/// <summary>The shaper of scripts that need nothing beyond the common features: Latin, Greek, Cyrillic, Han and most others.</summary>
internal sealed class DefaultShaper : ScriptShaper
{
    public static readonly DefaultShaper Instance = new();

    private DefaultShaper()
    {
    }
}

/// <summary>
/// The shaper that replaces a script's own when <c>morx</c> substitutes (HarfBuzz's <c>_hb_ot_shaper_dumber</c>): the
/// font's state machines do the script's work, so nothing is added, and marks are neither zeroed nor placed by
/// fallback.
/// </summary>
internal sealed class DumberShaper : ScriptShaper
{
    public static readonly DumberShaper Instance = new();

    private DumberShaper()
    {
    }

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.None;

    public override bool FallbackPosition => false;
}

/// <summary>
/// A script whose own shaper isn't ported yet: it shapes as the default shaper does, but answers as HarfBuzz's
/// shaper for the script does where the planner and positioning ask (whether marks are zeroed and when, whether
/// marks and kerning fall back), and as a shaper other than the default where <c>morx</c> replaces it.
/// </summary>
internal sealed class UnportedShaper : ScriptShaper
{
    public static readonly UnportedShaper Indic = new(ZeroWidthMarks.None);
    public static readonly UnportedShaper Khmer = new(ZeroWidthMarks.None);
    public static readonly UnportedShaper Myanmar = new(ZeroWidthMarks.ByGdefEarly);
    public static readonly UnportedShaper Thai = new(ZeroWidthMarks.ByGdefLate);
    public static readonly UnportedShaper Use = new(ZeroWidthMarks.ByGdefEarly);

    private UnportedShaper(ZeroWidthMarks zeroWidthMarks)
    {
        ZeroWidthMarks = zeroWidthMarks;
    }

    public override ZeroWidthMarks ZeroWidthMarks { get; }

    /// <summary>None of these scripts' shapers falls back to placing marks or to the legacy kern table.</summary>
    public override bool FallbackPosition => false;
}
