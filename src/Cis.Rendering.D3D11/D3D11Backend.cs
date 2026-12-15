using System.Runtime.InteropServices;
using Cis.Interop.Windows;

namespace Cis.Rendering.D3D11;

/// <summary>
/// <see cref="IGpuBackend"/> on Direct3D 11: commands go straight to the device's immediate context, in the order the
/// core gives them, and are sent to the GPU at the end of each frame.
/// </summary>
/// <remarks>
/// <para>
/// Uploads are <c>UpdateSubresource</c> calls, which copy the CPU's bytes before they return: the staging bytes and
/// upload buffers are free again at once, so upload buffers are plain native memory. Instances and clip nodes go
/// into dynamic structured buffers, mapped with discard at each flush: the passes of an earlier flush keep reading
/// the contents they were encoded with, as the driver gives the buffer new memory.
/// </para>
/// <para>
/// A texture handle stands for the texture, the view the shader reads it through and, for render targets, the view
/// it is drawn into. Handles carry a generation, so one used after its release (a bug in the core) is caught as an
/// exception rather than drawing with whatever texture took its place. Released objects are given up at once:
/// Direct3D keeps an object alive while work queued on the context uses it.
/// </para>
/// <para>
/// Unlike Metal, binding a texture as the render target unbinds it from the shader's inputs, and binding it as an
/// input while it is the target binds nothing. So each pass binds its target first and its inputs after, and
/// <see cref="EndPass"/> unbinds both: the next pass may read the page this one drew.
/// </para>
/// </remarks>
internal sealed unsafe class D3D11Backend : IGpuBackend
{
    private const int Slots = 2;
    private const int HandleIndexBits = 24;
    private const int MinInstances = 1024;
    private const int MinClips = 64;

    private readonly D3D11Device _device;
    private readonly FrameSlot[] _slots;
    private FrameSlot? _slot;
    private GpuTime _gpuTime;
    private bool _lost;

    private Texture[] _textures = new Texture[64];
    private int _textureCount;
    private readonly Stack<int> _freeTextures = new();
    private nint _emptyTexture;
    private long _textureBytes;

    private readonly StructuredBuffer _instances;
    private readonly StructuredBuffer _clips;

    // The pass being encoded.
    private int _targetWidth;
    private int _targetHeight;

    // What frames are read back through.
    private ID3D11Texture2D* _readback;
    private int _readbackWidth;
    private int _readbackHeight;

    public D3D11Backend(D3D11Device device)
    {
        _device = device;
        _slots = new FrameSlot[Slots];
        for (var i = 0; i < _slots.Length; i++) _slots[i] = new FrameSlot(device.Device);
        _instances = new StructuredBuffer(device.Device, GpuInstance.Size, MinInstances, "instance");
        _clips = new StructuredBuffer(device.Device, GpuClip.Size, MinClips, "clip");
        _emptyTexture = CreateTexture(GpuFormat.R8, 1, 1, renderTarget: false);
    }

    public int FramesInFlight => Slots;

    public bool IsLost => _lost;

    public void MarkLost() => _lost = true;

    /// <summary>
    /// The bytes of the GPU resources this backend made and still holds: textures, the instance and clip buffers, the
    /// readback copy and the constants. Counted here rather than asked of the adapter, whose count
    /// (<c>IDXGIAdapter3::QueryVideoMemoryInfo</c>) is the whole process's, across every device, and which WARP doesn't
    /// keep at all (it stays 0 after a 16 MB texture, seen on CI), so it couldn't show one renderer's memory staying
    /// bounded. What the driver keeps for itself on top isn't counted.
    /// </summary>
    /// <summary>Whether the device is on the debug layer, whose complaints fail the frame (<see cref="D3D11Device.OnDebugLayer"/>).</summary>
    public bool OnDebugLayer => _device.OnDebugLayer;

    public long AllocatedBytes => _textureBytes + _instances.Bytes + _clips.Bytes + ((long)_readbackWidth * _readbackHeight * 4) + Shaders.Constants.Size;

    /// <summary>None: <c>UpdateSubresource</c> copies from the core's staging.</summary>
    public long UploadBufferCapacity => 0;

    public bool CountsUploadBuffers => false;

    public nint EmptyTexture => _emptyTexture;

    public bool Presents => false;

    public nint CreateTexture(GpuFormat format, int width, int height, bool renderTarget)
    {
        var dxgiFormat = format switch
        {
            GpuFormat.R8 => DxgiFormat.R8Unorm,
            GpuFormat.Rgba8 => DxgiFormat.R8G8B8A8Unorm,
            GpuFormat.Bgra8 => DxgiFormat.B8G8R8A8Unorm,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
        };
        var desc = new D3D11Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = dxgiFormat,
            SampleDesc = new DxgiSampleDesc { Count = 1 },
            Usage = D3D11Usage.Default,
            BindFlags = D3D11Bind.ShaderResource | (renderTarget ? D3D11Bind.RenderTarget : D3D11Bind.None),
        };
        var device = _device.Device;
        ID3D11Texture2D* texture;
        Com.ThrowIfFailed(device->CreateTexture2D(&desc, null, &texture), $"ID3D11Device::CreateTexture2D ({width} x {height} {format})");
        ID3D11ShaderResourceView* view = null;
        ID3D11RenderTargetView* target = null;
        try
        {
            Com.ThrowIfFailed(device->CreateShaderResourceView((ID3D11Resource*)texture, null, &view), "ID3D11Device::CreateShaderResourceView");
            if (renderTarget) Com.ThrowIfFailed(device->CreateRenderTargetView((ID3D11Resource*)texture, null, &target), "ID3D11Device::CreateRenderTargetView");
        }
        catch
        {
            Com.Release(ref view);
            Com.Release(ref texture);
            throw;
        }

        var bytes = (long)width * height * (format == GpuFormat.R8 ? 1 : 4);
        _textureBytes += bytes;
        int index;
        if (_freeTextures.Count > 0)
        {
            index = _freeTextures.Pop();
        }
        else
        {
            if (_textureCount == _textures.Length) Array.Resize(ref _textures, _textures.Length * 2);
            index = _textureCount++;
            if (index >= 1 << HandleIndexBits) throw new InvalidOperationException("Too many textures.");
        }
        ref var entry = ref _textures[index];
        entry.Generation++;
        entry.Resource = texture;
        entry.View = view;
        entry.Target = target;
        entry.Bytes = bytes;
        return ((nint)entry.Generation << HandleIndexBits) | (index + 1);
    }

    public void ReleaseTexture(nint texture)
    {
        ref var entry = ref Find(texture);
        Com.Release(ref entry.Target);
        Com.Release(ref entry.View);
        Com.Release(ref entry.Resource);
        _textureBytes -= entry.Bytes;
        _freeTextures.Push((int)(texture & ((1 << HandleIndexBits) - 1)) - 1);
    }

    /// <summary>The texture <paramref name="handle"/> stands for; throws if it was released, which is a bug in the caller.</summary>
    private ref Texture Find(nint handle)
    {
        var index = (int)(handle & ((1 << HandleIndexBits) - 1)) - 1;
        var generation = (int)(handle >> HandleIndexBits);
        if (index < 0 || index >= _textureCount || _textures[index].Generation != generation || _textures[index].Resource is null)
            throw new InvalidOperationException($"Texture handle 0x{handle:X} is not a texture of this backend, or was released.");
        return ref _textures[index];
    }

    /// <summary>Native memory the caller writes, with its length in the 16 bytes before it.</summary>
    public nint CreateUploadBuffer(long size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        var block = (byte*)NativeMemory.Alloc((nuint)(size + 16));
        *(long*)block = size;
        return (nint)(block + 16);
    }

    public Span<byte> UploadBufferContents(nint buffer) => new((void*)buffer, checked((int)*(long*)(buffer - 16)));

    public void ReleaseUploadBuffer(nint buffer) => NativeMemory.Free((void*)(buffer - 16));

    public bool BeginFrame(int slot)
    {
        _slot = _slots[slot];
        if (!_slot.WaitUntilDone(_device.Context, ref _gpuTime) || _device.RemovedReason != 0) return false;
        _slot.Begin(_device.Context);
        return true;
    }

    public bool TryAcquireDrawable(int width, int height, out nint texture)
    {
        texture = 0;
        return false;
    }

    public void Upload(ReadOnlySpan<byte> staging, ReadOnlySpan<GpuUpload> uploads)
    {
        var context = _device.Context;
        fixed (byte* bytes = staging)
        {
            foreach (ref readonly var u in uploads)
            {
                var source = u.Buffer != 0 ? (byte*)u.Buffer : bytes + u.Offset;
                var box = D3D11Box.Region(u.Region.X, u.Region.Y, u.Region.Width, u.Region.Height);
                context->UpdateSubresource((ID3D11Resource*)Find(u.Texture).Resource, 0, &box, source, (uint)u.BytesPerRow, 0);
            }
        }
    }

    public void SetDrawData(ReadOnlySpan<GpuInstance> instances, ReadOnlySpan<GpuClip> clips)
    {
        var context = _device.Context;
        if (!_instances.Write(context, instances) || !_clips.Write(context, clips)) MarkLost();
    }

    public void BeginPass(nint target, int width, int height, bool clear)
    {
        var context = _device.Context;
        var view = Find(target).Target;
        if (view is null) throw new InvalidOperationException("A pass draws into a texture that isn't a render target.");
        context->OMSetRenderTargets(1, &view, null);
        if (clear)
        {
            var transparent = stackalloc float[4];
            context->ClearRenderTargetView(view, transparent);
        }
        var viewport = new D3D11Viewport { Width = width, Height = height, MaxDepth = 1 };
        context->RSSetViewports(1, &viewport);
        context->RSSetState(_device.Rasterizer);
        context->IASetPrimitiveTopology(D3D11PrimitiveTopology.TriangleStrip);
        context->VSSetShader(_device.VertexShader, null, 0);
        context->PSSetShader(_device.PixelShader, null, 0);
        var constants = _device.Constants;
        context->VSSetConstantBuffers(0, 1, &constants);
        // Inputs after the target, so none of them is unbound for being it.
        var inputs = stackalloc ID3D11ShaderResourceView*[2] { _instances.View, _clips.View };
        context->VSSetShaderResources(0, 1, inputs);
        context->PSSetShaderResources(0, 2, inputs);
        _targetWidth = width;
        _targetHeight = height;
    }

    public void SetPipeline(bool replace) => _device.Context->OMSetBlendState(replace ? null : _device.Blend, null, 0xFFFFFFFF);

    public void SetTexture(nint texture)
    {
        var view = Find(texture).View;
        _device.Context->PSSetShaderResources(2, 1, &view);
    }

    public void Draw(int start, int count)
    {
        var context = _device.Context;
        D3D11MappedSubresource mapped;
        if (context->Map((ID3D11Resource*)_device.Constants, 0, D3D11Map.WriteDiscard, 0, &mapped) < 0)
        {
            MarkLost();
            return;
        }
        *(Shaders.Constants*)mapped.Data = new Shaders.Constants
        {
            TargetWidth = _targetWidth,
            TargetHeight = _targetHeight,
            BaseInstance = (uint)start,
        };
        context->Unmap((ID3D11Resource*)_device.Constants, 0);
        context->DrawInstanced(4, (uint)count, 0, 0);
    }

    public void EndPass()
    {
        var context = _device.Context;
        context->OMSetRenderTargets(0, null, null);
        ID3D11ShaderResourceView* none = null;
        context->PSSetShaderResources(2, 1, &none);
    }

    public void Submit(bool present)
    {
        var context = _device.Context;
        _slot!.End(context);
        context->Flush();
        _device.ThrowIfDebugLayerComplained("a frame was submitted");
    }

    public GpuTime GpuTimeSpent => _gpuTime;

    public bool FinishFrames()
    {
        var done = true;
        foreach (var slot in _slots) done &= slot.WaitUntilDone(_device.Context, ref _gpuTime);
        return done && _device.RemovedReason == 0;
    }

    public bool TryReadPixels(nint texture, int width, int height, Span<byte> destination)
    {
        var device = _device.Device;
        var context = _device.Context;
        if (_readback is null || _readbackWidth < width || _readbackHeight < height)
        {
            Com.Release(ref _readback);
            var desc = new D3D11Texture2DDesc
            {
                Width = (uint)Math.Max(width, _readbackWidth),
                Height = (uint)Math.Max(height, _readbackHeight),
                MipLevels = 1,
                ArraySize = 1,
                Format = DxgiFormat.B8G8R8A8Unorm,
                SampleDesc = new DxgiSampleDesc { Count = 1 },
                Usage = D3D11Usage.Staging,
                CpuAccessFlags = D3D11CpuAccess.Read,
            };
            ID3D11Texture2D* readback;
            Com.ThrowIfFailed(device->CreateTexture2D(&desc, null, &readback), "ID3D11Device::CreateTexture2D (read back)");
            _readback = readback;
            _readbackWidth = (int)desc.Width;
            _readbackHeight = (int)desc.Height;
        }
        var box = D3D11Box.Region(0, 0, width, height);
        context->CopySubresourceRegion((ID3D11Resource*)_readback, 0, 0, 0, 0, (ID3D11Resource*)Find(texture).Resource, 0, &box);
        D3D11MappedSubresource mapped;
        // Mapping to read waits for the GPU to finish the copy, and the drawing before it.
        if (context->Map((ID3D11Resource*)_readback, 0, D3D11Map.Read, 0, &mapped) < 0) return false;
        try
        {
            var row = width * 4;
            for (var y = 0; y < height; y++)
                new ReadOnlySpan<byte>((byte*)mapped.Data + ((long)y * mapped.RowPitch), row).CopyTo(destination.Slice(y * row, row));
        }
        finally
        {
            context->Unmap((ID3D11Resource*)_readback, 0);
        }
        _device.ThrowIfDebugLayerComplained("a frame was read back");
        return _device.RemovedReason == 0;
    }

    public void Dispose()
    {
        foreach (var slot in _slots)
        {
            slot.WaitUntilDone(_device.Context, ref _gpuTime);
            slot.Dispose();
        }
        if (_emptyTexture != 0) ReleaseTexture(_emptyTexture);
        _emptyTexture = 0;
        for (var i = 0; i < _textureCount; i++)
        {
            ref var entry = ref _textures[i];
            Com.Release(ref entry.Target);
            Com.Release(ref entry.View);
            Com.Release(ref entry.Resource);
        }
        _textureCount = 0;
        _instances.Dispose();
        _clips.Dispose();
        Com.Release(ref _readback);
        _device.Dispose();
    }

    private struct Texture
    {
        public ID3D11Texture2D* Resource;
        public ID3D11ShaderResourceView* View;
        public ID3D11RenderTargetView* Target;
        public long Bytes;
        public int Generation;
    }

    /// <summary>
    /// A dynamic structured buffer the CPU writes anew at each flush (mapped with discard), grown when a flush needs
    /// more, and given up again after a spike, as the Metal backend's buffers are: every
    /// <see cref="TrimWrites"/> writes, one more than four times the most a write used since is replaced.
    /// </summary>
    private sealed class StructuredBuffer(ID3D11Device* device, int stride, int minElements, string label) : IDisposable
    {
        public const int TrimWrites = 240;

        private ID3D11Buffer* _buffer;
        private ID3D11ShaderResourceView* _view;
        private int _capacity;
        private int _peak;
        private int _writes;

        public ID3D11ShaderResourceView* View => _view;

        public long Bytes => (long)_capacity * stride;

        /// <summary>Writes <paramref name="data"/> at the start; false when the device was removed.</summary>
        public bool Write<T>(ID3D11DeviceContext* context, ReadOnlySpan<T> data)
            where T : unmanaged
        {
            var count = data.Length;
            _peak = Math.Max(_peak, count);
            if (++_writes >= TrimWrites)
            {
                if (_capacity > minElements && _capacity > 4 * _peak) Dispose();
                _peak = count;
                _writes = 0;
            }
            if (_buffer is null || count > _capacity) Grow(Math.Max(count, _capacity * 2));
            if (count == 0) return true;
            D3D11MappedSubresource mapped;
            if (context->Map((ID3D11Resource*)_buffer, 0, D3D11Map.WriteDiscard, 0, &mapped) < 0) return false;
            MemoryMarshal.AsBytes(data).CopyTo(new Span<byte>(mapped.Data, count * stride));
            context->Unmap((ID3D11Resource*)_buffer, 0);
            return true;
        }

        private void Grow(int elements)
        {
            Dispose();
            var capacity = Math.Max(elements, minElements);
            var desc = new D3D11BufferDesc
            {
                ByteWidth = (uint)(capacity * stride),
                Usage = D3D11Usage.Dynamic,
                BindFlags = D3D11Bind.ShaderResource,
                CpuAccessFlags = D3D11CpuAccess.Write,
                MiscFlags = D3D11ResourceMisc.BufferStructured,
                StructureByteStride = (uint)stride,
            };
            ID3D11Buffer* buffer;
            Com.ThrowIfFailed(device->CreateBuffer(&desc, null, &buffer), $"ID3D11Device::CreateBuffer ({label}s, {capacity})");
            var viewDesc = new D3D11ShaderResourceViewDesc { Format = DxgiFormat.Unknown, ViewDimension = D3DSrvDimension.Buffer, First = 0, Count = (uint)capacity };
            ID3D11ShaderResourceView* view;
            var hr = device->CreateShaderResourceView((ID3D11Resource*)buffer, &viewDesc, &view);
            if (hr < 0)
            {
                Com.Release(ref buffer);
                throw Com.Failure(hr, $"ID3D11Device::CreateShaderResourceView ({label}s)");
            }
            _buffer = buffer;
            _view = view;
            _capacity = capacity;
        }

        public void Dispose()
        {
            Com.Release(ref _view);
            Com.Release(ref _buffer);
            _capacity = 0;
        }
    }

    /// <summary>
    /// The queries of one frame in flight: an event, answered once the GPU has done the frame, and the timestamps
    /// around it.
    /// </summary>
    private sealed class FrameSlot : IDisposable
    {
        private ID3D11Query* _done;
        private ID3D11Query* _disjoint;
        private ID3D11Query* _start;
        private ID3D11Query* _end;
        private bool _pending;

        public FrameSlot(ID3D11Device* device)
        {
            _done = Make(device, D3D11QueryType.Event);
            _disjoint = Make(device, D3D11QueryType.TimestampDisjoint);
            _start = Make(device, D3D11QueryType.Timestamp);
            _end = Make(device, D3D11QueryType.Timestamp);
        }

        private static ID3D11Query* Make(ID3D11Device* device, D3D11QueryType type)
        {
            var desc = new D3D11QueryDesc { Query = type };
            ID3D11Query* query;
            Com.ThrowIfFailed(device->CreateQuery(&desc, &query), $"ID3D11Device::CreateQuery ({type})");
            return query;
        }

        public void Begin(ID3D11DeviceContext* context)
        {
            context->Begin(_disjoint);
            context->End(_start);
        }

        public void End(ID3D11DeviceContext* context)
        {
            context->End(_end);
            context->End(_disjoint);
            context->End(_done);
            _pending = true;
        }

        /// <summary>
        /// Waits for the slot's last frame, adding the time the GPU took for it to <paramref name="gpu"/>; false if the
        /// device was removed while waiting.
        /// </summary>
        public bool WaitUntilDone(ID3D11DeviceContext* context, ref GpuTime gpu)
        {
            if (!_pending) return true;
            _pending = false;
            int done;
            if (!Wait(context, _done, &done, sizeof(int))) return false;
            D3D11QueryDataTimestampDisjoint clock;
            ulong start, end;
            if (Wait(context, _disjoint, &clock, (uint)sizeof(D3D11QueryDataTimestampDisjoint))
                && Wait(context, _start, &start, sizeof(ulong)) && Wait(context, _end, &end, sizeof(ulong))
                && clock.Disjoint == 0 && clock.Frequency > 0 && end >= start)
            {
                gpu = new GpuTime(gpu.Frames + 1, gpu.Milliseconds + ((end - start) * 1000.0 / clock.Frequency));
            }
            else
            {
                gpu = gpu with { Frames = gpu.Frames + 1 };
            }
            return true;
        }

        /// <summary>Polls the query until it is answered; false when the device fails instead.</summary>
        private static bool Wait(ID3D11DeviceContext* context, ID3D11Query* query, void* data, uint size)
        {
            for (var polls = 0; ; polls++)
            {
                // Without the do-not-flush flag the first poll sends what is queued, so the answer comes.
                var hr = context->GetData(query, data, size, 0);
                if (hr == 0) return true;
                if (hr < 0) return false;
                // A frame takes milliseconds: yield the core at first, then sleep, so a long wait doesn't spin a core.
                if (polls < 64) Thread.Yield();
                else Thread.Sleep(1);
            }
        }

        public void Dispose()
        {
            Com.Release(ref _end);
            Com.Release(ref _start);
            Com.Release(ref _disjoint);
            Com.Release(ref _done);
        }
    }
}
