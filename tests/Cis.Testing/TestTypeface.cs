using System.Numerics;
using Cis.Graphics;

namespace Cis.Testing;

/// <summary>
/// A tiny synthetic font with curved outlines (1000 units per em), so tests exercise glyph anti-aliasing without
/// depending on a real font file or the text engine.
/// </summary>
/// <remarks>
/// Glyphs: 0 has no outline (like a space); <see cref="Ring"/> is an "O" with a hole; <see cref="Wedge"/> is a
/// quadratic-curved "V"; <see cref="Dot"/> is a small disc. Three are color glyphs: <see cref="Badge"/> is a ring
/// filled with a gradient around a dot in the foreground color; <see cref="Picture"/> is an image, as bitmap glyphs
/// are; <see cref="Giant"/> is a small square whose plain outline, which renderers must not draw, is far larger.
/// </remarks>
public sealed class TestTypeface : IGlyphTypeface
{
    public const ushort Ring = 1;
    public const ushort Wedge = 2;
    public const ushort Dot = 3;
    public const ushort Badge = 4;
    public const ushort Picture = 5;
    public const ushort Giant = 6;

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
        // The color glyphs' plain outlines: the badge's is the ring, the picture has none, the giant's spans 40 ems.
        new PathBuilder()
            .AddEllipse(Rect.FromLTRB(60, -10, 600, 710))
            .Build(),
        new PathBuilder().Build(),
        new PathBuilder().MoveTo(-20000, -20000).LineTo(20000, -20000).LineTo(20000, 20000).LineTo(-20000, 20000).Close().Build(),
    ];

    /// <summary>What each color glyph draws: the bounds of its color form.</summary>
    private static readonly Rect[] s_colorBounds =
    [
        Rect.FromLTRB(60, -10, 600, 710),
        Rect.FromLTRB(60, 0, 600, 700),
        Rect.FromLTRB(100, 0, 500, 400),
    ];

    public int CacheId { get; } = Interlocked.Increment(ref s_nextId) | 0x4000_0000;

    public float UnitsPerEm => 1000;

    public bool TryGetGlyphOutline(ushort glyphId, IPathSink sink)
    {
        if (glyphId >= s_glyphs.Length || s_glyphs[glyphId].IsEmpty) return false;
        s_glyphs[glyphId].Replay(sink);
        return true;
    }

    public bool IsColorGlyph(ushort glyphId) => glyphId is Badge or Picture or Giant;

    public bool TryGetColorGlyph(ushort glyphId, float pixelsPerEm, IColorGlyphSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        switch (glyphId)
        {
            case Badge:
                sink.PushClipGlyph(Ring);
                sink.FillLinearGradient(new Point(60, 0), new Point(600, 700), new Point(-640, 540),
                    [new GradientStop(0, GlyphColor.Palette(Color.Parse("#f5a623"))), new GradientStop(1, GlyphColor.Palette(Color.Parse("#d0021b")))], GradientExtend.Pad);
                sink.PopClip();
                // The dot, moved into the ring's hole.
                sink.PushTransform(Matrix3x2.CreateTranslation(0, 270));
                sink.PushClipGlyph(Dot);
                sink.FillSolid(GlyphColor.Foreground(1));
                sink.PopClip();
                sink.PopTransform();
                return true;
            case Picture:
                sink.DrawImage(TestScenes.Checker, Rect.FromLTRB(60, 0, 600, 700));
                return true;
            case Giant:
                sink.PushClipRect(Rect.FromLTRB(100, 0, 500, 400));
                sink.FillSolid(GlyphColor.Palette(Color.Parse("#2e8b57")));
                sink.PopClip();
                return true;
            default:
                return false;
        }
    }

    public Rect GetGlyphBounds(ushort glyphId)
    {
        if (IsColorGlyph(glyphId)) return s_colorBounds[glyphId - Badge];
        return glyphId < s_glyphs.Length && !s_glyphs[glyphId].IsEmpty ? s_glyphs[glyphId].Bounds : Rect.Empty;
    }

    /// <summary>A run of <paramref name="glyphs"/> laid out <see cref="Advance"/> apart.</summary>
    public GlyphRun CreateRun(float fontSize, params ReadOnlySpan<ushort> glyphs)
    {
        var placements = new GlyphPlacement[glyphs.Length];
        for (var i = 0; i < glyphs.Length; i++) placements[i] = new GlyphPlacement(glyphs[i], i * Advance * fontSize / UnitsPerEm, 0);
        return new GlyphRun(this, fontSize, placements);
    }
}
