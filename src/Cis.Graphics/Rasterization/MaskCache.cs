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

/// <summary>
/// A coverage mask outside the atlas, borrowed from <see cref="MaskCache"/>'s reusable buffer: valid until the next
/// call to <see cref="MaskCache.TryRasterizeLarge"/> or <see cref="MaskCache.RasterizeClipped"/>. Its top-left pixel
/// goes at (<see cref="OffsetX"/>, <see cref="OffsetY"/>) relative to the integer device origin it was rasterized for.
/// </summary>
public readonly ref struct MaskImage(ReadOnlySpan<byte> pixels, int width, int height, int offsetX, int offsetY)
{
    /// <summary>Row-major coverage, <see cref="Width"/> bytes per row.</summary>
    public ReadOnlySpan<byte> Pixels { get; } = pixels;

    public int Width { get; } = width;
    public int Height { get; } = height;
    public int OffsetX { get; } = offsetX;
    public int OffsetY { get; } = offsetY;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>
/// Identifies the mask of a path drawn under a device transform whose translation is reduced to a quantized fraction
/// (see <see cref="MaskCache.SplitTranslation"/>), so moving a path by whole pixels reuses its mask.
/// </summary>
public readonly record struct PathMaskKey(Path Path, Matrix3x2 Transform, StrokeStyle? Stroke);

/// <summary>
/// Rasterizes glyphs and paths on demand into a <see cref="MaskAtlas"/> and remembers where each one went.
/// </summary>
/// <remarks>
/// <para>
/// Glyphs are keyed by typeface instance, glyph, device pixel size and a quarter-pixel horizontal phase, so
/// text keeps sub-pixel positioning without re-rasterizing per frame. Paths are keyed by <see cref="PathMaskKey"/>.
/// </para>
/// <para>
/// Paths too large for an atlas page take one of two routes. Up to <see cref="MaxLargeMaskSide"/> pixels per side,
/// <see cref="TryRasterizeLarge"/> produces the whole mask once; the renderer uploads it and keeps the texture in an
/// <see cref="LruCache{TKey, TValue}"/> under its <see cref="PathMaskKey"/>, so the CPU keeps no copy. Larger paths
/// are rasterized every draw by <see cref="RasterizeClipped"/>, limited to the visible pixels. Both reuse one buffer,
/// so filling allocates only when a mask is larger than any before it (stroking also builds an outline).
/// </para>
/// <para>
/// Entries live until the atlas is reset, which happens when it is full. A tiny mask takes little of it (a few pixels
/// with its padding, so a full atlas holds hundreds of thousands), and one without pixels (an outline that encloses
/// nothing though the font gives the glyph bounds) none. So the cache also counts as full once it holds
/// <see cref="MaxGlyphs"/> glyphs or <see cref="MaxPaths"/> paths: otherwise tiny text at a size that changes every
/// frame would grow it by hundreds of thousands of entries before a reset, and tiny paths made anew every frame would
/// keep as many paths alive.
/// </para>
/// </remarks>
public sealed class MaskCache
{
    /// <summary>Number of horizontal sub-pixel phases glyphs are rasterized at.</summary>
    public const int SubpixelBins = 4;

    /// <summary>Largest side, in device pixels, of a path mask that is rasterized whole for caching.</summary>
    public const int MaxLargeMaskSide = 4096;

    /// <summary>
    /// Most glyphs remembered between atlas resets: more than a full atlas holds of masks at text sizes, so only tiny
    /// glyphs, or ones without pixels, reach it.
    /// </summary>
    public const int MaxGlyphs = 1 << 15;

    /// <summary>Most paths remembered between atlas resets; each entry keeps its <see cref="Path"/> alive.</summary>
    public const int MaxPaths = 1 << 12;

    private const float Tolerance = 0.1f;

    private readonly Dictionary<GlyphKey, MaskEntry> _glyphs = [];
    private readonly Dictionary<PathMaskKey, MaskEntry> _paths = [];
    private readonly CoverageRasterizer _rasterizer = new();
    private readonly RasterizerSink _sink = new();
    private byte[] _scratch = new byte[64 * 64];
    private byte[] _largeScratch = [];
    private int _generation;

    public MaskCache(MaskAtlas atlas)
    {
        Atlas = atlas;
        _generation = atlas.Generation;
    }

    public MaskAtlas Atlas { get; }

    /// <summary>Glyphs and paths remembered since the atlas was last reset.</summary>
    public int Count
    {
        get
        {
            SyncGeneration();
            return _glyphs.Count + _paths.Count;
        }
    }

    /// <summary>Gets (rasterizing if needed) the mask of a glyph at <paramref name="pixelSize"/> device pixels per em.</summary>
    /// <returns>
    /// False if the atlas is full, or the cache holds <see cref="MaxGlyphs"/> glyphs: flush pending draws, reset the
    /// atlas and retry.
    /// </returns>
    public bool TryGetGlyph(IGlyphTypeface face, ushort glyphId, float pixelSize, int subpixelBin, out MaskEntry entry)
    {
        SyncGeneration();
        var key = new GlyphKey(face.CacheId, glyphId, pixelSize, subpixelBin);
        if (_glyphs.TryGetValue(key, out entry)) return true;
        if (_glyphs.Count >= MaxGlyphs) return false;

        var s = pixelSize / face.UnitsPerEm;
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

    /// <summary>Whether the mask of a glyph at <paramref name="pixelSize"/> device pixels per em fits in an atlas page.</summary>
    public bool FitsInAtlas(IGlyphTypeface face, ushort glyphId, float pixelSize)
    {
        ArgumentNullException.ThrowIfNull(face);
        var b = face.GetGlyphBounds(glyphId);
        var s = pixelSize / face.UnitsPerEm;
        return b.Width * s + 4 < Atlas.PageSize && b.Height * s + 4 < Atlas.PageSize;
    }

    /// <summary>
    /// Snaps a glyph's device-space origin to the grid its masks are cached for: a quarter pixel horizontally,
    /// returned as the sub-pixel bin for <see cref="TryGetGlyph"/>, and a whole pixel vertically. The mask's top-left
    /// pixel then goes at (<paramref name="x"/> + <see cref="MaskEntry.OffsetX"/>, <paramref name="y"/> +
    /// <see cref="MaskEntry.OffsetY"/>).
    /// </summary>
    public static int SnapGlyphOrigin(Point origin, out int x, out int y)
    {
        var fraction = SplitAxis(origin.X, out x);
        y = (int)RoundHalfUp(origin.Y);
        return (int)(fraction * SubpixelBins);
    }

    /// <summary>
    /// Splits <paramref name="deviceTransform"/> into whole-pixel offsets and the remaining transform, whose
    /// translation lies in [0, 1). Mask keys use the remainder; the offsets position the mask when drawing.
    /// </summary>
    public static Matrix3x2 SplitTranslation(Matrix3x2 deviceTransform, out int offsetX, out int offsetY)
    {
        deviceTransform.M31 = SplitAxis(deviceTransform.M31, out offsetX);
        deviceTransform.M32 = SplitAxis(deviceTransform.M32, out offsetY);
        return deviceTransform;
    }

    /// <summary>
    /// Rounds a translation to a multiple of 1/<see cref="SubpixelBins"/> pixel, returning the fraction and the whole
    /// part. Quantizing keeps the fraction exact (10.3 and 110.3 share a key, which raw float subtraction would not
    /// give) and bounds the number of masks per path, at most 1/8 px off.
    /// </summary>
    private static float SplitAxis(float translation, out int whole)
    {
        var steps = RoundHalfUp(translation * SubpixelBins);
        var floor = MathF.Floor(steps / SubpixelBins);
        whole = (int)floor;
        return (steps - (floor * SubpixelBins)) / SubpixelBins;
    }

    /// <summary>
    /// Gets the atlas mask of a filled (or, with a stroke, stroked) path. The key's transform must already have its
    /// translation reduced to the fractional part (see <see cref="SplitTranslation"/>).
    /// </summary>
    /// <returns>
    /// False if the atlas is full, or the cache holds <see cref="MaxPaths"/> paths: flush pending draws, reset the atlas
    /// and retry.
    /// </returns>
    public bool TryGetPath(PathMaskKey key, out MaskEntry entry)
    {
        SyncGeneration();
        if (_paths.TryGetValue(key, out entry)) return true;
        if (_paths.Count >= MaxPaths) return false;
        var polygons = BuildPathPolygons(key.Path, key.Transform, key.Stroke, out var rule);
        if (!TryRasterizeToAtlas(polygons, rule, out entry)) return false;
        _paths[key] = entry;
        return true;
    }

    /// <summary>Whether a path under <paramref name="transform"/> fits in an atlas page.</summary>
    public bool FitsInAtlas(Path path, Matrix3x2 transform, StrokeStyle? stroke)
    {
        var b = DeviceBounds(path, transform, stroke);
        return b.Width + 4 < Atlas.PageSize && b.Height + 4 < Atlas.PageSize;
    }

    /// <summary>Conservative device-space bounds of a filled or stroked path, without flattening it.</summary>
    private static Rect DeviceBounds(Path path, Matrix3x2 transform, StrokeStyle? stroke) =>
        path.Bounds.Inflate(stroke?.OutlineReach ?? 0).TransformBounds(transform);

    /// <summary>
    /// Rasterizes the whole mask of a path too large for the atlas, for the renderer to upload and cache under
    /// <paramref name="key"/> (whose translation is fractional, see <see cref="SplitTranslation"/>).
    /// </summary>
    /// <returns>
    /// False when the mask would exceed <see cref="MaxLargeMaskSide"/> on either side; use
    /// <see cref="RasterizeClipped"/> instead.
    /// </returns>
    public bool TryRasterizeLarge(PathMaskKey key, out MaskImage image)
    {
        // Reject oversized paths from their bounds, before paying for flattening and stroking.
        var estimate = DeviceBounds(key.Path, key.Transform, key.Stroke);
        if (estimate.Width > MaxLargeMaskSide || estimate.Height > MaxLargeMaskSide)
        {
            image = default;
            return false;
        }
        var polygons = BuildPathPolygons(key.Path, key.Transform, key.Stroke, out var rule);
        if (Bounds(polygons) is not { } b)
        {
            image = default;
            return true;
        }
        int x0 = (int)MathF.Floor(b.Left), y0 = (int)MathF.Floor(b.Top);
        int w = (int)MathF.Ceiling(b.Right) - x0, h = (int)MathF.Ceiling(b.Bottom) - y0;
        if (w > MaxLargeMaskSide || h > MaxLargeMaskSide)
        {
            image = default;
            return false;
        }
        image = RasterizeLargeRegion(polygons, rule, x0, y0, w, h);
        return true;
    }

    /// <summary>
    /// Rasterizes only the part of a path that falls inside <paramref name="clip"/> (device pixels), for paths too
    /// large to cache. <paramref name="deviceTransform"/> is the full transform, translation included.
    /// </summary>
    /// <remarks>
    /// Runs on every draw, so fills stream straight into the rasterizer and allocate nothing once the buffer is large
    /// enough. Strokes still build their outline with <see cref="Stroker"/>, which allocates.
    /// </remarks>
    public MaskImage RasterizeClipped(Path path, Matrix3x2 deviceTransform, StrokeStyle? stroke, PixelRect clip)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (stroke is null)
        {
            var region = PixelRect.Enclosing(path.Bounds.TransformBounds(deviceTransform)).Intersect(clip);
            if (region.IsEmpty) return default;
            var pixels = LargeScratch(region.Width * region.Height);
            _rasterizer.Reset(region.Width, region.Height);
            _sink.Begin(_rasterizer, deviceTransform * Matrix3x2.CreateTranslation(-region.X, -region.Y), Tolerance);
            path.Replay(_sink);
            _sink.End();
            _rasterizer.Resolve(pixels, region.Width, path.FillRule);
            return new MaskImage(pixels, region.Width, region.Height, region.X, region.Y);
        }
        var polygons = BuildPathPolygons(path, deviceTransform, stroke, out var rule);
        if (Bounds(polygons) is not { } b) return default;
        int x0 = Math.Max(clip.X, (int)MathF.Floor(b.Left)), y0 = Math.Max(clip.Y, (int)MathF.Floor(b.Top));
        int x1 = Math.Min(clip.Right, (int)MathF.Ceiling(b.Right)), y1 = Math.Min(clip.Bottom, (int)MathF.Ceiling(b.Bottom));
        return x1 <= x0 || y1 <= y0 ? default : RasterizeLargeRegion(polygons, rule, x0, y0, x1 - x0, y1 - y0);
    }

    private MaskImage RasterizeLargeRegion(List<Polyline> polygons, FillRule rule, int x0, int y0, int w, int h)
    {
        var pixels = LargeScratch(w * h);
        Rasterize(polygons, x0, y0, w, h, rule, pixels);
        return new MaskImage(pixels, w, h, x0, y0);
    }

    private Span<byte> LargeScratch(int size)
    {
        if (_largeScratch.Length < size) _largeScratch = new byte[size];
        return _largeScratch.AsSpan(0, size);
    }

    private static List<Polyline> BuildPathPolygons(Path path, Matrix3x2 transform, StrokeStyle? stroke, out FillRule rule)
    {
        if (stroke is not { } style)
        {
            rule = path.FillRule;
            return Flattener.Flatten(path, transform, Tolerance);
        }
        // Stroke in local space so the pen is transformed with the geometry (non-uniform scale widens it correctly).
        var scale = MathF.Sqrt(MathF.Abs(transform.M11 * transform.M22 - transform.M12 * transform.M21));
        var localTol = Tolerance / MathF.Max(scale, 1e-3f);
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
        if (!Atlas.TryAllocate(w, h, out var page, out var rect))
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
            for (var i = 0; i < pts.Count; i++)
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

    /// <summary>
    /// Rounds halves up. <see cref="MathF.Round(float)"/> rounds them to even, which snaps evenly spaced positions
    /// unevenly: at scale 1.5, baselines 2 logical units apart land on 16.5, 19.5, 22.5 and would become 16, 20, 22,
    /// gaps of 4 and 2 pixels instead of 3.
    /// </summary>
    private static float RoundHalfUp(float v) => MathF.Floor(v + 0.5f);

    private void SyncGeneration()
    {
        if (_generation == Atlas.Generation) return;
        _glyphs.Clear();
        _paths.Clear();
        _generation = Atlas.Generation;
    }

    private readonly record struct GlyphKey(int Face, ushort Glyph, float PixelSize, int Bin);

}
