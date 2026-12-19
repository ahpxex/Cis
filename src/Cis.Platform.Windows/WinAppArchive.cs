using System.IO.Compression;

namespace Cis.Platform.Windows;

/// <summary>
/// Unpacks an app's folder (<see cref="WinAppFolder"/>) from a zip archive that holds it with its folder: one folder at
/// the top, the app's files in it, as Explorer's "Compress to ZIP file", <c>tar -a -c -f app.zip "My App"</c> and
/// <c>ZipFile.CreateFromDirectory(..., includeBaseDirectory: true)</c> make it.
/// </summary>
/// <remarks>
/// <para>
/// The archive is the publisher's (its SHA-256 is in the signed feed), but it is unpacked as if it weren't: no absolute
/// path, drive or <c>..</c>; no name Windows would take for something else (a device such as <c>CON</c> or <c>COM1</c>,
/// an alternate data stream after a <c>:</c>, one ending in a dot or a space, which Windows drops); no entry twice,
/// whatever its case (Windows' names aren't told apart by case) or however a backslash in it is read; no symbolic link
/// or other special file (an app folder for Windows holds files and folders); at most <see cref="MaxEntries"/> entries and
/// <see cref="MaxBytes"/> bytes unpacked (counted as they come, whatever the archive says). Files are only ever made
/// new, never written over what is there, and nothing is written through a link or junction.
/// </para>
/// </remarks>
internal static class WinAppArchive
{
    public const int MaxEntries = 200_000;

    public const long MaxBytes = 16L * 1024 * 1024 * 1024;

    // st_mode's file types, in the high half of the external attributes of an archive made on a Unix system.
    private const int TypeMask = 0xF000;
    private const int TypeDirectory = 0x4000;
    private const int TypeFile = 0x8000;

    // ERROR_FILE_EXISTS and ERROR_ALREADY_EXISTS.
    private const int FileExists = unchecked((int)0x80070050);
    private const int AlreadyExists = unchecked((int)0x800700B7);

    private sealed record Item(string Path, ZipArchiveEntry Entry, bool IsFolder);

    /// <summary>
    /// Unpacks the archive read from <paramref name="archive"/> (which stays open) into <paramref name="destination"/>
    /// (an empty folder of the caller's) and returns the path of the app's folder there.
    /// </summary>
    /// <exception cref="UpdateInstallException">It isn't an app folder's archive, or holds what none should (<see cref="UpdateInstallProblem.InvalidArchive"/>), or the disk failed.</exception>
    public static string Extract(Stream archive, string destination, CancellationToken cancellation)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException ex)
        {
            throw Invalid($"it isn't a zip archive ({ex.Message})");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Failed(ex);
        }
        using (zip)
        {
            if (zip.Entries.Count > MaxEntries) throw Invalid($"it has more than {MaxEntries} entries");
            var items = Classify(zip);
            var top = TopFolder(items);
            var root = Path.GetFullPath(destination);
            long written = 0;
            try
            {
                foreach (var item in items)
                {
                    cancellation.ThrowIfCancellationRequested();
                    EnsureParent(root, item.Path);
                    var full = Path.Combine(root, item.Path);
                    if (item.IsFolder)
                    {
                        if (!IsFolder(root, item.Path)) Directory.CreateDirectory(full);
                    }
                    else
                    {
                        written = WriteFile(item, full, written, cancellation);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw Failed(ex);
            }
            catch (InvalidDataException ex)
            {
                throw Invalid($"an entry can't be read ({ex.Message})");
            }
            return Path.Combine(root, top);
        }
    }

    /// <summary>The entries to write, in the archive's order, each named as a relative path with '/' between its parts.</summary>
    private static List<Item> Classify(ZipArchive zip)
    {
        var items = new List<Item>();
        // Every path, and every folder a path implies, told apart as Windows tells names apart: not by case.
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            // An archive made by an older Windows tool may separate the parts with a backslash.
            var name = entry.FullName.Replace('\\', '/');
            var named = name.EndsWith('/');
            var mode = (entry.ExternalAttributes >> 16) & 0xFFFF;
            var isFolder = (mode & TypeMask) switch
            {
                // No Unix attributes (an archive made on Windows): a folder is named with a slash at the end.
                0 => named,
                TypeDirectory => true,
                TypeFile => false,
                _ => throw Invalid($"'{name}' is a symbolic link or other special file, which an app's folder for Windows doesn't hold"),
            };
            if (named && !isFolder) throw Invalid($"'{name}' is named as a folder but isn't one");
            var path = Normalize(name);
            if (isFolder)
            {
                if (files.Contains(path)) throw Invalid($"it has '{path}' as a file and a folder");
                if (!folders.Add(path)) throw Invalid($"it has the folder '{path}' twice");
            }
            else
            {
                if (folders.Contains(path)) throw Invalid($"it has '{path}' as a file and a folder");
                if (!files.Add(path)) throw Invalid($"it has '{path}' twice");
            }
            items.Add(new Item(path, entry, isFolder));
        }
        // A file where an entry's folder is to be.
        foreach (var item in items)
        {
            for (var at = item.Path.IndexOf('/', StringComparison.Ordinal); at >= 0; at = item.Path.IndexOf('/', at + 1))
            {
                if (files.Contains(item.Path[..at])) throw Invalid($"it has '{item.Path[..at]}' as a file and a folder");
            }
        }
        return items;
    }

    /// <summary>The one folder at the top that everything is in.</summary>
    private static string TopFolder(List<Item> items)
    {
        string? top = null;
        foreach (var item in items)
        {
            var slash = item.Path.IndexOf('/', StringComparison.Ordinal);
            var first = slash < 0 ? item.Path : item.Path[..slash];
            if (slash < 0 && !item.IsFolder) throw Invalid($"'{first}' isn't in an app's folder");
            if (top is null) top = first;
            else if (!string.Equals(top, first, StringComparison.OrdinalIgnoreCase)) throw Invalid($"it holds '{top}' and '{first}', and an update is one app's folder");
        }
        return top ?? throw Invalid("it is empty");
    }

    // Names Windows takes for devices, in any folder and with any extension: CON, CON.txt.
    private static readonly string[] s_devices =
    [
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    ];

    /// <summary>An entry's path ('/' between its parts, no folder's slash at the end), each part a plain file name.</summary>
    internal static string Normalize(string name)
    {
        var path = name.EndsWith('/') ? name[..^1] : name;
        if (path.Length == 0) throw Invalid("it has an entry with no name");
        foreach (var part in path.Split('/'))
        {
            if (part is "" or "." or "..") throw Invalid($"it has an entry named '{name}', outside of where it is unpacked or not a plain path");
            if (part.Length > 255) throw Invalid($"it has a name longer than Windows allows in '{name}'");
            foreach (var c in part)
            {
                if (c < ' ' || c is '<' or '>' or ':' or '"' or '|' or '?' or '*') throw Invalid($"it has an entry named '{name}', which Windows can't hold or reads as something else");
            }
            if (part[^1] is '.' or ' ') throw Invalid($"it has an entry named '{name}', ending in a dot or a space, which Windows drops");
            var stem = part.AsSpan();
            var dot = stem.IndexOf('.');
            if (dot >= 0) stem = stem[..dot];
            stem = stem.TrimEnd(' ');
            foreach (var device in s_devices)
            {
                if (stem.Equals(device, StringComparison.OrdinalIgnoreCase)) throw Invalid($"it has an entry named '{name}', a name Windows keeps for a device");
            }
        }
        return path;
    }

    /// <summary>Makes the entry's folders as needed, each after checking that what is there is a folder and not a link.</summary>
    private static void EnsureParent(string root, string path)
    {
        for (var at = path.IndexOf('/', StringComparison.Ordinal); at >= 0; at = path.IndexOf('/', at + 1))
        {
            var folder = path[..at];
            if (!IsFolder(root, folder)) Directory.CreateDirectory(Path.Combine(root, folder));
        }
    }

    /// <summary>
    /// Whether a folder is at <paramref name="path"/> (false when nothing is); refuses a link or junction, or a file
    /// where a folder is to be. Looks at the entry itself, not what a link there points to.
    /// </summary>
    private static bool IsFolder(string root, string path)
    {
        var attributes = new FileInfo(Path.Combine(root, path)).Attributes;
        if ((int)attributes == -1) return false;
        if ((attributes & FileAttributes.ReparsePoint) != 0) throw Invalid($"it writes into '{path}', a link");
        if ((attributes & FileAttributes.Directory) == 0) throw Invalid($"it writes '{path}' where a file is");
        return true;
    }

    private static long WriteFile(Item item, string full, long written, CancellationToken cancellation)
    {
        FileStream output;
        try
        {
            // Never over anything there: a name Windows takes for another (a short 8.3 name, say) is refused.
            output = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (IOException ex) when (ex.HResult is FileExists or AlreadyExists)
        {
            throw Invalid($"it has '{item.Path}', which Windows takes for another of its entries");
        }
        using (output)
        using (var input = item.Entry.Open())
        {
            var buffer = new byte[64 * 1024];
            long length = 0;
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                length += read;
                written += read;
                if (length > item.Entry.Length) throw Invalid($"'{item.Path}' is longer than the archive says");
                if (written > MaxBytes) throw Invalid($"it unpacks to more than {MaxBytes} bytes");
                output.Write(buffer, 0, read);
            }
            if (length != item.Entry.Length) throw Invalid($"'{item.Path}' is shorter than the archive says");
        }
        return written;
    }

    private static UpdateInstallException Invalid(string why) =>
        new(UpdateInstallProblem.InvalidArchive, $"The update's archive isn't an app's folder: {why}.");

    private static UpdateInstallException Failed(Exception ex) =>
        new(UpdateInstallProblem.Failed, $"The update couldn't be unpacked: {ex.Message}", ex);
}
