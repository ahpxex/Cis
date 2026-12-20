using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Moving bytes between apps the way Wayland does it: the receiver hands the sender the write end of a pipe and reads
/// the other end until the sender closes it. Both sides block on the pipe, so they run off the UI thread; the UI thread
/// keeps dispatching meanwhile, which is how the app answers itself (pasting what it copied).
/// </summary>
internal static unsafe class WaylandTransfer
{
    /// <summary>How long a sender may go without writing before the read gives up on it.</summary>
    private const int StallMilliseconds = 5000;

    /// <summary>Makes a pipe whose ends close on exec; false when the system has no descriptors left.</summary>
    public static bool Pipe(out int readEnd, out int writeEnd)
    {
        var fds = stackalloc int[2];
        if (Libc.pipe2(fds, Libc.O_CLOEXEC) != 0)
        {
            readEnd = writeEnd = -1;
            return false;
        }
        (readEnd, writeEnd) = (fds[0], fds[1]);
        return true;
    }

    /// <summary>
    /// Reads <paramref name="fd"/> to its end and closes it, off the UI thread: the bytes, or null when they are more
    /// than <paramref name="maxBytes"/>, the sender stalls for seconds, or the read fails.
    /// </summary>
    public static Task<byte[]?> ReadAsync(int fd, int maxBytes) => Task.Run(() =>
    {
        try
        {
            return Read(fd, maxBytes);
        }
        finally
        {
            _ = Libc.close(fd);
        }
    });

    private static byte[]? Read(int fd, int maxBytes)
    {
        using var stream = new MemoryStream();
        var buffer = new byte[64 * 1024];
        var poll = new Libc.PollFd { Fd = fd, Events = Libc.POLLIN };
        while (true)
        {
            var ready = Libc.poll(&poll, 1, StallMilliseconds);
            if (ready < 0)
            {
                if (Libc.Errno == Libc.EINTR) continue;
                return null;
            }
            if (ready == 0) return null;
            nint count;
            fixed (byte* bytes = buffer) count = Libc.read(fd, bytes, (nuint)buffer.Length);
            if (count < 0)
            {
                if (Libc.Errno is Libc.EINTR or Libc.EAGAIN) continue;
                return null;
            }
            if (count == 0) return stream.ToArray();
            if (stream.Length + count > maxBytes) return null;
            stream.Write(buffer, 0, (int)count);
        }
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> to <paramref name="fd"/> and closes it, off the UI thread. A receiver that goes
    /// away (a broken pipe) ends the write; nothing is reported, as the receiver sees what it got.
    /// </summary>
    public static void WriteAndClose(int fd, Func<byte[]?> bytes) => _ = Task.Run(() =>
    {
        try
        {
            if (bytes() is not { } data) return;
            fixed (byte* start = data)
            {
                var written = 0;
                while (written < data.Length)
                {
                    var count = Libc.write(fd, start + written, (nuint)(data.Length - written));
                    if (count < 0)
                    {
                        if (Libc.Errno == Libc.EINTR) continue;
                        return;
                    }
                    written += (int)count;
                }
            }
        }
        finally
        {
            _ = Libc.close(fd);
        }
    });
}
