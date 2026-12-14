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
/// <remarks>
/// A run made by <see cref="DrawingContext.CreateGlyphRun(IGlyphTypeface, float, ReadOnlySpan{GlyphPlacement})"/> may be a recycled one; it stays unchanged until it is
/// released (<see cref="DrawingContext.Release(GlyphRun)"/>), and is filled again only once no renderer can still be
/// reading it.
/// </remarks>
public sealed class GlyphRun
{
    private GlyphPlacement[] _glyphs;
    private int _count;
    private char[] _text = [];
    private int _textLength;
    private int[] _clusters = [];

    /// <param name="glyphs">The glyphs; copied, so the caller may reuse its buffer.</param>
    public GlyphRun(IGlyphTypeface typeface, float fontSize, ReadOnlySpan<GlyphPlacement> glyphs)
        : this(typeface, fontSize, glyphs, default, default)
    {
    }

    /// <summary>A run that also says which text its glyphs show (see <see cref="Text"/> and <see cref="Clusters"/>).</summary>
    /// <param name="glyphs">The glyphs; copied, so the caller may reuse its buffer.</param>
    /// <param name="text">The text the glyphs show; copied. Empty for a run that doesn't say.</param>
    /// <param name="clusters">For each glyph, where in <paramref name="text"/> its cluster starts; copied. Empty when <paramref name="text"/> is.</param>
    /// <exception cref="ArgumentException">There isn't one cluster per glyph, or one is outside the text.</exception>
    public GlyphRun(IGlyphTypeface typeface, float fontSize, ReadOnlySpan<GlyphPlacement> glyphs, ReadOnlySpan<char> text, ReadOnlySpan<int> clusters)
    {
        ArgumentNullException.ThrowIfNull(typeface);
        _glyphs = [];
        Typeface = typeface;
        Fill(typeface, fontSize, glyphs, text, clusters);
    }

    public IGlyphTypeface Typeface { get; private set; }

    /// <summary>Em size in logical units.</summary>
    public float FontSize { get; private set; }

    public ReadOnlySpan<GlyphPlacement> Glyphs => _glyphs.AsSpan(0, _count);

    /// <summary>
    /// The text the glyphs show, in logical order, so that what the run draws can also be read (as a PDF's text is
    /// selected and searched): the characters of the glyphs' clusters, and what a glyph drawn in place of text shows
    /// (an ellipsis's <c>…</c>). Empty when whoever made the run didn't say; renderers never need it.
    /// </summary>
    public ReadOnlySpan<char> Text => _text.AsSpan(0, _textLength);

    /// <summary>
    /// For each glyph (in <see cref="Glyphs"/>' order), the offset in <see cref="Text"/> where the cluster it belongs to
    /// starts: the glyphs of one cluster share it, and a cluster's text runs from there up to the next larger offset any
    /// glyph of the run has, or the text's end. Shaping keeps offsets monotone, rising left to right and falling right to
    /// left; a ligature is one glyph whose cluster spans several characters, a decomposed character several glyphs of
    /// one cluster. Empty when <see cref="Text"/> is.
    /// </summary>
    public ReadOnlySpan<int> Clusters => _textLength == 0 ? default : _clusters.AsSpan(0, _count);

    /// <summary>
    /// Conservative bounds of the inked glyphs in logical units relative to the run's origin (y down, baseline at 0);
    /// <see cref="Rect.Empty"/> when no glyph has an outline. Used for culling, damage and layer sizing.
    /// </summary>
    public Rect Bounds { get; private set; }

    /// <summary>
    /// Whether the ink boxes of two glyphs overlap horizontally (combining marks, joined scripts, kerned or italic
    /// pairs). Renderers draw glyphs as separate quads, so fading such a run by multiplying each glyph's alpha would
    /// darken the overlaps; an opacity group around it needs an offscreen layer. Conservative: boxes may overlap
    /// where ink does not.
    /// </summary>
    public bool HasOverlappingGlyphs { get; private set; }

    /// <summary>How many glyphs the run can hold without growing.</summary>
    internal int Capacity => _glyphs.Length;

    /// <summary>Whether the run is waiting in a <see cref="Recycler"/> (released, and not yet taken again).</summary>
    internal bool IsReleased { get; set; }

    /// <summary>Makes the run (a new or a recycled one) hold <paramref name="glyphs"/> showing <paramref name="text"/>.</summary>
    internal void Fill(IGlyphTypeface typeface, float fontSize, ReadOnlySpan<GlyphPlacement> glyphs, ReadOnlySpan<char> text, ReadOnlySpan<int> clusters)
    {
        ArgumentNullException.ThrowIfNull(typeface);
        if (text.IsEmpty ? !clusters.IsEmpty : clusters.Length != glyphs.Length)
            throw new ArgumentException("A run with text has one cluster per glyph, and one without has none.", nameof(clusters));
        foreach (var cluster in clusters)
        {
            if ((uint)cluster >= (uint)text.Length) throw new ArgumentException($"Cluster {cluster} is outside the run's {text.Length} characters.", nameof(clusters));
        }
        if (_glyphs.Length < glyphs.Length) _glyphs = new GlyphPlacement[Math.Max(glyphs.Length, _glyphs.Length * 2)];
        glyphs.CopyTo(_glyphs);
        _count = glyphs.Length;
        if (_text.Length < text.Length) _text = new char[Math.Max(text.Length, _text.Length * 2)];
        text.CopyTo(_text);
        _textLength = text.Length;
        if (_clusters.Length < clusters.Length) _clusters = new int[Math.Max(clusters.Length, _clusters.Length * 2)];
        clusters.CopyTo(_clusters);
        Typeface = typeface;
        FontSize = fontSize;
        Bounds = Measure(typeface, fontSize, glyphs, out var overlapping);
        HasOverlappingGlyphs = overlapping;
    }

    /// <summary>Empties a run no renderer reads any more.</summary>
    internal void Clear()
    {
        _count = 0;
        _textLength = 0;
        Bounds = Rect.Empty;
        HasOverlappingGlyphs = false;
    }

    private static Rect Measure(IGlyphTypeface typeface, float fontSize, ReadOnlySpan<GlyphPlacement> glyphs, out bool overlapping)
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

    private static Rect Measure(IGlyphTypeface typeface, float fontSize, ReadOnlySpan<GlyphPlacement> glyphs, Span<float> lefts, Span<float> rights,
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
