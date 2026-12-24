using Cis.Graphics;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>An app's images as buffers a compositor shows: a drag's icon, a pointer's cursor.</summary>
internal static unsafe class WaylandImages
{
    /// <summary>
    /// A buffer of <paramref name="width"/> by <paramref name="height"/> pixels in shared memory, <paramref name="image"/>
    /// in its top-left corner and transparent elsewhere; 0 where the system has no memory to share.
    /// </summary>
    public static nint CreateBuffer(nint shm, Bitmap image, int width, int height)
    {
        var size = width * height * 4;
        var name = "cis-image"u8;
        int fd;
        fixed (byte* n = name) fd = Libc.memfd_create(n, Libc.MFD_CLOEXEC | Libc.MFD_ALLOW_SEALING);
        if (fd < 0) return 0;
        try
        {
            if (Libc.ftruncate(fd, size) != 0) return 0;
            // The compositor may rely on the size staying.
            _ = Libc.fcntl(fd, Libc.F_ADD_SEALS, Libc.F_SEAL_SHRINK | Libc.F_SEAL_SEAL);
            var memory = Libc.mmap(0, (nuint)size, Libc.PROT_READ | Libc.PROT_WRITE, Libc.MAP_SHARED, fd, 0);
            if (memory == Libc.MAP_FAILED) return 0;
            try
            {
                // Premultiplied RGBA to premultiplied BGRA, which is ARGB8888 in little-endian memory.
                var target = new Span<byte>((void*)memory, size);
                var pixels = image.Pixels;
                for (var y = 0; y < image.Height; y++)
                {
                    var from = pixels.Slice(y * image.Stride, image.Width * 4);
                    var to = target.Slice(y * width * 4, image.Width * 4);
                    for (var x = 0; x < from.Length; x += 4)
                    {
                        to[x] = from[x + 2];
                        to[x + 1] = from[x + 1];
                        to[x + 2] = from[x];
                        to[x + 3] = from[x + 3];
                    }
                }
            }
            finally
            {
                _ = Libc.munmap(memory, (nuint)size);
            }
            var pool = WlShm.CreatePool(shm, fd, size);
            var buffer = WlShmPool.CreateBuffer(pool, 0, width, height, width * 4, WlShm.Format.Argb8888);
            WlShmPool.Destroy(pool);
            return buffer;
        }
        finally
        {
            _ = Libc.close(fd);
        }
    }
}
