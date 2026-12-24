using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

// Unix domain sockets, with passing descriptors (SCM_RIGHTS): what a D-Bus connection needs beyond the descriptors,
// polling and pipes of Libc.Wayland.cs. Constants are the generic Linux values, which every architecture .NET runs on
// uses.
internal static unsafe partial class Libc
{
    public const int AF_UNIX = 1;
    public const int SOCK_STREAM = 1;
    public const int SOCK_CLOEXEC = 0x80000;
    public const int SOL_SOCKET = 1;
    public const int SCM_RIGHTS = 1;
    public const int SHUT_RDWR = 2;

    /// <summary>Don't raise SIGPIPE when the peer has gone; fail with EPIPE.</summary>
    public const int MSG_NOSIGNAL = 0x4000;

    /// <summary>Set in <see cref="MsgHdr.msg_flags"/> when control data (passed descriptors) didn't fit and was dropped.</summary>
    public const int MSG_CTRUNC = 0x8;

    /// <summary>Received descriptors are close-on-exec.</summary>
    public const int MSG_CMSG_CLOEXEC = 0x40000000;


    /// <summary>A connect interrupted by a signal and tried again finds the socket connected (<c>EISCONN</c>).</summary>
    public const int EISCONN = 106;

    /// <summary>The descriptor polled isn't open.</summary>
    public const short POLLNVAL = 0x20;

    /// <summary>The most descriptors one message may carry (the kernel's <c>SCM_MAX_FD</c>).</summary>
    public const int SCM_MAX_FD = 253;

    /// <summary><c>struct iovec</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct IoVec
    {
        public void* iov_base;
        public nuint iov_len;
    }

    /// <summary>
    /// <c>struct msghdr</c>. musl pads <c>msg_iovlen</c> and <c>msg_controllen</c> from <c>int</c> to the pointer's
    /// size where glibc declares them <c>size_t</c>; on little-endian machines the two lay out the same.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MsgHdr
    {
        public void* msg_name;
        public uint msg_namelen;
        public IoVec* msg_iov;
        public nuint msg_iovlen;
        public void* msg_control;
        public nuint msg_controllen;
        public int msg_flags;
    }

    /// <summary><c>struct cmsghdr</c>; its data follows at <see cref="CMSG_DATA"/>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CMsgHdr
    {
        public nuint cmsg_len;
        public int cmsg_level;
        public int cmsg_type;
    }

    /// <summary><c>struct sockaddr_un</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SockAddrUn
    {
        public ushort sun_family;
        public fixed byte sun_path[108];
    }

    /// <summary>The offset of <c>sun_path</c> in <see cref="SockAddrUn"/>.</summary>
    public const int SockaddrUnPathOffset = 2;

    /// <summary><c>CMSG_ALIGN</c>: control data is aligned to the size of <c>size_t</c>.</summary>
    public static nuint CMSG_ALIGN(nuint length) => (length + (nuint)sizeof(nuint) - 1) & ~((nuint)sizeof(nuint) - 1);

    public static nuint CMSG_SPACE(nuint length) => CMSG_ALIGN((nuint)sizeof(CMsgHdr)) + CMSG_ALIGN(length);

    public static nuint CMSG_LEN(nuint length) => CMSG_ALIGN((nuint)sizeof(CMsgHdr)) + length;

    public static byte* CMSG_DATA(CMsgHdr* header) => (byte*)header + CMSG_ALIGN((nuint)sizeof(CMsgHdr));

    /// <summary>The header after <paramref name="header"/> in <paramref name="message"/>'s control data, or null (<c>CMSG_NXTHDR</c>).</summary>
    public static CMsgHdr* CMSG_NXTHDR(MsgHdr* message, CMsgHdr* header)
    {
        if (header->cmsg_len < (nuint)sizeof(CMsgHdr)) return null;
        var next = (CMsgHdr*)((byte*)header + CMSG_ALIGN(header->cmsg_len));
        var end = (byte*)message->msg_control + message->msg_controllen;
        if ((byte*)(next + 1) > end || (byte*)next + CMSG_ALIGN(next->cmsg_len) > end) return null;
        return next;
    }

    /// <summary>The first header in <paramref name="message"/>'s control data, or null (<c>CMSG_FIRSTHDR</c>).</summary>
    public static CMsgHdr* CMSG_FIRSTHDR(MsgHdr* message) =>
        message->msg_controllen >= (nuint)sizeof(CMsgHdr) ? (CMsgHdr*)message->msg_control : null;

    [LibraryImport(Library, SetLastError = true)]
    public static partial int socket(int domain, int type, int protocol);

    [LibraryImport(Library, SetLastError = true)]
    public static partial int socketpair(int domain, int type, int protocol, int* fds);

    [LibraryImport(Library, SetLastError = true)]
    public static partial int connect(int fd, void* address, uint addressLength);

    [LibraryImport(Library, SetLastError = true)]
    public static partial nint sendmsg(int fd, MsgHdr* message, int flags);

    [LibraryImport(Library, SetLastError = true)]
    public static partial nint recvmsg(int fd, MsgHdr* message, int flags);

    [LibraryImport(Library, SetLastError = true)]
    public static partial int shutdown(int fd, int how);

    /// <summary>The calling thread's ID, as <c>/proc/self/task</c> lists it; never fails.</summary>
    [LibraryImport(Library)]
    public static partial int gettid();

    /// <summary>The real user ID of the process; never fails.</summary>
    [LibraryImport(Library)]
    public static partial uint getuid();
}
