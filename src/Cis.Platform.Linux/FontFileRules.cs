using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>What the fonts provider asks of a font file itself: whether it can be mapped, and whether the text engine reads its format.</summary>
internal static unsafe class FontFileRules
{
    /// <summary>The distribution's tree, which its package manager keeps.</summary>
    private const string DistributionTree = "/usr";

    /// <summary>The administrator's own tree inside it (the Filesystem Hierarchy Standard's), which no package manager keeps.</summary>
    private const string LocalTree = "/usr/local";

    /// <summary>
    /// Whether the file at <paramref name="path"/> cannot change or go away while the app runs (see
    /// <see cref="SystemFont.IsImmutable"/>), so that mapping it is safe: a file of the distribution's tree (under
    /// <c>/usr</c>, links resolved, but not <c>/usr/local</c>), on the file system <c>/usr</c> itself is on, that only
    /// its package manager changes: <c>/usr</c> is mounted read-only (an image-based system's, or a Flatpak runtime's),
    /// or the file is root's and no one else may write it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Package managers never write an installed file in place: dpkg and rpm write the new one beside it and rename it
    /// over, pacman unlinks it first, and image-based systems (ostree, composefs) mount a new tree. A mapped file keeps
    /// its pages through all of these, as through an unlink. Only root writing into the file itself could change what
    /// a mapping reads, as on macOS with its protection turned off, or on Windows an administrator's fonts.
    /// </para>
    /// <para>
    /// <c>/usr/local</c> is the administrator's, who may copy a font over one there (which writes it in place), and the
    /// user's own fonts (<c>~/.local/share/fonts</c>) are the user's: those, and a file on another file system mounted
    /// in the tree (which could be a removable disk or a network share, ejected or changed on its server), are read a
    /// table at a time instead. False if any of it can't be told.
    /// </para>
    /// </remarks>
    public static bool IsImmutable(string path)
    {
        if (RealPath(path) is not { } real || !IsUnder(real, DistributionTree) || IsUnder(real, LocalTree)) return false;
        if (!Status(real, out var file) || (file.Mode & Libc.FileTypeBits) != Libc.RegularFile) return false;
        if (!Status(DistributionTree, out var tree) || file.DeviceMajor != tree.DeviceMajor || file.DeviceMinor != tree.DeviceMinor) return false;
        return IsReadOnly(DistributionTree) || (file.Uid == 0 && (file.Mode & (Libc.GroupMayWrite | Libc.OthersMayWrite)) == 0);
    }

    /// <summary>
    /// Whether the file at <paramref name="path"/> is an OpenType font (TrueType or CFF outlines, or a collection of
    /// them), the format the text engine reads; false for a font fontconfig lists in another format (Type 1, bitmap
    /// formats, a web font's compressed wrapper) or one that can't be read.
    /// </summary>
    public static bool IsOpenType(string path)
    {
        Span<byte> tag = stackalloc byte[4];
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (RandomAccess.Read(file, tag, 0) != 4) return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return BinaryPrimitives.ReadUInt32BigEndian(tag) is 0x00010000 or 0x4F54544F /* OTTO */ or 0x74727565 /* true */ or 0x74746366 /* ttcf */;
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="tree"/> or a path inside it.</summary>
    internal static bool IsUnder(string path, string tree) =>
        path.StartsWith(tree, StringComparison.Ordinal) && (path.Length == tree.Length || path[tree.Length] == '/');

    /// <summary>The absolute path of <paramref name="path"/> with every link resolved; null if it can't be.</summary>
    internal static string? RealPath(string path)
    {
        var resolved = stackalloc byte[Libc.PATH_MAX];
        fixed (byte* name = Terminated(path))
        {
            return Libc.realpath(name, resolved) is null ? null : Marshal.PtrToStringUTF8((nint)resolved);
        }
    }

    private static bool Status(string path, out Libc.Statx status)
    {
        Libc.Statx result;
        int error;
        fixed (byte* name = Terminated(path))
        {
            error = Libc.statx(Libc.AT_FDCWD, name, 0, Libc.STATX_TYPE | Libc.STATX_MODE | Libc.STATX_UID, &result);
        }
        status = result;
        const uint Needed = Libc.STATX_TYPE | Libc.STATX_MODE | Libc.STATX_UID;
        return error == 0 && (result.Mask & Needed) == Needed;
    }

    private static bool IsReadOnly(string path)
    {
        Libc.Statvfs status;
        fixed (byte* name = Terminated(path))
        {
            return Libc.statvfs(name, &status) == 0 && (status.Flag & Libc.ST_RDONLY) != 0;
        }
    }

    /// <summary><paramref name="text"/> in UTF-8 with a zero byte after it.</summary>
    internal static byte[] Terminated(string text)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(text) + 1];
        Encoding.UTF8.GetBytes(text, bytes);
        return bytes;
    }
}
