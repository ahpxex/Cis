using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Interop.ObjC;

namespace Cis.Rendering.Metal;

/// <summary>
/// Where a renderer that draws for a display puts finished frames: a window's <c>CAMetalLayer</c>, or a stand-in in
/// tests. Called on the renderer's thread, in the order <see cref="TryAcquire"/>, <see cref="Present"/> (before the
/// frame's command buffer is committed), <see cref="Committed"/> (after).
/// </summary>
internal interface IMetalPresenter
{
    /// <summary>The renderer draws with <paramref name="device"/>; acquired textures must belong to it.</summary>
    void Attach(nint device);

    /// <summary>
    /// Acquires the texture to put the next frame in, <paramref name="width"/> x <paramref name="height"/> BGRA8 pixels.
    /// The renderer asks as late as it can, once the frame is recorded, so a display buffer is held only while the
    /// frame is encoded and drawn. False when none is available now (the window is hidden, or the display is not
    /// ready): the frame is drawn but not shown.
    /// </summary>
    bool TryAcquire(int width, int height, out nint texture);

    /// <summary>Schedules the acquired texture to be shown once <paramref name="commandBuffer"/> completes.</summary>
    void Present(nint commandBuffer);

    /// <summary>
    /// <paramref name="commandBuffer"/>, which draws into the acquired texture, was committed. The texture is no longer
    /// used by the renderer.
    /// </summary>
    void Committed(nint commandBuffer);
}

/// <summary>
/// Renders scenes with Metal, into an offscreen image (<see cref="TryCreate()"/>, read back with
/// <see cref="TryReadPixels"/>) or for a display.
/// </summary>
/// <remarks>
/// <para>
/// The image matches the CPU reference renderer within anti-aliasing differences along edges: glyph and path masks
/// come from the same <see cref="MaskCache"/>, color glyphs from the same <see cref="ColorGlyphCache"/>, gradients and
/// bitmaps are sampled with the same formulas, and blending
/// works on the same sRGB-encoded premultiplied values (see <see cref="Shaders"/>).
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
/// composites it; then the frame. While the GPU works on a frame the next one is recorded; a renderer keeps at most
/// <see cref="FramesInFlight"/> frames queued. Steady-state frames allocate no managed memory, and GPU memory only
/// grows to the largest frame seen (caches stay within their budgets).
/// </para>
/// </remarks>
public sealed partial class MetalRenderer : IRenderer
{
    private const int FramesInFlight = 2;

    private readonly MetalContext _context;
    private readonly IMetalPresenter? _presenter;
    private readonly FrameSlot[] _slots = new FrameSlot[FramesInFlight];
    private int _frameIndex;
    // Which of the slots the frame being recorded uses.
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

    private nint _commandBuffer;
    private nint _readback;
    private long _readbackSize;

    private MetalRenderer(MetalContext context, IMetalPresenter? presenter, MaskAtlas atlas, MaskAtlas? colorAtlas)
    {
        _context = context;
        _presenter = presenter;
        presenter?.Attach(context.Device);
        _masks = new MaskCache(atlas);
        _colors = new ColorGlyphCache(colorAtlas ?? new MaskAtlas(1024, 2, 4));
        for (var i = 0; i < _slots.Length; i++) _slots[i] = new FrameSlot(context.Device);
        _largeMasks = new LruCache<PathMaskKey, MaskTexture>(LargeMaskBudget, (_, mask) => _retired.Add(mask.Texture));
        _bitmaps = new LruCache<int, CachedBitmap>(BitmapBudget, (_, bitmap) => _retired.Add(bitmap.Texture));
        _videoTextures = new LruCache<int, VideoTexture>(VideoBudget, (_, video) => RetireVideo(video));
    }

    /// <summary>Whether this machine has a Metal device.</summary>
    public static bool IsSupported => MetalContext.IsSupported;

    /// <summary>Creates a renderer that draws offscreen, or returns null when there is no Metal device.</summary>
    public static MetalRenderer? TryCreate() => TryCreate(null, new MaskAtlas());

    /// <summary>
    /// Creates a renderer whose glyph and path masks live in <paramref name="atlas"/>, and its color glyphs in
    /// <paramref name="colorAtlas"/> (an RGBA atlas of two 1024-pixel pages by default).
    /// </summary>
    internal static MetalRenderer? TryCreate(IMetalPresenter? presenter, MaskAtlas atlas, MaskAtlas? colorAtlas = null)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        var context = MetalContext.Acquire();
        return context is null ? null : new MetalRenderer(context, presenter, atlas, colorAtlas);
    }

    /// <summary>Width of the rendered image in device pixels.</summary>
    public int PixelWidth => _width;

    /// <summary>Height of the rendered image in device pixels.</summary>
    public int PixelHeight => _height;

    /// <summary>The Metal device, for tests that check its memory.</summary>
    internal nint Device => _context.Device;

    /// <summary>
    /// Bytes allocated on the device (<c>currentAllocatedSize</c>), by every renderer sharing it: for statistics that
    /// show memory stays bounded over long runs.
    /// </summary>
    internal long DeviceAllocatedSize => Msg.Send(_context.Device, Sel.Get("currentAllocatedSize"));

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
        if (_lost || _context.IsLost) return Lost();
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
        if (region.IsEmpty && (_presenter is null || !_presentOwed)) return RenderResult.Presented;

        using var pool = AutoreleasePool.Push();
        _slotIndex = _frameIndex++ % FramesInFlight;
        var slot = _slots[_slotIndex];
        if (!slot.WaitUntilDone(ref _gpuTime)) return Lost();
        ReleaseRetired();
        TrimStaging();
        EnsureFrameTexture(width, height);
        _scale = scale;
        _hasFrame = true;

        BeginFrame(slot, bounds, region, scale);
        if (!region.IsEmpty)
        {
            AddBackground(region, scene.Background);
            Execute(scene.Ops, Transform);
        }

        var result = RenderResult.Presented;
        nint drawable = 0;
        if (_presenter is not null)
        {
            if (_presenter.TryAcquire(width, height, out drawable))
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
        if (_commandBuffer != 0)
        {
            var commandBuffer = _commandBuffer;
            _commandBuffer = 0;
            if (drawable != 0) _presenter!.Present(commandBuffer);
            Msg.SendVoid(commandBuffer, Sel.Get("commit"));
            slot.Submitted(commandBuffer);
            if (drawable != 0) _presenter!.Committed(commandBuffer);
        }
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
    public unsafe bool TryReadPixels(Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var size = (long)_width * _height * 4;
        if (destination.Length < size) throw new ArgumentException($"Expected {size} bytes.", nameof(destination));
        if (_lost || !_hasFrame || _frameTexture == 0) return false;

        using var pool = AutoreleasePool.Push();
        if (_readbackSize < size)
        {
            if (_readback != 0) ObjCRuntime.objc_release(_readback);
            _readback = Msg.Send(_context.Device, Sel.Get("newBufferWithLength:options:"), (nint)size, MTL.ResourceStorageModeShared);
            _readbackSize = size;
        }
        var commandBuffer = Msg.Send(_context.Queue, Sel.Get("commandBuffer"));
        var blit = Msg.Send(commandBuffer, Sel.Get("blitCommandEncoder"));
        MetalMsg.CopyTextureToBuffer(blit, _frameTexture, new MTLOrigin(0, 0, 0), new MTLSize((nuint)_width, (nuint)_height, 1), _readback, 0, _width * 4);
        Msg.SendVoid(blit, Sel.Get("endEncoding"));
        Msg.SendVoid(commandBuffer, Sel.Get("commit"));
        Msg.SendVoid(commandBuffer, Sel.Get("waitUntilCompleted"));
        if (Msg.Send(commandBuffer, Sel.Get("status")) == MTL.CommandBufferStatusError)
        {
            Lost();
            return false;
        }
        new ReadOnlySpan<byte>((void*)Msg.Send(_readback, Sel.Get("contents")), (int)size).CopyTo(destination);
        return true;
    }

    /// <summary>Makes the renderer behave as if the GPU reported a lost device, for tests of the recovery path.</summary>
    internal void SimulateDeviceLoss() => Lost();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var slot in _slots)
        {
            slot.WaitUntilDone(ref _gpuTime);
            slot.Dispose();
        }
        _largeMasks.Clear();
        _bitmaps.Clear();
        _videoTextures.Clear();
        ReleaseRetired();
        ClearUploads();
        foreach (var texture in _atlasTextures) ObjCRuntime.objc_release(texture);
        _atlasTextures.Clear();
        foreach (var texture in _colorAtlasTextures) ObjCRuntime.objc_release(texture);
        _colorAtlasTextures.Clear();
        _transientMasks?.Dispose();
        _transientImages?.Dispose();
        foreach (var page in _layerPages) page.Dispose();
        _layerPages.Clear();
        if (_frameTexture != 0) ObjCRuntime.objc_release(_frameTexture);
        if (_readback != 0) ObjCRuntime.objc_release(_readback);
        _frameTexture = _readback = 0;
        _width = _height = 0;
        _hasFrame = false;
        _context.Release();
    }

    private RenderResult Lost()
    {
        if (!_lost)
        {
            _lost = true;
            _context.MarkLost();
        }
        return RenderResult.DeviceLost;
    }

    private static Rect Scale(Rect r, float scale) => new(r.X * scale, r.Y * scale, r.Width * scale, r.Height * scale);

    private void EnsureFrameTexture(int width, int height)
    {
        if (_frameTexture != 0 && width == _width && height == _height) return;
        if (_frameTexture != 0) _retired.Add(_frameTexture);
        _frameTexture = _context.NewTexture(MTL.PixelFormatBGRA8Unorm, width, height, MTL.TextureUsageRenderTarget | MTL.TextureUsageShaderRead);
        _width = width;
        _height = height;
    }

    // ---- encoding ----------------------------------------------------------------------------------------

    /// <summary>
    /// Encodes everything recorded since the last flush: uploads first, then one render pass per segment. Called at
    /// the end of a frame, and mid-frame when a page of the glyph atlas is about to be evicted.
    /// </summary>
    private unsafe void Flush()
    {
        _masks.Atlas.TakeDirtyRegions(_dirtyRegions);
        foreach (var (page, region) in _dirtyRegions) UploadAtlasRegion(page, region);
        _colors.Atlas.TakeDirtyRegions(_dirtyRegions);
        foreach (var (page, region) in _dirtyRegions) UploadColorAtlasRegion(page, region);
        if (_uploads.Count == 0 && _batchCount == 0) return;

        _commandBuffer = _commandBuffer != 0 ? _commandBuffer : Msg.Send(_context.Queue, Sel.Get("commandBuffer"));
        var slot = _currentSlot!;
        if (_uploads.Count > 0)
        {
            _stagingPeak = Math.Max(_stagingPeak, _stagingLength);
            var uploaded = _work.UploadedBytes + _stagingLength;
            foreach (var u in _uploads)
            {
                if (u.Buffer != 0) uploaded += (long)u.BytesPerRow * u.Region.Height;
            }
            _work = _work with { UploadedBytes = uploaded };
            var staging = _stagingLength > 0 ? slot.Staging.Append<byte>(_staging.AsSpan(0, _stagingLength)) : 0;
            var blit = Msg.Send(_commandBuffer, Sel.Get("blitCommandEncoder"));
            foreach (var u in _uploads)
            {
                var (source, offset) = u.Buffer != 0 ? (u.Buffer, 0) : (slot.Staging.Handle, (nint)(staging + u.Offset));
                MetalMsg.CopyBufferToTexture(blit, source, offset, u.BytesPerRow,
                    new MTLSize((nuint)u.Region.Width, (nuint)u.Region.Height, 1), u.Texture, new MTLOrigin((nuint)u.Region.X, (nuint)u.Region.Y, 0));
            }
            Msg.SendVoid(blit, Sel.Get("endEncoding"));
            // The command buffer keeps the buffers its copies read until the GPU is done with them.
            ClearUploads();
        }

        if (_batchCount > 0)
        {
            var instances = slot.Instances.Append<GpuInstance>(_instances.AsSpan(0, _instanceCount));
            // The shader binds the clip buffer even when no instance reads it, so it always holds a node.
            if (_clipCount == 0) _clips[0] = default;
            var clips = slot.Clips.Append<GpuClip>(_clips.AsSpan(0, Math.Max(1, _clipCount)));
            // Deepest layers first: each pass reads only layers completed by earlier passes.
            var deepest = DrawableLevel;
            for (var p = 0; p < _passCount; p++) deepest = Math.Max(deepest, _passes[p].Level);
            for (var level = deepest; level >= DrawableLevel; level--)
            {
                for (var p = 0; p < _passCount; p++)
                {
                    if (_passes[p].Level == level) EncodePass(p, slot, instances, clips);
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

    private unsafe void EncodePass(int index, FrameSlot slot, long instances, long clips)
    {
        ref readonly var pass = ref _passes[index];
        var descriptor = Msg.Send(ObjCRuntime.GetClass("MTLRenderPassDescriptor"), Sel.Get("renderPassDescriptor"));
        var attachment = Msg.Send(Msg.Send(descriptor, Sel.Get("colorAttachments")), Sel.Get("objectAtIndexedSubscript:"), 0);
        Msg.SendVoid(attachment, Sel.Get("setTexture:"), pass.Texture);
        Msg.SendVoid(attachment, Sel.Get("setLoadAction:"), pass.Clear ? MTL.LoadActionClear : MTL.LoadActionLoad);
        Msg.SendVoid(attachment, Sel.Get("setStoreAction:"), MTL.StoreActionStore);
        if (pass.Clear) MetalMsg.SetClearColor(attachment, new MTLClearColor(0, 0, 0, 0));

        var encoder = Msg.Send(_commandBuffer, Sel.Get("renderCommandEncoderWithDescriptor:"), descriptor);
        var drawCalls = 0;
        MetalMsg.SetViewport(encoder, new MTLViewport(0, 0, pass.Width, pass.Height));
        var size = new Vector2(pass.Width, pass.Height);
        MetalMsg.SetBytes(encoder, "setVertexBytes:length:atIndex:", &size, sizeof(Vector2), 1);
        MetalMsg.SetBuffer(encoder, "setVertexBuffer:offset:atIndex:", slot.Instances.Handle, (nint)instances, 0);
        MetalMsg.SetBuffer(encoder, "setFragmentBuffer:offset:atIndex:", slot.Instances.Handle, (nint)instances, 0);
        MetalMsg.SetBuffer(encoder, "setFragmentBuffer:offset:atIndex:", slot.Clips.Handle, (nint)clips, 1);

        nint pipeline = 0, texture = 0;
        for (var b = 0; b < _batchCount; b++)
        {
            ref readonly var batch = ref _batches[b];
            if (batch.Pass != index) continue;
            var nextPipeline = batch.Replace ? _context.ReplacePipeline : _context.BlendPipeline;
            if (nextPipeline != pipeline) Msg.SendVoid(encoder, Sel.Get("setRenderPipelineState:"), pipeline = nextPipeline);
            var nextTexture = batch.Texture != 0 ? batch.Texture : texture != 0 ? texture : _context.DummyTexture;
            if (nextTexture != texture) Msg.SendVoid(encoder, Sel.Get("setFragmentTexture:atIndex:"), texture = nextTexture, 0);
            MetalMsg.DrawInstanced(encoder, MTL.PrimitiveTypeTriangleStrip, 0, 4, batch.Count, batch.Start);
            drawCalls++;
        }
        Msg.SendVoid(encoder, Sel.Get("endEncoding"));
        _work = _work with { Passes = _work.Passes + 1, DrawCalls = _work.DrawCalls + drawCalls };
    }

    /// <summary>Releases textures dropped from caches once no unencoded instance can refer to them.</summary>
    private void ReleaseRetired()
    {
        foreach (var texture in _retired) ObjCRuntime.objc_release(texture);
        _retired.Clear();
    }

    private GpuTime _gpuTime;

    /// <summary>
    /// The frames the GPU has finished since the renderer was made and the time it spent on them, from each frame's
    /// command buffer (<c>GPUStartTime</c> to <c>GPUEndTime</c>). A frame is counted once it is waited for: when its
    /// slot is used again, or by <see cref="FinishFrames"/>.
    /// </summary>
    internal GpuTime GpuTimeSpent => _gpuTime;

    /// <summary>Waits for every frame submitted, so that <see cref="GpuTimeSpent"/> counts them all.</summary>
    /// <returns>False if the GPU reported an error for one.</returns>
    internal bool FinishFrames()
    {
        var done = true;
        foreach (var slot in _slots) done &= slot.WaitUntilDone(ref _gpuTime);
        return done;
    }

    /// <summary>Frames finished by the GPU and the milliseconds it spent on them.</summary>
    internal readonly record struct GpuTime(int Frames, double Milliseconds);

    /// <summary>Bytes the frames' upload buffers hold, for tests.</summary>
    internal long UploadBufferCapacity
    {
        get
        {
            long total = 0;
            foreach (var slot in _slots) total += slot.Staging.Capacity;
            return total;
        }
    }

    /// <summary>
    /// Forgets the recorded uploads, giving up the buffers of their own they copy from, in one step so that no released
    /// buffer stays recorded.
    /// </summary>
    private void ClearUploads()
    {
        foreach (var upload in _uploads)
        {
            if (upload.Buffer != 0) ObjCRuntime.objc_release(upload.Buffer);
        }
        _uploads.Clear();
        _stagingLength = 0;
    }

    /// <summary>The per-frame GPU buffers of one frame in flight, and the command buffer that last used them.</summary>
    private sealed class FrameSlot(nint device) : IDisposable
    {
        private nint _submitted;

        public GpuBuffer Instances { get; } = new(device, "instance");
        public GpuBuffer Clips { get; } = new(device, "clip");
        public GpuBuffer Staging { get; } = new(device, "upload");

        /// <summary>
        /// Waits for the slot's last frame, adding the time the GPU took for it to <paramref name="gpu"/>; false if the
        /// GPU reported an error for it.
        /// </summary>
        public bool WaitUntilDone(ref GpuTime gpu)
        {
            var failed = false;
            if (_submitted != 0)
            {
                Msg.SendVoid(_submitted, Sel.Get("waitUntilCompleted"));
                failed = Msg.Send(_submitted, Sel.Get("status")) == MTL.CommandBufferStatusError;
                if (!failed)
                {
                    var seconds = Msg.SendDouble(_submitted, Sel.Get("GPUEndTime")) - Msg.SendDouble(_submitted, Sel.Get("GPUStartTime"));
                    gpu = new GpuTime(gpu.Frames + 1, gpu.Milliseconds + (Math.Max(0, seconds) * 1000));
                }
                ObjCRuntime.objc_release(_submitted);
                _submitted = 0;
            }
            Instances.Rewind();
            Clips.Rewind();
            Staging.Rewind();
            return !failed;
        }

        public void Submitted(nint commandBuffer) => _submitted = ObjCRuntime.objc_retain(commandBuffer);

        public void Dispose()
        {
            Instances.Dispose();
            Clips.Dispose();
            Staging.Dispose();
        }
    }
}
