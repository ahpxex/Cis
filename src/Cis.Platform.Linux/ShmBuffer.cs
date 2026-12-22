using Cis.Graphics.Rasterization;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>A buffer in shared memory: a <c>memfd</c> mapped into the process, which the compositor maps too.</summary>
internal sealed unsafe class ShmBuffer : WlBuffer.IEvents, IDisposable
{
    private int _fd;

    private ShmBuffer(nint proxy, int fd, nint memory, int width, int height)
    {
        Proxy = proxy;
        _fd = fd;
        Memory = memory;
        Width = width;
        Height = height;
        WlBuffer.Listen(proxy, this);
    }

    public nint Proxy { get; private set; }

    public nint Memory { get; private set; }

    public int Width { get; }

    public int Height { get; }

    private nuint Size => (nuint)Width * (nuint)Height * 4;

    /// <summary>Whether the compositor may be reading it.</summary>
    public bool Busy { get; set; }

    /// <summary>What frames drew since it was last used, which it lacks: all of it when it is new.</summary>
    public PixelRect Stale { get; set; }

    /// <summary>
    /// Notes a frame drawn into another buffer, <paramref name="drawn"/> of a <paramref name="width"/> by
    /// <paramref name="height"/> frame: a frame of another size leaves none of this buffer's pixels current.
    /// </summary>
    public void Missed(PixelRect drawn, int width, int height) =>
        Stale = width != Width || height != Height ? new PixelRect(0, 0, Width, Height)
            : Stale.IsEmpty ? drawn
            : Stale.Union(drawn);

    public static ShmBuffer Create(nint shm, int width, int height)
    {
        var size = (long)width * height * 4;
        var name = "cis-frame"u8;
        int fd;
        fixed (byte* n = name) fd = Libc.memfd_create(n, Libc.MFD_CLOEXEC | Libc.MFD_ALLOW_SEALING);
        if (fd < 0) throw new InvalidOperationException($"No shared memory for a frame: {Libc.Describe(Libc.Errno)}.");
        try
        {
            if (Libc.ftruncate(fd, size) != 0) throw new InvalidOperationException($"No shared memory for a frame: {Libc.Describe(Libc.Errno)}.");
            // The compositor may rely on the size staying.
            _ = Libc.fcntl(fd, Libc.F_ADD_SEALS, Libc.F_SEAL_SHRINK | Libc.F_SEAL_SEAL);
            var memory = Libc.mmap(0, (nuint)size, Libc.PROT_READ | Libc.PROT_WRITE, Libc.MAP_SHARED, fd, 0);
            if (memory == Libc.MAP_FAILED) throw new InvalidOperationException($"Shared memory for a frame can't be mapped: {Libc.Describe(Libc.Errno)}.");
            var pool = WlShm.CreatePool(shm, fd, (int)size);
            var proxy = WlShmPool.CreateBuffer(pool, 0, width, height, width * 4, WlShm.Format.Argb8888);
            WlShmPool.Destroy(pool);
            return new ShmBuffer(proxy, fd, memory, width, height) { Stale = new PixelRect(0, 0, width, height) };
        }
        catch
        {
            _ = Libc.close(fd);
            throw;
        }
    }

    void WlBuffer.IEvents.Release(nint proxy) => Busy = false;

    public void Dispose()
    {
        if (Proxy != 0) WlBuffer.Destroy(Proxy);
        Proxy = 0;
        if (Memory != 0) _ = Libc.munmap(Memory, Size);
        Memory = 0;
        if (_fd >= 0) _ = Libc.close(_fd);
        _fd = -1;
    }
}
