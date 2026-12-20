using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Unpacks an app's folder (<see cref="LinuxAppFolder"/>) from a gzip-compressed tar archive that holds it with its
/// folder: one folder at the top, the app's files in it, as <c>tar -czf "Notes-1.4.0.tar.gz" -C publish "Notes"</c>
/// makes it, the way Linux apps are handed out. A tar archive keeps what a zip archive made by most tools doesn't: each
/// file's permissions (the executable's), and symbolic links.
/// </summary>
/// <remarks>
/// <para>
/// The archive is the publisher's (its SHA-256 is in the signed feed), but it is unpacked as if it weren't: no absolute
/// path or <c>..</c>; nothing written through a symbolic link, no link pointing out of the app's folder (by its target's
/// names, then with every link on the way followed), and none that leads nowhere; no hard link (which could name a file
/// outside it), device, pipe or other special file; no entry twice; at most <see cref="MaxEntries"/> entries and
/// <see cref="MaxBytes"/> bytes unpacked (counted as they come, whatever the archive says); permissions of 0755 at most,
/// so no setuid, setgid or sticky bit, nor write access for the group or others, who could change the app after it was
/// checked. Files are only ever made new, never written over what is there. The archive's owners and times aren't
/// applied: the files are the user's, made now.
/// </para>
/// <para>
/// Read as it streams, the way tar is meant to be read: an entry's folders it doesn't list before it are made for it
/// (0755), and a folder's own mode is set last, deepest first, so a read-only folder is still written into until then.
/// The pax and GNU headers that carry long names and other attributes are read by .NET's tar reader; a global pax
/// header changes nothing here and is passed over.
/// </para>
/// </remarks>
internal static class LinuxAppArchive
{
    public const int MaxEntries = 200_000;

    public const long MaxBytes = 16L * 1024 * 1024 * 1024;

    private const int MaxLinkLength = 1024;

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    // rwxr-xr-x: the most an archive's mode gives a file or folder, and the mode of a folder it doesn't list.
    private const UnixFileMode MaxPermissions = OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    /// <summary>
    /// Unpacks the archive read from <paramref name="archive"/> (which stays open) into <paramref name="destination"/>
    /// (an empty folder of the caller's) and returns the path of the app's folder there.
    /// </summary>
    /// <exception cref="UpdateInstallException">It isn't an app folder's archive, or holds what none should (<see cref="UpdateInstallProblem.InvalidArchive"/>), or the disk failed.</exception>
    public static string Extract(Stream archive, string destination, CancellationToken cancellation)
    {
        var root = Path.GetFullPath(destination);
        try
        {
            Span<byte> magic = stackalloc byte[2];
            var start = archive.Position;
            if (archive.ReadAtLeast(magic, 2, throwOnEndOfStream: false) != 2 || magic[0] != 0x1F || magic[1] != 0x8B)
            {
                throw Invalid("it isn't a gzip-compressed tar archive (.tar.gz)");
            }
            archive.Position = start;
            using var gzip = new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true);
            using var reader = new TarReader(gzip, leaveOpen: true);
            return Unpack(reader, root, cancellation);
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or EndOfStreamException)
        {
            throw Invalid($"it can't be read as a tar archive ({ex.Message})");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Failed(ex);
        }
    }

    private static string Unpack(TarReader reader, string root, CancellationToken cancellation)
    {
        string? top = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var links = new List<string>();
        // Every folder made, and the mode it ends with: the archive's, or 0755 for one it doesn't list.
        var folders = new Dictionary<string, UnixFileMode>(StringComparer.Ordinal);
        long written = 0;
        var count = 0;
        while (reader.GetNextEntry() is { } entry)
        {
            cancellation.ThrowIfCancellationRequested();
            if (entry.EntryType == TarEntryType.GlobalExtendedAttributes) continue;
            if (++count > MaxEntries) throw Invalid($"it has more than {MaxEntries} entries");
            if (Normalize(entry.Name) is not { } path) continue;
            var slash = path.IndexOf('/', StringComparison.Ordinal);
            var first = slash < 0 ? path : path[..slash];
            if (slash < 0 && entry.EntryType != TarEntryType.Directory) throw Invalid($"'{first}' isn't in an app's folder");
            if (top is null) top = first;
            else if (top != first) throw Invalid($"it holds '{top}' and '{first}', and an update is one app's folder");
            if (!seen.Add(path)) throw Invalid($"it has '{path}' twice");

            var full = Path.Combine(root, path);
            EnsureParent(root, path, folders);
            var permissions = entry.Mode & MaxPermissions;
            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    if (!IsFolder(root, path)) Directory.CreateDirectory(full, OwnerOnly);
                    // The owner can always go on writing into it, and move it (which updates its '..').
                    folders[path] = permissions | OwnerOnly;
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                    written = WriteFile(entry, path, full, permissions, written, cancellation);
                    break;
                case TarEntryType.SymbolicLink:
                    File.CreateSymbolicLink(full, LinkTarget(path, entry.LinkName));
                    links.Add(path);
                    break;
                case TarEntryType.HardLink:
                    throw Invalid($"'{path}' is a hard link, which an app's folder doesn't hold (archive it with its files as they are)");
                default:
                    throw Invalid($"'{path}' is a device, pipe or other special file ({entry.EntryType})");
            }
        }
        if (top is null) throw Invalid("it is empty");
        var app = Path.Combine(root, top);
        if (!Directory.Exists(app)) throw Invalid($"'{top}' isn't a folder");
        CheckLinksLeadIntoFolder(root, top, links);
        // Last, deepest first: a folder the archive makes read-only is still written into until then.
        foreach (var (path, mode) in folders.OrderByDescending(f => f.Key.Length)) File.SetUnixFileMode(Path.Combine(root, path), mode);
        return app;
    }

    /// <summary>
    /// An entry's path, relative and with no <c>.</c> or <c>..</c>, without a folder's slash at the end; a leading
    /// <c>./</c> (as <c>tar -c ./Notes</c> writes) is taken off. Null for the archive's own root (<c>./</c>), which
    /// names nothing to unpack.
    /// </summary>
    internal static string? Normalize(string name)
    {
        var path = name;
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        if (name.Length == 0) throw Invalid("it has an entry with no name");
        // "./" or ".": the folder the archive was made in.
        if (path is "" or ".") return null;
        if (path.EndsWith('/')) path = path[..^1];
        if (path.Contains('\0', StringComparison.Ordinal)) throw Invalid($"it has an entry named '{name}'");
        foreach (var segment in path.Split('/'))
        {
            if (segment is "" or "." or "..") throw Invalid($"it has an entry named '{name}', outside of where it is unpacked or not a plain path");
        }
        return path;
    }

    /// <summary>
    /// Makes the entry's folders as needed, each after checking that what is there is a folder and not a link, so
    /// nothing is ever written through a link.
    /// </summary>
    private static void EnsureParent(string root, string path, Dictionary<string, UnixFileMode> folders)
    {
        for (var at = path.IndexOf('/', StringComparison.Ordinal); at >= 0; at = path.IndexOf('/', at + 1))
        {
            var folder = path[..at];
            if (IsFolder(root, folder)) continue;
            Directory.CreateDirectory(Path.Combine(root, folder), OwnerOnly);
            folders.TryAdd(folder, MaxPermissions);
        }
    }

    /// <summary>
    /// Whether a folder is at <paramref name="path"/> (false when nothing is); refuses a link, or a file where a folder
    /// is to be. Looks at the entry itself, not what a link there points to.
    /// </summary>
    private static bool IsFolder(string root, string path)
    {
        if (Libc.StatOf(Path.Combine(root, path), followLinks: false, out var errno) is not { } status)
        {
            return errno == Libc.ENOENT ? false : throw new IOException($"'{path}' can't be read: {System.Runtime.InteropServices.Marshal.GetPInvokeErrorMessage(errno)}.");
        }
        var type = status.Mode & Libc.FileTypeBits;
        if (type == Libc.SymbolicLink) throw Invalid($"it writes into '{path}', a symbolic link");
        if (type != Libc.Directory) throw Invalid($"it writes '{path}' where a file is");
        return true;
    }

    private static long WriteFile(TarEntry entry, string path, string full, UnixFileMode permissions, long written, CancellationToken cancellation)
    {
        var options = new FileStreamOptions
        {
            // Never over anything there, a link included.
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        };
        using (var output = new FileStream(full, options))
        {
            if (entry.DataStream is { } input)
            {
                var buffer = new byte[64 * 1024];
                long length = 0;
                int read;
                while ((read = input.Read(buffer)) > 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    length += read;
                    written += read;
                    if (length > entry.Length) throw Invalid($"'{path}' is longer than the archive says");
                    if (written > MaxBytes) throw Invalid($"it unpacks to more than {MaxBytes} bytes");
                    output.Write(buffer, 0, read);
                }
                if (length != entry.Length) throw Invalid($"'{path}' is shorter than the archive says");
            }
            else if (entry.Length != 0)
            {
                throw Invalid($"'{path}' has none of the {entry.Length} bytes the archive says");
            }
        }
        File.SetUnixFileMode(full, permissions);
        return written;
    }

    /// <summary>A link's target, checked: relative, and within the app's folder when followed from where the link is.</summary>
    internal static string LinkTarget(string path, string target)
    {
        if (target.Length == 0 || Encoding.UTF8.GetByteCount(target) > MaxLinkLength) throw Invalid($"the link '{path}' has no target, or one too long");
        if (target.StartsWith('/') || target.Contains('\0', StringComparison.Ordinal)) throw Invalid($"the link '{path}' points to '{target}', outside the app's folder");
        // Followed from the link's folder, step by step: never above the app's folder.
        var depth = path.Split('/').Length - 1;
        foreach (var segment in target.Split('/'))
        {
            if (segment == "..") depth--;
            else if (segment is not ("" or ".")) depth++;
            if (depth < 1) throw Invalid($"the link '{path}' points to '{target}', outside the app's folder");
        }
        return target;
    }

    /// <summary>
    /// Checks, once everything is written, that each link leads to something in the app's folder with every link on the
    /// way followed: <see cref="LinkTarget"/> reads a target by its names alone, which a link through a link (to
    /// <c>.</c>, then <c>..</c> from there) can lead above. A link that leads nowhere is refused too: no app needs one,
    /// and what it names could be made later.
    /// </summary>
    private static void CheckLinksLeadIntoFolder(string root, string top, List<string> links)
    {
        var folder = Libc.RealPath(Path.Combine(root, top)) ?? throw new IOException($"The unpacked folder can't be found at {Path.Combine(root, top)}.");
        foreach (var link in links)
        {
            var leads = Libc.RealPath(Path.Combine(root, link)) ?? throw Invalid($"the link '{link}' leads to nothing in the app's folder");
            if (leads != folder && !leads.StartsWith(folder + "/", StringComparison.Ordinal)) throw Invalid($"the link '{link}' leads outside the app's folder");
        }
    }

    private static UpdateInstallException Invalid(string why) =>
        new(UpdateInstallProblem.InvalidArchive, $"The update's archive isn't an app's folder: {why}.");

    private static UpdateInstallException Failed(Exception ex) =>
        new(UpdateInstallProblem.Failed, $"The update couldn't be unpacked: {ex.Message}", ex);
}
