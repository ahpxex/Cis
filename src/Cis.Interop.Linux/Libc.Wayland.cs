using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

/// <summary>The C library's functions the Wayland backend uses: file descriptors, polling and shared memory.</summary>
internal static unsafe partial class Libc
{
    [LibraryImport(Library, SetLastError = true)]
    public static partial int close(int fd);
}
