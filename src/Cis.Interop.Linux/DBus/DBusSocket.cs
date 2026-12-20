using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux;

/// <summary>
/// A connected Unix domain stream socket carrying D-Bus: sends a message's header and body with the descriptors it
/// passes in one <c>sendmsg</c>, receives bytes with the descriptors that came with them. Blocking; one thread
/// receives while others send.
/// </summary>
internal sealed unsafe class DBusSocket : IDisposable
{
    /// <summary>Room for the most descriptors one <c>recvmsg</c> can bring.</summary>
    private static readonly int s_controlLength = (int)Libc.CMSG_SPACE(sizeof(int) * Libc.SCM_MAX_FD);

    private readonly SafeFileHandle _handle;

    private DBusSocket(SafeFileHandle handle) => _handle = handle;

    /// <summary>A connected pair (<c>socketpair</c>): one end for each side of a peer-to-peer connection.</summary>
    public static (DBusSocket First, DBusSocket Second) Pair()
    {
        var fds = stackalloc int[2];
        if (Libc.socketpair(Libc.AF_UNIX, Libc.SOCK_STREAM | Libc.SOCK_CLOEXEC, 0, fds) != 0)
            throw new DBusException(DBusErrors.Failed, $"socketpair failed: {Libc.Describe(Libc.Errno)}.");
        return (new DBusSocket(new SafeFileHandle(fds[0], ownsHandle: true)), new DBusSocket(new SafeFileHandle(fds[1], ownsHandle: true)));
    }

    /// <summary>Connects to the <c>unix</c> transport <paramref name="address"/> (<c>path=</c> or <c>abstract=</c>).</summary>
    public static DBusSocket Connect(DBusAddress address)
    {
        if (address.Transport != "unix") throw new DBusException(DBusErrors.NotSupported, $"The {address.Transport} transport isn't supported; only unix is.");
        var path = address["path"];
        var name = address["abstract"];
        if ((path is null) == (name is null))
            throw new DBusException(DBusErrors.BadAddress, $"A unix address to connect to has either path= or abstract=: \"{address}\".");
        var bytes = Encoding.UTF8.GetBytes(path ?? name!);
        // A path ends with a NUL within the 108 bytes; an abstract name starts with one and has no end mark.
        if (bytes.Length > 107) throw new DBusException(DBusErrors.BadAddress, $"The socket name \"{path ?? name}\" is longer than 107 bytes.");
        var socketAddress = default(Libc.SockAddrUn);
        socketAddress.sun_family = Libc.AF_UNIX;
        var offset = path is null ? 1 : 0;
        socketAddress.sun_path[0] = 0;
        for (var i = 0; i < bytes.Length; i++) socketAddress.sun_path[offset + i] = bytes[i];
        if (path is not null) socketAddress.sun_path[bytes.Length] = 0;
        var length = (uint)(Libc.SockaddrUnPathOffset + offset + bytes.Length + (path is null ? 0 : 1));

        var fd = Libc.socket(Libc.AF_UNIX, Libc.SOCK_STREAM | Libc.SOCK_CLOEXEC, 0);
        if (fd < 0) throw new DBusException(DBusErrors.NoServer, $"Couldn't make a socket: {Libc.Describe(Libc.Errno)}.");
        var handle = new SafeFileHandle(fd, ownsHandle: true);
        while (Libc.connect(fd, &socketAddress, length) != 0)
        {
            var errno = Libc.Errno;
            // A connect interrupted by a signal goes on in the background; asking again says when it is done.
            if (errno == Libc.EINTR) continue;
            if (errno == Libc.EISCONN) break;
            handle.Dispose();
            throw new DBusException(DBusErrors.NoServer, $"Couldn't connect to {(path is null ? "abstract socket" : "socket")} \"{path ?? name}\": {Libc.Describe(errno)}.");
        }
        return new DBusSocket(handle);
    }

    /// <summary>
    /// Sends <paramref name="header"/> then <paramref name="body"/>, with <paramref name="unixFds"/> attached to the
    /// first byte; returns when all of it is in the socket's buffer. Throws <see cref="DBusException"/>
    /// (<see cref="DBusErrors.Disconnected"/>) if the peer has gone.
    /// </summary>
    public void Send(ReadOnlySpan<byte> header, ReadOnlySpan<byte> body, IReadOnlyList<SafeHandle> unixFds)
    {
        var added = false;
        _handle.DangerousAddRef(ref added);
        try
        {
            var fd = (int)_handle.DangerousGetHandle();
            var controlLength = unixFds.Count == 0 ? 0 : (int)Libc.CMSG_SPACE((nuint)(sizeof(int) * unixFds.Count));
            var control = stackalloc byte[Math.Max(controlLength, 1)];
            new Span<byte>(control, controlLength).Clear();
            if (controlLength > 0)
            {
                var cmsg = (Libc.CMsgHdr*)control;
                cmsg->cmsg_len = Libc.CMSG_LEN((nuint)(sizeof(int) * unixFds.Count));
                cmsg->cmsg_level = Libc.SOL_SOCKET;
                cmsg->cmsg_type = Libc.SCM_RIGHTS;
                var data = (int*)Libc.CMSG_DATA(cmsg);
                for (var i = 0; i < unixFds.Count; i++) data[i] = (int)unixFds[i].DangerousGetHandle();
            }
            fixed (byte* headerBytes = header)
            fixed (byte* bodyBytes = body)
            {
                var vectors = stackalloc Libc.IoVec[2];
                vectors[0] = new Libc.IoVec { iov_base = headerBytes, iov_len = (nuint)header.Length };
                vectors[1] = new Libc.IoVec { iov_base = bodyBytes, iov_len = (nuint)body.Length };
                var first = 0;
                var remaining = (long)header.Length + body.Length;
                while (remaining > 0)
                {
                    var message = new Libc.MsgHdr
                    {
                        msg_iov = vectors + first,
                        msg_iovlen = (nuint)(2 - first),
                        // Descriptors go with the first bytes only: once some are sent, so are they.
                        msg_control = controlLength > 0 ? control : null,
                        msg_controllen = (nuint)controlLength,
                    };
                    var sent = Libc.sendmsg(fd, &message, Libc.MSG_NOSIGNAL);
                    if (sent < 0)
                    {
                        var errno = Libc.Errno;
                        if (errno == Libc.EINTR) continue;
                        if (errno == Libc.EAGAIN)
                        {
                            Wait(fd, Libc.POLLOUT, -1);
                            continue;
                        }
                        throw new DBusException(DBusErrors.Disconnected, $"Couldn't send on the connection: {Libc.Describe(errno)}.");
                    }
                    controlLength = 0;
                    remaining -= sent;
                    // Move past what was sent, which may end in the middle of either part.
                    while (sent > 0 && first < 2)
                    {
                        var part = (nint)vectors[first].iov_len;
                        if (sent >= part)
                        {
                            sent -= part;
                            first++;
                        }
                        else
                        {
                            vectors[first].iov_base = (byte*)vectors[first].iov_base + sent;
                            vectors[first].iov_len -= (nuint)sent;
                            sent = 0;
                        }
                    }
                    while (first < 2 && vectors[first].iov_len == 0) first++;
                }
            }
        }
        finally
        {
            _handle.DangerousRelease();
        }
    }

    /// <summary>Sends <paramref name="bytes"/> alone (the authentication conversation).</summary>
    public void Send(ReadOnlySpan<byte> bytes) => Send(bytes, default, []);

    /// <summary>
    /// Waits for bytes and reads as many as fit in <paramref name="buffer"/>, queueing the descriptors that came with
    /// them onto <paramref name="unixFds"/>; returns 0 when the peer has closed the connection (or
    /// <see cref="Shutdown"/> was called). Throws <see cref="DBusException"/> on an error, and
    /// <see cref="InvalidDBusMessageException"/> when descriptors were sent that couldn't be received.
    /// </summary>
    public int Receive(Span<byte> buffer, Queue<SafeFileHandle> unixFds)
    {
        var added = false;
        _handle.DangerousAddRef(ref added);
        try
        {
            var fd = (int)_handle.DangerousGetHandle();
            var control = stackalloc byte[s_controlLength];
            fixed (byte* bytes = buffer)
            {
                var vector = new Libc.IoVec { iov_base = bytes, iov_len = (nuint)buffer.Length };
                while (true)
                {
                    var message = new Libc.MsgHdr { msg_iov = &vector, msg_iovlen = 1, msg_control = control, msg_controllen = (nuint)s_controlLength };
                    var received = Libc.recvmsg(fd, &message, Libc.MSG_CMSG_CLOEXEC);
                    if (received < 0)
                    {
                        var errno = Libc.Errno;
                        if (errno == Libc.EINTR) continue;
                        if (errno == Libc.EAGAIN)
                        {
                            Wait(fd, Libc.POLLIN, -1);
                            continue;
                        }
                        throw new DBusException(DBusErrors.Disconnected, $"Couldn't receive on the connection: {Libc.Describe(errno)}.");
                    }
                    var truncated = (message.msg_flags & Libc.MSG_CTRUNC) != 0;
                    for (var header = Libc.CMSG_FIRSTHDR(&message); header is not null; header = Libc.CMSG_NXTHDR(&message, header))
                    {
                        if (header->cmsg_level != Libc.SOL_SOCKET || header->cmsg_type != Libc.SCM_RIGHTS) continue;
                        var count = (int)((header->cmsg_len - Libc.CMSG_LEN(0)) / sizeof(int));
                        var data = (int*)Libc.CMSG_DATA(header);
                        for (var i = 0; i < count; i++) unixFds.Enqueue(new SafeFileHandle(data[i], ownsHandle: true));
                    }
                    if (truncated) throw new InvalidDBusMessageException("The peer sent more file descriptors than one read can take; some were lost.");
                    return (int)received;
                }
            }
        }
        finally
        {
            _handle.DangerousRelease();
        }
    }

    /// <summary>Waits up to <paramref name="timeout"/> milliseconds (-1: without end) for bytes to read; false if none came.</summary>
    public bool WaitReadable(int timeout)
    {
        var added = false;
        _handle.DangerousAddRef(ref added);
        try
        {
            return Wait((int)_handle.DangerousGetHandle(), Libc.POLLIN, timeout);
        }
        finally
        {
            _handle.DangerousRelease();
        }
    }

    /// <summary>Stops both directions: a blocked <see cref="Receive"/> returns 0 and sends fail. The descriptor stays open until disposed.</summary>
    public void Shutdown()
    {
        if (_handle.IsClosed) return;
        var added = false;
        try
        {
            _handle.DangerousAddRef(ref added);
            _ = Libc.shutdown((int)_handle.DangerousGetHandle(), Libc.SHUT_RDWR);
        }
        catch (ObjectDisposedException)
        {
            // Closed meanwhile: nothing left to stop.
        }
        finally
        {
            if (added) _handle.DangerousRelease();
        }
    }

    public void Dispose() => _handle.Dispose();

    private static bool Wait(int fd, short events, int timeout)
    {
        var poll = new Libc.PollFd { Fd = fd, Events = events };
        while (true)
        {
            var ready = Libc.poll(&poll, 1, timeout);
            if (ready > 0) return true;
            if (ready == 0) return false;
            var errno = Libc.Errno;
            if (errno != Libc.EINTR) throw new DBusException(DBusErrors.Disconnected, $"Couldn't wait on the connection: {Libc.Describe(errno)}.");
        }
    }
}
