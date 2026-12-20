using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

// What replacing an app's folder takes (an update): trading two folders' places in one step, making a folder only the
// user may open, asking whether the user may change a file, an advisory lock, and getting what was written onto the disk
// before it is put in place; and starting a process apart from this one that outlives it (the relaunch). None of these
// is variadic.
internal static unsafe partial class Libc
{
    /// <summary>
    /// <see cref="renameat2"/>'s flag that trades the two paths' places in one step (<c>RENAME_EXCHANGE</c>, Linux 3.15,
    /// on the file systems that support it: ext4, Btrfs, XFS, tmpfs, F2FS and others).
    /// </summary>
    public const uint RENAME_EXCHANGE = 2;

    /// <summary>Asks whether the user may write (<c>W_OK</c>, for <see cref="access"/>).</summary>
    public const int W_OK = 2;

    /// <summary>An exclusive lock (<c>LOCK_EX</c>, for <see cref="flock"/>).</summary>
    public const int LOCK_EX = 2;

    /// <summary>Fails at once rather than waiting for a lock another holds (<c>LOCK_NB</c>, for <see cref="flock"/>).</summary>
    public const int LOCK_NB = 4;

    /// <summary>A lock another holds (<c>EWOULDBLOCK</c>, the same as <c>EAGAIN</c>).</summary>
    public const int EWOULDBLOCK = 11;

    /// <summary>An argument the call doesn't take (<c>EINVAL</c>): from <see cref="renameat2"/>, a flag the file system can't do.</summary>
    public const int EINVAL = 22;

    /// <summary>The kernel has no such call (<c>ENOSYS</c>).</summary>
    public const int ENOSYS = 38;

    /// <summary>The file system can't do it (<c>EOPNOTSUPP</c>, which is <c>ENOTSUP</c> on Linux).</summary>
    public const int EOPNOTSUPP = 95;

    /// <summary>Opens for writing only (<c>O_WRONLY</c>).</summary>
    public const int O_WRONLY = 1;

    /// <summary><see cref="posix_spawn"/> starts the child in a session of its own (<c>POSIX_SPAWN_SETSID</c>, glibc 2.26).</summary>
    public const short POSIX_SPAWN_SETSID = 0x80;

    /// <summary><see cref="posix_spawn"/> sets the signals of <see cref="posix_spawnattr_setsigdefault"/> to their default action (<c>POSIX_SPAWN_SETSIGDEF</c>).</summary>
    public const short POSIX_SPAWN_SETSIGDEF = 0x04;

    /// <summary><see cref="posix_spawn"/> gives the child the signal mask of <see cref="posix_spawnattr_setsigmask"/> (<c>POSIX_SPAWN_SETSIGMASK</c>).</summary>
    public const short POSIX_SPAWN_SETSIGMASK = 0x08;

    /// <summary>
    /// Renames <paramref name="from"/> to <paramref name="to"/> (both relative to <paramref name="fromDirectory"/> and
    /// <paramref name="toDirectory"/>, or <see cref="AT_FDCWD"/>) as <paramref name="flags"/> says: with
    /// <see cref="RENAME_EXCHANGE"/>, both must be there and trade places in one step. 0 on success, -1 with
    /// <c>errno</c> set (<see cref="EINVAL"/> where the file system can't exchange). glibc 2.28.
    /// </summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial int renameat2(int fromDirectory, byte* from, int toDirectory, byte* to, uint flags);

    /// <summary>Makes a folder with <paramref name="mode"/> (less the umask); fails if anything, a link included, is there. 0, or -1 with <c>errno</c> set.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial int mkdir(byte* path, uint mode);

    /// <summary>Whether the user (by the real user and group ids) may access <paramref name="path"/> as <paramref name="mode"/> says. 0 if so, -1 with <c>errno</c> set.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial int access(byte* path, int mode);

    /// <summary>Takes or lets go of an advisory lock on the open file <paramref name="fd"/> (all its duplicates share it); let go of when the last closes.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial int flock(int fd, int operation);

    /// <summary>Writes what is cached of the file <paramref name="fd"/> (a folder's entries, for a folder) to the disk, and waits for it.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial int fsync(int fd);

    /// <summary>Writes what is cached of the whole file system <paramref name="fd"/> is on to the disk, and waits for it. glibc 2.14.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial int syncfs(int fd);

    [LibraryImport(Library)]
    public static partial int posix_spawn(int* pid, byte* path, SpawnFileActions* fileActions, SpawnAttributes* attributes, byte** argv, byte** envp);

    [LibraryImport(Library)]
    public static partial int posix_spawn_file_actions_init(SpawnFileActions* fileActions);

    [LibraryImport(Library)]
    public static partial int posix_spawn_file_actions_destroy(SpawnFileActions* fileActions);

    [LibraryImport(Library)]
    public static partial int posix_spawn_file_actions_adddup2(SpawnFileActions* fileActions, int fd, int newFd);

    [LibraryImport(Library)]
    public static partial int posix_spawn_file_actions_addopen(SpawnFileActions* fileActions, int fd, byte* path, int flags, uint mode);

    /// <summary>Closes every descriptor from <paramref name="from"/> up in the child. glibc 2.34: older ones don't export it (<see cref="EntryPointNotFoundException"/>).</summary>
    [LibraryImport(Library)]
    public static partial int posix_spawn_file_actions_addclosefrom_np(SpawnFileActions* fileActions, int from);

    [LibraryImport(Library)]
    public static partial int posix_spawnattr_init(SpawnAttributes* attributes);

    [LibraryImport(Library)]
    public static partial int posix_spawnattr_destroy(SpawnAttributes* attributes);

    [LibraryImport(Library)]
    public static partial int posix_spawnattr_setflags(SpawnAttributes* attributes, short flags);

    [LibraryImport(Library)]
    public static partial int posix_spawnattr_setsigdefault(SpawnAttributes* attributes, SignalSet* signals);

    [LibraryImport(Library)]
    public static partial int posix_spawnattr_setsigmask(SpawnAttributes* attributes, SignalSet* signals);

    [LibraryImport(Library, SetLastError = true)]
    public static partial int sigemptyset(SignalSet* signals);

    [LibraryImport(Library, SetLastError = true)]
    public static partial int sigfillset(SignalSet* signals);

    [LibraryImport(Library, SetLastError = true)]
    public static partial int waitpid(int pid, int* status, int options);

    /// <summary>
    /// Trades the places of <paramref name="from"/> and <paramref name="to"/> in one step (<see cref="renameat2"/> with
    /// <see cref="RENAME_EXCHANGE"/>): 0, or the <c>errno</c>; <see cref="ENOSYS"/> also where the C library is older than
    /// glibc 2.28 and has no <c>renameat2</c>.
    /// </summary>
    public static int Exchange(string from, string to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var fromBytes = Utf8Z(from);
        var toBytes = Utf8Z(to);
        try
        {
            fixed (byte* f = fromBytes)
            fixed (byte* t = toBytes)
            {
                return renameat2(AT_FDCWD, f, AT_FDCWD, t, RENAME_EXCHANGE) == 0 ? 0 : Marshal.GetLastPInvokeError();
            }
        }
        catch (EntryPointNotFoundException)
        {
            return ENOSYS;
        }
    }

    /// <summary>Makes the folder <paramref name="path"/> with <paramref name="mode"/> (<see cref="mkdir"/>): 0, or the <c>errno</c>.</summary>
    public static int MakeFolder(string path, uint mode)
    {
        ArgumentNullException.ThrowIfNull(path);
        var bytes = Utf8Z(path);
        fixed (byte* p = bytes) return mkdir(p, mode) == 0 ? 0 : Marshal.GetLastPInvokeError();
    }

    /// <summary>Whether the user may write <paramref name="path"/> (<see cref="access"/> with <see cref="W_OK"/>): 0, or the <c>errno</c> saying why not.</summary>
    public static int CanWrite(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var bytes = Utf8Z(path);
        fixed (byte* p = bytes) return access(p, W_OK) == 0 ? 0 : Marshal.GetLastPInvokeError();
    }

    /// <summary>What is known of the file system <paramref name="path"/> is on (<see cref="statvfs"/>); null with <paramref name="errno"/> set when it can't be read.</summary>
    public static Statvfs? FileSystemOf(string path, out int errno)
    {
        ArgumentNullException.ThrowIfNull(path);
        var bytes = Utf8Z(path);
        Statvfs status;
        int result;
        fixed (byte* p = bytes) result = statvfs(p, &status);
        errno = result == 0 ? 0 : Marshal.GetLastPInvokeError();
        return result == 0 ? status : null;
    }

    /// <summary>
    /// Writes what is cached of the folder or file at <paramref name="path"/> to the disk (<see cref="fsync"/>), and of
    /// the whole file system it is on first when <paramref name="wholeFileSystem"/> (<see cref="syncfs"/>): 0, or the
    /// <c>errno</c>.
    /// </summary>
    public static int Flush(string path, bool wholeFileSystem)
    {
        ArgumentNullException.ThrowIfNull(path);
        var bytes = Utf8Z(path);
        int fd;
        fixed (byte* p = bytes) fd = open(p, O_RDONLY | O_CLOEXEC, 0);
        if (fd < 0) return Marshal.GetLastPInvokeError();
        try
        {
            if (wholeFileSystem && syncfs(fd) != 0) return Marshal.GetLastPInvokeError();
            return fsync(fd) == 0 ? 0 : Marshal.GetLastPInvokeError();
        }
        finally
        {
            _ = close(fd);
        }
    }

    /// <summary>
    /// <c>posix_spawn_file_actions_t</c>: 80 bytes in glibc and musl on 64-bit architectures, initialized and destroyed
    /// by the C library only.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SpawnFileActions
    {
        public fixed long Opaque[10];
    }

    /// <summary>
    /// <c>posix_spawnattr_t</c>: 336 bytes in glibc and musl on 64-bit architectures, initialized and destroyed by the C
    /// library only.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SpawnAttributes
    {
        public fixed long Opaque[42];
    }

    /// <summary><c>sigset_t</c> of glibc: 1024 bits, set by <see cref="sigemptyset"/> and <see cref="sigfillset"/>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SignalSet
    {
        public fixed ulong Bits[16];
    }
}
