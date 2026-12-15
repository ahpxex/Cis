using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Graphics.Rasterization;

namespace Cis.Rendering;

/// <summary>
/// Renders scenes on a GPU through an <see cref="IGpuBackend"/>, into an offscreen image (read back with
/// <see cref="TryReadPixels"/>) or for a display. Everything but the graphics API's calls is here, so each backend
/// draws the same pixels the same way.
/// </summary>
/// <remarks>
/// <para>
/// The image matches the CPU reference renderer within anti-aliasing differences along edges: glyph and path masks
/// come from the same <see cref="MaskCache"/>, color glyphs from the same <see cref="ColorGlyphCache"/>, gradients and
/// bitmaps are sampled with the same formulas, and blending works on the same sRGB-encoded premultiplied values (see
/// the backends' shaders).
/// </para>
/// <para>
/// Each frame is drawn into a persistent BGRA8 texture, so only the damage is redrawn; as on the CPU, where and how a
/// pixel is drawn never depends on the damage, so a partial redraw is identical to a full one. For a display the
/// finished frame is then copied into the drawable, which is acquired only after the frame is recorded. When no
/// drawable is available the frame is still drawn but reported as skipped, and the next frame shows it, even one
/// with nothing damaged.
/// </para>
/// <para>
/// The scene is recorded into instances on the CPU, then encoded in a few passes: opacity layers are packed into
/// shared pages, one set per nesting level, drawn deepest first so each layer is complete before the pass that
/// composites it; then the frame. While the GPU works on a frame the next one is recorded; the backend keeps at most
/// <see cref="IGpuBackend.FramesInFlight"/> frames queued. Steady-state frames allocate no managed memory, and GPU
/// memory only grows to the largest frame seen (caches stay within their budgets).
/// </para>
/// </remarks>
internal sealed partial class GpuRenderer : IDisposable
{
    private readonly IGpuBackend _backend;
    private int _frameIndex;
    // Which of the backend's slots the frame being recorded uses.
    private int _slotIndex;
    private bool _lost;
    private bool _disposed;

    private nint _frameTexture;
    private int _width;
    private int _height;
    private float _scale;
    private bool _hasFrame;

    // The frame texture holds a frame that never reached the display (it was skipped).
    private bool _presentOwed;

    /// <summary>
    /// Creates a renderer drawing through <paramref name="backend"/>, which it disposes, with its glyph and path masks
    /// in <paramref name="atlas"/> and its color glyphs in <paramref name="colorAtlas"/> (an RGBA atlas of two
    /// 1024-pixel pages by default).
    /// </summary>
    public GpuRenderer(IGpuBackend backend, MaskAtlas atlas, MaskAtlas? colorAtlas)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(atlas);
        _backend = backend;
        _masks = new MaskCache(atlas);
        _colors = new ColorGlyphCache(colorAtlas ?? new MaskAtlas(1024, 2, 4));
        _largeMasks = new LruCache<PathMaskKey, MaskTexture>(LargeMaskBudget, (_, mask) => _retired.Add(mask.Texture));
        _bitmaps = new LruCache<int, CachedBitmap>(BitmapBudget, (_, bitmap) => _retired.Add(bitmap.Texture));
        _videoTextures = new LruCache<int, VideoTexture>(VideoBudget, (_, video) => RetireVideo(video));
    }

    /// <summary>Width of the rendered image in device pixels.</summary>
    public int PixelWidth => _width;

    /// <summary>Height of the rendered image in device pixels.</summary>
    public int PixelHeight => _height;

    /// <summary>The number of device pixels that <paramref name="logical"/> units span at <paramref name="scale"/>.</summary>
    public static int ToPixels(float logical, float scale)
    {
        // Ignore float noise just above a whole number (100.00001 is 100 pixels, not 101).
        var pixels = MathF.Ceiling((logical * scale) - 1e-3f);
        return pixels > 0 ? (int)MathF.Min(pixels, 1 << 14) : 0;
    }

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!(scale > 0) || !float.IsFinite(scale)) throw new ArgumentOutOfRangeException(nameof(scale), scale, "Scale must be positive.");
        if (_lost || _backend.IsLost) return Lost();
        _work = default;

        int width = ToPixels(size.Width, scale), height = ToPixels(size.Height, scale);
        var bounds = new PixelRect(0, 0, width, height);
        var full = damage is null || !_hasFrame || width != _width || height != _height || scale != _scale;
        // Damage is geometric: snap it outward and pad by a pixel for anti-aliasing (see IRenderer).
        var region = full ? bounds : PixelRect.Enclosing(Scale(damage!.Value, scale)).Inflate(1).Intersect(bounds);
        if (width == 0 || height == 0)
        {
            _width = width;
            _height = height;
            _hasFrame = false;
            return RenderResult.Presented;
        }

        // Nothing changed: the display already shows this frame.
        if (region.IsEmpty && (!_backend.Presents || !_presentOwed)) return RenderResult.Presented;

        _slotIndex = _frameIndex++ % _backend.FramesInFlight;
        if (!_backend.BeginFrame(_slotIndex)) return Lost();
        ReleaseRetired();
        TrimStaging();
        EnsureFrameTexture(width, height);
        _scale = scale;
        _hasFrame = true;

        BeginFrame(bounds, region, scale);
        if (!region.IsEmpty)
        {
            AddBackground(region, scene.Background);
            Execute(scene.Ops, Transform);
        }

        var result = RenderResult.Presented;
        nint drawable = 0;
        if (_backend.Presents)
        {
            if (_backend.TryAcquireDrawable(width, height, out drawable))
            {
                // Show the finished frame: copy all of it, since the drawable holds an older frame.
                SetSurface(new Surface(drawable, bounds, default, DrawableLevel, null, width, height));
                AddCopy(bounds, _frameTexture);
                _presentOwed = false;
            }
            else
            {
                // The frame texture is drawn and stays current; whichever frame acquires a drawable next shows it.
                _presentOwed = true;
                result = RenderResult.Skipped;
            }
        }
        Flush();
        _backend.Submit(present: drawable != 0);
        RetireIdleLayerPages();
        RetireIdleVideo();
        ReleaseRetired();
        return result;
    }

    /// <summary>
    /// Copies the last rendered frame into <paramref name="destination"/> as premultiplied BGRA8, rows of
    /// <see cref="PixelWidth"/> * 4 bytes, waiting for the GPU to finish it.
    /// </summary>
    /// <returns>False when there is no frame or the device was lost.</returns>
    public bool TryReadPixels(Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var size = (long)_width * _height * 4;
        if (destination.Length < size) throw new ArgumentException($"Expected {size} bytes.", nameof(destination));
        if (_lost || !_hasFrame || _frameTexture == 0) return false;
        if (_backend.TryReadPixels(_frameTexture, _width, _height, destination)) return true;
        Lost();
        return false;
    }

    /// <summary>Makes the renderer behave as if the GPU reported a lost device, for tests of the recovery path.</summary>
    internal void SimulateDeviceLoss() => Lost();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _backend.FinishFrames();
        _largeMasks.Clear();
        _bitmaps.Clear();
        _videoTextures.Clear();
        ReleaseRetired();
        ClearUploads();
        foreach (var texture in _atlasTextures) _backend.ReleaseTexture(texture);
        _atlasTextures.Clear();
        foreach (var texture in _colorAtlasTextures) _backend.ReleaseTexture(texture);
        _colorAtlasTextures.Clear();
        _transientMasks?.Dispose();
        _transientImages?.Dispose();
        foreach (var page in _layerPages) page.Dispose();
        _layerPages.Clear();
        if (_frameTexture != 0) _backend.ReleaseTexture(_frameTexture);
        _frameTexture = 0;
        _width = _height = 0;
        _hasFrame = false;
        _backend.Dispose();
    }

    private RenderResult Lost()
    {
        if (!_lost)
        {
            _lost = true;
            _backend.MarkLost();
        }
        return RenderResult.DeviceLost;
    }

    private static Rect Scale(Rect r, float scale) => new(r.X * scale, r.Y * scale, r.Width * scale, r.Height * scale);

    private void EnsureFrameTexture(int width, int height)
    {
        if (_frameTexture != 0 && width == _width && height == _height) return;
        if (_frameTexture != 0) _retired.Add(_frameTexture);
        _frameTexture = _backend.CreateTexture(GpuFormat.Bgra8, width, height, renderTarget: true);
        _width = width;
        _height = height;
    }

    // ---- encoding ----------------------------------------------------------------------------------------

    /// <summary>
    /// Encodes everything recorded since the last flush: uploads first, then one render pass per segment. Called at
    /// the end of a frame, and mid-frame when a page of the glyph atlas is about to be evicted.
    /// </summary>
    private void Flush()
    {
        _masks.Atlas.TakeDirtyRegions(_dirtyRegions);
        foreach (var (page, region) in _dirtyRegions) UploadAtlasRegion(page, region);
        _colors.Atlas.TakeDirtyRegions(_dirtyRegions);
        foreach (var (page, region) in _dirtyRegions) UploadColorAtlasRegion(page, region);
        if (_uploads.Count == 0 && _batchCount == 0) return;

        if (_uploads.Count > 0)
        {
            _stagingPeak = Math.Max(_stagingPeak, _stagingLength);
            var uploaded = _work.UploadedBytes + _stagingLength;
            foreach (var u in _uploads)
            {
                if (u.Buffer != 0) uploaded += (long)u.BytesPerRow * u.Region.Height;
            }
            _work = _work with { UploadedBytes = uploaded };
            _backend.Upload(_staging.AsSpan(0, _stagingLength), CollectionsMarshal.AsSpan(_uploads));
            // The backend keeps the buffers its copies read until the GPU is done with them.
            ClearUploads();
        }

        if (_batchCount > 0)
        {
            // The shader reads the clip nodes even when no instance does, so there is always one.
            if (_clipCount == 0) _clips[0] = default;
            _backend.SetDrawData(_instances.AsSpan(0, _instanceCount), _clips.AsSpan(0, Math.Max(1, _clipCount)));
            // Deepest layers first: each pass reads only layers completed by earlier passes.
            var deepest = DrawableLevel;
            for (var p = 0; p < _passCount; p++) deepest = Math.Max(deepest, _passes[p].Level);
            for (var level = deepest; level >= DrawableLevel; level--)
            {
                for (var p = 0; p < _passCount; p++)
                {
                    if (_passes[p].Level == level) EncodePass(p);
                }
            }
        }

        _instanceCount = 0;
        _batchCount = 0;
        _passCount = 0;
        _currentPass = -1;
        _transientMasks?.Reset();
        _transientImages?.Reset();
    }

    private void EncodePass(int index)
    {
        ref readonly var pass = ref _passes[index];
        _backend.BeginPass(pass.Texture, pass.Width, pass.Height, pass.Clear);
        var drawCalls = 0;
        // The pipeline bound: -1 none yet, 0 blending, 1 replacing.
        var pipeline = -1;
        nint texture = 0;
        for (var b = 0; b < _batchCount; b++)
        {
            ref readonly var batch = ref _batches[b];
            if (batch.Pass != index) continue;
            var nextPipeline = batch.Replace ? 1 : 0;
            if (nextPipeline != pipeline) _backend.SetPipeline(replace: (pipeline = nextPipeline) == 1);
            // A batch that reads no texture keeps whichever is bound; the first binds the empty one.
            var nextTexture = batch.Texture != 0 ? batch.Texture : texture != 0 ? texture : _backend.EmptyTexture;
            if (nextTexture != texture) _backend.SetTexture(texture = nextTexture);
            _backend.Draw(batch.Start, batch.Count);
            drawCalls++;
        }
        _backend.EndPass();
        _work = _work with { Passes = _work.Passes + 1, DrawCalls = _work.DrawCalls + drawCalls };
    }

    /// <summary>Releases textures and upload buffers dropped from caches once no unencoded instance or upload can refer to them.</summary>
    private void ReleaseRetired()
    {
        foreach (var texture in _retired) _backend.ReleaseTexture(texture);
        _retired.Clear();
        foreach (var buffer in _retiredBuffers) _backend.ReleaseUploadBuffer(buffer);
        _retiredBuffers.Clear();
    }

    /// <summary>
    /// The frames the GPU has finished since the renderer was made and the time it spent on them (see
    /// <see cref="IGpuBackend.GpuTimeSpent"/>). A frame is counted once it is waited for: when its slot is used again,
    /// or by <see cref="FinishFrames"/>.
    /// </summary>
    internal GpuTime GpuTimeSpent => _backend.GpuTimeSpent;

    /// <summary>Waits for every frame submitted, so that <see cref="GpuTimeSpent"/> counts them all.</summary>
    /// <returns>False if the GPU reported an error for one.</returns>
    internal bool FinishFrames() => _backend.FinishFrames();

    /// <summary>The backend the core drives, for tests that read its memory and buffers.</summary>
    internal IGpuBackend Backend => _backend;

    /// <summary>
    /// Forgets the recorded uploads, giving up the buffers of their own they copy from, in one step so that no released
    /// buffer stays recorded.
    /// </summary>
    private void ClearUploads()
    {
        foreach (var buffer in _uploadBuffers) _backend.ReleaseUploadBuffer(buffer);
        _uploadBuffers.Clear();
        _uploads.Clear();
        _stagingLength = 0;
    }
}
