using System.Numerics;
using Cis.Interop.ObjC;

namespace Cis.Rendering.Metal;

/// <summary>
/// <see cref="IGpuBackend"/> on Metal: one command buffer a frame, uploads encoded as a blit before the passes of a
/// flush, and per frame in flight the buffers the frame's instances, clip nodes and staged pixels are appended to.
/// </summary>
/// <remarks>
/// Released objects are given up at once: a command buffer retains the textures and buffers its commands use until the
/// GPU is done with them, so work already encoded keeps what it needs.
/// </remarks>
internal sealed unsafe class MetalBackend : IGpuBackend
{
    private const int Slots = 2;

    private readonly MetalContext _context;
    private readonly IMetalPresenter? _presenter;
    private readonly FrameSlot[] _slots = new FrameSlot[Slots];
    private FrameSlot? _slot;
    private nint _commandBuffer;
    private GpuTime _gpuTime;
    private nint _readback;
    private long _readbackSize;

    // Where SetDrawData put this flush's instances and clip nodes in the slot's buffers.
    private long _instances;
    private long _clips;
    private nint _encoder;

    public MetalBackend(MetalContext context, IMetalPresenter? presenter)
    {
        _context = context;
        _presenter = presenter;
        presenter?.Attach(context.Device);
        for (var i = 0; i < _slots.Length; i++) _slots[i] = new FrameSlot(context.Device);
    }

    /// <summary>The Metal device.</summary>
    public nint Device => _context.Device;

    public int FramesInFlight => Slots;

    public bool IsLost => _context.IsLost;

    public void MarkLost() => _context.MarkLost();

    /// <summary><c>currentAllocatedSize</c> of the device.</summary>
    public long AllocatedBytes => Msg.Send(_context.Device, Sel.Get("currentAllocatedSize"));

    public nint EmptyTexture => _context.DummyTexture;

    public bool Presents => _presenter is not null;

    /// <summary>Bytes the frames' upload buffers hold, for tests.</summary>
    public long UploadBufferCapacity
    {
        get
        {
            long total = 0;
            foreach (var slot in _slots) total += slot.Staging.Capacity;
            return total;
        }
    }

    public nint CreateTexture(GpuFormat format, int width, int height, bool renderTarget)
    {
        var pixelFormat = format switch
        {
            GpuFormat.R8 => MTL.PixelFormatR8Unorm,
            GpuFormat.Rgba8 => MTL.PixelFormatRGBA8Unorm,
            GpuFormat.Bgra8 => MTL.PixelFormatBGRA8Unorm,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
        };
        return _context.NewTexture(pixelFormat, width, height, renderTarget ? MTL.TextureUsageRenderTarget | MTL.TextureUsageShaderRead : MTL.TextureUsageShaderRead);
    }

    public void ReleaseTexture(nint texture) => ObjCRuntime.objc_release(texture);

    public nint CreateUploadBuffer(long size)
    {
        var buffer = Msg.Send(_context.Device, Sel.Get("newBufferWithLength:options:"), (nint)size, MTL.ResourceCpuCacheModeWriteCombined);
        if (buffer == 0) throw new InvalidOperationException($"Metal could not allocate a buffer of {size} bytes for an upload.");
        return buffer;
    }

    public Span<byte> UploadBufferContents(nint buffer) =>
        new((void*)Msg.Send(buffer, Sel.Get("contents")), checked((int)Msg.Send(buffer, Sel.Get("length"))));

    public void ReleaseUploadBuffer(nint buffer) => ObjCRuntime.objc_release(buffer);

    public bool BeginFrame(int slot)
    {
        _slot = _slots[slot];
        return _slot.WaitUntilDone(ref _gpuTime);
    }

    public bool TryAcquireDrawable(int width, int height, out nint texture)
    {
        texture = 0;
        return _presenter is not null && _presenter.TryAcquire(width, height, out texture);
    }

    public void Upload(ReadOnlySpan<byte> staging, ReadOnlySpan<GpuUpload> uploads)
    {
        var slot = _slot!;
        var commandBuffer = CommandBuffer();
        var offset = staging.Length > 0 ? slot.Staging.Append(staging) : 0;
        var blit = Msg.Send(commandBuffer, Sel.Get("blitCommandEncoder"));
        foreach (ref readonly var u in uploads)
        {
            var (source, start) = u.Buffer != 0 ? (u.Buffer, 0) : (slot.Staging.Handle, (nint)(offset + u.Offset));
            MetalMsg.CopyBufferToTexture(blit, source, start, u.BytesPerRow,
                new MTLSize((nuint)u.Region.Width, (nuint)u.Region.Height, 1), u.Texture, new MTLOrigin((nuint)u.Region.X, (nuint)u.Region.Y, 0));
        }
        Msg.SendVoid(blit, Sel.Get("endEncoding"));
    }

    public void SetDrawData(ReadOnlySpan<GpuInstance> instances, ReadOnlySpan<GpuClip> clips)
    {
        _ = CommandBuffer();
        _instances = _slot!.Instances.Append(instances);
        _clips = _slot.Clips.Append(clips);
    }

    public void BeginPass(nint target, int width, int height, bool clear)
    {
        var descriptor = Msg.Send(ObjCRuntime.GetClass("MTLRenderPassDescriptor"), Sel.Get("renderPassDescriptor"));
        var attachment = Msg.Send(Msg.Send(descriptor, Sel.Get("colorAttachments")), Sel.Get("objectAtIndexedSubscript:"), 0);
        Msg.SendVoid(attachment, Sel.Get("setTexture:"), target);
        Msg.SendVoid(attachment, Sel.Get("setLoadAction:"), clear ? MTL.LoadActionClear : MTL.LoadActionLoad);
        Msg.SendVoid(attachment, Sel.Get("setStoreAction:"), MTL.StoreActionStore);
        if (clear) MetalMsg.SetClearColor(attachment, new MTLClearColor(0, 0, 0, 0));

        var encoder = Msg.Send(_commandBuffer, Sel.Get("renderCommandEncoderWithDescriptor:"), descriptor);
        MetalMsg.SetViewport(encoder, new MTLViewport(0, 0, width, height));
        var size = new Vector2(width, height);
        MetalMsg.SetBytes(encoder, "setVertexBytes:length:atIndex:", &size, sizeof(Vector2), 1);
        var slot = _slot!;
        MetalMsg.SetBuffer(encoder, "setVertexBuffer:offset:atIndex:", slot.Instances.Handle, (nint)_instances, 0);
        MetalMsg.SetBuffer(encoder, "setFragmentBuffer:offset:atIndex:", slot.Instances.Handle, (nint)_instances, 0);
        MetalMsg.SetBuffer(encoder, "setFragmentBuffer:offset:atIndex:", slot.Clips.Handle, (nint)_clips, 1);
        _encoder = encoder;
    }

    public void SetPipeline(bool replace) =>
        Msg.SendVoid(_encoder, Sel.Get("setRenderPipelineState:"), replace ? _context.ReplacePipeline : _context.BlendPipeline);

    public void SetTexture(nint texture) => Msg.SendVoid(_encoder, Sel.Get("setFragmentTexture:atIndex:"), texture, 0);

    public void Draw(int start, int count) => MetalMsg.DrawInstanced(_encoder, MTL.PrimitiveTypeTriangleStrip, 0, 4, count, start);

    public void EndPass()
    {
        Msg.SendVoid(_encoder, Sel.Get("endEncoding"));
        _encoder = 0;
    }

    public void Submit(bool present)
    {
        if (_commandBuffer == 0) return;
        var commandBuffer = _commandBuffer;
        _commandBuffer = 0;
        if (present) _presenter!.Present(commandBuffer);
        Msg.SendVoid(commandBuffer, Sel.Get("commit"));
        _slot!.Submitted(commandBuffer);
        if (present) _presenter!.Committed(commandBuffer);
    }

    public GpuTime GpuTimeSpent => _gpuTime;

    public bool FinishFrames()
    {
        var done = true;
        foreach (var slot in _slots) done &= slot.WaitUntilDone(ref _gpuTime);
        return done;
    }

    public bool TryReadPixels(nint texture, int width, int height, Span<byte> destination)
    {
        var size = (long)width * height * 4;
        using var pool = AutoreleasePool.Push();
        if (_readbackSize < size)
        {
            if (_readback != 0) ObjCRuntime.objc_release(_readback);
            _readback = Msg.Send(_context.Device, Sel.Get("newBufferWithLength:options:"), (nint)size, MTL.ResourceStorageModeShared);
            _readbackSize = size;
        }
        var commandBuffer = Msg.Send(_context.Queue, Sel.Get("commandBuffer"));
        var blit = Msg.Send(commandBuffer, Sel.Get("blitCommandEncoder"));
        MetalMsg.CopyTextureToBuffer(blit, texture, new MTLOrigin(0, 0, 0), new MTLSize((nuint)width, (nuint)height, 1), _readback, 0, width * 4);
        Msg.SendVoid(blit, Sel.Get("endEncoding"));
        Msg.SendVoid(commandBuffer, Sel.Get("commit"));
        Msg.SendVoid(commandBuffer, Sel.Get("waitUntilCompleted"));
        if (Msg.Send(commandBuffer, Sel.Get("status")) == MTL.CommandBufferStatusError) return false;
        new ReadOnlySpan<byte>((void*)Msg.Send(_readback, Sel.Get("contents")), (int)size).CopyTo(destination);
        return true;
    }

    public void Dispose()
    {
        foreach (var slot in _slots)
        {
            slot.WaitUntilDone(ref _gpuTime);
            slot.Dispose();
        }
        if (_readback != 0) ObjCRuntime.objc_release(_readback);
        _readback = 0;
        _context.Release();
    }

    /// <summary>The frame's command buffer, made when the frame first encodes something.</summary>
    private nint CommandBuffer() =>
        _commandBuffer != 0 ? _commandBuffer : _commandBuffer = Msg.Send(_context.Queue, Sel.Get("commandBuffer"));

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
