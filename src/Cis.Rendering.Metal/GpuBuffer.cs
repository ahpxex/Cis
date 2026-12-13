using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Rendering.Metal;

/// <summary>
/// A CPU-written Metal buffer that data is appended to during a frame and rewound when the frame's GPU work is done.
/// It grows within a frame: replacing it with a larger buffer is safe mid-frame because command buffers retain the
/// buffers their commands use. Grown for a spike, it is given up again: every <see cref="TrimRewinds"/> rewinds, one
/// more than four times the most a frame used since is let go, and the next append makes one the size it needs.
/// </summary>
internal sealed unsafe class GpuBuffer(nint device, string label) : IDisposable
{
    private readonly nint _device = device;
    private readonly string _label = label;
    private nint _buffer;
    private long _capacity;
    private long _used;
    // The most a frame used since the buffer was last trimmed, and the rewinds since.
    private long _peak;
    private int _rewinds;

    /// <summary>How many rewinds apart a buffer grown for a spike is trimmed.</summary>
    public const int TrimRewinds = 120;

    private const long MinCapacity = 64 * 1024;

    public nint Handle => _buffer;

    /// <summary>Bytes held by the GPU allocation.</summary>
    public long Capacity => _capacity;

    /// <summary>Starts appending from the beginning again; the GPU must be done with the previous contents.</summary>
    public void Rewind()
    {
        _peak = Math.Max(_peak, _used);
        _used = 0;
        if (++_rewinds < TrimRewinds) return;
        if (_capacity > MinCapacity && _capacity > 4 * _peak) Dispose();
        _peak = 0;
        _rewinds = 0;
    }

    /// <summary>Appends <paramref name="data"/> at a 256-byte aligned offset and returns that offset.</summary>
    public long Append<T>(ReadOnlySpan<T> data)
        where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(data);
        var offset = (_used + 255) & ~255L;
        if (_buffer == 0 || offset + bytes.Length > _capacity)
        {
            Grow(Math.Max(bytes.Length, 1));
            offset = 0;
        }
        bytes.CopyTo(new Span<byte>((byte*)Msg.Send(_buffer, Sel.Get("contents")) + offset, bytes.Length));
        _used = offset + bytes.Length;
        return offset;
    }

    private void Grow(long needed)
    {
        var capacity = Math.Max(Math.Max(needed, _capacity * 2), MinCapacity);
        if (_buffer != 0) ObjCRuntime.objc_release(_buffer);
        _buffer = Msg.Send(_device, Sel.Get("newBufferWithLength:options:"), (nint)capacity, MTL.ResourceCpuCacheModeWriteCombined);
        if (_buffer == 0) throw new InvalidOperationException($"Metal could not allocate the {_label} buffer ({capacity} bytes).");
        _capacity = capacity;
        _used = 0;
    }

    public void Dispose()
    {
        if (_buffer != 0) ObjCRuntime.objc_release(_buffer);
        _buffer = 0;
        _capacity = _used = 0;
    }
}
