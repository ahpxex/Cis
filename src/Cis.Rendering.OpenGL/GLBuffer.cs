using System.Runtime.InteropServices;
using Cis.Interop.Linux;

namespace Cis.Rendering.OpenGL;

/// <summary>
/// A GL buffer the CPU writes through a persistent, coherent mapping (<c>glNamedBufferStorage</c>), which data is
/// appended to during a frame and rewound when the frame's GPU work is done, as the Metal backend's buffers are.
/// </summary>
/// <remarks>
/// <para>
/// Coherent mapping makes what the CPU wrote visible to every command issued after it, without a flush. Nothing makes
/// the GPU wait for the CPU or the CPU for the GPU: what was appended in a frame is read by that frame's commands, and
/// the frame slot's fence (<see cref="GLBackend"/>) guarantees the GPU has finished with it before it is rewound and
/// written again.
/// </para>
/// <para>
/// It grows within a frame: replacing it with a larger buffer is safe mid-frame because GL keeps a deleted buffer's
/// storage until the commands already issued that read it are done. Grown for a spike, it is given up again: every
/// <see cref="TrimRewinds"/> rewinds, one more than four times the most a frame used since is let go, and the next
/// append makes one the size it needs.
/// </para>
/// </remarks>
internal sealed unsafe class GLBuffer(string label, int alignment) : IDisposable
{
    /// <summary>How many rewinds apart a buffer grown for a spike is trimmed.</summary>
    public const int TrimRewinds = 120;

    private const long MinCapacity = 64 * 1024;

    private uint _buffer;
    private byte* _contents;
    private long _capacity;
    private long _used;
    // The most a frame used since the buffer was last trimmed, and the rewinds since.
    private long _peak;
    private int _rewinds;

    /// <summary>The GL buffer's name, 0 before the first append.</summary>
    public uint Handle => _buffer;

    /// <summary>Bytes of the buffer's storage.</summary>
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

    /// <summary>Appends <paramref name="data"/> at an offset aligned to the buffer's alignment and returns that offset.</summary>
    public long Append<T>(ReadOnlySpan<T> data)
        where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(data);
        var offset = (_used + alignment - 1) / alignment * alignment;
        if (_buffer == 0 || offset + bytes.Length > _capacity)
        {
            Grow(Math.Max(bytes.Length, 1));
            offset = 0;
        }
        bytes.CopyTo(new Span<byte>(_contents + offset, bytes.Length));
        _used = offset + bytes.Length;
        return offset;
    }

    private void Grow(long needed)
    {
        var capacity = Math.Max(Math.Max(needed, _capacity * 2), MinCapacity);
        Dispose();
        _buffer = CreateMapped(capacity, label, out _contents);
        _capacity = capacity;
        _used = 0;
    }

    /// <summary>
    /// A buffer of <paramref name="size"/> bytes the CPU writes through a persistent, coherent mapping
    /// (<paramref name="contents"/>); throws when the driver can't make it (out of memory).
    /// </summary>
    public static uint CreateMapped(long size, string label, out byte* contents)
    {
        const uint Flags = GL.GL_MAP_WRITE_BIT | GL.GL_MAP_PERSISTENT_BIT | GL.GL_MAP_COHERENT_BIT;
        uint buffer;
        GL.glCreateBuffers(1, &buffer);
        GL.glNamedBufferStorage(buffer, (nint)size, null, Flags);
        contents = (byte*)GL.glMapNamedBufferRange(buffer, 0, (nint)size, Flags);
        if (contents is null)
        {
            var error = GL.glGetError();
            GL.glDeleteBuffers(1, &buffer);
            throw new InvalidOperationException($"OpenGL could not make the {label} buffer ({size} bytes): {GL.ErrorName(error)}.");
        }
        return buffer;
    }

    /// <summary>Deletes the buffer, which unmaps it; commands already issued keep reading it.</summary>
    public void Dispose()
    {
        if (_buffer != 0)
        {
            var buffer = _buffer;
            GL.glDeleteBuffers(1, &buffer);
        }
        _buffer = 0;
        _contents = null;
        _capacity = _used = 0;
    }
}
