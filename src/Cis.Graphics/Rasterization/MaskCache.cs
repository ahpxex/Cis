using System.Numerics;

namespace Cis.Graphics.Rasterization;

/// <summary>
/// Where a rasterized mask lives in the atlas, and where its top-left pixel goes relative to the integer
/// device-pixel origin it was rasterized for.
/// </summary>
public readonly record struct MaskEntry(int Page, PixelRect Rect, int OffsetX, int OffsetY)
{
    public static readonly MaskEntry Empty = new(-1, default, 0, 0);
    public bool IsEmpty => Rect.IsEmpty;
}

/// <summary>A mask too large for an atlas page: rasterized for one draw and not cached.</summary>
public sealed class StandaloneMask(int width, int height, byte[] pixels, int offsetX, int offsetY)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Pixels { get; } = pixels;
    public int OffsetX { get; } = offsetX;
    public int OffsetY { get; } = offsetY;
}

/// <summary>
/// Rasterizes glyphs and paths on demand into a <see cref="MaskAtlas"/> and remembers where each one went.
/// </summary>
/// <remarks>
/// Glyphs are keyed by typeface instance, glyph, device pixel size and a quarter-pixel horizontal phase, so
/// text keeps sub-pixel positioning without re-rasterizing per frame. Paths are keyed by identity plus the
/// linear part of the device transform and its fractional translation.
/// </remarks>
public sealed class MaskCache
{
    /// <summary>Number of horizontal sub-pixel phases glyphs are rasterized at.</summary>
    public const int SubpixelBins = 4;

    private const float Tolerance = 0.1f;

    private readonly Dictionary<GlyphKey, MaskEntry> _glyphs = [];
    private readonly Dictionary<PathKey, MaskEntry> _paths = [];
    private readonly CoverageRasterizer _rasterizer = new();
    private byte[] _scratch = new byte[64 * 64];
    private int _generation;

    public MaskCache(MaskAtlas atlas)
    {
        Atlas = atlas;
        _generation = atlas.Generation;
    }

    public MaskAtlas Atlas { get; }

    /// <summary>Gets (rasterizing if needed) the mask of a glyph at <paramref name="pixelSize"/> device pixels per em.</summary>
    /// <returns>False if the atlas is full: flush pending draws, reset the atlas and retry.</returns>
    public bool TryGetGlyph(IGlyphTypeface face, ushort glyphId, float pixelSize, int subpixelBin, out MaskEntry entry)
    {
        SyncGeneration();
        var key = new GlyphKey(face.CacheId, glyphId, pixelSize, subpixelBin);
        if (_glyphs.TryGetValue(key, out entry)) return true;

        float s = pixelSize / face.UnitsPerEm;
        var transform = new Matrix3x2(s, 0, 0, -s, subpixelBin / (float)SubpixelBins, 0);
        var flattener = new Flattener(Tolerance, transform);
        if (!face.TryGetGlyphOutline(glyphId, flattener))
        {
            entry = MaskEntry.Empty;
            _glyphs[key] = entry;
            return true;
        }
        if (!TryRasterizeToAtlas(flattener.Finish(), FillRule.NonZero, out entry)) return false;
        _glyphs[key] = entry;
        return true;
    }

    /// <summary>
    /// Gets the mask of a filled (or, with <paramref name="stroke"/>, stroked) path under <paramref name="transform"/>,
    /// whose translation must already be reduced to its fractional part.
    /// </summary>
    public bool TryGetPath(Path path, Matrix3x2 transform, StrokeStyle? stroke, out MaskEntry entry)
    {
        SyncGeneration();
        var key = new PathKey(path, transform, stroke);
        if (_paths.TryGetValue(key, out entry)) return true;
        var polygons = BuildPathPolygons(path, transform, stroke, out var rule);
        if (!TryRasterizeToAtlas(polygons, rule, out entry)) return false;
        _paths[key] = entry;
        return true;
    }

    /// <summary>Whether a path under <paramref name="transform"/> fits in an atlas page.</summary>
    public bool FitsInAtlas(Path path, Matrix3x2 transform, StrokeStyle? stroke)
    {
        float grow = stroke is { } st ? st.Width * MathF.Max(st.MiterLimit, 1) : 0;
        var b = path.Bounds.Inflate(grow).TransformBounds(transform);
        return b.Width + 4 < Atlas.PageSize && b.Height + 4 < Atlas.PageSize;
    }

    /// <summary>Rasterizes a path into a one-off mask, restricted to <paramref name="clip"/> (device pixels).</summary>
    public StandaloneMask? RasterizeStandalone(Path path, Matrix3x2 transform, StrokeStyle? stroke, PixelRect clip)
    {
        var polygons = BuildPathPolygons(path, transform, stroke, out var rule);
        var bounds = Bounds(polygons);
        if (bounds is not { } b) return null;
        int x0 = Math.Max(clip.X, (int)MathF.Floor(b.Left)), y0 = Math.Max(clip.Y, (int)MathF.Floor(b.Top));
        int x1 = Math.Min(clip.Right, (int)MathF.Ceiling(b.Right)), y1 = Math.Min(clip.Bottom, (int)MathF.Ceiling(b.Bottom));
        if (x1 <= x0 || y1 <= y0) return null;
        int w = x1 - x0, h = y1 - y0;
        var pixels = new byte[w * h];
        Rasterize(polygons, x0, y0, w, h, rule, pixels);
        return new StandaloneMask(w, h, pixels, x0, y0);
    }

    private static List<Polyline> BuildPathPolygons(Path path, Matrix3x2 transform, StrokeStyle? stroke, out FillRule rule)
    {
        if (stroke is not { } style)
        {
            rule = path.FillRule;
            return Flattener.Flatten(path, transform, Tolerance);
        }
        // Stroke in local space so the pen is transformed with the geometry (non-uniform scale widens it correctly).
        float scale = MathF.Sqrt(MathF.Abs(transform.M11 * transform.M22 - transform.M12 * transform.M21));
        float localTol = Tolerance / MathF.Max(scale, 1e-3f);
        var local = Flattener.Flatten(path, Matrix3x2.Identity, localTol);
        var outline = Stroker.Stroke(local, style, localTol);
        var result = new List<Polyline>(outline.Count);
        foreach (var poly in outline)
        {
            var pts = new List<Point>(poly.Length);
            foreach (var p in poly) pts.Add(p.Transform(transform));
            result.Add(new Polyline(pts, true));
        }
        rule = FillRule.NonZero;
        return result;
    }

    private bool TryRasterizeToAtlas(List<Polyline> polygons, FillRule rule, out MaskEntry entry)
    {
        if (Bounds(polygons) is not { } b)
        {
            entry = MaskEntry.Empty;
            return true;
        }
        int x0 = (int)MathF.Floor(b.Left), y0 = (int)MathF.Floor(b.Top);
        int w = (int)MathF.Ceiling(b.Right) - x0, h = (int)MathF.Ceiling(b.Bottom) - y0;
        if (w <= 0 || h <= 0)
        {
            entry = MaskEntry.Empty;
            return true;
        }
        if (!Atlas.TryAllocate(w, h, out int page, out var rect))
        {
            entry = default;
            return false;
        }
        if (_scratch.Length < w * h) _scratch = new byte[Math.Max(w * h, _scratch.Length * 2)];
        Rasterize(polygons, x0, y0, w, h, rule, _scratch);
        Atlas.Write(page, rect, _scratch, w);
        entry = new MaskEntry(page, rect, x0, y0);
        return true;
    }

    private void Rasterize(List<Polyline> polygons, int x0, int y0, int w, int h, FillRule rule, Span<byte> destination)
    {
        _rasterizer.Reset(w, h);
        var offset = new Point(x0, y0);
        foreach (var pl in polygons)
        {
            var pts = pl.Points;
            for (int i = 0; i < pts.Count; i++)
            {
                _rasterizer.AddLine(pts[i] - offset, pts[(i + 1) % pts.Count] - offset);
            }
        }
        _rasterizer.Resolve(destination, w, rule);
    }

    private static Rect? Bounds(List<Polyline> polygons)
    {
        float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
        foreach (var pl in polygons)
        {
            foreach (var p in pl.Points)
            {
                l = MathF.Min(l, p.X);
                t = MathF.Min(t, p.Y);
                r = MathF.Max(r, p.X);
                b = MathF.Max(b, p.Y);
            }
        }
        return l > r || t > b ? null : Rect.FromLTRB(l, t, r, b);
    }

    private void SyncGeneration()
    {
        if (_generation == Atlas.Generation) return;
        _glyphs.Clear();
        _paths.Clear();
        _generation = Atlas.Generation;
    }

    private readonly record struct GlyphKey(int Face, ushort Glyph, float PixelSize, int Bin);

    private readonly record struct PathKey(Path Path, Matrix3x2 Transform, StrokeStyle? Stroke);
}
