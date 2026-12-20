using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

// What a file is, where it really is, and what holds it: its owner and mode, the file system it is on and how that is
// mounted.
internal static unsafe partial class Libc
{
    /// <summary>Relative paths are taken from the current directory (<c>AT_FDCWD</c>).</summary>
    public const int AT_FDCWD = -100;

    /// <summary><see cref="Statx.Mode"/>'s file type bits (<c>STATX_TYPE</c>).</summary>
    public const uint STATX_TYPE = 0x0001;

    /// <summary><see cref="Statx.Mode"/>'s permission bits (<c>STATX_MODE</c>).</summary>
    public const uint STATX_MODE = 0x0002;

    /// <summary><see cref="Statx.Uid"/> (<c>STATX_UID</c>).</summary>
    public const uint STATX_UID = 0x0008;

    /// <summary>The file type bits of a mode (<c>S_IFMT</c>).</summary>
    public const ushort FileTypeBits = 0xF000;

    /// <summary>A regular file's type (<c>S_IFREG</c>).</summary>
    public const ushort RegularFile = 0x8000;

    /// <summary>The group may write (<c>S_IWGRP</c>).</summary>
    public const ushort GroupMayWrite = 0x0010;

    /// <summary>Others may write (<c>S_IWOTH</c>).</summary>
    public const ushort OthersMayWrite = 0x0002;

    /// <summary>The file system is mounted read-only (<c>ST_RDONLY</c>, in <see cref="Statvfs.Flag"/>).</summary>
    public const ulong ST_RDONLY = 1;

    /// <summary>The longest path <see cref="realpath"/> writes, its ending zero byte included (<c>PATH_MAX</c>).</summary>
    public const int PATH_MAX = 4096;

    /// <summary>
    /// What is known of the file at <paramref name="path"/> (following symbolic links when <paramref name="flags"/> is
    /// 0): at least the fields <paramref name="mask"/> asks for, as <see cref="Statx.Mask"/> says. 0 on success, -1 with
    /// <c>errno</c> set. glibc 2.28 and later.
    /// </summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial int statx(int directory, byte* path, int flags, uint mask, Statx* status);

    /// <summary>What is known of the file system the file at <paramref name="path"/> is on. 0 on success, -1 with <c>errno</c> set.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial int statvfs(byte* path, Statvfs* status);

    /// <summary>
    /// Writes into <paramref name="resolved"/> (<see cref="PATH_MAX"/> bytes) the absolute path of <paramref name="path"/>
    /// with every symbolic link, <c>.</c> and <c>..</c> in it resolved; null with <c>errno</c> set if it can't (one
    /// part is missing, or the path is too long).
    /// </summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial byte* realpath(byte* path, byte* resolved);

    /// <summary>The absolute path of <paramref name="path"/> with every link, <c>.</c> and <c>..</c> resolved (<see cref="realpath"/>); null if it can't be (a part is missing).</summary>
    public static string? RealPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var bytes = Utf8Z(path);
        var resolved = stackalloc byte[PATH_MAX];
        fixed (byte* p = bytes)
        {
            return realpath(p, resolved) is null ? null : Marshal.PtrToStringUTF8((nint)resolved);
        }
    }

    /// <summary>A timestamp of <see cref="Statx"/> (<c>struct statx_timestamp</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct StatxTimestamp
    {
        public long Seconds;
        public uint Nanoseconds;
        public int Reserved;
    }

    /// <summary><c>struct statx</c>: the same on every architecture, 256 bytes.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 256)]
    public struct Statx
    {
        public uint Mask;
        public uint BlockSize;
        public ulong Attributes;
        public uint Links;
        public uint Uid;
        public uint Gid;
        public ushort Mode;
        public ushort Spare0;
        public ulong Inode;
        public ulong Size;
        public ulong Blocks;
        public ulong AttributesMask;
        public StatxTimestamp AccessTime;
        public StatxTimestamp BirthTime;
        public StatxTimestamp ChangeTime;
        public StatxTimestamp ModifyTime;
        public uint DeviceMajorOfSpecialFile;
        public uint DeviceMinorOfSpecialFile;

        /// <summary>The device of the file system the file is on, with <see cref="DeviceMinor"/>.</summary>
        public uint DeviceMajor;

        public uint DeviceMinor;
    }

    /// <summary><c>struct statvfs</c> of glibc on 64-bit architectures (x86-64 and arm64 alike): 112 bytes.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 112)]
    public struct Statvfs
    {
        public ulong BlockSize;
        public ulong FragmentSize;
        public ulong Blocks;
        public ulong FreeBlocks;
        public ulong AvailableBlocks;
        public ulong Files;
        public ulong FreeFiles;
        public ulong AvailableFiles;
        public ulong FileSystemId;

        /// <summary>How the file system is mounted: <see cref="ST_RDONLY"/> and others.</summary>
        public ulong Flag;

        public ulong MaxNameLength;
    }
}
