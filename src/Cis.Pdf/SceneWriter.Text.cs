using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Text;

namespace Cis.Pdf;

internal sealed partial class SceneWriter
{
    /// <summary>The resolution color glyphs are drawn at for print: 600 dots per inch.</summary>
    private const float ColorGlyphPixelsPerPoint = 600f / 72;

    private readonly Dictionary<IGlyphTypeface, Dictionary<ushort, string>> _reverseMaps = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(IGlyphTypeface Face, ushort Glyph, int PixelsPerEm, Color? Foreground), ColorGlyphImage> _colorGlyphs = [];
    private readonly ColorGlyphRasterizer _colorRasterizer = new();

    /// <summary>
    /// Draws a glyph run as text: every glyph, color glyphs included, is shown through its typeface's embedded font in
    /// the run's order, so the text reads and selects in that order. Outline glyphs are filled with the brush; color
    /// glyphs are shown invisibly (render mode 3) and drawn after the text as images, as the renderers draw a run's
    /// color glyphs after its outline glyphs, each in the brush's color at its origin.
    /// </summary>
    /// <remarks>
    /// Each glyph is placed where the run puts it: a text matrix for each change of baseline offset, and between
    /// glyphs on one baseline, the difference between where the last glyph's width took the pen and where the run
    /// puts the next (in a <c>TJ</c> array). Widths are the typeface's advances, so for text set by its advances that
    /// difference is 0 and readers see the spacing of words.
    /// </remarks>
    private void DrawGlyphRun(in SceneOp op)
    {
        var run = (GlyphRun)op.Payload!;
        var glyphs = run.Glyphs;
        var size = run.FontSize;
        if (glyphs.IsEmpty || !(size > 0) || !float.IsFinite(size)) return;
        var face = run.Typeface;
        var texts = GlyphTexts(run);
        var origin = op.Offset;

        var hasColor = false;
        // A run that draws nothing (a space in a run of its own) is only text: shown invisibly, it needs no paint.
        var inkless = run.Bounds.IsEmpty;
        if (inkless ? BeginInvisible() : BeginPaint(op.Brush, run.Bounds.Offset(origin), stroke: false))
        {
            _content.Op("BT");
            PdfFont? font = null;
            var invisible = false;
            var lineY = float.NaN;
            var pen = 0f;
            var array = false;
            for (var i = 0; i < glyphs.Length; i++)
            {
                var glyph = glyphs[i];
                var color = face.IsColorGlyph(glyph.GlyphId);
                hasColor |= color;
                var hidden = color || inkless;
                var glyphFont = _resources.Font(face, glyph.GlyphId, texts[i], out var code);
                if (!ReferenceEquals(glyphFont, font) || hidden != invisible)
                {
                    if (array) _content.Raw(">]").Op("TJ");
                    array = false;
                    if (!ReferenceEquals(glyphFont, font)) _content.Name(glyphFont.ResourceName).Real(size).Op("Tf");
                    if (hidden != invisible) _content.Int(hidden ? 3 : 0).Op("Tr");
                    font = glyphFont;
                    invisible = hidden;
                }
                float x = origin.X + glyph.X, y = origin.Y + glyph.Y;
                if (y != lineY)
                {
                    if (array) _content.Raw(">]").Op("TJ");
                    array = false;
                    // Text space is flipped back, so glyphs stand upright in the page's y-down space.
                    _content.Reals(1, 0, 0, -1, x, y).Op("Tm");
                    lineY = y;
                    pen = x;
                }
                var adjust = (pen - x) * 1000 / size;
                // A new array (after a change of font or rendering mode) starts where the last glyph took the pen too.
                var adjusts = MathF.Abs(adjust) >= 0.0005f;
                if (!array)
                {
                    _content.Space().Raw("[");
                    if (adjusts) _content.Real(adjust);
                    _content.Raw("<");
                    array = true;
                }
                else if (adjusts)
                {
                    _content.Raw(">").Real(adjust).Raw("<");
                }
                font.WriteCode(_content, code);
                pen = x + (font.Width(code) * size / 1000);
            }
            if (array) _content.Raw(">]").Op("TJ");
            _content.Op("ET").Op("Q");
        }
        else
        {
            foreach (var glyph in glyphs) hasColor |= face.IsColorGlyph(glyph.GlyphId);
        }
        if (hasColor) DrawColorGlyphs(op, run);
    }

    /// <summary>
    /// Starts drawing what only shows text, which is invisible: in the current transform, with no paint. Not in a group
    /// that hides everything, where the text drawn with paint isn't either.
    /// </summary>
    private bool BeginInvisible()
    {
        if (_alpha <= 0) return false;
        _content.Op("q");
        if (!Transform.IsIdentity) _content.Matrix(Transform).Op("cm");
        return true;
    }

    /// <summary>
    /// The text each glyph of <paramref name="run"/> reads as: its cluster's text on one glyph of the cluster (the
    /// first in logical order) and nothing on the others, so a cluster of several glyphs reads once and a ligature
    /// reads as all its characters. A run that doesn't say what it shows reads as the characters the typeface's
    /// character map gives its glyphs, where it has one.
    /// </summary>
    private string[] GlyphTexts(GlyphRun run)
    {
        var glyphs = run.Glyphs;
        var texts = new string[glyphs.Length];
        var text = run.Text;
        if (text.IsEmpty)
        {
            var map = ReverseMap(run.Typeface);
            for (var i = 0; i < glyphs.Length; i++) texts[i] = map.TryGetValue(glyphs[i].GlyphId, out var s) ? s : "";
            return texts;
        }
        var clusters = run.Clusters;
        // Clusters rise left to right and fall right to left; logical order is the run's or its reverse.
        var rightToLeft = clusters[0] > clusters[^1];
        var ends = new SortedSet<int>(clusters.ToArray()) { text.Length };
        for (var i = 0; i < glyphs.Length; i++)
        {
            var cluster = clusters[i];
            var previous = rightToLeft ? i + 1 : i - 1;
            var first = previous < 0 || previous >= glyphs.Length || clusters[previous] != cluster;
            if (!first)
            {
                texts[i] = "";
                continue;
            }
            var end = ends.GetViewBetween(cluster + 1, text.Length).Min;
            texts[i] = new string(text[cluster..end]);
        }
        return texts;
    }

    /// <summary>
    /// Each glyph of a typeface the character map reaches, with the lowest code point that reaches it: what a glyph
    /// reads as when its run doesn't say. Empty for a typeface that has no character map.
    /// </summary>
    private Dictionary<ushort, string> ReverseMap(IGlyphTypeface typeface)
    {
        if (_reverseMaps.TryGetValue(typeface, out var map)) return map;
        map = [];
        if (typeface is Typeface face)
        {
            for (var codePoint = 0x20; codePoint <= 0x10FFFF; codePoint++)
            {
                if (codePoint == 0xD800) codePoint = 0xE000;
                if (face.Face.TryGetGlyph(codePoint, out var glyph)) map.TryAdd(glyph, char.ConvertFromUtf32(codePoint));
            }
        }
        _reverseMaps.Add(typeface, map);
        return map;
    }

    /// <summary>
    /// Draws a run's color glyphs as images, each over its ink, in the brush's color at the glyph's origin (its
    /// foreground parts) and that color's alpha (all of it), as the renderers do.
    /// </summary>
    private void DrawColorGlyphs(in SceneOp op, GlyphRun run)
    {
        var face = run.Typeface;
        var unitScale = run.FontSize / face.UnitsPerEm;
        var transform = Transform;
        // How large an em is on the page, in points, for the resolution the glyphs need.
        var points = run.FontSize * MathF.Sqrt(MathF.Abs(transform.GetDeterminant()));
        var pixelsPerEm = (int)Math.Clamp(BitOperations.RoundUpToPowerOf2((uint)Math.Max(1, MathF.Ceiling(points * ColorGlyphPixelsPerPoint))), 64, 1024);
        foreach (var glyph in run.Glyphs)
        {
            if (!face.IsColorGlyph(glyph.GlyphId)) continue;
            var ink = face.GetGlyphBounds(glyph.GlyphId);
            if (ink.IsEmpty) continue;
            var origin = new Point(op.Offset.X + glyph.X, op.Offset.Y + glyph.Y);
            var color = op.Brush.ColorAt(origin);
            var alpha = Math.Clamp(color.A, 0, 1) * _alpha;
            if (alpha <= 0) continue;
            if (ColorGlyph(face, glyph.GlyphId, ink, pixelsPerEm, color with { A = 1 }) is not { } image) continue;

            _content.Op("q");
            if (!transform.IsIdentity) _content.Matrix(transform).Op("cm");
            if (alpha < 1) _content.Name(_resources.State(alpha)).Op("gs");
            // The image's top row is at the ink's top (its largest y, font units pointing up), its pixels a
            // 1/pixelsPerEm em square each.
            var width = image.Width * face.UnitsPerEm / image.PixelsPerEm * unitScale;
            var height = image.Height * face.UnitsPerEm / image.PixelsPerEm * unitScale;
            var top = origin.Y - (ink.Bottom * unitScale);
            _content.Reals(width, 0, 0, -height, origin.X + (ink.Left * unitScale), top + height).Op("cm");
            _content.Name(image.Name).Op("Do").Op("Q");
        }
    }

    /// <summary>
    /// The image of a color glyph drawn at <paramref name="pixelsPerEm"/> by the same compositor the renderers use,
    /// written once for every foreground color when the glyph doesn't use the foreground; null when it draws nothing.
    /// </summary>
    private ColorGlyphImage? ColorGlyph(IGlyphTypeface face, ushort glyph, Rect ink, int pixelsPerEm, Color foreground)
    {
        if (_colorGlyphs.TryGetValue((face, glyph, pixelsPerEm, null), out var image) ||
            _colorGlyphs.TryGetValue((face, glyph, pixelsPerEm, foreground), out image))
        {
            return image;
        }
        // Fewer pixels for a huge glyph, within what the compositor draws.
        var scale = pixelsPerEm / face.UnitsPerEm;
        var area = (double)ink.Width * ink.Height * scale * scale;
        if (area > ColorGlyphRasterizer.MaxPixels) scale *= (float)Math.Sqrt(ColorGlyphRasterizer.MaxPixels / area) * 0.999f;
        var width = Math.Max(1, (int)MathF.Ceiling(ink.Width * scale));
        var height = Math.Max(1, (int)MathF.Ceiling(ink.Height * scale));
        var pixels = new byte[width * height * 4];
        var fontToPixels = new Matrix3x2(scale, 0, 0, -scale, -ink.Left * scale, ink.Bottom * scale);
        if (!_colorRasterizer.Render(face, glyph, fontToPixels, foreground, pixels, width, height, width * 4, out var usesForeground)) return null;
        var name = Images.Write(_resources, pixels, width, height);
        image = new ColorGlyphImage(name, width, height, scale * face.UnitsPerEm);
        _colorGlyphs.Add((face, glyph, pixelsPerEm, usesForeground ? foreground : null), image);
        return image;
    }

    /// <summary>A color glyph's image: its name, size in pixels, and the pixels per em it was drawn at.</summary>
    private sealed record ColorGlyphImage(string Name, int Width, int Height, float PixelsPerEm);
}
