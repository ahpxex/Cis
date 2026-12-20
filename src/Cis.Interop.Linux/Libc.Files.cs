using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

// Opening a file as a handle to hand another process (the desktop portal takes files as descriptors), and moving one
// within its file system only, as the trash must.
internal static unsafe partial class Libc
{
    /// <summary>Opens for reading only (<c>O_RDONLY</c>).</summary>
    public const int O_RDONLY = 0;

    /// <summary>
    /// Opens a handle that names the file without opening it for reading or writing (<c>O_PATH</c>, the same value on
    /// x86-64 and arm64): what the portal's OpenURI takes, for a file the app may not read too.
    /// </summary>
    public const int O_PATH = 0x200000;

    /// <summary>Doesn't follow a symbolic link at the end of the path (<c>AT_SYMLINK_NOFOLLOW</c>), for <see cref="statx"/>.</summary>
    public const int AT_SYMLINK_NOFOLLOW = 0x100;

    /// <summary>A directory's type in a mode (<c>S_IFDIR</c>).</summary>
    public const ushort Directory = 0x4000;

    /// <summary>A symbolic link's type in a mode (<c>S_IFLNK</c>).</summary>
    public const ushort SymbolicLink = 0xA000;

    /// <summary>The sticky bit (<c>S_ISVTX</c>): in a directory, only an entry's owner may remove or rename it.</summary>
    public const ushort Sticky = 0x0200;

    /// <summary>No such file or directory (<c>ENOENT</c>).</summary>
    public const int ENOENT = 2;

    /// <summary>The file is there already (<c>EEXIST</c>).</summary>
    public const int EEXIST = 17;

    /// <summary>The two paths are on different file systems (<c>EXDEV</c>): <see cref="rename"/> moves only within one.</summary>
    public const int EXDEV = 18;

    /// <summary>Opens <paramref name="path"/>: a descriptor, or -1 with <c>errno</c> set.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial int open(byte* path, int flags, uint mode);

    /// <summary>
    /// Moves <paramref name="from"/> to <paramref name="to"/>, within one file system only (<see cref="EXDEV"/> otherwise:
    /// never a copy), replacing what is at <paramref name="to"/>. 0 on success, -1 with <c>errno</c> set.
    /// </summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial int rename(byte* from, byte* to);

    /// <summary>
    /// Opens a handle on the file or folder at <paramref name="path"/> (following symbolic links) as
    /// <paramref name="flags"/> says, owned by the handle returned.
    /// </summary>
    /// <exception cref="IOException">The file can't be opened, saying why in the system's words.</exception>
    public static Microsoft.Win32.SafeHandles.SafeFileHandle Open(string path, int flags)
    {
        ArgumentNullException.ThrowIfNull(path);
        var bytes = Utf8Z(path);
        int fd;
        fixed (byte* p = bytes) fd = open(p, flags | O_CLOEXEC, 0);
        if (fd < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            throw errno == ENOENT
                ? new FileNotFoundException($"There is nothing at \"{path}\".", path)
                : new IOException($"\"{path}\" can't be opened: {Marshal.GetPInvokeErrorMessage(errno)}.", errno);
        }
        return new Microsoft.Win32.SafeHandles.SafeFileHandle(fd, ownsHandle: true);
    }

    /// <summary>
    /// What is known of the file at <paramref name="path"/> itself (a symbolic link rather than what it points to):
    /// its type and mode, owner and device; null with <paramref name="errno"/> set when it can't be read.
    /// </summary>
    public static Statx? StatOf(string path, bool followLinks, out int errno)
    {
        ArgumentNullException.ThrowIfNull(path);
        var bytes = Utf8Z(path);
        Statx status;
        int result;
        fixed (byte* p = bytes) result = statx(AT_FDCWD, p, followLinks ? 0 : AT_SYMLINK_NOFOLLOW, STATX_TYPE | STATX_MODE | STATX_UID, &status);
        errno = result == 0 ? 0 : Marshal.GetLastPInvokeError();
        return result == 0 ? status : null;
    }

    /// <summary>Moves <paramref name="from"/> to <paramref name="to"/> within its file system (<see cref="rename"/>): 0, or the <c>errno</c>.</summary>
    public static int Rename(string from, string to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var fromBytes = Utf8Z(from);
        var toBytes = Utf8Z(to);
        fixed (byte* f = fromBytes)
        fixed (byte* t = toBytes)
        {
            return rename(f, t) == 0 ? 0 : Marshal.GetLastPInvokeError();
        }
    }

    private static byte[] Utf8Z(string text)
    {
        var bytes = new byte[System.Text.Encoding.UTF8.GetByteCount(text) + 1];
        System.Text.Encoding.UTF8.GetBytes(text, bytes);
        return bytes;
    }
}
