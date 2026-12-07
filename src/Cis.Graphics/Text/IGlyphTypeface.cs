using System.Buffers;

namespace Cis.Graphics;

/// <summary>
/// The minimal view of a font that rendering needs: glyph outlines, color glyphs and their bounds, in font units.
/// Implemented by the text engine; one instance per (font file, face, variation instance).
/// </summary>
/// <remarks>
/// Renderers call these members from their render thread while the UI thread may lay out text with the same
/// instance, so implementations must be safe for concurrent use from any thread (font data is read-only).
/// </remarks>
public interface IGlyphTypeface
{
    /// <summary>Unique, process-wide identity used to key glyph caches.</summary>
    int CacheId { get; }

    /// <summary>Font design units per em.</summary>
    float UnitsPerEm { get; }

    /// <summary>
    /// Writes the outline of <paramref name="glyphId"/> to <paramref name="sink"/> in font units with y pointing up.
    /// Returns false when the glyph has no outline (e.g. a space). For a color glyph this is its plain outline, which
    /// renderers do not draw.
    /// </summary>
    bool TryGetGlyphOutline(ushort glyphId, IPathSink sink);

    /// <summary>
    /// Whether the glyph draws in its own colors (<see cref="TryGetColorGlyph"/>) instead of filling its outline with
    /// the run's brush. Only glyphs whose color form the typeface can draw are color glyphs; the answer never changes.
    /// </summary>
    bool IsColorGlyph(ushort glyphId);

    /// <summary>
    /// Writes the color glyph's paint operations to <paramref name="sink"/>. Returns false, writing nothing, when the
    /// glyph is not a color glyph. A color glyph whose data is malformed draws what its format prescribes for that:
    /// nothing for a malformed paint graph, as for a malformed outline; the outline for a bitmap that fails to decode.
    /// </summary>
    /// <param name="pixelsPerEm">
    /// The size the glyph will be drawn at, in device pixels per em. Bitmap glyphs pick the bitmap made for the size
    /// closest to it; vector color glyphs do not depend on it.
    /// </param>
    bool TryGetColorGlyph(ushort glyphId, float pixelsPerEm, IColorGlyphSink sink);

    /// <summary>
    /// Conservative bounds of what the glyph draws (its color form for a color glyph, else its outline) in font
    /// units with y pointing up, at every size: <see cref="Rect.X"/> and <see cref="Rect.Y"/> are the minimum x and
    /// y. Returns <see cref="Rect.Empty"/> when the glyph draws nothing.
    /// </summary>
    Rect GetGlyphBounds(ushort glyphId);
}

/// <summary>A glyph at a position relative to its run's origin (y is the baseline).</summary>
public readonly record struct GlyphPlacement(ushort GlyphId, float X, float Y);

/// <summary>
/// An immutable sequence of positioned glyphs sharing one typeface and size. Immutable so scenes that reference it
/// can be rendered on another thread.
/// </summary>
public sealed class GlyphRun
{
    private readonly GlyphPlacement[] _glyphs;

    /// <param name="glyphs">The glyphs; copied, so the caller may reuse its buffer.</param>
    public GlyphRun(IGlyphTypeface typeface, float fontSize, ReadOnlySpan<GlyphPlacement> glyphs)
    {
        ArgumentNullException.ThrowIfNull(typeface);
        Typeface = typeface;
        FontSize = fontSize;
        _glyphs = glyphs.ToArray();
        Bounds = Measure(typeface, fontSize, _glyphs, out var overlapping);
        HasOverlappingGlyphs = overlapping;
    }

    public IGlyphTypeface Typeface { get; }

    /// <summary>Em size in logical units.</summary>
    public float FontSize { get; }

    public ReadOnlySpan<GlyphPlacement> Glyphs => _glyphs;

    /// <summary>
    /// Conservative bounds of the inked glyphs in logical units relative to the run's origin (y down, baseline at 0);
    /// <see cref="Rect.Empty"/> when no glyph has an outline. Used for culling, damage and layer sizing.
    /// </summary>
    public Rect Bounds { get; }

    /// <summary>
    /// Whether the ink boxes of two glyphs overlap horizontally (combining marks, joined scripts, kerned or italic
    /// pairs). Renderers draw glyphs as separate quads, so fading such a run by multiplying each glyph's alpha would
    /// darken the overlaps; an opacity group around it needs an offscreen layer. Conservative: boxes may overlap
    /// where ink does not.
    /// </summary>
    public bool HasOverlappingGlyphs { get; }

    private static Rect Measure(IGlyphTypeface typeface, float fontSize, GlyphPlacement[] glyphs, out bool overlapping)
    {
        // The ink boxes' edges, on the stack for short runs.
        const int StackEdges = 256;
        float[]? rented = null;
        var edges = glyphs.Length * 2 <= StackEdges ? stackalloc float[StackEdges] : (rented = ArrayPool<float>.Shared.Rent(glyphs.Length * 2));
        try
        {
            return Measure(typeface, fontSize, glyphs, edges[..glyphs.Length], edges[glyphs.Length..(glyphs.Length * 2)], out overlapping);
        }
        finally
        {
            if (rented is not null) ArrayPool<float>.Shared.Return(rented);
        }
    }

    private static Rect Measure(IGlyphTypeface typeface, float fontSize, GlyphPlacement[] glyphs, Span<float> lefts, Span<float> rights,
        out bool overlapping)
    {
        var scale = fontSize / typeface.UnitsPerEm;
        var inked = 0;
        float top = float.MaxValue, bottom = float.MinValue;
        foreach (var g in glyphs)
        {
            var b = typeface.GetGlyphBounds(g.GlyphId);
            if (b.IsEmpty) continue;
            lefts[inked] = g.X + b.Left * scale;
            rights[inked] = g.X + b.Right * scale;
            inked++;
            // Font units are y-up: the glyph's top edge is its maximum y.
            top = MathF.Min(top, g.Y - b.Bottom * scale);
            bottom = MathF.Max(bottom, g.Y - b.Top * scale);
        }

        // Sweep the boxes in order of their left edge: one starting before an earlier one ends overlaps it.
        lefts[..inked].Sort(rights[..inked]);
        overlapping = false;
        float left = float.MaxValue, right = float.MinValue;
        for (var i = 0; i < inked; i++)
        {
            if (lefts[i] < right) overlapping = true;
            left = MathF.Min(left, lefts[i]);
            right = MathF.Max(right, rights[i]);
        }
        return inked == 0 ? Rect.Empty : Rect.FromLTRB(left, top, right, bottom);
    }
}
