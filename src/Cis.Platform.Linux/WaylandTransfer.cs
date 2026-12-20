using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Moving bytes between apps the way Wayland does it: the receiver hands the sender the write end of a pipe and reads
/// the other end until the sender closes it. Both sides wait on the pipe, so they run off the UI thread; the UI thread
/// keeps dispatching meanwhile, which is how the app answers itself (pasting what it copied).
/// </summary>
/// <remarks>
/// The other app is untrusted and may be stuck: a transfer gives up when the other side makes no progress for
/// <see cref="StallMilliseconds"/>, and in any case after <see cref="TransferMilliseconds"/>, so a sender trickling
/// bytes or a receiver that never reads holds a thread only that long.
/// </remarks>
internal static unsafe class WaylandTransfer
{
    /// <summary>How long the other side may make no progress before the transfer gives up on it.</summary>
    private const int StallMilliseconds = 5000;

    /// <summary>The longest a whole transfer may take.</summary>
    private const int TransferMilliseconds = 60_000;

    private const int F_GETFL = 3;
    private const int F_SETFL = 4;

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
    /// than <paramref name="maxBytes"/>, the sender stalls or takes too long, or the read fails.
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
        var deadline = Environment.TickCount64 + TransferMilliseconds;
        while (true)
        {
            if (!WaitFor(fd, Libc.POLLIN, deadline)) return null;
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
    /// Writes the bytes <paramref name="content"/> makes to <paramref name="fd"/> and closes it, off the UI thread. A
    /// receiver that goes away (a broken pipe), stalls or takes too long ends the write; nothing is reported, as the
    /// receiver sees what it got.
    /// </summary>
    public static void WriteAndClose(int fd, Lazy<byte[]?> content) => _ = Task.Run(() =>
    {
        try
        {
            if (content.Value is not { } data) return;
            // Without blocking, so the write waits for room no longer than the deadlines allow.
            var flags = Libc.fcntl(fd, F_GETFL, 0);
            if (flags < 0 || Libc.fcntl(fd, F_SETFL, flags | Libc.O_NONBLOCK) < 0) return;
            var deadline = Environment.TickCount64 + TransferMilliseconds;
            fixed (byte* start = data)
            {
                var written = 0;
                while (written < data.Length)
                {
                    if (!WaitFor(fd, Libc.POLLOUT, deadline)) return;
                    var count = Libc.write(fd, start + written, (nuint)(data.Length - written));
                    if (count < 0)
                    {
                        if (Libc.Errno is Libc.EINTR or Libc.EAGAIN) continue;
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

    /// <summary>
    /// Waits until <paramref name="fd"/> is ready for <paramref name="events"/> (or closed at the other end, which the
    /// read or write then finds); false when the other side made no progress for the stall time or the deadline passed.
    /// </summary>
    private static bool WaitFor(int fd, short events, long deadline)
    {
        while (true)
        {
            var left = deadline - Environment.TickCount64;
            if (left <= 0) return false;
            var poll = new Libc.PollFd { Fd = fd, Events = events };
            var ready = Libc.poll(&poll, 1, (int)Math.Min(left, StallMilliseconds));
            if (ready > 0) return true;
            if (ready == 0 || Libc.Errno != Libc.EINTR) return false;
        }
    }
}
