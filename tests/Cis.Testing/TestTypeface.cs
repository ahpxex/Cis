using Cis.Graphics;

namespace Cis.Testing;

/// <summary>
/// A tiny synthetic font with curved outlines (1000 units per em), so tests exercise glyph anti-aliasing without
/// depending on a real font file or the text engine.
/// </summary>
/// <remarks>
/// Glyphs: 0 has no outline (like a space); <see cref="Ring"/> is an "O" with a hole; <see cref="Wedge"/> is a
/// quadratic-curved "V"; <see cref="Dot"/> is a small disc.
/// </remarks>
public sealed class TestTypeface : IGlyphTypeface
{
    public const ushort Ring = 1;
    public const ushort Wedge = 2;
    public const ushort Dot = 3;

    /// <summary>Horizontal distance between glyph origins that keeps the ink of neighboring glyphs apart.</summary>
    public const float Advance = 700;

    private static int s_nextId;

    private static readonly Path[] s_glyphs =
    [
        new PathBuilder().Build(),
        new PathBuilder()
            .AddEllipse(Rect.FromLTRB(60, -10, 600, 710))
            // The hole, wound the other way so the non-zero rule leaves it empty.
            .MoveTo(480, 350)
            .CubicTo(new(480, 180), new(410, 100), new(330, 100))
            .CubicTo(new(250, 100), new(180, 180), new(180, 350))
            .CubicTo(new(180, 520), new(250, 600), new(330, 600))
            .CubicTo(new(410, 600), new(480, 520), new(480, 350))
            .Close()
            .Build(),
        new PathBuilder()
            .MoveTo(40, 700).LineTo(160, 700).QuadTo(new(250, 300), new(330, 130))
            .QuadTo(new(410, 300), new(500, 700)).LineTo(620, 700).QuadTo(new(450, 200), new(380, 0))
            .LineTo(280, 0).QuadTo(new(210, 200), new(40, 700)).Close()
            .Build(),
        new PathBuilder().AddEllipse(Rect.FromLTRB(250, 0, 410, 160)).Build(),
    ];

    public int CacheId { get; } = Interlocked.Increment(ref s_nextId) | 0x4000_0000;

    public float UnitsPerEm => 1000;

    public bool TryGetGlyphOutline(ushort glyphId, IPathSink sink)
    {
        if (glyphId >= s_glyphs.Length || s_glyphs[glyphId].IsEmpty) return false;
        s_glyphs[glyphId].Replay(sink);
        return true;
    }

    public bool IsColorGlyph(ushort glyphId) => false;

    public bool TryGetColorGlyph(ushort glyphId, float pixelsPerEm, IColorGlyphSink sink) => false;

    public Rect GetGlyphBounds(ushort glyphId) =>
        glyphId < s_glyphs.Length && !s_glyphs[glyphId].IsEmpty ? s_glyphs[glyphId].Bounds : Rect.Empty;

    /// <summary>A run of <paramref name="glyphs"/> laid out <see cref="Advance"/> apart.</summary>
    public GlyphRun CreateRun(float fontSize, params ReadOnlySpan<ushort> glyphs)
    {
        var placements = new GlyphPlacement[glyphs.Length];
        for (var i = 0; i < glyphs.Length; i++) placements[i] = new GlyphPlacement(glyphs[i], i * Advance * fontSize / UnitsPerEm, 0);
        return new GlyphRun(this, fontSize, placements);
    }
}
