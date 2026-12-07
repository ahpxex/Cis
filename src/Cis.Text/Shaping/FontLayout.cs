namespace Cis.Text;

/// <summary>
/// A face's OpenType layout tables (GSUB, GPOS, GDEF), read when shaping first uses the face, and the shape plans
/// made for it. Safe to use from any thread.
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
        Definitions = face.Table("GDEF") is { Length: > 0 } gdef ? new GlyphDefinitions(gdef, axisCount) : GlyphDefinitions.Empty;
        Substitution = LayoutTable.Open(face.Table("GSUB"), isPositioning: false);
        Positioning = LayoutTable.Open(face.Table("GPOS"), isPositioning: true);
    }

    public FontFace Face { get; }

    public GlyphDefinitions Definitions { get; }

    public LayoutTable? Substitution { get; }

    public LayoutTable? Positioning { get; }

    /// <summary>GSUB (0) or GPOS (1).</summary>
    public LayoutTable? Table(int table) => table == 0 ? Substitution : Positioning;

    /// <summary>The plan for shaping a run with these properties, made on first use.</summary>
    public ShapePlan GetPlan(Script script, TextDirection direction, uint language, ReadOnlySpan<FeatureSetting> features, TypefaceLayout instance)
    {
        var plans = Volatile.Read(ref _plans);
        foreach (var plan in plans)
        {
            if (plan.Key.Matches(script, direction, language, features, instance.SubstitutionVariation, instance.PositioningVariation)) return plan;
        }
        return AddPlan(script, direction, language, features, instance);
    }

    private ShapePlan AddPlan(Script script, TextDirection direction, uint language, ReadOnlySpan<FeatureSetting> features, TypefaceLayout instance)
    {
        lock (_lock)
        {
            foreach (var plan in _plans)
            {
                if (plan.Key.Matches(script, direction, language, features, instance.SubstitutionVariation, instance.PositioningVariation)) return plan;
            }
            var key = new ShapePlanKey(script, direction, language, features, instance.SubstitutionVariation, instance.PositioningVariation);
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
        SubstitutionVariation = LayoutTable.NotFound;
        PositioningVariation = LayoutTable.NotFound;
        if (coordinates.IsEmpty) return;

        // Feature variation conditions compare normalized coordinates in 2.14 units, which the coordinates already are.
        var units = coordinates.Length <= 64 ? stackalloc int[coordinates.Length] : new int[coordinates.Length];
        for (var i = 0; i < coordinates.Length; i++) units[i] = (int)MathF.Round(coordinates[i] * 16384);
        var store = layout.Definitions.VariationStore;
        if (store is not null) DefinitionScalars = store.RegionScalars(coordinates);
        // Conditions on values vary with GDEF's store.
        SubstitutionVariation = layout.Substitution?.FindVariation(units, store, DefinitionScalars) ?? LayoutTable.NotFound;
        PositioningVariation = layout.Positioning?.FindVariation(units, store, DefinitionScalars) ?? LayoutTable.NotFound;
    }

    public int SubstitutionVariation { get; }

    public int PositioningVariation { get; }

    /// <summary>The region scalars of GDEF's variation store at this instance, or null at the default instance.</summary>
    public float[]? DefinitionScalars { get; }
}

/// <summary>A glyph's ink extents in font units, y up: the top-left corner and the size (height is negative), as HarfBuzz reports them.</summary>
internal readonly record struct GlyphExtents(int XBearing, int YBearing, int Width, int Height);
