using Cis.Graphics;

namespace Cis.Text;

/// <summary>
/// A face at one instance of its variation axes (the default instance for a static font): what text is drawn and
/// measured with. Safe to use from any thread; renderers and layout share instances.
/// </summary>
/// <remarks>
/// Glyph bounds and advances are computed on first use and cached in the instance, so create one typeface per
/// (face, instance) and reuse it rather than creating one per draw.
/// </remarks>
public sealed class Typeface : IGlyphTypeface
{
    private const int PageSize = 256;
    private const int BoundsKnown = 1;
    private const int AdvanceKnown = 2;

    private static int s_nextId;

    /// <summary>Normalized coordinates, or empty at the default instance (where no variation applies).</summary>
    private readonly float[] _coordinates;
    private readonly float[]? _hvarScalars;
    /// <summary>The CFF2 store's region scalars at this instance, or empty.</summary>
    private readonly float[] _cffScalars = [];
    /// <summary>The COLR store's region scalars at this instance, or empty.</summary>
    private readonly float[] _colrScalars = [];
    private readonly GlyphPage?[] _pages;
    private TypefaceLayout? _layout;

    /// <summary>Creates the instance at <paramref name="variations"/> (user-space axis values; unset axes keep their default).</summary>
    public Typeface(FontFace face, params ReadOnlySpan<FontVariation> variations)
    {
        ArgumentNullException.ThrowIfNull(face);
        Face = face;
        CacheId = Interlocked.Increment(ref s_nextId);
        _pages = new GlyphPage?[(face.GlyphCount + PageSize - 1) / PageSize];

        var coordinates = face.Variations?.Normalize(variations) ?? [];
        _coordinates = Array.TrueForAll(coordinates, c => c == 0) ? [] : coordinates;
        if (_coordinates.Length > 0 && face.Hvar is { } hvar) _hvarScalars = hvar.Store.RegionScalars(_coordinates);
        if (_coordinates.Length > 0 && face.Cff?.Store is { } cffStore) _cffScalars = cffStore.RegionScalars(_coordinates);
        if (_coordinates.Length > 0 && face.Colr?.Store is { } colrStore) _colrScalars = colrStore.RegionScalars(_coordinates);
        Metrics = DeriveMissing(VaryMetrics(face, _coordinates));
    }

    public FontFace Face { get; }

    public int CacheId { get; }

    public float UnitsPerEm => Face.UnitsPerEm;

    /// <summary>The face's metrics at this instance.</summary>
    public FontMetrics Metrics { get; }

    /// <summary>Whether this is a variable font away from its default instance.</summary>
    public bool IsVariationInstance => _coordinates.Length > 0;

    /// <summary>The instance's normalized coordinates, one per axis; empty at the default instance.</summary>
    internal ReadOnlySpan<float> Coordinates => _coordinates;

    /// <summary>The glyph's advance width in font units at this instance; 0 for a glyph that does not exist.</summary>
    public float GetAdvanceWidth(ushort glyphId)
    {
        if (glyphId >= Face.GlyphCount) return 0;
        var advance = (float)Face.HorizontalMetrics.Advance(glyphId);
        if (_coordinates.Length == 0) return advance;
        if (_hvarScalars is not null)
        {
            // HVAR data was checked when the face loaded; a delta set index past the data reads as no delta.
            var varied = advance + Face.Hvar!.AdvanceDelta(glyphId, _hvarScalars);
            return Sane(varied) ? MathF.Max(0, varied) : advance;
        }
        if (Face.Glyf is null || Face.Gvar is null) return advance;
        // Without HVAR, a TrueType glyph's advance moves with its phantom points: decode it once and keep it.
        ref var entry = ref Entry(glyphId);
        if ((Volatile.Read(ref entry.Flags) & AdvanceKnown) == 0) Resolve(glyphId, ref entry);
        return entry.Advance;
    }

    /// <summary>
    /// The glyph's advance in whole font units as shaping positions it, rounded as HarfBuzz rounds it: the hmtx advance
    /// plus the HVAR delta rounded half away from zero, or else the advance the varied outline's phantom points give.
    /// A glyph id past the face's glyphs, which a substitution can produce, advances by 0 (plus its HVAR delta).
    /// </summary>
    internal int GetShapingAdvance(int glyph)
    {
        var exists = (uint)glyph < (uint)Face.GlyphCount;
        var advance = exists ? Face.HorizontalMetrics.Advance(glyph) : 0;
        if (_coordinates.Length == 0) return advance;
        if (_hvarScalars is not null)
        {
            var delta = Face.Hvar!.AdvanceDelta(glyph, _hvarScalars);
            return Sane(delta) ? Math.Max(0, advance + Saturating.Round(delta)) : advance;
        }
        if (!exists || Face.Glyf is null || Face.Gvar is null) return advance;
        return Math.Max(0, Saturating.Round(GetAdvanceWidth((ushort)glyph)));
    }

    /// <summary>
    /// The glyph's ink extents in whole font units (y up), as HarfBuzz measures them for placing marks without GPOS:
    /// the left side bearing and header box of an unvaried TrueType glyph, else the rounded bounds of its points.
    /// False for a glyph id past the face's glyphs.
    /// </summary>
    internal bool TryGetShapingExtents(int glyph, out GlyphExtents extents)
    {
        extents = default;
        if ((uint)glyph >= (uint)Face.GlyphCount) return false;
        var bounds = GetGlyphBounds((ushort)glyph);
        if (bounds.IsEmpty) return true;
        var xBearing = Saturating.Round(bounds.X);
        var yBearing = Saturating.Round(bounds.Bottom);
        var width = Saturating.Subtract(Saturating.Round(bounds.Right), xBearing);
        var height = Saturating.Subtract(Saturating.Round(bounds.Y), yBearing);
        // An unvaried TrueType outline is placed at its left side bearing, which HarfBuzz reports as its x bearing.
        if (_coordinates.Length == 0 && Face.Glyf is not null && !IsColorGlyph((ushort)glyph)) xBearing = Face.HorizontalMetrics.LeftSideBearing(glyph);
        extents = new GlyphExtents(xBearing, yBearing, width, height);
        return true;
    }

    /// <summary>What shaping needs at this instance: the feature variations in effect and the GDEF variation scalars.</summary>
    internal TypefaceLayout Layout => Volatile.Read(ref _layout) ?? CreateLayout();

    private TypefaceLayout CreateLayout()
    {
        Interlocked.CompareExchange(ref _layout, new TypefaceLayout(Face.Layout, _coordinates), null);
        return _layout!;
    }

    public bool TryGetGlyphOutline(ushort glyphId, IPathSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (glyphId >= Face.GlyphCount || !Face.HasOutlines) return false;
        var points = GlyphPoints.Rent();
        try
        {
            try
            {
                Decode(glyphId, points);
            }
            catch (InvalidFontException)
            {
                // A malformed glyph in a face that loaded draws as empty rather than failing the frame.
                return false;
            }
            if (points.Count == 0) return false;
            if (Face.Glyf is not null) points.WriteQuadratic(sink);
            else points.WriteCommands(sink);
            return true;
        }
        finally
        {
            points.Return();
        }
    }

    /// <summary>
    /// Whether the glyph has a color form, which renderers draw instead of its outline: a COLR glyph, or else a bitmap
    /// (CBDT's, or sbix's).
    /// </summary>
    public bool IsColorGlyph(ushort glyphId) => Face.IsColorGlyph(glyphId);

    /// <summary>
    /// Writes the glyph's color form: a COLR glyph in palette 0 at this instance, or else the bitmap (CBDT's or sbix's)
    /// from the strike that suits <paramref name="pixelsPerEm"/>, with the outline over it when the table asks for
    /// that, or the outline alone when no image decodes. False when the glyph has no color form.
    /// </summary>
    public bool TryGetColorGlyph(ushort glyphId, float pixelsPerEm, IColorGlyphSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (IsColrGlyph(glyphId))
        {
            Face.Colr!.Emit(glyphId, sink, new ColorInstance(0, _colrScalars));
            return true;
        }
        if (Face.BitmapsOf(glyphId) is not { } bitmaps) return false;
        var outlined = TryGetOutlineBounds(glyphId, out var outline);
        var drawn = bitmaps.Emit(glyphId, pixelsPerEm, UnitsPerEm, ImageOrigin(bitmaps, outlined, outline), sink);
        if (outlined && (!drawn || bitmaps.DrawsOutlines))
        {
            // The outline in the foreground color, as a glyph without a color form draws.
            sink.PushClipGlyph(glyphId);
            sink.FillSolid(GlyphColor.Foreground(1));
            sink.PopClip();
        }
        return true;
    }

    /// <summary>The bounds of what the glyph draws: its color form for a color glyph, else its outline.</summary>
    public Rect GetGlyphBounds(ushort glyphId)
    {
        if (glyphId >= Face.GlyphCount) return Rect.Empty;
        ref var entry = ref Entry(glyphId);
        if ((Volatile.Read(ref entry.Flags) & BoundsKnown) == 0) Resolve(glyphId, ref entry);
        return entry.Bounds;
    }

    /// <summary>
    /// Decodes a glyph into <paramref name="points"/>, throwing <see cref="InvalidFontException"/> if its data is
    /// malformed or its coordinates are out of range. Returns its advance from the outline data (phantom points), or
    /// NaN where outlines carry none.
    /// </summary>
    internal float Decode(ushort glyphId, GlyphPoints points)
    {
        var advance = float.NaN;
        if (Face.Glyf is { } glyf) advance = glyf.Decode(glyphId, points, Face.HorizontalMetrics, Face.Gvar, _coordinates);
        else Face.Cff?.Decode(glyphId, points, _cffScalars);
        points.CheckCoordinates();
        return advance;
    }

    private ref GlyphEntry Entry(ushort glyphId)
    {
        ref var page = ref _pages[glyphId / PageSize];
        if (Volatile.Read(ref page) is null) Interlocked.CompareExchange(ref page, new GlyphPage(), null);
        return ref page!.Entries[glyphId % PageSize];
    }

    /// <summary>
    /// Decodes a glyph to fill its cache entry. Threads racing on one glyph compute the same values, so the entry's
    /// fields may be written twice but never differ; the flags are published after the values they guard.
    /// </summary>
    private void Resolve(ushort glyphId, ref GlyphEntry entry)
    {
        var points = GlyphPoints.Rent();
        try
        {
            Rect bounds;
            float advance;
            var outlined = false;
            try
            {
                advance = Decode(glyphId, points);
                bounds = points.Bounds();
                outlined = points.Count > 0;
            }
            catch (InvalidFontException)
            {
                (advance, bounds) = (float.NaN, Rect.Empty);
            }
            if (IsColrGlyph(glyphId)) bounds = ColorBounds(glyphId);
            else if (Face.BitmapsOf(glyphId) is { } bitmaps) bounds = BitmapBounds(bitmaps, glyphId, outlined, bounds);
            entry.Bounds = bounds;
            entry.Advance = Sane(advance) ? MathF.Max(0, advance) : Face.HorizontalMetrics.Advance(glyphId);
            Interlocked.Or(ref entry.Flags, BoundsKnown | AdvanceKnown);
        }
        finally
        {
            points.Return();
        }
    }

    /// <summary>
    /// A color glyph's clip box at this instance, or else the bounds of what its paints can touch, within the range
    /// glyph coordinates may take. Transforms nest, so a malformed glyph's paints can reach any magnitude, or none
    /// that is finite; what lies beyond the range is cut off, and bounds that are not finite are empty.
    /// </summary>
    private Rect ColorBounds(ushort glyphId)
    {
        if (!Face.Colr!.TryGetClipBox(glyphId, new ColorInstance(0, _colrScalars), out var bounds)) bounds = new ColorGlyphBounds().Measure(this, glyphId, UnitsPerEm);
        return Limit(bounds);
    }

    /// <summary>
    /// A bitmap glyph's bounds at every size: where its images lie in all strikes, and its outline
    /// (<paramref name="outline"/>), which draws over them or in their place.
    /// </summary>
    private Rect BitmapBounds(IBitmapGlyphs bitmaps, ushort glyphId, bool outlined, Rect outline)
    {
        // An image's size comes from its header or metrics, which can claim far more than the glyph range.
        var images = Limit(bitmaps.Bounds(glyphId, UnitsPerEm, ImageOrigin(bitmaps, outlined, outline)));
        return images.IsEmpty ? outline : outline.IsEmpty ? images : images.Union(outline);
    }

    /// <summary>Bounds cut to the range glyph coordinates may take; empty when they are not finite.</summary>
    private static Rect Limit(Rect bounds)
    {
        if (bounds.IsEmpty || !(float.IsFinite(bounds.Left) && float.IsFinite(bounds.Top) && float.IsFinite(bounds.Right) && float.IsFinite(bounds.Bottom))) return Rect.Empty;
        const float Max = GlyphPoints.MaxCoordinate;
        return bounds.Intersect(Rect.FromLTRB(-Max, -Max, Max, Max));
    }

    private bool IsColrGlyph(ushort glyphId) => Face.Colr?.IsColorGlyph(glyphId) == true;

    /// <summary>
    /// The bounds of the glyph's outline at this instance, which may have no area (a contour of one point). False
    /// when it has no outline, or a malformed one.
    /// </summary>
    private bool TryGetOutlineBounds(ushort glyphId, out Rect bounds)
    {
        bounds = Rect.Empty;
        if (!Face.HasOutlines) return false;
        var points = GlyphPoints.Rent();
        try
        {
            Decode(glyphId, points);
            bounds = points.Bounds();
            return points.Count > 0;
        }
        catch (InvalidFontException)
        {
            return false;
        }
        finally
        {
            points.Return();
        }
    }

    /// <summary>
    /// Where a bitmap glyph's images are placed from: its outline's bottom-left corner (xMin, yMin) for a table that
    /// places them so (sbix) and a glyph with an outline, else the origin.
    /// </summary>
    private static Point ImageOrigin(IBitmapGlyphs bitmaps, bool outlined, Rect outline) =>
        bitmaps.PlacesFromOutline && outlined ? new Point(outline.Left, outline.Top) : default;

    /// <summary>Whether a varied value is usable: finite and within the range glyph coordinates may take.</summary>
    private static bool Sane(float value) => MathF.Abs(value) <= GlyphPoints.MaxCoordinate;

    /// <summary>Fills in the values the font leaves out (NaN), as <see cref="FontMetrics"/> describes.</summary>
    private FontMetrics DeriveMissing(FontMetrics m)
    {
        var em = Face.UnitsPerEm;
        if (float.IsNaN(m.XHeight)) m = m with { XHeight = MeasureTop('x', em * 0.5f) };
        if (float.IsNaN(m.CapHeight)) m = m with { CapHeight = MeasureTop('H', em * 0.7f) };
        if (float.IsNaN(m.UnderlineThickness)) m = m with { UnderlinePosition = -em / 10f, UnderlineThickness = em / 20f };
        if (float.IsNaN(m.StrikeoutThickness)) m = m with { StrikeoutPosition = (m.XHeight + m.UnderlineThickness) / 2, StrikeoutThickness = m.UnderlineThickness };
        return m;
    }

    /// <summary>The top of the glyph for <paramref name="character"/> at this instance, or the fallback.</summary>
    private float MeasureTop(char character, float fallback)
    {
        if (!Face.TryGetGlyph(character, out var glyph)) return fallback;
        var bounds = GetGlyphBounds(glyph);
        // Font units are y-up: the glyph's top is its bounds' maximum y.
        return bounds.IsEmpty || bounds.Bottom <= 0 ? fallback : bounds.Bottom;
    }

    private static FontMetrics VaryMetrics(FontFace face, float[] coordinates)
    {
        var m = face.TableMetrics;
        if (coordinates.Length == 0 || face.Mvar is not { Store: { } store } mvar) return m;
        var scalars = store.RegionScalars(coordinates);
        float Delta(string tag) => mvar.Delta(tag, scalars);
        return m with
        {
            // MVAR defines hasc, hdsc and hlgp against the OS/2 typographic values; like HarfBuzz, they vary the line
            // metrics whichever table those came from (variable fonts keep hhea and OS/2 in step). Descent is a
            // positive distance; the deltas move the (negative) descender.
            Ascent = m.Ascent + Delta("hasc"),
            Descent = m.Descent - Delta("hdsc"),
            LineGap = m.LineGap + Delta("hlgp"),
            CapHeight = m.CapHeight + Delta("cpht"),
            XHeight = m.XHeight + Delta("xhgt"),
            UnderlinePosition = m.UnderlinePosition + Delta("undo"),
            UnderlineThickness = m.UnderlineThickness + Delta("unds"),
            StrikeoutPosition = m.StrikeoutPosition + Delta("stro"),
            StrikeoutThickness = m.StrikeoutThickness + Delta("strs"),
        };
    }

    private struct GlyphEntry
    {
        public Rect Bounds;
        public float Advance;
        public int Flags;
    }

    private sealed class GlyphPage
    {
        public readonly GlyphEntry[] Entries = new GlyphEntry[PageSize];
    }
}
