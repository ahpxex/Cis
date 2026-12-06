namespace Cis.Graphics;

/// <summary>
/// The minimal view of a font that rendering needs: glyph outlines in font units.
/// Implemented by the text engine; one instance per (font file, face, variation instance).
/// </summary>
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
}

/// <summary>A glyph at a position relative to its run's origin (y is the baseline).</summary>
public readonly record struct GlyphPlacement(ushort GlyphId, float X, float Y);

/// <summary>A sequence of positioned glyphs sharing one typeface and size.</summary>
public sealed class GlyphRun
{
    public GlyphRun(IGlyphTypeface typeface, float fontSize, GlyphPlacement[] glyphs)
    {
        Typeface = typeface;
        FontSize = fontSize;
        Glyphs = glyphs;
    }

    public IGlyphTypeface Typeface { get; }

    /// <summary>Em size in logical units.</summary>
    public float FontSize { get; }

    public GlyphPlacement[] Glyphs { get; }
}
