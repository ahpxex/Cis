using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Path = Cis.Graphics.Path;

namespace Cis.Rendering;

/// <summary>
/// Recording: walks the scene exactly as the CPU reference does (same transforms, clip windows, layer bounds and
/// mask routes) and turns each primitive into a <see cref="GpuInstance"/> covering the device pixels it may write.
/// </summary>
internal sealed partial class GpuRenderer
{
    /// <summary>Maximum distance, in device pixels, between a curve and the segments that approximate it.</summary>
    private const float Tolerance = 0.1f;

    private const float Sqrt2 = 1.41421356f;

    /// <summary>Memory budget of path masks too large for the atlas, in bytes.</summary>
    private const long LargeMaskBudget = 64L << 20;

    /// <summary>Memory budget of uploaded bitmaps, in bytes.</summary>
    private const long BitmapBudget = 256L << 20;

    /// <summary>
    /// Memory budget of the textures kept for video surfaces, with their upload buffers (a texture and one buffer per
    /// frame in flight, each a frame's size), in bytes.
    /// </summary>
    private const long VideoBudget = 256L << 20;

    /// <summary>How many frames a video surface's texture is kept without being drawn (see <see cref="RetireIdleVideo"/>).</summary>
    internal const int VideoIdleFrames = 120;

    private readonly MaskCache _masks;
    private readonly ColorGlyphCache _colors;
    private readonly LruCache<PathMaskKey, MaskTexture> _largeMasks;
    // By Bitmap.TextureKey: a pool buffer's frames share one texture, written again with each frame's pixels.
    private readonly LruCache<int, CachedBitmap> _bitmaps;
    private readonly LruCache<int, VideoTexture> _videoTextures;
    // Bytes on the device of the video textures the cache holds, with their upload buffers where the device counts them.
    private long _videoGpuBytes;
    private readonly List<nint> _retired = [];
    private readonly List<nint> _atlasTextures = [];
    private readonly List<nint> _colorAtlasTextures = [];
    private readonly List<LayerPage> _layerPages = [];
    private readonly List<(int Page, PixelRect Region)> _dirtyRegions = [];
    private readonly CoverageRasterizer _rasterizer = new();
    private readonly RasterizerSink _sink = new();
    private TransientMasks? _transientMasks;
    private TransientMasks? _transientImages;
    private byte[] _coverage = new byte[64 * 64];
    private byte[] _colorScratch = [];

    // Recorded since the last flush, with the upload buffers of their own they copy from.
    private readonly List<GpuUpload> _uploads = [];
    private readonly List<nint> _uploadBuffers = [];
    // Upload buffers dropped with their video texture, given up with the textures retired.
    private readonly List<nint> _retiredBuffers = [];
    private byte[] _staging = new byte[MinStaging];
    private int _stagingLength;
    // The most staged at once since the staging array was last trimmed, and the frames since.
    private int _stagingPeak;
    private int _stagingFrames;
    private GpuInstance[] _instances = new GpuInstance[256];
    private int _instanceCount;
    private Batch[] _batches = new Batch[64];
    private int _batchCount;
    private Pass[] _passes = new Pass[8];
    private int _passCount;
    private int _currentPass = -1;

    // Per-frame state. The stacks are arrays that only grow, so frames reuse them.
    private GpuClip[] _clips = new GpuClip[16];
    private int _clipCount;
    private PixelRect _damage;
    private Surface _surface;
    private Matrix3x2[] _transforms = new Matrix3x2[16];
    private int _transformDepth;
    private ClipState[] _clipStack = new ClipState[16];
    private int _clipDepth;
    private GroupState[] _groups = new GroupState[8];
    private int _groupDepth;
    private int _layerDepth;
    private float _alpha;
    private long _instancesThisFrame;
    // What the frame asked of the GPU so far.
    private FrameWork _work;

    private TransientMasks Transient => _transientMasks ??= new TransientMasks(_backend, GpuFormat.R8);

    /// <summary>Space for color glyph images rendered for one draw.</summary>
    private TransientMasks TransientImages => _transientImages ??= new TransientMasks(_backend, GpuFormat.Rgba8);

    private void BeginFrame(PixelRect bounds, PixelRect damage, float scale)
    {
        _damage = damage;
        _clipCount = 0;
        _transformDepth = 0;
        PushTransform(Matrix3x2.CreateScale(scale));
        _clipDepth = 0;
        PushClipState(new ClipState(bounds, -1));
        _groupDepth = 0;
        _layerDepth = 0;
        _alpha = 1;
        _instancesThisFrame = 0;
        foreach (var page in _layerPages) page.Reset();
        SetSurface(new Surface(_frameTexture, bounds, default, FrameLevel, null, _width, _height));
    }

    private Matrix3x2 Transform => _transforms[_transformDepth - 1];

    private ref readonly ClipState Clip => ref _clipStack[_clipDepth - 1];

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

    private bool IsVisible(Rect localBounds, in Matrix3x2 transform) =>
        PixelRect.Enclosing(localBounds.TransformBounds(transform)).Inflate(1).Intersects(WriteRegion);

    private void PushTransform(Matrix3x2 transform)
    {
        if (_transformDepth == _transforms.Length) Array.Resize(ref _transforms, _transforms.Length * 2);
        _transforms[_transformDepth++] = transform;
    }

    private void PushClipState(ClipState state)
    {
        if (_clipDepth == _clipStack.Length) Array.Resize(ref _clipStack, _clipStack.Length * 2);
        _clipStack[_clipDepth++] = state;
    }

    // ---- clips -------------------------------------------------------------------------------------------

    private void PushClip(in SceneOp op)
    {
        var parent = Clip;
        var transform = Transform;
        var device = op.Rect.TransformBounds(transform);
        if (transform.M12 == 0 && transform.M21 == 0 && op.Radius.IsZero && IsWholePixels(device))
        {
            // Edges on pixel boundaries: the clip is exactly these pixels and needs no coverage. Round rather than
            // enclose, as the reference does, so an edge at 9.9995 does not let column 9 in.
            int left = (int)MathF.Round(device.Left), top = (int)MathF.Round(device.Top);
            var pixels = new PixelRect(left, top, (int)MathF.Round(device.Right) - left, (int)MathF.Round(device.Bottom) - top);
            PushClipState(new ClipState(pixels.Intersect(parent.Window), parent.Node));
            return;
        }
        var window = PixelRect.Enclosing(device).Intersect(parent.Window);
        if (window.IsEmpty || !Matrix3x2.Invert(transform, out var inverse))
        {
            PushClipState(new ClipState(default, parent.Node));
            return;
        }
        if (_clipCount == _clips.Length) Array.Resize(ref _clips, _clips.Length * 2);
        var radius = op.Radius.ClampTo(op.Rect.Size);
        _clips[_clipCount] = new GpuClip
        {
            Inverse = new Vector4(inverse.M11, inverse.M12, inverse.M21, inverse.M22),
            InverseTranslation = new Vector2(inverse.M31, inverse.M32),
            Parent = parent.Node,
            Rect = Edges(op.Rect),
            Radii = Radii(radius),
        };
        PushClipState(new ClipState(window, _clipCount++));
    }

    private static bool IsWholePixels(Rect r)
    {
        static bool Whole(float v) => MathF.Abs(v - MathF.Round(v)) <= 1e-3f;
        return Whole(r.Left) && Whole(r.Top) && Whole(r.Right) && Whole(r.Bottom);
    }

    // ---- opacity groups ----------------------------------------------------------------------------------

    private void PushOpacity(in SceneOp op, in Matrix3x2 listTransform)
    {
        if (_groupDepth == _groups.Length) Array.Resize(ref _groups, _groups.Length * 2);
        if (!op.RequiresLayer)
        {
            // Opaque, or a single primitive whose parts do not overlap: fading each pixel is the same as a layer.
            _groups[_groupDepth++] = new GroupState(false, _alpha, op.Value, default, 0);
            _alpha *= op.Value;
            return;
        }

        // Content is rasterized against the group's bounds, not the damage, so it comes out the same in partial
        // redraws; the layer's pixels only need to cover what may be written.
        var window = PixelRect.Enclosing(op.Rect.TransformBounds(listTransform)).Inflate(1).Intersect(Clip.Window);
        var rect = window.Intersect(_surface.Bounds).Intersect(_damage);
        var level = ++_layerDepth;
        _groups[_groupDepth++] = new GroupState(true, _alpha, op.Value, _surface, _instancesThisFrame);
        if (rect.IsEmpty)
        {
            // Nothing inside can be written; draws find an empty write region.
            SetSurface(new Surface(0, rect, default, level, null, 0, 0));
        }
        else
        {
            var page = AllocateLayer(level, rect.Width, rect.Height, out var x, out var y);
            SetSurface(new Surface(page.Texture, rect, new Int2(x - rect.X, y - rect.Y), level, page, page.Width, page.Height));
        }
        // The parent's clip applies once, when the layer is composited, not to the content as well.
        PushClipState(new ClipState(window, -1));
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
        SetSurface(group.SavedSurface);
        var opacity = group.Opacity * _alpha;
        // A layer nothing was drawn into is transparent: compositing it changes nothing.
        if (opacity <= 0 || _instancesThisFrame == group.InstanceMark) return;
        var quad = layer.Bounds.Intersect(WriteRegion);
        if (quad.IsEmpty) return;
        var instance = new GpuInstance { Opacity = opacity, Clip = Clip.Node, Tex = new Int4(-layer.Offset.X, -layer.Offset.Y, 0, 0) };
        instance.SetKind(CoverageKind.Full, PaintKind.Texture);
        Add(ref instance, quad, layer.Texture);
    }

    // ---- shapes ------------------------------------------------------------------------------------------

    private void DrawShape(in SceneOp op)
    {
        var transform = Transform;
        var instance = new GpuInstance();
        if (!TrySetPaint(op.Brush, transform, ref instance, out var paint)) return;
        Rect bounds;
        switch (op.Kind)
        {
            case SceneOpKind.FillRect:
                bounds = op.Rect;
                instance.SetKind(CoverageKind.Shape, paint);
                instance.Shape0 = Edges(op.Rect);
                instance.Shape1 = Radii(op.Radius.ClampTo(op.Rect.Size));
                break;
            case SceneOpKind.StrokeRect:
                {
                    // The band between the rectangle and the one inset by the width (see Outlines.AddBorder).
                    bounds = op.Rect;
                    var outer = op.Radius.ClampTo(op.Rect.Size);
                    var inset = new Thickness(op.Value);
                    var inner = op.Rect.Deflate(inset);
                    instance.SetKind(CoverageKind.Border, paint);
                    instance.Shape0 = Edges(op.Rect);
                    instance.Shape1 = Radii(outer);
                    if (!inner.IsEmpty)
                    {
                        instance.Shape2 = Edges(inner);
                        instance.Shape3 = Radii(outer.Deflate(inset).ClampTo(inner.Size));
                    }
                    break;
                }
            case SceneOpKind.Arc:
                {
                    // The band between two circles, cut at the ends by the lines across it there and capped past them
                    // (see Outlines.AddArc); worked out from these numbers in the shader.
                    var half = MathF.Min(op.Value / 2, op.Rect.Width / 2);
                    if (!(half > 0)) return;
                    var sweep = op.ArcSweep;
                    if (sweep == 0 && op.Stroke.Cap == LineCap.Butt) return;
                    var center = op.Rect.Center;
                    instance.SetKind(CoverageKind.Arc, paint);
                    instance.Shape0 = new Vector4(center.X, center.Y, op.Rect.Width / 2, half);
                    instance.Shape1 = new Vector4(op.ArcStart, sweep, (float)op.Stroke.Cap, 0);
                    bounds = op.Rect.Inflate(half * Sqrt2);
                    break;
                }
            default:
                {
                    // A line is a rectangle along it (see Outlines.AddLine), rounded into a capsule for round caps.
                    var from = op.Rect.TopLeft;
                    var to = op.LineEnd;
                    var half = op.Value / 2;
                    if (!(half > 0)) return;
                    var delta = to - from;
                    var length = delta.Length;
                    var cap = op.Stroke.Cap;
                    Point direction;
                    if (length > 1e-6f)
                    {
                        direction = delta / length;
                    }
                    else
                    {
                        if (cap == LineCap.Butt) return;
                        direction = new Point(1, 0);
                        length = 0;
                    }
                    var extend = cap == LineCap.Butt ? 0 : half;
                    instance.SetKind(CoverageKind.Line, paint);
                    instance.Shape0 = new Vector4(-extend, -half, length + extend, half);
                    instance.Shape1 = cap == LineCap.Round ? new Vector4(half) : default;
                    instance.Shape2 = new Vector4(from.X, from.Y, direction.X, direction.Y);
                    // A square cap's corners lie sqrt(2) half-widths from the endpoint.
                    bounds = Rect.FromPoints(from, to).Inflate(op.Value * 0.5f * Sqrt2);
                    break;
                }
        }
        instance.Opacity = _alpha;
        AddClipped(ref instance, PixelRect.Enclosing(bounds.TransformBounds(transform)), 0);
    }

    /// <summary>
    /// A Gaussian blur (standard deviation half the blur radius) of the shape grown by the spread, drawn within three
    /// standard deviations, as the reference does. The blur is evaluated in the shape's own space, which matches the
    /// reference's per-axis device blur for any rotation with uniform scale and any axis-aligned scale. A shadow
    /// <see cref="SceneOp.OutsideOnly"/> is multiplied by one minus the box's coverage, each rounded to a byte as there;
    /// pixels the box covers whole get nothing, so under an axis-aligned transform they are left out of the quads
    /// drawn (<see cref="CoveredInterior"/>) and the shader is not run on them.
    /// </summary>
    private void DrawBoxShadow(in SceneOp op)
    {
        var shape = op.Rect.Offset(op.Offset).Inflate(op.Spread);
        if (shape.IsEmpty) return;
        var transform = Transform;
        var instance = new GpuInstance();
        if (!TrySetPaint(op.Brush, transform, ref instance, out var paint)) return;

        // Corners grow and shrink with the spread, as in CSS; square corners stay square.
        var r = op.Radius;
        var spread = op.Spread;
        var radius = new CornerRadius(Spread(r.TopLeft, spread), Spread(r.TopRight, spread), Spread(r.BottomRight, spread), Spread(r.BottomLeft, spread));
        var sigma = op.Value * 0.5f;
        var sigmaX = sigma * MathF.Sqrt((transform.M11 * transform.M11) + (transform.M21 * transform.M21));
        var sigmaY = sigma * MathF.Sqrt((transform.M12 * transform.M12) + (transform.M22 * transform.M22));
        var reachX = Reach(sigmaX);
        var reachY = Reach(sigmaY);

        instance.Shape0 = Edges(shape);
        instance.Shape1 = Radii(radius.ClampTo(shape.Size));
        if (op.OutsideOnly)
        {
            // Whether it blurs is decided here, by the reference's threshold, and not again by the shader.
            instance.SetKind(CoverageKind.ShadowOutside, paint);
            instance.Shape2 = new Vector4(reachX > 0 || reachY > 0 ? sigma : 0, op.Offset.X, op.Offset.Y, op.Spread);
            instance.Shape3 = Radii(op.Radius);
        }
        else if (reachX > 0 || reachY > 0)
        {
            instance.SetKind(CoverageKind.Shadow, paint);
            instance.Shape2 = new Vector4(sigma, 0, 0, 0);
        }
        else
        {
            instance.SetKind(CoverageKind.Shape, paint);
        }
        instance.Opacity = _alpha;
        var device = PixelRect.Enclosing(shape.TransformBounds(transform));
        var quad = new PixelRect(device.X - reachX, device.Y - reachY, device.Width + (2 * reachX), device.Height + (2 * reachY));
        if (!op.OutsideOnly || !SkipsCoveredShadowInterior || !CoveredInterior(op.Rect, op.Radius, transform, out var across, out var down))
        {
            AddClipped(ref instance, quad, 0);
            return;
        }
        // The quad less the two bands, in at most eight pieces: the parts of it outside the band across, then the parts
        // of those outside the band down.
        Span<PixelRect> pieces = stackalloc PixelRect[4];
        Span<PixelRect> parts = stackalloc PixelRect[4];
        var count = Subtract(quad, across, pieces);
        for (var i = 0; i < count; i++)
        {
            var partCount = Subtract(pieces[i], down, parts);
            for (var j = 0; j < partCount; j++) AddClipped(ref instance, parts[j], 0);
        }

        static float Spread(float corner, float spread) => corner > 0 ? MathF.Max(0, corner + spread) : 0;

        // Three standard deviations, in whole pixels; a negligible blur is none.
        static int Reach(float sigma) => sigma > 0.01f ? (int)MathF.Ceiling(3 * sigma) : 0;
    }

    /// <summary>For tests: whether outside-only shadows leave out the pixels their box covers whole (the default).</summary>
    internal bool SkipsCoveredShadowInterior { get; set; } = true;

    /// <summary>What the last frame asked of the GPU (nothing when it had nothing to draw), for tests and budgets.</summary>
    internal FrameWork LastFrameWork => _work;

    /// <summary>
    /// Device pixels that <paramref name="box"/> with corners <paramref name="radius"/> covers whole under an
    /// axis-aligned <paramref name="transform"/>, as two bands: across, the box's whole width between its corners' rows,
    /// and down, its whole height between their columns. Every radius is taken as the largest, so the bands hold for a
    /// transform that flips or turns the box a quarter. A pixel wholly inside a band has a box coverage of exactly one in
    /// the shader (<c>rounded_rect</c>): inside both slabs, and on the near side of every corner's center.
    /// </summary>
    /// <returns>False when the transform is not axis-aligned or the bands are empty.</returns>
    private static bool CoveredInterior(Rect box, CornerRadius radius, in Matrix3x2 transform, out PixelRect across, out PixelRect down)
    {
        across = down = default;
        var straight = transform.M12 == 0 && transform.M21 == 0;
        var turned = transform.M11 == 0 && transform.M22 == 0;
        if (!straight && !turned) return false;
        var bounds = box.TransformBounds(transform);
        var r = MathF.Max(MathF.Max(radius.TopLeft, radius.TopRight), MathF.Max(radius.BottomRight, radius.BottomLeft));
        var rx = r * MathF.Sqrt((transform.M11 * transform.M11) + (transform.M21 * transform.M21));
        var ry = r * MathF.Sqrt((transform.M12 * transform.M12) + (transform.M22 * transform.M22));
        across = Inside(bounds.Left, bounds.Top + ry, bounds.Right, bounds.Bottom - ry);
        down = Inside(bounds.Left + rx, bounds.Top, bounds.Right - rx, bounds.Bottom);
        return !across.IsEmpty || !down.IsEmpty;

        static PixelRect Inside(float left, float top, float right, float bottom)
        {
            if (!(right - left >= 1 && bottom - top >= 1)) return default;
            int x0 = (int)MathF.Ceiling(left), y0 = (int)MathF.Ceiling(top), x1 = (int)MathF.Floor(right), y1 = (int)MathF.Floor(bottom);
            return x1 > x0 && y1 > y0 ? new PixelRect(x0, y0, x1 - x0, y1 - y0) : default;
        }
    }

    /// <summary>Writes the parts of <paramref name="r"/> outside <paramref name="hole"/>, at most four, and returns how many.</summary>
    private static int Subtract(PixelRect r, PixelRect hole, Span<PixelRect> parts)
    {
        if (r.IsEmpty) return 0;
        var inside = r.Intersect(hole);
        if (inside.IsEmpty)
        {
            parts[0] = r;
            return 1;
        }
        var count = 0;
        if (inside.Y > r.Y) parts[count++] = new PixelRect(r.X, r.Y, r.Width, inside.Y - r.Y);
        if (inside.Bottom < r.Bottom) parts[count++] = new PixelRect(r.X, inside.Bottom, r.Width, r.Bottom - inside.Bottom);
        if (inside.X > r.X) parts[count++] = new PixelRect(r.X, inside.Y, inside.X - r.X, inside.Height);
        if (inside.Right < r.Right) parts[count++] = new PixelRect(inside.Right, inside.Y, r.Right - inside.Right, inside.Height);
        return count;
    }

    private void DrawBitmap(in SceneOp op)
    {
        var bitmap = (Bitmap)op.Payload!;
        DrawImage(op, bitmap.Width, bitmap.Height, bitmap, null);
    }

    /// <summary>
    /// A video frame, sampled as a bitmap is from the texture kept for its surface (a BGRA texture, which the GPU samples
    /// as RGBA, so the bitmap's shader path serves it).
    /// </summary>
    private void DrawVideoFrame(in SceneOp op)
    {
        var frame = (VideoFrame)op.Payload!;
        DrawImage(op, frame.Width, frame.Height, null, frame);
    }

    /// <summary>Draws a bitmap or a video frame (whichever is given) of <paramref name="width"/> x <paramref name="height"/> pixels.</summary>
    private void DrawImage(in SceneOp op, int width, int height, Bitmap? bitmap, VideoFrame? frame)
    {
        var transform = Transform;
        var destination = op.Rect;
        var source = op.SourceRect;
        if (destination.IsEmpty || source.IsEmpty || !Matrix3x2.Invert(transform, out var inverse)) return;
        var instance = new GpuInstance();
        instance.SetInverse(inverse);
        instance.SetKind(CoverageKind.Shape, PaintKind.Bitmap);
        instance.Shape0 = Edges(destination);
        instance.Paint0 = new Vector4(destination.X, destination.Y, destination.Width, destination.Height);
        instance.Paint1 = new Vector4(source.X, source.Y, source.Width, source.Height);
        // Texels the source rectangle touches; sampling clamps to them so neighbors do not bleed in.
        instance.Tex = new Int4(
            Math.Max(0, (int)MathF.Floor(source.Left)), Math.Min(width - 1, (int)MathF.Ceiling(source.Right) - 1),
            Math.Max(0, (int)MathF.Floor(source.Top)), Math.Min(height - 1, (int)MathF.Ceiling(source.Bottom) - 1));
        instance.Opacity = _alpha * op.Value;
        var quad = PixelRect.Enclosing(destination.TransformBounds(transform)).Intersect(WriteRegion);
        if (quad.IsEmpty || instance.Opacity <= 0) return;
        Add(ref instance, quad, bitmap is not null ? BitmapTexture(bitmap) : VideoTextureFor(frame!));
    }

    // ---- paths and text ----------------------------------------------------------------------------------

    private void DrawPath(in SceneOp op)
    {
        var path = (Path)op.Payload!;
        StrokeStyle? stroke = op.Kind == SceneOpKind.StrokePath ? op.Stroke : null;
        var transform = Transform;
        var instance = new GpuInstance();
        if (!IsVisible(op.Rect, transform) || !TrySetPaint(op.Brush, transform, ref instance, out var paint)) return;
        instance.SetKind(CoverageKind.Mask, paint);
        instance.Opacity = _alpha;

        // Masks are cached for the fractional part of the translation, so moving a path by whole pixels reuses them.
        var fraction = MaskCache.SplitTranslation(transform, out var x, out var y);
        var key = new PathMaskKey(path, fraction, stroke);
        var fits = _masks.FitsInAtlas(path, fraction, stroke);
        if (fits && _masks.Keeps(key))
        {
            if (!_masks.TryGetPath(key, out var entry))
            {
                // No room: encode what uses the atlas so far, then make some.
                MakeRoomInAtlas();
                if (!_masks.TryGetPath(key, out entry)) return;
            }
            AddAtlasMask(ref instance, entry, x, y);
            return;
        }
        if (fits || !_largeMasks.TryGet(key, out var large))
        {
            if (!_masks.TryRasterizeWhole(key, out var image))
            {
                // Too large to cache: rasterize the part inside the clip, at the exact transform, whenever it is drawn.
                var clipped = _masks.RasterizeClipped(path, transform, stroke, Clip.Window);
                if (!clipped.IsEmpty)
                    AddTransientMask(ref instance, clipped.Pixels, clipped.Width, new PixelRect(clipped.OffsetX, clipped.OffsetY, clipped.Width, clipped.Height));
                return;
            }
            if (image.IsEmpty) return;
            if (fits || !_masks.Keeps(key))
            {
                // Drawn once (a path turning every frame draws a new mask every frame): not kept, with the pixels it
                // would have if it were.
                AddTransientMask(ref instance, image.Pixels, image.Width, new PixelRect(x + image.OffsetX, y + image.OffsetY, image.Width, image.Height));
                return;
            }
            var texture = _backend.CreateTexture(GpuFormat.R8, image.Width, image.Height, renderTarget: false);
            Stage(texture, new PixelRect(0, 0, image.Width, image.Height), image.Pixels, image.Width);
            large = new MaskTexture(texture, image.Width, image.Height, image.OffsetX, image.OffsetY);
            if (!_largeMasks.Add(key, large, (long)image.Width * image.Height)) _retired.Add(texture);
        }
        var rect = new PixelRect(x + large.OffsetX, y + large.OffsetY, large.Width, large.Height);
        instance.Tex = new Int4(rect.X, rect.Y, 0, 0);
        AddClipped(ref instance, rect, large.Texture);
    }

    /// <summary>
    /// Draws a glyph run: outline glyphs filled with the brush, then color glyphs in their own colors, as the CPU
    /// reference does (which also keeps the run to two texture batches). A color glyph takes the brush's color at its
    /// origin: its foreground parts in that color, all of it faded by that color's alpha.
    /// </summary>
    private void DrawGlyphRun(in SceneOp op)
    {
        var run = (GlyphRun)op.Payload!;
        var transform = Transform;
        var instance = new GpuInstance();
        if (!IsVisible(run.Bounds.Offset(op.Offset), transform) || !TrySetPaint(op.Brush, transform, ref instance, out var paint)) return;
        instance.SetKind(CoverageKind.Mask, paint);
        instance.Opacity = _alpha;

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
                    MakeRoomInAtlas();
                    if (!_masks.TryGetGlyph(face, glyph.GlyphId, pixelSize, bin, out entry)) continue;
                }
                AddAtlasMask(ref instance, entry, x, y);
                continue;
            }
            // Rotated, skewed or huge: rasterize the outline at the exact transform, as the reference does.
            var window = PixelRect.Enclosing(ink.TransformBounds(glyphTransform)).Intersect(Clip.Window);
            if (!window.Intersects(WriteRegion)) continue;
            _rasterizer.Reset(window.Width, window.Height);
            _sink.Begin(_rasterizer, glyphTransform * Matrix3x2.CreateTranslation(-window.X, -window.Y), Tolerance);
            face.TryGetGlyphOutline(glyph.GlyphId, _sink);
            _sink.End();
            var size = window.Width * window.Height;
            if (_coverage.Length < size) _coverage = new byte[Math.Max(size, _coverage.Length * 2)];
            _rasterizer.Resolve(_coverage, window.Width, FillRule.NonZero);
            AddTransientMask(ref instance, _coverage, window.Width, window);
        }
        if (hasColor) DrawColorGlyphs(op, run, transform, snap, pixelSize);
    }

    private void DrawColorGlyphs(in SceneOp op, GlyphRun run, Matrix3x2 transform, bool snap, float pixelSize)
    {
        var face = run.Typeface;
        var unitScale = run.FontSize / face.UnitsPerEm;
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
            // The image's premultiplied pixels, read one for one from the bound texture.
            var instance = new GpuInstance { Opacity = _alpha * opacity };
            instance.SetKind(CoverageKind.Full, PaintKind.Texture);

            if (snap && _colors.FitsInAtlas(face, glyph.GlyphId, pixelSize))
            {
                ColorGlyphCache.SnapGlyphOrigin(origin.Transform(transform), out var x, out var y);
                if (!_colors.TryGetGlyph(face, glyph.GlyphId, pixelSize, foreground, out var entry))
                {
                    MakeRoomInColorAtlas();
                    if (!_colors.TryGetGlyph(face, glyph.GlyphId, pixelSize, foreground, out entry)) continue;
                }
                if (entry.IsEmpty) continue;
                var rect = new PixelRect(x + entry.OffsetX, y + entry.OffsetY, entry.Rect.Width, entry.Rect.Height);
                // The texture holds device pixel p at p - Tex.XY: the glyph's place in the atlas.
                instance.Tex = new Int4(rect.X - entry.Rect.X, rect.Y - entry.Rect.Y, 0, 0);
                AddClipped(ref instance, rect, ColorAtlasTexture(entry.Page));
                continue;
            }
            // Rotated, skewed or larger than a page: render the part inside the clip at the exact transform, in tiles
            // laid from the clipped glyph's corner (never from the damage), as the CPU reference does.
            var window = PixelRect.Enclosing(ink.TransformBounds(glyphTransform)).Intersect(Clip.Window);
            for (var ty = window.Y; ty < window.Bottom; ty += ColorGlyphCache.TileSize)
            {
                for (var tx = window.X; tx < window.Right; tx += ColorGlyphCache.TileSize)
                {
                    var tile = new PixelRect(tx, ty, Math.Min(ColorGlyphCache.TileSize, window.Right - tx), Math.Min(ColorGlyphCache.TileSize, window.Bottom - ty));
                    var quad = tile.Intersect(WriteRegion);
                    if (quad.IsEmpty) continue;
                    var size = tile.Width * tile.Height * 4;
                    if (_colorScratch.Length < size) _colorScratch = new byte[Math.Max(size, _colorScratch.Length * 2)];
                    _colors.RenderRegion(face, glyph.GlyphId, glyphTransform, foreground, tile, _colorScratch);
                    var texture = TransientImages.Allocate(quad.Width, quad.Height, out var sx, out var sy);
                    var stride = tile.Width * 4;
                    Stage(texture, new PixelRect(sx, sy, quad.Width, quad.Height), _colorScratch.AsSpan(((quad.Y - tile.Y) * stride) + ((quad.X - tile.X) * 4)), stride, 4);
                    instance.Tex = new Int4(quad.X - sx, quad.Y - sy, 0, 0);
                    Add(ref instance, quad, texture);
                }
            }
        }
    }

    /// <summary>
    /// Encodes everything recorded so far, uploading the atlas masks it uses and drawing from them before any page is
    /// cleared, then has the mask cache make room (evicting a page).
    /// </summary>
    private void MakeRoomInAtlas()
    {
        Flush();
        _masks.MakeRoom();
    }

    /// <summary>Encodes everything recorded so far, then has the color glyph cache make room (evicting a page).</summary>
    private void MakeRoomInColorAtlas()
    {
        Flush();
        _colors.MakeRoom();
    }

    private void AddAtlasMask(ref GpuInstance instance, MaskEntry entry, int x, int y)
    {
        if (entry.IsEmpty) return;
        var rect = new PixelRect(x + entry.OffsetX, y + entry.OffsetY, entry.Rect.Width, entry.Rect.Height);
        instance.Tex = new Int4(rect.X, rect.Y, entry.Rect.X, entry.Rect.Y);
        AddClipped(ref instance, rect, AtlasTexture(entry.Page));
    }

    /// <summary>
    /// Draws a mask rasterized for this draw only (top-left pixel at <paramref name="rect"/>'s origin), uploading the
    /// part that may be written.
    /// </summary>
    private void AddTransientMask(ref GpuInstance instance, ReadOnlySpan<byte> mask, int stride, PixelRect rect)
    {
        var quad = rect.Intersect(WriteRegion);
        if (quad.IsEmpty || instance.Opacity <= 0) return;
        var texture = Transient.Allocate(quad.Width, quad.Height, out var tx, out var ty);
        Stage(texture, new PixelRect(tx, ty, quad.Width, quad.Height), mask[(((quad.Y - rect.Y) * stride) + quad.X - rect.X)..], stride);
        instance.Tex = new Int4(quad.X, quad.Y, tx, ty);
        Add(ref instance, quad, texture);
    }

    // ---- paint -------------------------------------------------------------------------------------------

    /// <summary>
    /// Sets the instance's device-to-local transform and the paint of <paramref name="brush"/>, computed as the
    /// reference computes it. False when the transform is degenerate (nothing to draw).
    /// </summary>
    private static bool TrySetPaint(in Brush brush, in Matrix3x2 transform, ref GpuInstance instance, out PaintKind kind)
    {
        kind = PaintKind.Solid;
        if (!Matrix3x2.Invert(transform, out var inverse)) return false;
        instance.SetInverse(inverse);
        var c0 = Premultiply(brush.Color0);
        var c1 = Premultiply(brush.Color1);
        instance.Color0 = c0;
        switch (brush.Kind)
        {
            case BrushKind.LinearGradient:
                {
                    var d = brush.Point1 - brush.Point0;
                    var lengthSquared = d.LengthSquared;
                    if (lengthSquared <= 1e-12f)
                    {
                        // A gradient with no length shows its end color, as in CSS.
                        instance.Color0 = c1;
                        return true;
                    }
                    // t = dot(local - p0, d) / |d|^2 with local = device * inverse, as an affine function of device.
                    var a = ((inverse.M11 * d.X) + (inverse.M12 * d.Y)) / lengthSquared;
                    var b = ((inverse.M21 * d.X) + (inverse.M22 * d.Y)) / lengthSquared;
                    var c = (((inverse.M31 - brush.Point0.X) * d.X) + ((inverse.M32 - brush.Point0.Y) * d.Y)) / lengthSquared;
                    instance.Color1 = c1;
                    instance.Paint0 = new Vector4(a, b, c, 0);
                    kind = PaintKind.Linear;
                    return true;
                }
            case BrushKind.RadialGradient:
                if (brush.Radius <= 1e-6f)
                {
                    instance.Color0 = c1;
                    return true;
                }
                instance.Color1 = c1;
                instance.Paint0 = new Vector4(brush.Point0.X, brush.Point0.Y, brush.Radius, 0);
                kind = PaintKind.Radial;
                return true;
            default:
                return true;
        }
    }

    /// <summary>A straight-alpha sRGB color as premultiplied R, G, B, A in [0, 1].</summary>
    private static Vector4 Premultiply(Color color)
    {
        var a = Math.Clamp(color.A, 0, 1);
        return new Vector4(Math.Clamp(color.R, 0, 1) * a, Math.Clamp(color.G, 0, 1) * a, Math.Clamp(color.B, 0, 1) * a, a);
    }

    private static Vector4 Edges(Rect r) => new(r.Left, r.Top, r.Right, r.Bottom);

    private static Vector4 Radii(CornerRadius r) => new(r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft);

    // ---- recording ---------------------------------------------------------------------------------------

    private void AddBackground(PixelRect region, Color color)
    {
        var instance = new GpuInstance { Color0 = Premultiply(color), Opacity = 1, Clip = -1 };
        instance.SetKind(CoverageKind.Full, PaintKind.Solid);
        Add(ref instance, region, 0, replace: true);
    }

    /// <summary>Copies <paramref name="source"/>, a texture of the frame's size, over <paramref name="region"/>.</summary>
    private void AddCopy(PixelRect region, nint source)
    {
        var instance = new GpuInstance { Opacity = 1, Clip = -1 };
        instance.SetKind(CoverageKind.Full, PaintKind.Texture);
        Add(ref instance, region, source, replace: true);
    }

    /// <summary>Adds an instance covering <paramref name="rect"/> within the pixels that may be written, in the current clip.</summary>
    private void AddClipped(ref GpuInstance instance, PixelRect rect, nint texture)
    {
        var quad = rect.Intersect(WriteRegion);
        if (quad.IsEmpty || instance.Opacity <= 0) return;
        Add(ref instance, quad, texture);
    }

    private void Add(ref GpuInstance instance, PixelRect quad, nint texture, bool replace = false)
    {
        if (!replace) instance.Clip = Clip.Node;
        instance.Bounds = new Int4(quad.X, quad.Y, quad.Right, quad.Bottom);
        instance.Offset = _surface.Offset;
        if (_currentPass < 0) _currentPass = PassFor(_surface);
        if (_instanceCount == _instances.Length) Array.Resize(ref _instances, _instances.Length * 2);
        _instances[_instanceCount] = instance;
        _instancesThisFrame++;
        _work = _work with { Instances = _work.Instances + 1, PixelsShaded = _work.PixelsShaded + ((long)quad.Width * quad.Height) };

        // Extend the pass's last batch when it ends here, the pipeline matches and the textures do not conflict.
        ref var pass = ref _passes[_currentPass];
        if (pass.LastBatch >= 0)
        {
            ref var last = ref _batches[pass.LastBatch];
            if (last.Start + last.Count == _instanceCount && last.Replace == replace && (texture == 0 || last.Texture == 0 || last.Texture == texture))
            {
                if (last.Texture == 0) last.Texture = texture;
                last.Count++;
                _instanceCount++;
                return;
            }
        }
        if (_batchCount == _batches.Length) Array.Resize(ref _batches, _batches.Length * 2);
        pass.LastBatch = _batchCount;
        _batches[_batchCount++] = new Batch(_currentPass, _instanceCount, 1, texture, replace);
        _instanceCount++;
    }

    /// <summary>The pass drawing into <paramref name="surface"/>'s texture in this flush, started on first use.</summary>
    private int PassFor(in Surface surface)
    {
        for (var i = 0; i < _passCount; i++)
        {
            if (_passes[i].Texture == surface.Texture) return i;
        }
        // Layer pages start transparent once a frame; the drawable is overwritten whole; the frame texture persists.
        var clear = surface.Level == DrawableLevel;
        if (surface.Page is { ClearedThisFrame: false } page)
        {
            page.ClearedThisFrame = true;
            clear = true;
        }
        if (_passCount == _passes.Length) Array.Resize(ref _passes, _passes.Length * 2);
        _passes[_passCount] = new Pass(surface.Texture, surface.TextureWidth, surface.TextureHeight, surface.Level, clear, -1);
        return _passCount++;
    }

    private void SetSurface(Surface surface)
    {
        _surface = surface;
        _currentPass = -1;
    }

    /// <summary>
    /// Frames a layer page may go unused before it is given up: a frame that once nested layers deeply, or made one
    /// larger than the standard page, would otherwise keep their pages (16 MB each at the standard size) for as long as
    /// the renderer lives. Pages used every frame or two are never given up, so steady frames allocate nothing.
    /// </summary>
    private const int LayerPageIdleFrames = 120;

    /// <summary>
    /// After a frame is committed, gives up the layer pages that have gone unused for <see cref="LayerPageIdleFrames"/>
    /// frames. Their textures are released with the retired ones; the backend keeps them for earlier frames that drew
    /// into them until those complete.
    /// </summary>
    private void RetireIdleLayerPages()
    {
        for (var i = _layerPages.Count - 1; i >= 0; i--)
        {
            var page = _layerPages[i];
            if (page.Level >= 0)
            {
                page.IdleFrames = 0;
                continue;
            }
            if (++page.IdleFrames <= LayerPageIdleFrames) continue;
            _retired.Add(page.TakeTexture());
            _layerPages.RemoveAt(i);
        }
    }

    /// <summary>The layer pages held, for tests.</summary>
    internal int LayerPageCount => _layerPages.Count;

    /// <summary>The layer pages ever created, for tests.</summary>
    internal int LayerPagesCreated { get; private set; }

    /// <summary>
    /// Finds room for a layer of <paramref name="width"/> x <paramref name="height"/> pixels at nesting
    /// <paramref name="level"/>. Layers of one level share pages, so one pass draws all of them, and the passes of
    /// deeper levels run first: a layer's content is complete before the pass that composites it.
    /// </summary>
    private LayerPage AllocateLayer(int level, int width, int height, out int x, out int y)
    {
        foreach (var page in _layerPages)
        {
            if (page.Level == level && page.TryAllocate(width, height, out x, out y)) return page;
        }
        foreach (var page in _layerPages)
        {
            if (page.Level < 0 && page.Width >= width && page.Height >= height)
            {
                page.Level = level;
                page.TryAllocate(width, height, out x, out y);
                return page;
            }
        }
        var created = new LayerPage(_backend, Math.Max(LayerPage.StandardSize, width), Math.Max(LayerPage.StandardSize, height)) { Level = level };
        _layerPages.Add(created);
        LayerPagesCreated++;
        created.TryAllocate(width, height, out x, out y);
        return created;
    }

    // ---- resources ---------------------------------------------------------------------------------------

    /// <summary>
    /// Copies <paramref name="pixels"/> (rows <paramref name="stride"/> apart) for upload into <paramref name="region"/>
    /// of <paramref name="texture"/> at the next flush. Small uploads share the staging array, copied into the frame's
    /// upload buffer; one of <see cref="OwnBufferBytes"/> or more (a large image, a whole atlas page) is copied straight
    /// into an upload buffer of its own, given up once the flush has encoded its copy (the backend keeps it until the GPU
    /// is done), so a large upload leaves no buffer grown to its size behind.
    /// </summary>
    private void Stage(nint texture, PixelRect region, ReadOnlySpan<byte> pixels, int stride, int bytesPerPixel = 1)
    {
        var rowBytes = region.Width * bytesPerPixel;
        var size = (long)rowBytes * region.Height;
        if (size >= OwnBufferBytes)
        {
            var buffer = _backend.CreateUploadBuffer(size);
            _uploadBuffers.Add(buffer);
            var contents = _backend.UploadBufferContents(buffer);
            for (var y = 0; y < region.Height; y++)
                pixels.Slice(y * stride, rowBytes).CopyTo(contents.Slice(y * rowBytes, rowBytes));
            _uploads.Add(new GpuUpload(texture, region, 0, rowBytes, buffer));
            return;
        }
        var offset = (_stagingLength + 15) & ~15;
        var end = offset + (rowBytes * region.Height);
        if (_staging.Length < end) Array.Resize(ref _staging, Math.Max(end, _staging.Length * 2));
        for (var y = 0; y < region.Height; y++)
            pixels.Slice(y * stride, rowBytes).CopyTo(_staging.AsSpan(offset + (y * rowBytes), rowBytes));
        _stagingLength = end;
        _uploads.Add(new GpuUpload(texture, region, offset, rowBytes, 0));
    }

    /// <summary>
    /// Gives back a staging array grown for a spike of uploads: every <see cref="TrimFrames"/> frames, one more than four
    /// times the most staged at once since is made as small as that again.
    /// </summary>
    private void TrimStaging()
    {
        if (++_stagingFrames < TrimFrames) return;
        if (_staging.Length > MinStaging && _staging.Length > 4L * _stagingPeak) _staging = new byte[Math.Max(MinStaging, _stagingPeak)];
        _stagingPeak = 0;
        _stagingFrames = 0;
    }

    /// <summary>Bytes the staging array holds, for tests.</summary>
    internal int StagingCapacity => _staging.Length;

    private void UploadAtlasRegion(int page, PixelRect region)
    {
        var size = _masks.Atlas.PageSize;
        Stage(AtlasTexture(page), region, _masks.Atlas.GetPagePixels(page)[((region.Y * size) + region.X)..], size);
    }

    private void UploadColorAtlasRegion(int page, PixelRect region)
    {
        var stride = _colors.Atlas.Stride;
        Stage(ColorAtlasTexture(page), region, _colors.Atlas.GetPagePixels(page)[((region.Y * stride) + (region.X * 4))..], stride, 4);
    }

    private nint ColorAtlasTexture(int page)
    {
        while (_colorAtlasTextures.Count <= page)
        {
            var size = _colors.Atlas.PageSize;
            _colorAtlasTextures.Add(_backend.CreateTexture(GpuFormat.Rgba8, size, size, renderTarget: false));
        }
        return _colorAtlasTextures[page];
    }

    private nint AtlasTexture(int page)
    {
        while (_atlasTextures.Count <= page)
        {
            var size = _masks.Atlas.PageSize;
            _atlasTextures.Add(_backend.CreateTexture(GpuFormat.R8, size, size, renderTarget: false));
        }
        return _atlasTextures[page];
    }

    private nint BitmapTexture(Bitmap bitmap)
    {
        var region = new PixelRect(0, 0, bitmap.Width, bitmap.Height);
        if (_bitmaps.TryGet(bitmap.TextureKey, out var cached))
        {
            if (cached.Id == bitmap.Id) return cached.Texture;
            // Another frame of the same pool buffer (of the same size): its pixels go into the texture the earlier
            // frame had. The upload runs with this frame's work, after the frames that sampled the earlier one.
            Stage(cached.Texture, region, bitmap.Pixels, bitmap.Stride, bytesPerPixel: 4);
            cached.Id = bitmap.Id;
            BitmapRewrites++;
            return cached.Texture;
        }
        var texture = _backend.CreateTexture(GpuFormat.Rgba8, bitmap.Width, bitmap.Height, renderTarget: false);
        BitmapTexturesMade++;
        Stage(texture, region, bitmap.Pixels, bitmap.Stride, bytesPerPixel: 4);
        // Over budget on its own: use it for this frame only.
        if (!_bitmaps.Add(bitmap.TextureKey, new CachedBitmap(texture, bitmap.Id), (long)bitmap.Stride * bitmap.Height)) _retired.Add(texture);
        return texture;
    }

    /// <summary>How many textures were made for bitmaps so far.</summary>
    internal int BitmapTexturesMade { get; private set; }

    /// <summary>How many times a pool buffer's texture was written with a later frame's pixels.</summary>
    internal int BitmapRewrites { get; private set; }

    /// <summary>How many bitmap textures are kept now, and their bytes.</summary>
    internal (int Count, long Bytes) CachedBitmaps => (_bitmaps.Count, _bitmaps.TotalCost);

    /// <summary>A bitmap's texture, and the <see cref="Bitmap.Id"/> whose pixels it holds.</summary>
    private sealed class CachedBitmap(nint texture, int id)
    {
        public nint Texture { get; } = texture;
        public int Id { get; set; } = id;
    }

    /// <summary>
    /// The texture kept for <paramref name="frame"/>'s surface, holding that frame: when it holds an older one, the
    /// frame is copied into the surface's upload buffer of this frame's slot (whose last copy the GPU finished before the
    /// slot was used again) and copied from there into the texture by the frame's uploads, which the GPU orders after the
    /// passes of earlier frames that still sample the texture. A frame older than the one the texture holds (two windows'
    /// frames of the surface in one scene) is drawn as the newer one: a texture holds one picture per frame.
    /// </summary>
    private nint VideoTextureFor(VideoFrame frame)
    {
        var id = frame.Surface.Id;
        var kept = true;
        if (!_videoTextures.TryGet(id, out var video) || video.Width != frame.Width || video.Height != frame.Height)
        {
            video = new VideoTexture(
                _backend.CreateTexture(GpuFormat.Bgra8, frame.Width, frame.Height, renderTarget: false), frame.Width, frame.Height, _backend.FramesInFlight);
            // Over budget on its own: used for this frame only, and given up, with the upload buffer made for it, once
            // its upload is recorded.
            kept = _videoTextures.Add(id, video, (long)frame.Stride * frame.Height * (_backend.FramesInFlight + 1));
            if (kept)
            {
                video.Kept = true;
                _videoGpuBytes += video.GpuBytes;
            }
        }
        video.LastFrame = _frameIndex;
        if (frame.Sequence > video.Sequence) UploadVideo(video, frame);
        if (!kept) RetireVideo(video);
        return video.Texture;
    }

    /// <summary>Copies <paramref name="frame"/> into the upload buffer of this frame's slot and records its upload.</summary>
    private void UploadVideo(VideoTexture video, VideoFrame frame)
    {
        video.Sequence = frame.Sequence;
        ref var staging = ref video.Staging[_slotIndex];
        if (staging == 0)
        {
            var size = (long)frame.Stride * frame.Height;
            staging = _backend.CreateUploadBuffer(size);
            if (_backend.CountsUploadBuffers)
            {
                video.GpuBytes += size;
                if (video.Kept) _videoGpuBytes += size;
            }
        }
        frame.Pixels.CopyTo(_backend.UploadBufferContents(staging));
        // The buffer stays the video's: given up with it, after the upload is encoded (see RetireVideo).
        _uploads.Add(new GpuUpload(video.Texture, new PixelRect(0, 0, frame.Width, frame.Height), 0, frame.Stride, staging));
    }

    /// <summary>
    /// After a frame is committed, gives up the textures of video surfaces not drawn for <see cref="VideoIdleFrames"/>
    /// frames: a player closed, a view gone, a page left. The least recently drawn go first, as long as they are that
    /// old. A surface shown again (a paused video in a part of the window redrawn later) goes up again from the frame
    /// its view holds.
    /// </summary>
    private void RetireIdleVideo()
    {
        while (_videoTextures.TryPeekLeastRecent(out var id, out var video) && _frameIndex - video.LastFrame > VideoIdleFrames)
        {
            _videoTextures.Remove(id);
        }
    }

    /// <summary>How many video surfaces have a texture kept, for tests.</summary>
    internal int VideoTextureCount => _videoTextures.Count;

    /// <summary>
    /// What the caches hold after the latest frame (see <see cref="RendererCaches"/>): the mask and color atlases'
    /// pages in the managed heap, with a texture mirroring each page on the device; on the device only, the masks of
    /// paths too large for the atlas (within <see cref="LargeMaskBudget"/>), the bitmaps' textures (within
    /// <see cref="BitmapBudget"/>) and the video surfaces' (within <see cref="VideoBudget"/>), each as its cache counts
    /// it against its budget, but video, counted as made: its budget counts an upload buffer for each frame in flight,
    /// made as frames use them, and on a device that doesn't count upload buffers (Direct3D 11's are the process's own
    /// memory) none.
    /// </summary>
    internal RendererCaches Caches => new(
        Masks: AtlasMemory(_masks.Atlas, _atlasTextures.Count),
        ColorGlyphs: AtlasMemory(_colors.Atlas, _colorAtlasTextures.Count),
        LargeMasks: new CacheMemory(0, 0, _largeMasks.TotalCost, _largeMasks.Budget),
        Shadows: default,
        Bitmaps: new CacheMemory(0, 0, _bitmaps.TotalCost, _bitmaps.Budget),
        Video: new CacheMemory(0, 0, _videoGpuBytes, _videoTextures.Budget));

    /// <summary>An atlas's pages and the <paramref name="textures"/> mirroring them, a page's bytes each.</summary>
    private static CacheMemory AtlasMemory(MaskAtlas atlas, int textures) =>
        new(atlas.Bytes, atlas.MaxBytes, textures * atlas.PageBytes, atlas.MaxBytes);

    /// <summary>
    /// Gives up a video texture dropped from the cache, and its upload buffers, once no unencoded instance or upload can
    /// refer to them.
    /// </summary>
    private void RetireVideo(VideoTexture video)
    {
        if (video.Kept) _videoGpuBytes -= video.GpuBytes;
        video.Kept = false;
        _retired.Add(video.Texture);
        foreach (var buffer in video.Staging)
        {
            if (buffer != 0) _retiredBuffers.Add(buffer);
        }
        Array.Clear(video.Staging);
    }

    /// <summary>
    /// The texture kept for a video surface, the sequence of the frame it holds (or is given by an upload already
    /// recorded), and an upload buffer per frame in flight, made the first time each is needed.
    /// </summary>
    private sealed class VideoTexture(nint texture, int width, int height, int framesInFlight)
    {
        public nint Texture { get; } = texture;
        public int Width { get; } = width;
        public int Height { get; } = height;
        public long Sequence { get; set; }
        // The renderer's frame that last drew it.
        public int LastFrame { get; set; }
        public nint[] Staging { get; } = new nint[framesInFlight];

        /// <summary>Whether the cache holds it, so that its bytes count in what the cache holds.</summary>
        public bool Kept { get; set; }

        /// <summary>Bytes of it on the device: the texture's, and the upload buffers' where the device counts them.</summary>
        public long GpuBytes { get; set; } = (long)width * height * 4;
    }

    /// <summary>The smallest upload given a buffer of its own.</summary>
    internal const int OwnBufferBytes = 1 << 20;

    private const int MinStaging = 64 * 1024;

    /// <summary>How many frames apart buffers grown for a spike are trimmed.</summary>
    internal const int TrimFrames = 120;

    private const int FrameLevel = 0;
    private const int DrawableLevel = -1;

    /// <summary>
    /// A render pass of the current flush: everything drawn into one texture. Passes run deepest
    /// <see cref="Level"/> first (layers nested deeper, then their parents, then the frame, then the drawable).
    /// </summary>
    private record struct Pass(nint Texture, int Width, int Height, int Level, bool Clear, int LastBatch);

    /// <summary>Consecutive instances of one pass drawn with one pipeline and one bound texture (0: any).</summary>
    private record struct Batch(int Pass, int Start, int Count, nint Texture, bool Replace);

    private readonly record struct MaskTexture(nint Texture, int Width, int Height, int OffsetX, int OffsetY);

    /// <summary>
    /// What is drawn into: the frame, a layer or the drawable. It covers device pixels <see cref="Bounds"/>, held in
    /// <see cref="Texture"/> at position + <see cref="Offset"/>.
    /// </summary>
    private readonly record struct Surface(nint Texture, PixelRect Bounds, Int2 Offset, int Level, LayerPage? Page, int TextureWidth, int TextureHeight);

    /// <summary>The clip in effect: <see cref="Window"/> bounds everything drawn; <see cref="Node"/> is the innermost anti-aliased clip, or -1.</summary>
    private readonly record struct ClipState(PixelRect Window, int Node);

    /// <summary>An open opacity group; <see cref="InstanceMark"/> tells whether anything was drawn into its layer.</summary>
    private readonly record struct GroupState(bool Layer, float SavedAlpha, float Opacity, Surface SavedSurface, long InstanceMark);

    /// <summary>
    /// A texture holding the layers of one nesting level for a frame, packed by a shelf allocator. Pages persist
    /// across frames and are reassigned each frame; a page is cleared by its first pass in a frame. One left unused for
    /// <see cref="LayerPageIdleFrames"/> frames is given up (see <see cref="RetireIdleLayerPages"/>).
    /// </summary>
    private sealed class LayerPage(IGpuBackend backend, int width, int height) : IDisposable
    {
        public const int StandardSize = 2048;

        private int _x;
        private int _y;
        private int _shelf;

        public nint Texture { get; private set; } = backend.CreateTexture(GpuFormat.Bgra8, width, height, renderTarget: true);
        public int Width { get; } = width;
        public int Height { get; } = height;

        /// <summary>The nesting level whose layers this page holds this frame, or -1 while unused.</summary>
        public int Level { get; set; } = -1;

        /// <summary>Frames in a row this page went unused.</summary>
        public int IdleFrames { get; set; }

        public bool ClearedThisFrame { get; set; }

        public bool TryAllocate(int width, int height, out int x, out int y)
        {
            if (_x + width > Width)
            {
                _x = 0;
                _y += _shelf;
                _shelf = 0;
            }
            if (width > Width || _y + height > Height)
            {
                x = y = 0;
                return false;
            }
            x = _x;
            y = _y;
            _x += width;
            _shelf = Math.Max(_shelf, height);
            return true;
        }

        public void Reset()
        {
            Level = -1;
            ClearedThisFrame = false;
            _x = _y = _shelf = 0;
        }

        /// <summary>Gives up the texture to the caller, who releases it.</summary>
        public nint TakeTexture()
        {
            var texture = Texture;
            Texture = 0;
            return texture;
        }

        public void Dispose()
        {
            if (Texture != 0) backend.ReleaseTexture(Texture);
            Texture = 0;
        }
    }

    /// <summary>
    /// Space for images rendered for one draw (masks of rotated glyphs and of paths too large to cache, color glyphs
    /// that cannot be cached), in one pixel format: pages filled by a shelf allocator and emptied after every flush,
    /// plus dedicated textures for images larger than a page.
    /// </summary>
    private sealed class TransientMasks(IGpuBackend backend, GpuFormat format) : IDisposable
    {
        private const int PageSize = 1024;
        private readonly List<nint> _pages = [];
        private readonly List<(nint Texture, int Width, int Height)> _oversize = [];
        private int _page;
        private int _x;
        private int _y;
        private int _shelf;
        private int _oversizeUsed;

        public nint Allocate(int width, int height, out int x, out int y)
        {
            if (width > PageSize || height > PageSize)
            {
                x = y = 0;
                if (_oversizeUsed == _oversize.Count) _oversize.Add((0, 0, 0));
                var (texture, w, h) = _oversize[_oversizeUsed];
                if (texture == 0 || w < width || h < height)
                {
                    // Draws using the old texture were encoded in an earlier flush, which keeps it alive.
                    if (texture != 0) backend.ReleaseTexture(texture);
                    w = Math.Max(w, width);
                    h = Math.Max(h, height);
                    texture = backend.CreateTexture(format, w, h, renderTarget: false);
                    _oversize[_oversizeUsed] = (texture, w, h);
                }
                _oversizeUsed++;
                return texture;
            }
            if (_x + width > PageSize)
            {
                _x = 0;
                _y += _shelf;
                _shelf = 0;
            }
            if (_y + height > PageSize)
            {
                _page++;
                _x = _y = _shelf = 0;
            }
            while (_pages.Count <= _page) _pages.Add(backend.CreateTexture(format, PageSize, PageSize, renderTarget: false));
            x = _x;
            y = _y;
            _x += width;
            _shelf = Math.Max(_shelf, height);
            return _pages[_page];
        }

        /// <summary>Makes all space available again; draws using it have been encoded.</summary>
        public void Reset()
        {
            _page = _x = _y = _shelf = 0;
            _oversizeUsed = 0;
        }

        public void Dispose()
        {
            foreach (var page in _pages) backend.ReleaseTexture(page);
            foreach (var (texture, _, _) in _oversize) backend.ReleaseTexture(texture);
            _pages.Clear();
            _oversize.Clear();
        }
    }
}
