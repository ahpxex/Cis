using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Graphics.Rasterization;

namespace Cis.Rendering.Software;

/// <summary>
/// Renders scenes on the CPU into a premultiplied BGRA8 image (<see cref="Pixels"/>). It is the reference
/// implementation of the scene contract that GPU renderers are tested against, the fallback when no GPU renderer can
/// be created, and the renderer of the headless backend.
/// </summary>
/// <remarks>
/// <para>
/// Blending happens on sRGB-encoded values, as GPU renderers do when they blend into a BGRA8Unorm target, so both
/// produce the same image. Coverage comes from <see cref="CoverageRasterizer"/>: glyphs and paths through the same
/// <see cref="MaskCache"/> (and therefore the same position quantization) as GPU renderers, everything else streamed
/// through a <see cref="RasterizerSink"/>. Color glyphs are images from the same <see cref="ColorGlyphCache"/>.
/// </para>
/// <para>
/// Damage: the target persists between frames, so <see cref="Render"/> redraws only the damaged region when given one.
/// Where and how a shape is rasterized depends only on the shape and the scene's clips, never on the damage, which
/// only limits the pixels written; a partial redraw is therefore pixel-identical to a full one.
/// </para>
/// <para>
/// Steady-state frames allocate nothing: buffers for coverage, clip masks and layers are kept and reused, and only
/// grow. The one exception is stroking a path too large to cache (over <see cref="MaskCache.MaxLargeMaskSide"/>
/// pixels), whose outline is rebuilt on every draw. Like every renderer it is confined to the thread that calls it.
/// </para>
/// </remarks>
public sealed partial class SoftwareRenderer : IRenderer
{
    /// <summary>Maximum distance, in device pixels, between a curve and the segments that approximate it.</summary>
    private const float Tolerance = 0.1f;

    /// <summary>Memory budget of path masks too large for the atlas, in bytes.</summary>
    private const long LargeMaskBudget = 64L << 20;

    private readonly MaskCache _masks;
    private readonly ColorGlyphCache _colors;
    private readonly LruCache<PathMaskKey, LargeMask> _largeMasks = new(LargeMaskBudget, null);
    private readonly ShadowMasks _shadowMasks = new();
    private readonly CoverageRasterizer _rasterizer = new();
    private readonly RasterizerSink _sink = new();

    private byte[] _target = [];
    private int _width;
    private int _height;
    private float _scale;
    private bool _hasFrame;
    private bool _disposed;

    // Per-frame state. The stacks are arrays that only grow, so frames reuse them.
    private PixelRect _damage;
    private Surface _surface;
    private Matrix3x2[] _transforms = new Matrix3x2[16];
    private int _transformDepth;
    private ClipState[] _clips = new ClipState[16];
    private int _clipDepth;
    private GroupState[] _groups = new GroupState[8];
    private int _groupDepth;
    private float _alpha;
    private readonly List<byte[]> _clipMasks = [];
    private readonly List<byte[]> _layers = [];
    private int _layerDepth;
    private byte[] _coverage = new byte[64 * 64];
    private byte[] _colorScratch = [];

    public SoftwareRenderer() : this(new MaskAtlas())
    {
    }

    /// <summary>
    /// Creates a renderer whose glyph and path masks live in <paramref name="atlas"/>, and its color glyphs in
    /// <paramref name="colorAtlas"/> (an RGBA atlas of two 1024-pixel pages by default).
    /// </summary>
    internal SoftwareRenderer(MaskAtlas atlas, MaskAtlas? colorAtlas = null)
    {
        _masks = new MaskCache(atlas);
        _colors = new ColorGlyphCache(colorAtlas ?? new MaskAtlas(1024, 2, 4));
    }

    /// <summary>The glyph and path masks kept between frames.</summary>
    internal MaskCache Masks => _masks;

    /// <summary>The color glyphs kept between frames.</summary>
    internal ColorGlyphCache ColorGlyphs => _colors;

    /// <summary>The blurred shadow masks kept between frames.</summary>
    internal ShadowMasks ShadowMasks => _shadowMasks;

    /// <inheritdoc/>
    /// <remarks>
    /// All in the managed heap: the pages of the mask and color atlases, the masks of paths too large for them (within
    /// <see cref="LargeMaskBudget"/>) and the blurred shadows (within <see cref="ShadowMasks.Budget"/>). Bitmaps and
    /// video frames are read where they are, so nothing is cached for them.
    /// </remarks>
    public RendererCaches Caches => new(
        Masks: new CacheMemory(_masks.Atlas.Bytes, _masks.Atlas.MaxBytes, 0, 0),
        ColorGlyphs: new CacheMemory(_colors.Atlas.Bytes, _colors.Atlas.MaxBytes, 0, 0),
        LargeMasks: new CacheMemory(_largeMasks.TotalCost, _largeMasks.Budget, 0, 0),
        Shadows: new CacheMemory(_shadowMasks.Bytes, ShadowMasks.Budget, 0, 0),
        Bitmaps: default,
        Video: default);

    /// <summary>Width of the rendered image in device pixels.</summary>
    public int PixelWidth => _width;

    /// <summary>Height of the rendered image in device pixels.</summary>
    public int PixelHeight => _height;

    /// <summary>The rendered image: premultiplied BGRA8, rows of <see cref="PixelWidth"/> * 4 bytes.</summary>
    public ReadOnlySpan<byte> Pixels => _target.AsSpan(0, _width * _height * 4);

    /// <summary>
    /// The pixels the last <see cref="Render"/> drew: the whole frame, or the damage it was given snapped outward to
    /// whole pixels and padded by one for anti-aliasing; empty when nothing was drawn. What a surface showing
    /// <see cref="Pixels"/> needs to copy again.
    /// </summary>
    public PixelRect Drawn => _damage;

    /// <summary>The number of device pixels that <paramref name="logical"/> units span at <paramref name="scale"/>.</summary>
    public static int ToPixels(float logical, float scale)
    {
        // Ignore float noise just above a whole number (100.00001 is 100 pixels, not 101).
        var pixels = MathF.Ceiling((logical * scale) - 1e-3f);
        return pixels > 0 ? (int)MathF.Min(pixels, 1 << 15) : 0;
    }

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!(scale > 0) || !float.IsFinite(scale)) throw new ArgumentOutOfRangeException(nameof(scale), scale, "Scale must be positive.");

        int width = ToPixels(size.Width, scale), height = ToPixels(size.Height, scale);
        var full = damage is null || !_hasFrame || width != _width || height != _height || scale != _scale;
        if (width != _width || height != _height)
        {
            var bytes = width * height * 4;
            if (_target.Length < bytes) _target = new byte[bytes];
            _width = width;
            _height = height;
        }
        _scale = scale;
        _hasFrame = true;

        var bounds = new PixelRect(0, 0, width, height);
        // Damage is geometric: snap it outward and pad by a pixel for anti-aliasing (see IRenderer).
        _damage = full ? bounds : PixelRect.Enclosing(Scale(damage!.Value, scale)).Inflate(1).Intersect(bounds);
        if (_damage.IsEmpty) return RenderResult.Presented;

        _surface = new Surface(_target, bounds, width * 4);
        Fill(_surface, _damage, Paint.Premultiply(scene.Background));

        _transformDepth = 0;
        var root = Matrix3x2.CreateScale(scale);
        PushTransform(root);
        _clipDepth = 0;
        PushClipState(new ClipState(bounds, null, default));
        _groupDepth = 0;
        _layerDepth = 0;
        _alpha = 1;

        Execute(scene.Ops, root);
        return RenderResult.Presented;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _largeMasks.Clear();
        _shadowMasks.Clear();
        _target = [];
        _width = _height = 0;
        _clipMasks.Clear();
        _layers.Clear();
    }

    private static Rect Scale(Rect r, float scale) => new(r.X * scale, r.Y * scale, r.Width * scale, r.Height * scale);

    private Matrix3x2 Transform => _transforms[_transformDepth - 1];

    private ref readonly ClipState Clip => ref _clips[_clipDepth - 1];

    /// <summary>The pixels the current operation may write: inside the surface, the clip and the damage.</summary>
    private PixelRect WriteRegion => _surface.Bounds.Intersect(Clip.Window).Intersect(_damage);

    /// <param name="listTransform">
    /// The transform of the display list being executed: opacity-group bounds are recorded in the list's coordinates.
    /// </param>
    private void Execute(ReadOnlySpan<SceneOp> ops, in Matrix3x2 listTransform)
    {
        foreach (ref readonly var op in ops)
        {
            switch (op.Kind)
            {
                case SceneOpKind.PushTransform: PushTransform(op.Transform * Transform); break;
                case SceneOpKind.PopTransform: _transformDepth--; break;
                case SceneOpKind.PushClip: PushClip(op); break;
                case SceneOpKind.PopClip: _clipDepth--; break;
                case SceneOpKind.PushOpacity: PushOpacity(op, listTransform); break;
                case SceneOpKind.PopOpacity: PopOpacity(); break;
                case SceneOpKind.FillRect:
                case SceneOpKind.StrokeRect:
                case SceneOpKind.Line:
                case SceneOpKind.Arc:
                    DrawShape(op);
                    break;
                case SceneOpKind.BoxShadow: DrawBoxShadow(op); break;
                case SceneOpKind.FillPath:
                case SceneOpKind.StrokePath:
                    DrawPath(op);
                    break;
                case SceneOpKind.GlyphRun: DrawGlyphRun(op); break;
                case SceneOpKind.Bitmap: DrawBitmap(op); break;
                case SceneOpKind.VideoFrame: DrawVideoFrame(op); break;
                case SceneOpKind.DrawDisplayList:
                    {
                        var list = (DisplayList)op.Payload!;
                        var transform = op.Transform * Transform;
                        if (!IsVisible(list.Bounds, transform)) break;
                        PushTransform(transform);
                        Execute(list.Ops, transform);
                        _transformDepth--;
                        break;
                    }
            }
        }
    }

    /// <summary>
    /// Whether geometry with <paramref name="localBounds"/> can touch a writable pixel. Bounds are geometric, so they
    /// are padded by a pixel for anti-aliasing.
    /// </summary>
    private bool IsVisible(Rect localBounds, in Matrix3x2 transform) =>
        PixelRect.Enclosing(localBounds.TransformBounds(transform)).Inflate(1).Intersects(WriteRegion);

    private void PushTransform(Matrix3x2 transform)
    {
        if (_transformDepth == _transforms.Length) Array.Resize(ref _transforms, _transforms.Length * 2);
        _transforms[_transformDepth++] = transform;
    }

    private void PushClipState(ClipState state)
    {
        if (_clipDepth == _clips.Length) Array.Resize(ref _clips, _clips.Length * 2);
        _clips[_clipDepth++] = state;
    }

    // ---- clips -------------------------------------------------------------------------------------------

    private void PushClip(in SceneOp op)
    {
        var parent = Clip;
        var transform = Transform;
        var device = op.Rect.TransformBounds(transform);
        if (transform.M12 == 0 && transform.M21 == 0 && op.Radius.IsZero && IsWholePixels(device))
        {
            // Edges on pixel boundaries (up to float noise): the clip is exactly these pixels, no mask needed, and the
            // parent's mask still applies. Round rather than enclose, or an edge at 9.9995 would let column 9 in.
            int left = (int)MathF.Round(device.Left), top = (int)MathF.Round(device.Top);
            var pixels = new PixelRect(left, top, (int)MathF.Round(device.Right) - left, (int)MathF.Round(device.Bottom) - top);
            PushClipState(new ClipState(pixels.Intersect(parent.Window), parent.Mask, parent.MaskRect));
            return;
        }
        var window = PixelRect.Enclosing(device).Intersect(parent.Window);
        if (window.IsEmpty)
        {
            PushClipState(new ClipState(window, parent.Mask, parent.MaskRect));
            return;
        }

        // Anti-aliased edges: rasterize the clip's coverage over its window, times the parent's mask.
        var mask = Rent(_clipMasks, _clipDepth, window.Width * window.Height);
        _rasterizer.Reset(window.Width, window.Height);
        _sink.Begin(_rasterizer, transform * Matrix3x2.CreateTranslation(-window.X, -window.Y), Tolerance);
        Outlines.AddRoundedRect(_sink, op.Rect, op.Radius);
        _sink.End();
        _rasterizer.Resolve(mask, window.Width, FillRule.NonZero);
        if (parent.Mask is { } parentMask)
        {
            for (var y = 0; y < window.Height; y++)
            {
                var row = y * window.Width;
                var parentRow = ((window.Y + y - parent.MaskRect.Y) * parent.MaskRect.Width) + window.X - parent.MaskRect.X;
                for (var x = 0; x < window.Width; x++) mask[row + x] = MultiplyCoverage(mask[row + x], parentMask[parentRow + x]);
            }
        }
        PushClipState(new ClipState(window, mask, window));
    }

    private static bool IsWholePixels(Rect r)
    {
        static bool Whole(float v) => MathF.Abs(v - MathF.Round(v)) <= 1e-3f;
        return Whole(r.Left) && Whole(r.Top) && Whole(r.Right) && Whole(r.Bottom);
    }

    private static byte MultiplyCoverage(byte a, byte b) => (byte)(((a * b) + 127) / 255);

    // ---- opacity groups ----------------------------------------------------------------------------------

    private void PushOpacity(in SceneOp op, in Matrix3x2 listTransform)
    {
        if (_groupDepth == _groups.Length) Array.Resize(ref _groups, _groups.Length * 2);
        if (!op.RequiresLayer)
        {
            // Opaque, or a single primitive whose parts do not overlap: fading each pixel is the same as a layer.
            _groups[_groupDepth++] = new GroupState(false, _alpha, op.Value, default);
            _alpha *= op.Value;
            return;
        }

        // Content inside the layer is rasterized against the group's bounds, not the damage, so it comes out the
        // same in partial redraws; the layer's pixels only need to cover what may be written.
        var window = PixelRect.Enclosing(op.Rect.TransformBounds(listTransform)).Inflate(1).Intersect(Clip.Window);
        var rect = window.Intersect(_surface.Bounds).Intersect(_damage);
        var pixels = Rent(_layers, _layerDepth++, rect.Width * rect.Height * 4);
        Array.Clear(pixels, 0, rect.Width * rect.Height * 4);
        _groups[_groupDepth++] = new GroupState(true, _alpha, op.Value, _surface);
        _surface = new Surface(pixels, rect, rect.Width * 4);
        // The parent's clip mask applies once, when the layer is composited, not to the content as well.
        PushClipState(new ClipState(window, null, default));
        _alpha = 1;
    }

    private void PopOpacity()
    {
        var group = _groups[--_groupDepth];
        _alpha = group.SavedAlpha;
        if (!group.Layer) return;

        _clipDepth--;
        _layerDepth--;
        var layer = _surface;
        _surface = group.SavedSurface;
        var opacity = group.Opacity * _alpha;
        if (opacity <= 0 || layer.Bounds.IsEmpty) return;

        ref readonly var clip = ref Clip;
        var r = layer.Bounds;
        // Layer content is mostly flat fills: each run of one pixel value is one color at one factor.
        var blender = new RunBlender();
        for (var y = r.Y; y < r.Bottom; y++)
        {
            var source = layer.Pixels.AsSpan((y - r.Y) * layer.Stride, r.Width * 4);
            var words = MemoryMarshal.Cast<byte, uint>(source);
            var pixels = PixelRow(_surface, r.X, y, r.Width);
            var mask = MaskRow(clip, r.X, y, r.Width);
            for (var x = 0; x < words.Length;)
            {
                var word = words[x];
                if (word == 0)
                {
                    // Nothing was drawn there.
                    var skip = words[x..].IndexOfAnyExcept(0u);
                    if (skip < 0) break;
                    x += skip;
                    continue;
                }
                var length = 1;
                if (x + 1 < words.Length && words[x + 1] == word)
                {
                    length = words[x..].IndexOfAnyExcept(word);
                    if (length < 0) length = words.Length - x;
                }
                var i = x * 4;
                blender.SetColor(new Vector4(source[i], source[i + 1], source[i + 2], source[i + 3]) * (1f / 255f));
                blender.BlendFactor(pixels.Slice(i, length * 4), mask.IsEmpty ? default : mask.Slice(x, length), opacity, r.X + x, y);
                x += length;
            }
        }
    }

    // ---- compositing -------------------------------------------------------------------------------------

    /// <summary>
    /// Blends <paramref name="paint"/> into the current surface through a coverage mask whose top-left pixel lies at
    /// (<paramref name="rect"/>.X, <paramref name="rect"/>.Y) in device pixels, rows <paramref name="stride"/> apart.
    /// </summary>
    private void Composite(ReadOnlySpan<byte> coverage, int stride, PixelRect rect, in Paint paint, float opacity)
    {
        var alpha = _alpha * opacity;
        if (alpha <= 0) return;
        var region = rect.Intersect(WriteRegion);
        if (region.IsEmpty) return;
        ref readonly var clip = ref Clip;
        var blender = new RunBlender(paint, alpha);
        for (var y = region.Y; y < region.Bottom; y++)
        {
            var cover = coverage.Slice(((y - rect.Y) * stride) + region.X - rect.X, region.Width);
            var pixels = PixelRow(_surface, region.X, y, region.Width);
            var mask = MaskRow(clip, region.X, y, region.Width);
            for (var x = 0; x < cover.Length;)
            {
                var c = cover[x];
                if (c == 0)
                {
                    // Uncovered pixels are most of an outline's box: a border's whole inside.
                    var skip = cover[x..].IndexOfAnyExcept((byte)0);
                    if (skip < 0) break;
                    x += skip;
                    continue;
                }
                var length = RunBlender.Run(cover[x..], c);
                blender.Blend(pixels.Slice(x * 4, length * 4), mask.IsEmpty ? default : mask.Slice(x, length), c, region.X + x, y);
                x += length;
            }
        }
    }

    /// <summary>
    /// Blends premultiplied RGBA8 pixels (<paramref name="stride"/> bytes per row) whose top-left pixel goes at
    /// <paramref name="rect"/>'s origin, faded by <paramref name="opacity"/>, within the clip and the pixels that may be
    /// written.
    /// </summary>
    private void CompositeColor(ReadOnlySpan<byte> rgba, int stride, PixelRect rect, float opacity)
    {
        var alpha = _alpha * opacity;
        if (alpha <= 0) return;
        var region = rect.Intersect(WriteRegion);
        if (region.IsEmpty) return;
        ref readonly var clip = ref Clip;
        var mask = clip.Mask;
        var surface = _surface;
        for (var y = region.Y; y < region.Bottom; y++)
        {
            var src = ((y - rect.Y) * stride) + ((region.X - rect.X) * 4);
            ref var row = ref Row(surface, region.X, y, region.Width);
            var maskIndex = mask is null ? 0 : clip.MaskIndex(region.X, y);
            for (var x = 0; x < region.Width; x++, src += 4, maskIndex++)
            {
                if (rgba[src + 3] == 0) continue;
                var k = alpha;
                if (mask is not null)
                {
                    var m = mask[maskIndex];
                    if (m == 0) continue;
                    k *= m * (1f / 255f);
                }
                // The target's bytes are B, G, R, A.
                var source = new Vector4(rgba[src + 2], rgba[src + 1], rgba[src], rgba[src + 3]) * (1f / 255f);
                BlendTerm.Blend(ref Unsafe.Add(ref row, x * 4), source, k);
            }
        }
    }

    /// <summary>
    /// The first byte of <paramref name="width"/> pixels of a row of <paramref name="surface"/> from (<paramref name="x"/>,
    /// <paramref name="y"/>), after checking they lie in its buffer: the row's pixels are then reached from it unchecked.
    /// </summary>
    private static ref byte Row(in Surface surface, int x, int y, int width) =>
        ref MemoryMarshal.GetReference(PixelRow(surface, x, y, width));

    /// <summary>The bytes of <paramref name="width"/> pixels of a row of <paramref name="surface"/> from (<paramref name="x"/>, <paramref name="y"/>).</summary>
    private static Span<byte> PixelRow(in Surface surface, int x, int y, int width) =>
        surface.Pixels.AsSpan(surface.Offset(x, y), width * 4);

    /// <summary>The clip mask bytes of <paramref name="width"/> pixels from (<paramref name="x"/>, <paramref name="y"/>); empty when there is no mask.</summary>
    private static ReadOnlySpan<byte> MaskRow(in ClipState clip, int x, int y, int width) =>
        clip.Mask is { } mask ? mask.AsSpan(clip.MaskIndex(x, y), width) : default;

    private static byte ToByte(float v) => (byte)Math.Clamp(v + 0.5f, 0, 255);

    private static void Fill(Surface surface, PixelRect r, Vector4 color)
    {
        // The pixel's four bytes in memory order, as one word.
        ReadOnlySpan<byte> bytes = [ToByte(color.X * 255), ToByte(color.Y * 255), ToByte(color.Z * 255), ToByte(color.W * 255)];
        var pixel = MemoryMarshal.Read<uint>(bytes);
        for (var y = r.Y; y < r.Bottom; y++) MemoryMarshal.Cast<byte, uint>(PixelRow(surface, r.X, y, r.Width)).Fill(pixel);
    }

    /// <summary>Returns the reusable buffer at <paramref name="index"/> of a pool, grown to at least <paramref name="size"/>.</summary>
    private static byte[] Rent(List<byte[]> pool, int index, int size)
    {
        while (pool.Count <= index) pool.Add([]);
        if (pool[index].Length < size) pool[index] = new byte[Math.Max(size, pool[index].Length * 2)];
        return pool[index];
    }

    /// <summary>A grow-only scratch buffer for one coverage mask.</summary>
    private byte[] CoverageBuffer(int size)
    {
        if (_coverage.Length < size) _coverage = new byte[Math.Max(size, _coverage.Length * 2)];
        return _coverage;
    }

    /// <summary>Pixels being drawn into: the target, or an opacity layer. Bounds are in device pixels.</summary>
    private readonly struct Surface(byte[] pixels, PixelRect bounds, int stride)
    {
        public readonly byte[] Pixels = pixels;
        public readonly PixelRect Bounds = bounds;
        public readonly int Stride = stride;

        public int Offset(int x, int y) => ((y - Bounds.Y) * Stride) + ((x - Bounds.X) * 4);
    }

    /// <summary>
    /// The clip in effect. <see cref="Window"/> bounds everything drawn, and is also where shapes are rasterized, so it
    /// must not depend on damage. <see cref="Mask"/>, when present, holds anti-aliased coverage over
    /// <see cref="MaskRect"/>, which contains the window.
    /// </summary>
    private readonly struct ClipState(PixelRect window, byte[]? mask, PixelRect maskRect)
    {
        public readonly PixelRect Window = window;
        public readonly byte[]? Mask = mask;
        public readonly PixelRect MaskRect = maskRect;

        public int MaskIndex(int x, int y) => ((y - MaskRect.Y) * MaskRect.Width) + x - MaskRect.X;
    }

    private readonly struct GroupState(bool layer, float savedAlpha, float opacity, Surface savedSurface)
    {
        public readonly bool Layer = layer;
        public readonly float SavedAlpha = savedAlpha;
        public readonly float Opacity = opacity;
        public readonly Surface SavedSurface = savedSurface;
    }

    /// <summary>A path mask too large for the atlas, cached under its <see cref="PathMaskKey"/>.</summary>
    private sealed class LargeMask(byte[] pixels, int width, int height, int offsetX, int offsetY)
    {
        public byte[] Pixels { get; } = pixels;
        public int Width { get; } = width;
        public int Height { get; } = height;
        public int OffsetX { get; } = offsetX;
        public int OffsetY { get; } = offsetY;
    }
}
