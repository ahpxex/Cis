namespace Cis.Graphics;

/// <summary>
/// The minimal view of a font that rendering needs: glyph outlines and their bounds, in font units.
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
    /// Returns false when the glyph has no outline (e.g. a space).
    /// </summary>
    bool TryGetGlyphOutline(ushort glyphId, IPathSink sink);

    /// <summary>
    /// Conservative bounds of the glyph's outline in font units with y pointing up: <see cref="Rect.X"/> and
    /// <see cref="Rect.Y"/> are the minimum x and y. Returns <see cref="Rect.Empty"/> when the glyph has no outline.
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
        Bounds = ComputeBounds(typeface, fontSize, _glyphs);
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

    private static Rect ComputeBounds(IGlyphTypeface typeface, float fontSize, GlyphPlacement[] glyphs)
    {
        var scale = fontSize / typeface.UnitsPerEm;
        float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
        foreach (var g in glyphs)
        {
            var b = typeface.GetGlyphBounds(g.GlyphId);
            if (b.IsEmpty) continue;
            // Font units are y-up: the glyph's top edge is its maximum y.
            left = MathF.Min(left, g.X + b.Left * scale);
            right = MathF.Max(right, g.X + b.Right * scale);
            top = MathF.Min(top, g.Y - b.Bottom * scale);
            bottom = MathF.Max(bottom, g.Y - b.Top * scale);
        }
        return left > right ? Rect.Empty : Rect.FromLTRB(left, top, right, bottom);
    }
}
