using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Path = Cis.Graphics.Path;

namespace Cis.Rendering.Software;

public sealed partial class SoftwareRenderer
{
    private const float Sqrt2 = 1.41421356f;

    private readonly MaskBlur _blur = new();

    /// <summary>A grow-only scratch buffer for the coverage of a box left out of its shadow.</summary>
    private byte[] _cutCoverage = [];

    // ---- shapes ------------------------------------------------------------------------------------------

    private void DrawShape(in SceneOp op)
    {
        var transform = Transform;
        if (!Paint.TryCreate(op.Brush, transform, out var paint)) return;
        switch (op.Kind)
        {
            case SceneOpKind.FillRect when op.Radius.IsZero:
                FillRectangle(op.Rect, transform, paint, 1);
                break;
            case SceneOpKind.FillRect:
                if (!TryBeginShape(op.Rect, transform, out var window)) return;
                Outlines.AddRoundedRect(_sink, op.Rect, op.Radius);
                FinishShape(window, FillRule.NonZero, paint, 1);
                break;
            case SceneOpKind.StrokeRect:
                if (!TryBeginShape(op.Rect, transform, out window)) return;
                Outlines.AddBorder(_sink, op.Rect, op.Radius, op.Value);
                FinishShape(window, FillRule.EvenOdd, paint, 1);
                break;
            case SceneOpKind.Arc:
                // A square cap's far corners lie at most sqrt(2) half-widths outside the circle's bounds.
                if (!TryBeginShape(op.Rect.Inflate(op.Value * 0.5f * Sqrt2), transform, out window)) return;
                Outlines.AddArc(_sink, op.Rect.Center, op.Rect.Width / 2, op.Value, op.ArcStart, op.ArcSweep, op.Stroke.Cap);
                FinishShape(window, FillRule.NonZero, paint, 1);
                break;
            default:
                // Line. A square cap's corners lie sqrt(2) half-widths from the endpoint.
                var from = op.Rect.TopLeft;
                var bounds = Rect.FromPoints(from, op.LineEnd).Inflate(op.Value * 0.5f * Sqrt2);
                if (!TryBeginShape(bounds, transform, out window)) return;
                Outlines.AddLine(_sink, from, op.LineEnd, op.Value, op.Stroke.Cap);
                FinishShape(window, FillRule.NonZero, paint, 1);
                break;
        }
    }

    /// <summary>
    /// Starts rasterizing an outline with <paramref name="localBounds"/> under <paramref name="transform"/>: the
    /// window is the outline's pixels within the clip. False when nothing would be written.
    /// </summary>
    private bool TryBeginShape(Rect localBounds, in Matrix3x2 transform, out PixelRect window)
    {
        window = PixelRect.Enclosing(localBounds.TransformBounds(transform)).Intersect(Clip.Window);
        if (!window.Intersects(WriteRegion)) return false;
        _rasterizer.Reset(window.Width, window.Height);
        _sink.Begin(_rasterizer, transform * Matrix3x2.CreateTranslation(-window.X, -window.Y), Tolerance);
        return true;
    }

    private void FinishShape(PixelRect window, FillRule rule, in Paint paint, float opacity)
    {
        _sink.End();
        var coverage = CoverageBuffer(window.Width * window.Height);
        _rasterizer.Resolve(coverage, window.Width, rule);
        Composite(coverage, window.Width, window, paint, opacity);
    }

    /// <summary>Fills a rectangle, computing coverage directly when it stays axis-aligned on the device.</summary>
    private void FillRectangle(Rect rect, in Matrix3x2 transform, in Paint paint, float opacity)
    {
        if (transform.M12 != 0 || transform.M21 != 0)
        {
            if (!TryBeginShape(rect, transform, out var window)) return;
            Outlines.AddRect(_sink, rect);
            FinishShape(window, FillRule.NonZero, paint, opacity);
            return;
        }

        var alpha = _alpha * opacity;
        if (alpha <= 0) return;
        var device = rect.TransformBounds(transform);
        var region = PixelRect.Enclosing(device).Intersect(WriteRegion);
        if (region.IsEmpty) return;
        ref readonly var clip = ref Clip;
        var blender = new RunBlender(paint, alpha);
        // Columns wholly inside the rectangle overlap it by exactly 1 ((x + 1) - x), so across them a row's coverage
        // is one byte: those columns are one run.
        var inner = (int)Math.Clamp(MathF.Ceiling(device.Left), region.X, region.Right);
        var innerEnd = (int)Math.Clamp(MathF.Floor(device.Right), inner, region.Right);
        for (var y = region.Y; y < region.Bottom; y++)
        {
            var rowCoverage = Overlap(y, device.Top, device.Bottom);
            var pixels = PixelRow(_surface, region.X, y, region.Width);
            var mask = MaskRow(clip, region.X, y, region.Width);
            for (var x = region.X; x < region.Right;)
            {
                var length = x >= inner && x < innerEnd ? innerEnd - x : 1;
                // The exact area, quantized like the rasterizer's coverage so both routes give the same pixels.
                var c = (int)((rowCoverage * Overlap(x, device.Left, device.Right) * 255) + 0.5f);
                if (c != 0)
                {
                    var i = x - region.X;
                    blender.Blend(pixels.Slice(i * 4, length * 4), mask.IsEmpty ? default : mask.Slice(i, length), c, x, y);
                }
                x += length;
            }
        }

        static float Overlap(int pixel, float low, float high) => MathF.Max(0, MathF.Min(pixel + 1, high) - MathF.Max(pixel, low));
    }

    // ---- paths -------------------------------------------------------------------------------------------

    private void DrawPath(in SceneOp op)
    {
        var path = (Path)op.Payload!;
        StrokeStyle? stroke = op.Kind == SceneOpKind.StrokePath ? op.Stroke : null;
        var transform = Transform;
        if (!IsVisible(op.Rect, transform) || !Paint.TryCreate(op.Brush, transform, out var paint)) return;

        // Masks are cached for the fractional part of the translation, so moving a path by whole pixels reuses them.
        var fraction = MaskCache.SplitTranslation(transform, out var x, out var y);
        var key = new PathMaskKey(path, fraction, stroke);
        var fits = _masks.FitsInAtlas(path, fraction, stroke);
        if (fits && _masks.Keeps(key))
        {
            if (!_masks.TryGetPath(key, out var entry))
            {
                // No room. Everything drawn so far is already blended, so a page of its masks can go.
                _masks.MakeRoom();
                if (!_masks.TryGetPath(key, out entry)) return;
            }
            CompositeAtlas(entry, x, y, paint);
            return;
        }
        if (!fits && _largeMasks.TryGet(key, out var large))
        {
            Composite(large.Pixels, large.Width, new PixelRect(x + large.OffsetX, y + large.OffsetY, large.Width, large.Height), paint, 1);
            return;
        }
        if (_masks.TryRasterizeWhole(key, out var image))
        {
            if (image.IsEmpty) return;
            if (!fits && _masks.Keeps(key))
            {
                large = new LargeMask(image.Pixels.ToArray(), image.Width, image.Height, image.OffsetX, image.OffsetY);
                _largeMasks.Add(key, large, large.Pixels.Length);
            }
            // Kept or not, the mask has the pixels it has in the atlas or the large masks.
            Composite(image.Pixels, image.Width, new PixelRect(x + image.OffsetX, y + image.OffsetY, image.Width, image.Height), paint, 1);
            return;
        }
        // Too large to cache: rasterize the part inside the clip, at the exact transform, whenever it is drawn.
        var clipped = _masks.RasterizeClipped(path, transform, stroke, Clip.Window);
        if (!clipped.IsEmpty)
            Composite(clipped.Pixels, clipped.Width, new PixelRect(clipped.OffsetX, clipped.OffsetY, clipped.Width, clipped.Height), paint, 1);
    }

    /// <summary>Blends an atlas mask whose integer device origin is (<paramref name="x"/>, <paramref name="y"/>).</summary>
    private void CompositeAtlas(MaskEntry entry, int x, int y, in Paint paint)
    {
        if (entry.IsEmpty) return;
        var pageSize = _masks.Atlas.PageSize;
        var page = _masks.Atlas.GetPagePixels(entry.Page);
        var rect = new PixelRect(x + entry.OffsetX, y + entry.OffsetY, entry.Rect.Width, entry.Rect.Height);
        Composite(page[((entry.Rect.Y * pageSize) + entry.Rect.X)..], pageSize, rect, paint, 1);
    }

    // ---- text --------------------------------------------------------------------------------------------

    /// <summary>
    /// Draws a glyph run: outline glyphs filled with the brush, then color glyphs in their own colors (both renderers
    /// keep this order, so overlapping glyphs of the two kinds stack alike). A color glyph takes the brush's color at
    /// its origin: its foreground parts in that color, all of it faded by that color's alpha.
    /// </summary>
    private void DrawGlyphRun(in SceneOp op)
    {
        var run = (GlyphRun)op.Payload!;
        var transform = Transform;
        if (!IsVisible(run.Bounds.Offset(op.Offset), transform) || !Paint.TryCreate(op.Brush, transform, out var paint)) return;

        var face = run.Typeface;
        var unitScale = run.FontSize / face.UnitsPerEm;
        // Cached masks are rasterized upright at one size: usable when the transform only scales uniformly and moves.
        var snap = transform.M12 == 0 && transform.M21 == 0 && transform.M11 == transform.M22 && transform.M11 > 0;
        var pixelSize = run.FontSize * transform.M11;
        var hasColor = false;
        foreach (var glyph in run.Glyphs)
        {
            if (face.IsColorGlyph(glyph.GlyphId))
            {
                hasColor = true;
                continue;
            }
            var ink = face.GetGlyphBounds(glyph.GlyphId);
            if (ink.IsEmpty) continue;
            var origin = new Point(op.Offset.X + glyph.X, op.Offset.Y + glyph.Y);
            // Font units point up: flip them into the run's y-down space at the glyph's origin.
            var glyphTransform = new Matrix3x2(unitScale, 0, 0, -unitScale, origin.X, origin.Y) * transform;
            if (!IsVisible(ink, glyphTransform)) continue;

            if (snap && _masks.FitsInAtlas(face, glyph.GlyphId, pixelSize))
            {
                var bin = MaskCache.SnapGlyphOrigin(origin.Transform(transform), out var x, out var y);
                if (!_masks.TryGetGlyph(face, glyph.GlyphId, pixelSize, bin, out var entry))
                {
                    _masks.MakeRoom();
                    if (!_masks.TryGetGlyph(face, glyph.GlyphId, pixelSize, bin, out entry)) continue;
                }
                CompositeAtlas(entry, x, y, paint);
                continue;
            }
            if (!TryBeginShape(ink, glyphTransform, out var window)) continue;
            face.TryGetGlyphOutline(glyph.GlyphId, _sink);
            FinishShape(window, FillRule.NonZero, paint, 1);
        }
        if (!hasColor) return;

        foreach (var glyph in run.Glyphs)
        {
            if (!face.IsColorGlyph(glyph.GlyphId)) continue;
            var ink = face.GetGlyphBounds(glyph.GlyphId);
            if (ink.IsEmpty) continue;
            var origin = new Point(op.Offset.X + glyph.X, op.Offset.Y + glyph.Y);
            var glyphTransform = new Matrix3x2(unitScale, 0, 0, -unitScale, origin.X, origin.Y) * transform;
            if (!IsVisible(ink, glyphTransform)) continue;
            var color = op.Brush.ColorAt(origin);
            var opacity = Math.Clamp(color.A, 0, 1);
            if (opacity <= 0) continue;
            var foreground = color with { A = 1 };

            if (snap && _colors.FitsInAtlas(face, glyph.GlyphId, pixelSize))
            {
                ColorGlyphCache.SnapGlyphOrigin(origin.Transform(transform), out var x, out var y);
                if (!_colors.TryGetGlyph(face, glyph.GlyphId, pixelSize, foreground, out var entry))
                {
                    _colors.MakeRoom();
                    if (!_colors.TryGetGlyph(face, glyph.GlyphId, pixelSize, foreground, out entry)) continue;
                }
                if (entry.IsEmpty) continue;
                var stride = _colors.Atlas.Stride;
                var page = _colors.Atlas.GetPagePixels(entry.Page);
                CompositeColor(page[((entry.Rect.Y * stride) + (entry.Rect.X * 4))..], stride,
                    new PixelRect(x + entry.OffsetX, y + entry.OffsetY, entry.Rect.Width, entry.Rect.Height), opacity);
                continue;
            }
            // Rotated, skewed or larger than a page: render the part inside the clip at the exact transform, in tiles
            // laid from the clipped glyph's corner (never from the damage), so a partial redraw renders the same tiles.
            var window = PixelRect.Enclosing(ink.TransformBounds(glyphTransform)).Intersect(Clip.Window);
            for (var ty = window.Y; ty < window.Bottom; ty += ColorGlyphCache.TileSize)
            {
                for (var tx = window.X; tx < window.Right; tx += ColorGlyphCache.TileSize)
                {
                    var tile = new PixelRect(tx, ty, Math.Min(ColorGlyphCache.TileSize, window.Right - tx), Math.Min(ColorGlyphCache.TileSize, window.Bottom - ty));
                    if (!tile.Intersects(WriteRegion)) continue;
                    var size = tile.Width * tile.Height * 4;
                    if (_colorScratch.Length < size) _colorScratch = new byte[Math.Max(size, _colorScratch.Length * 2)];
                    _colors.RenderRegion(face, glyph.GlyphId, glyphTransform, foreground, tile, _colorScratch);
                    CompositeColor(_colorScratch, tile.Width * 4, tile, opacity);
                }
            }
        }
    }

    // ---- images ------------------------------------------------------------------------------------------

    private void DrawBitmap(in SceneOp op)
    {
        var transform = Transform;
        if (Paint.TryCreate((Bitmap)op.Payload!, op.Rect, op.SourceRect, transform, out var paint))
            FillRectangle(op.Rect, transform, paint, op.Value);
    }

    /// <summary>A video frame, drawn as a bitmap is: its pixels are read in place, as the scene holds them.</summary>
    private void DrawVideoFrame(in SceneOp op)
    {
        var transform = Transform;
        if (Paint.TryCreate((VideoFrame)op.Payload!, op.Rect, op.SourceRect, transform, out var paint))
            FillRectangle(op.Rect, transform, paint, op.Value);
    }

    // ---- shadows -----------------------------------------------------------------------------------------

    /// <summary>
    /// A Gaussian blur (standard deviation half the blur radius) of the shape grown by the spread, drawn within three
    /// standard deviations: the extent <see cref="DrawingContext.DrawBoxShadow"/> records. When the op is
    /// <see cref="SceneOp.OutsideOnly"/>, each pixel's coverage is then multiplied by one minus the box's own coverage,
    /// rasterized in the same window as a fill of the box would be.
    /// </summary>
    /// <remarks>
    /// The blur is transformed with the shape. Along each device axis it gets the standard deviation that the transformed
    /// Gaussian has along that axis, which is exact for any rotation with uniform scale and any axis-aligned scale; a
    /// rotation combined with non-uniform scale gets the axis-aligned Gaussian with the same spread along each axis.
    /// </remarks>
    private void DrawBoxShadow(in SceneOp op)
    {
        var shape = op.Rect.Offset(op.Offset).Inflate(op.Spread);
        if (shape.IsEmpty) return;
        var transform = Transform;
        if (!Paint.TryCreate(op.Brush, transform, out var paint)) return;

        // Corners grow and shrink with the spread, as in CSS; square corners stay square.
        var r = op.Radius;
        var spread = op.Spread;
        var radius = new CornerRadius(Spread(r.TopLeft, spread), Spread(r.TopRight, spread), Spread(r.BottomRight, spread), Spread(r.BottomLeft, spread));
        var sigma = op.Value * 0.5f;
        var sigmaX = sigma * MathF.Sqrt((transform.M11 * transform.M11) + (transform.M21 * transform.M21));
        var sigmaY = sigma * MathF.Sqrt((transform.M12 * transform.M12) + (transform.M22 * transform.M22));
        var reachX = Reach(sigmaX);
        var reachY = Reach(sigmaY);

        // Pixels of the shape up to the blur's reach outside the clip still blur into it.
        var window = Grow(PixelRect.Enclosing(shape.TransformBounds(transform)), reachX, reachY).Intersect(Grow(Clip.Window, reachX, reachY));
        if (!window.Intersects(WriteRegion)) return;
        var local = transform * Matrix3x2.CreateTranslation(-window.X, -window.Y);
        var key = new ShadowMaskKey(
            window.Width, window.Height, local, shape, radius, sigmaX, sigmaY, op.OutsideOnly ? op.Rect : default, op.OutsideOnly ? op.Radius : default);
        if (_shadowMasks.TryGet(key, out var cached))
        {
            Composite(cached, window.Width, window, paint, 1);
            return;
        }
        _rasterizer.Reset(window.Width, window.Height);
        _sink.Begin(_rasterizer, local, Tolerance);
        Outlines.AddRoundedRect(_sink, shape, radius);
        _sink.End();
        var size = window.Width * window.Height;
        var coverage = CoverageBuffer(size);
        _rasterizer.Resolve(coverage, window.Width, FillRule.NonZero);
        if (reachX > 0 || reachY > 0) _blur.Apply(coverage, window.Width, window.Height, sigmaX, reachX, sigmaY, reachY);
        if (op.OutsideOnly) CutOut(coverage.AsSpan(0, size), window, local, op.Rect, op.Radius);
        _shadowMasks.Offer(key, coverage.AsSpan(0, size));
        Composite(coverage, window.Width, window, paint, 1);

        static float Spread(float corner, float spread) => corner > 0 ? MathF.Max(0, corner + spread) : 0;

        // Three standard deviations, in whole pixels; a negligible blur is none.
        static int Reach(float sigma) => sigma > 0.01f ? (int)MathF.Ceiling(3 * sigma) : 0;

        static PixelRect Grow(PixelRect r, int dx, int dy) =>
            r.IsEmpty ? r : new PixelRect(r.X - dx, r.Y - dy, r.Width + (2 * dx), r.Height + (2 * dy));
    }

    /// <summary>
    /// Multiplies <paramref name="coverage"/>, a mask of <paramref name="window"/>, by one minus the coverage of the
    /// (rounded) <paramref name="box"/> rasterized there under <paramref name="local"/>, rounding to the nearest byte.
    /// </summary>
    private void CutOut(Span<byte> coverage, PixelRect window, in Matrix3x2 local, Rect box, CornerRadius radius)
    {
        _rasterizer.Reset(window.Width, window.Height);
        _sink.Begin(_rasterizer, local, Tolerance);
        Outlines.AddRoundedRect(_sink, box, radius);
        _sink.End();
        if (_cutCoverage.Length < coverage.Length) _cutCoverage = new byte[Math.Max(coverage.Length, _cutCoverage.Length * 2)];
        _rasterizer.Resolve(_cutCoverage, window.Width, FillRule.NonZero);
        var cut = _cutCoverage.AsSpan(0, coverage.Length);
        for (var i = 0; i < coverage.Length; i++)
        {
            if (cut[i] != 0) coverage[i] = (byte)(((coverage[i] * (255 - cut[i])) + 127) / 255);
        }
    }
}
