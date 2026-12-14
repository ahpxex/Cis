using System.Runtime.InteropServices;

namespace Cis.Platform.MacOS;

/// <summary>
/// The C library calls of the updater (<see cref="MacUpdateInstaller"/>): the file system's swap of two folders, volume
/// and permission checks, extended attributes, an advisory lock, and spawning the relaunch helper. None of these is
/// variadic (arm64 passes variadic arguments differently), which is why there is no <c>open</c> or <c>fcntl</c> here.
/// </summary>
internal static unsafe partial class UpdatePosix
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";

    /// <summary><c>RENAME_SWAP</c> (sys/stdio.h): the two names trade what they name, in one step.</summary>
    public const uint RenameSwap = 0x2;

    /// <summary><c>W_OK</c>.</summary>
    public const int WriteAccess = 2;

    /// <summary><c>ST_RDONLY</c> in <see cref="Statvfs.Flag"/>.</summary>
    public const nuint ReadOnlyVolume = 1;

    /// <summary><c>XATTR_NOFOLLOW</c>: the attribute of a symbolic link itself, never of what it points to.</summary>
    public const int NoFollow = 0x1;

    /// <summary><c>LOCK_EX</c> | <c>LOCK_NB</c>.</summary>
    public const int LockExclusiveNow = 2 | 4;

    /// <summary><c>POSIX_SPAWN_SETSID</c> (sys/spawn.h): the child starts a session of its own, apart from any terminal.</summary>
    public const short SpawnSetSid = 0x0400;

    /// <summary><c>POSIX_SPAWN_CLOEXEC_DEFAULT</c>: the child inherits no file descriptor but those the file actions give it.</summary>
    public const short SpawnCloseByDefault = 0x4000;

    /// <summary><c>O_WRONLY</c>.</summary>
    public const int OpenWriteOnly = 1;

    /// <summary><c>ENOTSUP</c>: the file system can't do it (a swap, on one that isn't APFS or HFS+).</summary>
    public const int NotSupported = 45;

    /// <summary><c>EINTR</c>.</summary>
    public const int Interrupted = 4;

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial int renamex_np(string from, string to, uint flags);

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial int rename(string from, string to);

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial int mkdir(string path, ushort mode);

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial int access(string path, int mode);

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial int statvfs(string path, Statvfs* info);

    /// <summary>The path with every link and <c>.</c> or <c>..</c> resolved, in a buffer of <c>malloc</c>'s to <see cref="free"/>; 0 if it can't be (nothing there, say).</summary>
    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial byte* realpath(string path, byte* resolved);

    [LibraryImport(LibSystem)]
    public static partial void free(void* pointer);

    /// <summary>Where <paramref name="path"/> leads with every link followed (<see cref="realpath"/>); null if nowhere.</summary>
    public static string? ResolvedPath(string path)
    {
        var resolved = realpath(path, null);
        if (resolved is null) return null;
        try
        {
            return Marshal.PtrToStringUTF8((nint)resolved);
        }
        finally
        {
            free(resolved);
        }
    }

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial int setxattr(string path, string name, byte* value, nuint size, uint position, int options);

    /// <summary>Sets the times of <paramref name="path"/>; null <paramref name="times"/> is now.</summary>
    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial int utimes(string path, void* times);

    [LibraryImport(LibSystem, SetLastError = true)]
    public static partial int flock(int fd, int operation);

    [LibraryImport(LibSystem)]
    public static partial int posix_spawn(int* pid, byte* path, nint* fileActions, nint* attributes, byte** argv, byte** envp);

    [LibraryImport(LibSystem)]
    public static partial int posix_spawn_file_actions_init(nint* fileActions);

    [LibraryImport(LibSystem)]
    public static partial int posix_spawn_file_actions_destroy(nint* fileActions);

    [LibraryImport(LibSystem)]
    public static partial int posix_spawn_file_actions_adddup2(nint* fileActions, int fd, int newFd);

    [LibraryImport(LibSystem)]
    public static partial int posix_spawn_file_actions_addopen(nint* fileActions, int fd, byte* path, int flags, ushort mode);

    [LibraryImport(LibSystem)]
    public static partial int posix_spawnattr_init(nint* attributes);

    [LibraryImport(LibSystem)]
    public static partial int posix_spawnattr_destroy(nint* attributes);

    [LibraryImport(LibSystem)]
    public static partial int posix_spawnattr_setflags(nint* attributes, short flags);

    [LibraryImport(LibSystem, SetLastError = true)]
    public static partial int waitpid(int pid, int* status, int options);

    /// <summary>The error <c>errno</c> names, in the system's words.</summary>
    public static string Describe(int errno) => Marshal.GetPInvokeErrorMessage(errno);

    /// <summary><c>struct statvfs</c>, the same on arm64 and x86-64 (64 bytes, flags at offset 48).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Statvfs
    {
        public nuint BlockSize;
        public nuint FragmentSize;
        public uint Blocks;
        public uint FreeBlocks;
        public uint AvailableBlocks;
        public uint Files;
        public uint FreeFiles;
        public uint AvailableFiles;
        public nuint FileSystemId;
        public nuint Flag;
        public nuint MaxNameLength;
    }
}
