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
/// call to <see cref="MaskCache.TryRasterizeWhole"/> or <see cref="MaskCache.RasterizeClipped"/>. Its top-left pixel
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
/// A path's mask is kept from the second time it is asked for (<see cref="Keeps"/>): the first time, the renderer draws
/// it from <see cref="TryRasterizeWhole"/>, which gives the same pixels and keeps nothing, so a path whose transform
/// changes every frame neither fills the atlas nor allocates.
/// </para>
/// <para>
/// Paths too large for an atlas page take one of two routes. Up to <see cref="MaxLargeMaskSide"/> pixels per side,
/// <see cref="TryRasterizeWhole"/> produces the whole mask; the renderer uploads it and keeps the texture in an
/// <see cref="LruCache{TKey, TValue}"/> under its <see cref="PathMaskKey"/>, so the CPU keeps no copy. Larger paths
/// are rasterized every draw by <see cref="RasterizeClipped"/>, limited to the visible pixels. Both reuse one buffer,
/// and flattening and stroking reuse theirs, so a mask allocates only when it is larger than any before it.
/// </para>
/// <para>
/// Entries live until their page is evicted: when the atlas is full, <see cref="MakeRoom"/> evicts the page used longest
/// ago (see <see cref="MaskAtlas"/>), and the masks on the other pages stay. A tiny mask takes little of the atlas (a
/// few pixels with its padding, so a full atlas holds hundreds of thousands), and one without pixels (an outline that
/// encloses nothing though the font gives the glyph bounds) none. So the cache also counts as full once it holds
/// <see cref="MaxGlyphs"/> glyphs or <see cref="MaxPaths"/> paths: otherwise tiny text at a size that changes every
/// frame would grow it by hundreds of thousands of entries, and tiny paths made anew every frame would keep as many
/// paths alive. Making room then lets go of the masks without pixels, cheap to find again, and evicts pages until the
/// cache is below its most.
/// </para>
/// </remarks>
public sealed class MaskCache
{
    /// <summary>Number of horizontal sub-pixel phases glyphs are rasterized at.</summary>
    public const int SubpixelBins = 4;

    /// <summary>Largest side, in device pixels, of a path mask that is rasterized whole for caching.</summary>
    public const int MaxLargeMaskSide = 4096;

    /// <summary>
    /// Most glyphs remembered: more than a full atlas holds of masks at text sizes, so only tiny glyphs, or ones without
    /// pixels, reach it.
    /// </summary>
    public const int MaxGlyphs = 1 << 15;

    /// <summary>Most paths remembered; each entry keeps its <see cref="Path"/> alive.</summary>
    public const int MaxPaths = 1 << 12;

    private const float Tolerance = 0.1f;

    /// <summary>How many path masks asked for once <see cref="Keeps"/> remembers (a power of two).</summary>
    private const int SightedSlots = 1 << 12;

    private readonly Dictionary<GlyphKey, MaskEntry> _glyphs = [];
    private readonly Dictionary<PathMaskKey, MaskEntry> _paths = [];
    private readonly CoverageRasterizer _rasterizer = new();
    private readonly RasterizerSink _sink = new();
    private byte[] _scratch = new byte[64 * 64];
    private byte[] _largeScratch = [];
    // The contours of the mask being made, and of a stroked path before it is stroked; reused for every mask.
    private readonly Contours _contours = new();
    private readonly Contours _centerLines = new();
    private readonly Flattener _flattener = new();
    private readonly Stroker _stroker = new();
    // Hashes of path masks asked for once (see Keeps), each in the slot its low bits pick; 0 is an empty slot.
    private readonly int[] _sighted = new int[SightedSlots];
    // How many glyphs and paths with pixels each page holds.
    private readonly int[] _glyphsOn;
    private readonly int[] _pathsOn;
    // What the last call that returned false was short of.
    private Shortage _shortOf;

    public MaskCache(MaskAtlas atlas)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        Atlas = atlas;
        _glyphsOn = new int[atlas.MaxPages];
        _pathsOn = new int[atlas.MaxPages];
    }

    public MaskAtlas Atlas { get; }

    /// <summary>Glyphs and paths remembered.</summary>
    public int Count => _glyphs.Count + _paths.Count;

    /// <summary>Gets (rasterizing if needed) the mask of a glyph at <paramref name="pixelSize"/> device pixels per em.</summary>
    /// <returns>
    /// False if the atlas is full, or the cache holds <see cref="MaxGlyphs"/> glyphs: finish drawing what uses the
    /// atlas, <see cref="MakeRoom"/> and try again, which then succeeds.
    /// </returns>
    public bool TryGetGlyph(IGlyphTypeface face, ushort glyphId, float pixelSize, int subpixelBin, out MaskEntry entry)
    {
        var key = new GlyphKey(face.CacheId, glyphId, pixelSize, subpixelBin);
        if (_glyphs.TryGetValue(key, out entry))
        {
            if (!entry.IsEmpty) Atlas.Touch(entry.Page);
            return true;
        }
        if (_glyphs.Count >= MaxGlyphs)
        {
            _shortOf = Shortage.Glyphs;
            return false;
        }

        var s = pixelSize / face.UnitsPerEm;
        var transform = new Matrix3x2(s, 0, 0, -s, subpixelBin / (float)SubpixelBins, 0);
        _contours.Clear();
        _flattener.Begin(_contours, transform, Tolerance);
        var outlined = face.TryGetGlyphOutline(glyphId, _flattener);
        _flattener.End();
        if (!outlined)
        {
            entry = MaskEntry.Empty;
            _glyphs[key] = entry;
            return true;
        }
        if (!TryRasterizeToAtlas(FillRule.NonZero, out entry)) return false;
        _glyphs[key] = entry;
        if (!entry.IsEmpty) _glyphsOn[entry.Page]++;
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
    /// Whether the mask of <paramref name="key"/> is worth keeping: it is kept already, or it was asked about before.
    /// The first time a mask is asked about, the answer is no: draw it from <see cref="TryRasterizeWhole"/>, which has
    /// the same pixels, and it is kept from the second time on. So a path whose transform changes every frame (turning,
    /// growing) never fills the atlas with masks no frame draws again, and a path that stays as it is is kept from its
    /// second frame. What was asked about is remembered by hash in a fixed table, so it keeps no path alive and costs
    /// nothing to remember; a hash that collides only keeps a mask a little early.
    /// </summary>
    public bool Keeps(PathMaskKey key)
    {
        if (_paths.ContainsKey(key)) return true;
        var hash = key.GetHashCode() | 1;
        ref var slot = ref _sighted[hash & (SightedSlots - 1)];
        if (slot == hash) return true;
        slot = hash;
        return false;
    }

    /// <summary>
    /// Gets the atlas mask of a filled (or, with a stroke, stroked) path. The key's transform must already have its
    /// translation reduced to the fractional part (see <see cref="SplitTranslation"/>).
    /// </summary>
    /// <returns>
    /// False if the atlas is full, or the cache holds <see cref="MaxPaths"/> paths: finish drawing what uses the atlas,
    /// <see cref="MakeRoom"/> and try again, which then succeeds.
    /// </returns>
    public bool TryGetPath(PathMaskKey key, out MaskEntry entry)
    {
        if (_paths.TryGetValue(key, out entry))
        {
            if (!entry.IsEmpty) Atlas.Touch(entry.Page);
            return true;
        }
        if (_paths.Count >= MaxPaths)
        {
            _shortOf = Shortage.Paths;
            return false;
        }
        var rule = BuildContours(key.Path, key.Transform, key.Stroke);
        if (!TryRasterizeToAtlas(rule, out entry)) return false;
        _paths[key] = entry;
        if (!entry.IsEmpty) _pathsOn[entry.Page]++;
        return true;
    }

    /// <summary>
    /// Makes room for what the last <see cref="TryGetGlyph"/> or <see cref="TryGetPath"/> that returned false asked
    /// for, so asking again succeeds: evicts the page used longest ago when the atlas is full; when the cache holds the
    /// most glyphs or paths, lets go of those without pixels and evicts the pages used longest ago that hold the rest
    /// until it holds fewer. A renderer that draws from the atlas later (a GPU's) first finishes what it recorded.
    /// Does nothing when nothing asked for room.
    /// </summary>
    public void MakeRoom()
    {
        switch (_shortOf)
        {
            case Shortage.Room:
                Evict(Atlas.LeastRecentlyUsedPage());
                break;
            case Shortage.Glyphs:
                Forget(_glyphs, page: -1);
                while (_glyphs.Count >= MaxGlyphs) Evict(LeastRecentlyUsedHolding(_glyphsOn));
                break;
            case Shortage.Paths:
                Forget(_paths, page: -1);
                while (_paths.Count >= MaxPaths) Evict(LeastRecentlyUsedHolding(_pathsOn));
                break;
            case Shortage.None:
            default:
                break;
        }
        _shortOf = Shortage.None;
    }

    /// <summary>Evicts <paramref name="page"/> of the atlas and forgets the masks that were on it.</summary>
    internal void Evict(int page)
    {
        Atlas.Evict(page);
        Forget(_glyphs, page);
        Forget(_paths, page);
        _glyphsOn[page] = 0;
        _pathsOn[page] = 0;
    }

    /// <summary>The page used longest ago of those that hold masks counted in <paramref name="held"/>.</summary>
    private int LeastRecentlyUsedHolding(int[] held)
    {
        var least = -1;
        for (var i = 0; i < Atlas.PageCount; i++)
        {
            if (held[i] > 0 && (least < 0 || Atlas.LastUse(i) < Atlas.LastUse(least))) least = i;
        }
        // Only masks with pixels are left, and each is on a page.
        return least >= 0 ? least : throw new InvalidOperationException("The cache is full, yet no page holds its masks.");
    }

    /// <summary>Removes the entries on <paramref name="page"/>, or, for -1, those without pixels.</summary>
    private static void Forget<TKey>(Dictionary<TKey, MaskEntry> entries, int page) where TKey : notnull
    {
        // Removing while enumerating is allowed, and allocates nothing.
        foreach (var (key, entry) in entries)
        {
            if (page < 0 ? entry.IsEmpty : !entry.IsEmpty && entry.Page == page) entries.Remove(key);
        }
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
    /// Rasterizes the whole mask of a path, with the pixels it would have in the atlas, for a mask the atlas doesn't
    /// keep: one too large for a page, which the renderer uploads and keeps under <paramref name="key"/> (whose
    /// translation is fractional, see <see cref="SplitTranslation"/>), or one not worth keeping (see
    /// <see cref="Keeps"/>), drawn and forgotten.
    /// </summary>
    /// <returns>
    /// False when the mask would exceed <see cref="MaxLargeMaskSide"/> on either side; use
    /// <see cref="RasterizeClipped"/> instead.
    /// </returns>
    public bool TryRasterizeWhole(PathMaskKey key, out MaskImage image)
    {
        // Reject oversized paths from their bounds, before paying for flattening and stroking.
        var estimate = DeviceBounds(key.Path, key.Transform, key.Stroke);
        if (estimate.Width > MaxLargeMaskSide || estimate.Height > MaxLargeMaskSide)
        {
            image = default;
            return false;
        }
        var rule = BuildContours(key.Path, key.Transform, key.Stroke);
        if (_contours.Bounds() is not { } b)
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
        image = RasterizeLargeRegion(rule, x0, y0, w, h);
        return true;
    }

    /// <summary>
    /// Rasterizes only the part of a path that falls inside <paramref name="clip"/> (device pixels), for paths too
    /// large to cache. <paramref name="deviceTransform"/> is the full transform, translation included.
    /// </summary>
    /// <remarks>
    /// Runs on every draw, so it allocates nothing once its buffers are large enough: fills stream straight into the
    /// rasterizer, and strokes build their outline in reused buffers.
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
        var rule = BuildContours(path, deviceTransform, stroke);
        if (_contours.Bounds() is not { } b) return default;
        int x0 = Math.Max(clip.X, (int)MathF.Floor(b.Left)), y0 = Math.Max(clip.Y, (int)MathF.Floor(b.Top));
        int x1 = Math.Min(clip.Right, (int)MathF.Ceiling(b.Right)), y1 = Math.Min(clip.Bottom, (int)MathF.Ceiling(b.Bottom));
        return x1 <= x0 || y1 <= y0 ? default : RasterizeLargeRegion(rule, x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>Rasterizes the contours built last into the large buffer, for the pixels from (<paramref name="x0"/>, <paramref name="y0"/>).</summary>
    private MaskImage RasterizeLargeRegion(FillRule rule, int x0, int y0, int w, int h)
    {
        var pixels = LargeScratch(w * h);
        Rasterize(x0, y0, w, h, rule, pixels);
        return new MaskImage(pixels, w, h, x0, y0);
    }

    private Span<byte> LargeScratch(int size)
    {
        if (_largeScratch.Length < size) _largeScratch = new byte[size];
        return _largeScratch.AsSpan(0, size);
    }

    /// <summary>
    /// Builds the contours of a filled or stroked path under <paramref name="transform"/>, replacing those built before;
    /// returns the rule that fills them.
    /// </summary>
    private FillRule BuildContours(Path path, Matrix3x2 transform, StrokeStyle? stroke)
    {
        _contours.Clear();
        if (stroke is not { } style)
        {
            _flattener.Begin(_contours, transform, Tolerance);
            path.Replay(_flattener);
            _flattener.End();
            return path.FillRule;
        }
        // Stroke in local space so the pen is transformed with the geometry (non-uniform scale widens it correctly).
        var scale = MathF.Sqrt(MathF.Abs(transform.M11 * transform.M22 - transform.M12 * transform.M21));
        var localTol = Tolerance / MathF.Max(scale, 1e-3f);
        _centerLines.Clear();
        _flattener.Begin(_centerLines, Matrix3x2.Identity, localTol);
        path.Replay(_flattener);
        _flattener.End();
        _stroker.Stroke(_centerLines, style, localTol, _contours);
        _contours.Transform(transform);
        return FillRule.NonZero;
    }

    /// <summary>Rasterizes the contours built last into the atlas.</summary>
    private bool TryRasterizeToAtlas(FillRule rule, out MaskEntry entry)
    {
        if (_contours.Bounds() is not { } b)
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
            _shortOf = Shortage.Room;
            entry = default;
            return false;
        }
        if (_scratch.Length < w * h) _scratch = new byte[Math.Max(w * h, _scratch.Length * 2)];
        Rasterize(x0, y0, w, h, rule, _scratch);
        Atlas.Write(page, rect, _scratch, w);
        entry = new MaskEntry(page, rect, x0, y0);
        return true;
    }

    /// <summary>Rasterizes the contours built last, every one closed, for the pixels from (<paramref name="x0"/>, <paramref name="y0"/>).</summary>
    private void Rasterize(int x0, int y0, int w, int h, FillRule rule, Span<byte> destination)
    {
        _rasterizer.Reset(w, h);
        var offset = new Point(x0, y0);
        for (var c = 0; c < _contours.Count; c++)
        {
            var pts = _contours[c];
            for (var i = 0; i < pts.Length; i++)
            {
                _rasterizer.AddLine(pts[i] - offset, pts[(i + 1) % pts.Length] - offset);
            }
        }
        _rasterizer.Resolve(destination, w, rule);
    }

    /// <summary>
    /// Rounds halves up. <see cref="MathF.Round(float)"/> rounds them to even, which snaps evenly spaced positions
    /// unevenly: at scale 1.5, baselines 2 logical units apart land on 16.5, 19.5, 22.5 and would become 16, 20, 22,
    /// gaps of 4 and 2 pixels instead of 3.
    /// </summary>
    private static float RoundHalfUp(float v) => MathF.Floor(v + 0.5f);

    private readonly record struct GlyphKey(int Face, ushort Glyph, float PixelSize, int Bin);

    private enum Shortage
    {
        None,
        Room,
        Glyphs,
        Paths,
    }

}
