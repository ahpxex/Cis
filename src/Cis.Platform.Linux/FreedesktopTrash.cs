using System.Globalization;
using System.Text;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Moves files into the trash as the freedesktop.org Trash specification (1.0) has it, which every Linux file manager
/// reads (Nautilus, Dolphin, Nemo, Thunar, GLib's <c>gio trash</c>): the item moves into the trash's <c>files</c>
/// folder, and an <c>info/NAME.trashinfo</c> beside it says where it came from and when, from which the user can put
/// it back.
/// </summary>
/// <remarks>
/// <para>
/// An item on the file system of the user's home trash (<c>$XDG_DATA_HOME/Trash</c>, <c>~/.local/share/Trash</c> by
/// default) goes there. One on another file system (a second disk, a USB stick) goes into that file system's own
/// trash, at the top of the mount it is on: <c>.Trash/$uid</c> if the administrator made <c>.Trash</c> (a real folder
/// with the sticky bit, not a link: anything else is ignored, as the specification asks, since another user could have
/// made it), or <c>.Trash-$uid</c> otherwise, made for the user alone. An item is never copied across file systems:
/// the move is a <c>rename</c>, which either happens whole or not at all.
/// </para>
/// <para>
/// The name in the trash is the item's own, or with <c>.2</c>, <c>.3</c>... after it when the trash holds one by that
/// name already; the <c>.trashinfo</c> file is made first and exclusively, which reserves the name against another
/// program trashing at the same time, and removed again if the move fails. Its <c>Path</c> is absolute for the home
/// trash and relative to the mount's top for a mount's own (so the stick's trash still works mounted elsewhere),
/// URL-escaped; its <c>DeletionDate</c> is local time, as the specification has it.
/// </para>
/// </remarks>
internal static class FreedesktopTrash
{
    private const string InfoExtension = ".trashinfo";

    /// <summary>
    /// Moves the file or folder at <paramref name="path"/> (a symbolic link itself, not what it points to) into the
    /// trash, giving where it is now: in the <c>files</c> folder of the trash it went into. Blocks on the file system.
    /// </summary>
    /// <param name="path">The item's full path.</param>
    /// <param name="homeTrash">The user's home trash: <see cref="HomeTrash"/>, another folder for tests.</param>
    /// <param name="now">The deletion's time, written as local time.</param>
    /// <exception cref="FileNotFoundException">There is nothing at the path.</exception>
    /// <exception cref="IOException">The item can't be moved into a trash: it stays where it was.</exception>
    public static string Trash(string path, string homeTrash, DateTime now)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" isn't a full path.", nameof(path));
        var item = Path.TrimEndingDirectorySeparator(path);
        var name = Path.GetFileName(item);
        if (name.Length == 0 || name is "." or "..") throw new IOException($"\"{path}\" can't be moved into the trash.");
        if (Libc.StatOf(item, followLinks: false, out var errno) is not { } status)
        {
            throw errno == Libc.ENOENT
                ? new FileNotFoundException($"There is nothing at \"{path}\".", path)
                : new IOException($"\"{path}\" can't be read: {Describe(errno)}.", errno);
        }
        // The folder it is in, with links resolved, so that its mount is found from where it really is.
        var folder = RealPath(Path.GetDirectoryName(item)!) ?? throw new IOException($"The folder of \"{path}\" can't be read.");
        item = Path.Join(folder, name);
        var device = (status.DeviceMajor, status.DeviceMinor);

        Directory.CreateDirectory(homeTrash, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (Device(homeTrash) == device)
        {
            if (IsWithin(item, homeTrash)) throw new IOException($"\"{path}\" is in the trash already.");
            return MoveInto(homeTrash, item, item, now);
        }

        var top = MountTop(folder, device);
        var trash = MountTrash(top) ?? throw new IOException($"\"{path}\" can't be moved into the trash: the disk it is on ({top}) has no trash the user may use.");
        if (IsWithin(item, trash)) throw new IOException($"\"{path}\" is in the trash already.");
        return MoveInto(trash, item, Path.GetRelativePath(top, item), now);
    }

    /// <summary>The user's home trash: <c>$XDG_DATA_HOME/Trash</c>, <c>~/.local/share/Trash</c> without it.</summary>
    public static string HomeTrash
    {
        get
        {
            var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrEmpty(data) || !Path.IsPathFullyQualified(data))
                data = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            return Path.Join(data, "Trash");
        }
    }

    /// <summary>
    /// Moves <paramref name="item"/> into <paramref name="trash"/>'s <c>files</c>, its <c>.trashinfo</c> saying it came
    /// from <paramref name="recordedPath"/>.
    /// </summary>
    private static string MoveInto(string trash, string item, string recordedPath, DateTime now)
    {
        const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var files = Path.Join(trash, "files");
        var info = Path.Join(trash, "info");
        Directory.CreateDirectory(files, Private);
        Directory.CreateDirectory(info, Private);
        var contents = Encoding.UTF8.GetBytes(Info(recordedPath, now));
        var name = Path.GetFileName(item);
        for (var n = 1; ; n++)
        {
            var candidate = n == 1 ? name : string.Create(CultureInfo.InvariantCulture, $"{name}.{n}");
            var infoFile = Path.Join(info, candidate + InfoExtension);
            var target = Path.Join(files, candidate);
            // An entry in files without its info (left by a program that failed part way) keeps its name too.
            if (Path.Exists(target)) continue;
            FileStream stream;
            try
            {
                stream = new FileStream(infoFile, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                });
            }
            catch (IOException) when (File.Exists(infoFile) || Directory.Exists(infoFile))
            {
                continue;
            }
            using (stream) stream.Write(contents);
            var errno = Libc.Rename(item, target);
            if (errno == 0) return target;
            File.Delete(infoFile);
            if (errno == Libc.EEXIST) continue;
            throw new IOException($"\"{item}\" can't be moved into the trash: {Describe(errno)}.", errno);
        }
    }

    /// <summary>The <c>.trashinfo</c> file's text.</summary>
    internal static string Info(string recordedPath, DateTime now) =>
        string.Create(CultureInfo.InvariantCulture, $"[Trash Info]\nPath={Escape(recordedPath)}\nDeletionDate={now.ToLocalTime():yyyy-MM-ddTHH:mm:ss}\n");

    /// <summary>A path URL-escaped as the specification asks: every byte of its UTF-8 but unreserved ones and <c>/</c> as <c>%XX</c>.</summary>
    internal static string Escape(string path)
    {
        var builder = new StringBuilder(path.Length);
        foreach (var b in Encoding.UTF8.GetBytes(path))
        {
            if (b is (>= (byte)'a' and <= (byte)'z') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'0' and <= (byte)'9')
                or (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~' or (byte)'/')
            {
                builder.Append((char)b);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return builder.ToString();
    }

    /// <summary>The top of the mount <paramref name="folder"/> is on: the highest folder above it on <paramref name="device"/>.</summary>
    private static string MountTop(string folder, (uint, uint) device)
    {
        var top = folder;
        while (Path.GetDirectoryName(top) is { } parent && Device(parent) == device) top = parent;
        return top;
    }

    /// <summary>The trash of the mount at <paramref name="top"/> the user may use, made if need be; null if none.</summary>
    private static string? MountTrash(string top)
    {
        var uid = Libc.getuid().ToString(CultureInfo.InvariantCulture);
        var shared = Path.Join(top, ".Trash");
        // An administrator's .Trash counts only as a real folder with the sticky bit, which another user can't fake.
        if (Libc.StatOf(shared, followLinks: false, out _) is { } status
            && (status.Mode & Libc.FileTypeBits) == Libc.Directory && (status.Mode & Libc.Sticky) != 0)
        {
            var own = Path.Join(shared, uid);
            if (UsableTrash(own)) return own;
        }
        var single = Path.Join(top, ".Trash-" + uid);
        return UsableTrash(single) ? single : null;
    }

    /// <summary>Whether the user's trash at <paramref name="path"/> is (or could be made) a folder of their own, not a link.</summary>
    private static bool UsableTrash(string path)
    {
        try
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return Libc.StatOf(path, followLinks: false, out _) is { } status
            && (status.Mode & Libc.FileTypeBits) == Libc.Directory && status.Uid == Libc.getuid();
    }

    private static (uint, uint)? Device(string path) =>
        Libc.StatOf(path, followLinks: true, out _) is { } status ? (status.DeviceMajor, status.DeviceMinor) : null;

    private static bool IsWithin(string item, string folder)
    {
        var real = RealPath(folder) ?? folder;
        return item.Equals(real, StringComparison.Ordinal) || item.StartsWith(Path.TrimEndingDirectorySeparator(real) + "/", StringComparison.Ordinal);
    }

    private static unsafe string? RealPath(string path)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(path) + 1];
        Encoding.UTF8.GetBytes(path, bytes);
        var resolved = stackalloc byte[Libc.PATH_MAX];
        fixed (byte* p = bytes)
        {
            return Libc.realpath(p, resolved) is null ? null : System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)resolved);
        }
    }

    private static string Describe(int errno) => System.Runtime.InteropServices.Marshal.GetPInvokeErrorMessage(errno);
}
