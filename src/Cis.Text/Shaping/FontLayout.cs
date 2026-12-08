namespace Cis.Text;

/// <summary>
/// A face's layout tables (GSUB, GPOS, GDEF, the legacy <c>kern</c>, and Apple's <c>morx</c> or <c>mort</c>,
/// <c>feat</c>, <c>ltag</c>, <c>kerx</c> and <c>ankr</c>), read when shaping first uses the face, and the shape plans made for it.
/// Safe to use from any thread.
/// </summary>
/// <remarks>
/// Plans are kept in a small array that is replaced, never changed, when a plan is added: finding a plan reads it
/// without locking or allocating. Text usually needs a handful of plans per face (a script or two, each direction, a
/// feature set or two); past <see cref="MaxPlans"/> the oldest is dropped.
/// </remarks>
internal sealed class FontLayout
{
    /// <summary>How many plans a face keeps.</summary>
    public const int MaxPlans = 32;

    private readonly Lock _lock = new();
    private ShapePlan[] _plans = [];

    public FontLayout(FontFace face)
    {
        Face = face;
        var axisCount = face.Axes.Count;
        var gdef = face.Table("GDEF");
        Definitions = gdef.Length > 0 && !GlyphDefinitions.IsBlocklisted(gdef.Length, face.Table("GSUB").Length, face.Table("GPOS").Length)
            ? new GlyphDefinitions(gdef, axisCount)
            : GlyphDefinitions.Empty;
        Substitution = LayoutTable.Open(face.Table("GSUB"), isPositioning: false);
        Positioning = LayoutTable.Open(face.Table("GPOS"), isPositioning: true);
        Kerning = KerningTable.Read(face.Table("kern"), face.GlyphCount);
        ExtendedKerning = KerningTable.ReadExtended(face.Table("kerx"), face.GlyphCount);
        Anchors = AnchorTable.Read(face.Table("ankr"), face.GlyphCount);
        Metamorphosis = ReadMetamorphosis(face);
        FeatureNames = FeatureNameTable.Read(face.Table("feat"));
        Languages = AatLanguageTable.Read(face.Table("ltag"));
        Tracking = StyleAttributesTable.HasData(face.Table("STAT")) ? TrackingTable.Read(face.Table("trak")) : null;
    }

    public FontFace Face { get; }

    public GlyphDefinitions Definitions { get; }

    public LayoutTable? Substitution { get; }

    public LayoutTable? Positioning { get; }

    /// <summary>The legacy <c>kern</c> table, used when GPOS doesn't kern.</summary>
    public KerningTable? Kerning { get; }

    /// <summary>Apple's <c>kerx</c> table, used instead of GPOS unless the face has GSUB and GPOS.</summary>
    public KerningTable? ExtendedKerning { get; }

    /// <summary>Apple's <c>ankr</c> table, the anchor points <c>kerx</c> attaches glyphs by.</summary>
    public AnchorTable? Anchors { get; }

    /// <summary>Apple's <c>morx</c> table, or else its <c>mort</c> table, which substitutes instead of GSUB.</summary>
    public MetamorphosisTable? Metamorphosis { get; }

    /// <summary>Apple's <c>feat</c> table, the features <c>morx</c> offers: without it, requested features don't change <c>morx</c>.</summary>
    public FeatureNameTable? FeatureNames { get; }

    /// <summary>Apple's <c>ltag</c> table, the languages <c>morx</c> feature records of the language tag type name.</summary>
    public AatLanguageTable? Languages { get; }

    /// <summary>
    /// Apple's <c>trak</c> table, when the face also has a <c>STAT</c> table: HarfBuzz tracks only such modern fonts,
    /// following Apple.
    /// </summary>
    public TrackingTable? Tracking { get; }

    /// <summary>GSUB (0) or GPOS (1).</summary>
    public LayoutTable? Table(int table) => table == 0 ? Substitution : Positioning;

    /// <summary>
    /// The <c>morx</c> table, unless it is malformed or one HarfBuzz blocks (a font whose <c>morx</c> and GSUB disagree,
    /// known by the lengths of its tables); else the <c>mort</c> table.
    /// </summary>
    private static MetamorphosisTable? ReadMetamorphosis(FontFace face)
    {
        var morx = face.Table("morx");
        // AALMAGHRIBI.ttf (harfbuzz/harfbuzz#4108).
        var blocked = morx.Length == 19892 && face.Table("GSUB").Length == 2794 && face.Table("GDEF").Length == 340;
        return (blocked ? null : MetamorphosisTable.Read(morx, extended: true, face.GlyphCount))
            ?? MetamorphosisTable.Read(face.Table("mort"), extended: false, face.GlyphCount);
    }

    /// <summary>The plan for shaping a run with these properties, made on first use.</summary>
    public ShapePlan GetPlan(Script script, TextDirection direction, OpenTypeLanguage language, ReadOnlySpan<FeatureSetting> features, TypefaceLayout instance)
    {
        var plans = Volatile.Read(ref _plans);
        foreach (var plan in plans)
        {
            if (plan.Key.Matches(script, direction, language, features, instance)) return plan;
        }
        return AddPlan(script, direction, language, features, instance);
    }

    private ShapePlan AddPlan(Script script, TextDirection direction, OpenTypeLanguage language, ReadOnlySpan<FeatureSetting> features, TypefaceLayout instance)
    {
        lock (_lock)
        {
            foreach (var plan in _plans)
            {
                if (plan.Key.Matches(script, direction, language, features, instance)) return plan;
            }
            var key = new ShapePlanKey(script, direction, language, features, instance);
            var created = ShapePlan.Create(this, key);
            var keep = Math.Min(_plans.Length, MaxPlans - 1);
            var plans = new ShapePlan[keep + 1];
            Array.Copy(_plans, _plans.Length - keep, plans, 0, keep);
            plans[keep] = created;
            Volatile.Write(ref _plans, plans);
            return created;
        }
    }
}

/// <summary>What shaping needs of one instance of a face: the feature variations in effect and the GDEF variation scalars.</summary>
internal sealed class TypefaceLayout
{
    public TypefaceLayout(FontLayout layout, ReadOnlySpan<float> coordinates)
    {
        // Feature variations are chosen at the default instance too (its coordinates are all 0, which an empty span
        // reads as): a condition's range can include 0. Conditions compare normalized coordinates in 2.14 units.
        var units = coordinates.Length <= 64 ? stackalloc int[coordinates.Length] : new int[coordinates.Length];
        for (var i = 0; i < coordinates.Length; i++) units[i] = Saturating.Round(coordinates[i] * 16384);
        var store = layout.Definitions.VariationStore;
        if (store is not null && !coordinates.IsEmpty) DefinitionScalars = store.RegionScalars(coordinates);
        // Conditions on values vary with GDEF's store.
        SubstitutionVariation = layout.Substitution?.FindVariation(units, store, DefinitionScalars) ?? LayoutTable.NotFound;
        PositioningVariation = layout.Positioning?.FindVariation(units, store, DefinitionScalars) ?? LayoutTable.NotFound;
        SubstitutionLookupVariations = layout.Substitution?.ResolveLookupVariations(units, store, DefinitionScalars, SubstitutionVariation) ?? [];
        PositioningLookupVariations = layout.Positioning?.ResolveLookupVariations(units, store, DefinitionScalars, PositioningVariation) ?? [];
    }

    public int SubstitutionVariation { get; }

    public int PositioningVariation { get; }

    /// <summary>The lookups GSUB's features apply instead of their own at this instance (<see cref="LayoutTable.ResolveLookupVariations"/>).</summary>
    public int[] SubstitutionLookupVariations { get; }

    /// <summary>The lookups GPOS's features apply instead of their own at this instance.</summary>
    public int[] PositioningLookupVariations { get; }

    /// <summary>The region scalars of GDEF's variation store at this instance, or null at the default instance.</summary>
    public float[]? DefinitionScalars { get; }
}

/// <summary>A glyph's ink extents in font units, y up: the top-left corner and the size (height is negative), as HarfBuzz reports them.</summary>
internal readonly record struct GlyphExtents(int XBearing, int YBearing, int Width, int Height);
