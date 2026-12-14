using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Cis.Platform.MacOS;

/// <summary>
/// Unpacks an app bundle from a zip archive as <c>ditto -c -k --keepParent</c> makes it (what Apple's notarization takes,
/// and what <c>cis-update</c> asks for): one <c>.app</c> folder at the top, Unix permissions and symbolic links kept in
/// each entry's external attributes, and extended attributes in AppleDouble entries (<c>__MACOSX/…/._name</c>, or
/// <c>._name</c> beside the file).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ZipFile.ExtractToDirectory(string, string)"/> would write symbolic links as files holding their targets,
/// and drop extended attributes, either of which breaks a bundle's code signature: a framework's <c>Versions/Current</c>
/// is a link, and a file that isn't Mach-O (an assembly beside the executable of an app published without NativeAOT)
/// keeps its signature in <c>com.apple.cs.*</c> attributes. Only those attributes are restored; the others (quarantine,
/// Finder information, resource forks) have no place in a bundle being installed.
/// </para>
/// <para>
/// The archive is the publisher's (its SHA-256 is in the signed feed), but it is unpacked as if it weren't: no absolute
/// path or <c>..</c>, nothing written through a symbolic link, no link pointing out of the bundle, no device or other
/// special file, no entry twice, at most <see cref="MaxEntries"/> entries and <see cref="MaxBytes"/> bytes unpacked
/// (counted as they come, whatever the archive says), modes without setuid, setgid or sticky bits.
/// </para>
/// </remarks>
internal static class MacBundleArchive
{
    public const int MaxEntries = 200_000;

    public const long MaxBytes = 16L * 1024 * 1024 * 1024;

    private const int MaxLinkLength = 1024;
    private const int MaxAppleDoubleLength = 4 * 1024 * 1024;
    private const string MetadataFolder = "__MACOSX/";
    private const string AppleDoublePrefix = "._";
    private const string SignatureAttributePrefix = "com.apple.cs.";

    // st_mode's file types.
    private const int TypeMask = 0xF000;
    private const int TypeDirectory = 0x4000;
    private const int TypeFile = 0x8000;
    private const int TypeLink = 0xA000;

    // rwxr-xr-x: the most an archive's mode gives a file or folder.
    private const int MaxPermissions = 0b111_101_101;

    private enum Kind : byte
    {
        Directory,
        File,
        Link,
    }

    private sealed record Item(string Path, ZipArchiveEntry Entry, Kind Kind, UnixFileMode Mode);

    /// <summary>
    /// Unpacks <paramref name="archive"/> into <paramref name="destination"/> (an empty folder of the caller's) and
    /// returns the path of the bundle there.
    /// </summary>
    /// <exception cref="UpdateInstallException">It isn't a bundle's archive, or holds what no bundle should (<see cref="UpdateInstallProblem.InvalidArchive"/>), or the disk failed.</exception>
    public static string Extract(string archive, string destination, CancellationToken cancellation)
    {
        FileStream stream;
        try
        {
            stream = File.OpenRead(archive);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Failed(ex);
        }
        using (stream) return Extract(stream, destination, cancellation);
    }

    /// <summary>Unpacks the archive read from <paramref name="archive"/> (which stays open) as <see cref="Extract(string, string, CancellationToken)"/> does.</summary>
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
            var (items, metadata) = Classify(zip);
            var bundle = TopFolder(items);
            var root = Path.GetFullPath(destination);
            long written = 0;
            // Every folder made, and the mode it ends with: the archive's, or that of a folder others may read.
            var folders = new Dictionary<string, UnixFileMode>(StringComparer.Ordinal);
            try
            {
                foreach (var item in items)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var full = Path.Combine(root, item.Path);
                    EnsureParent(root, item.Path, folders);
                    switch (item.Kind)
                    {
                        case Kind.Directory:
                            _ = IsFolder(root, item.Path);
                            Directory.CreateDirectory(full, OwnerOnly);
                            // The owner can always go on writing into it, and move it (which updates its '..').
                            folders[item.Path] = item.Mode | OwnerOnly;
                            break;
                        case Kind.File:
                            written = WriteFile(item, full, written, cancellation);
                            break;
                        case Kind.Link:
                            File.CreateSymbolicLink(full, LinkTarget(item, bundle));
                            break;
                    }
                }
                CheckLinksLeadIntoBundle(root, bundle, items);
                foreach (var (path, entry) in metadata)
                {
                    cancellation.ThrowIfCancellationRequested();
                    RestoreSignatureAttributes(root, path, entry);
                }
                // Last, deepest first: a folder the archive makes read-only is still written into until then.
                foreach (var (path, mode) in folders.OrderByDescending(f => f.Key.Length)) File.SetUnixFileMode(Path.Combine(root, path), mode);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw Failed(ex);
            }
            catch (InvalidDataException ex)
            {
                throw Invalid($"an entry can't be read ({ex.Message})");
            }
            return Path.Combine(root, bundle);
        }
    }

    /// <summary>The entries to write, in the archive's order, and the AppleDouble entries by the path they describe.</summary>
    private static (List<Item> Items, Dictionary<string, ZipArchiveEntry> Metadata) Classify(ZipArchive zip)
    {
        var items = new List<Item>();
        var byPath = new Dictionary<string, Item>(StringComparer.Ordinal);
        var metadata = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            if (name.StartsWith(MetadataFolder, StringComparison.Ordinal))
            {
                // ditto --sequesterRsrc: __MACOSX/<folder>/._<name> describes <folder>/<name>.
                if (name.EndsWith('/')) continue;
                var described = Normalize(name[MetadataFolder.Length..]);
                var slash = described.LastIndexOf('/');
                var file = described[(slash + 1)..];
                if (!file.StartsWith(AppleDoublePrefix, StringComparison.Ordinal) || file.Length == AppleDoublePrefix.Length) continue;
                var target = described[..(slash + 1)] + file[AppleDoublePrefix.Length..];
                if (!metadata.TryAdd(target, entry)) throw Invalid($"it describes '{target}' twice");
                continue;
            }
            var path = Normalize(name);
            var mode = (entry.ExternalAttributes >> 16) & 0xFFFF;
            var kind = (mode & TypeMask) switch
            {
                // No Unix attributes (an archive made elsewhere): a folder is named with a slash at the end.
                0 => name.EndsWith('/') ? Kind.Directory : Kind.File,
                TypeDirectory => Kind.Directory,
                TypeFile => Kind.File,
                TypeLink => Kind.Link,
                _ => throw Invalid($"'{path}' is a device or other special file"),
            };
            if (kind != Kind.Directory && name.EndsWith('/')) throw Invalid($"'{path}' is named as a folder but isn't one");
            var permissions = (mode & TypeMask) == 0
                ? kind == Kind.Directory ? (UnixFileMode)0b111_101_101 : (UnixFileMode)0b110_100_100
                // Permissions only, 0755 at most: no setuid, setgid or sticky bit comes from an archive, nor write
                // access for the group or others (who could then change the app after its signature was checked).
                : (UnixFileMode)(mode & MaxPermissions);
            var item = new Item(path, entry, kind, permissions);
            if (!byPath.TryAdd(path, item)) throw Invalid($"it has '{path}' twice");
            items.Add(item);
        }
        // ditto without --sequesterRsrc: <folder>/._<name> beside <folder>/<name>, when it is AppleDouble.
        var sidecars = new HashSet<Item>();
        foreach (var item in items)
        {
            var slash = item.Path.LastIndexOf('/');
            var file = item.Path[(slash + 1)..];
            if (item.Kind != Kind.File || !file.StartsWith(AppleDoublePrefix, StringComparison.Ordinal) || file.Length == AppleDoublePrefix.Length) continue;
            var target = item.Path[..(slash + 1)] + file[AppleDoublePrefix.Length..];
            if (!byPath.ContainsKey(target) || !IsAppleDouble(item.Entry)) continue;
            if (!metadata.TryAdd(target, item.Entry)) throw Invalid($"it describes '{target}' twice");
            sidecars.Add(item);
        }
        if (sidecars.Count > 0) items.RemoveAll(sidecars.Contains);
        foreach (var target in metadata.Keys)
        {
            if (!byPath.TryGetValue(target, out var described) || described.Kind == Kind.Link) throw Invalid($"it has attributes of '{target}', which it doesn't hold");
        }
        return (items, metadata);
    }

    /// <summary>The one folder at the top, a <c>.app</c>, that everything is in.</summary>
    private static string TopFolder(List<Item> items)
    {
        string? top = null;
        foreach (var item in items)
        {
            var slash = item.Path.IndexOf('/', StringComparison.Ordinal);
            var first = slash < 0 ? item.Path : item.Path[..slash];
            if (slash < 0 && item.Kind != Kind.Directory) throw Invalid($"'{first}' isn't in an app bundle's folder");
            if (top is null) top = first;
            else if (top != first) throw Invalid($"it holds '{top}' and '{first}', and an update is one app bundle");
        }
        if (top is null) throw Invalid("it is empty");
        if (!top.EndsWith(".app", StringComparison.Ordinal) || top.Length == ".app".Length) throw Invalid($"'{top}' isn't an app bundle (a folder named .app)");
        return top;
    }

    /// <summary>An entry's path, relative and with no <c>.</c> or <c>..</c>, without a folder's slash at the end.</summary>
    private static string Normalize(string name)
    {
        var path = name.EndsWith('/') ? name[..^1] : name;
        if (path.Length == 0 || path.Contains('\0', StringComparison.Ordinal)) throw Invalid($"it has an entry named '{name}'");
        foreach (var segment in path.Split('/'))
        {
            if (segment is "" or "." or "..") throw Invalid($"it has an entry named '{name}', outside of where it is unpacked or not a plain path");
        }
        return path;
    }

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    // rwxr-xr-x: a folder the archive doesn't list, made for what it holds.
    private const UnixFileMode ReadableFolder = OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    /// <summary>
    /// Makes the entry's folders as needed, each after checking that what is there is a folder and not a link, so
    /// nothing is ever written through a link.
    /// </summary>
    private static void EnsureParent(string root, string path, Dictionary<string, UnixFileMode> folders)
    {
        var at = path.IndexOf('/', StringComparison.Ordinal);
        while (at >= 0)
        {
            var folder = path[..at];
            // Asked of the file system itself, which knows the volume's rules for case and Unicode better than any
            // comparison of names.
            if (!IsFolder(root, folder))
            {
                Directory.CreateDirectory(Path.Combine(root, folder), OwnerOnly);
                folders.TryAdd(folder, ReadableFolder);
            }
            at = path.IndexOf('/', at + 1);
        }
    }

    /// <summary>
    /// Whether a folder is at <paramref name="path"/> (false when nothing is); refuses a link, or a file where a folder
    /// is to be. Looks at the entry itself, not what a link there points to.
    /// </summary>
    private static bool IsFolder(string root, string path)
    {
        var info = new FileInfo(Path.Combine(root, path));
        var attributes = info.Attributes;
        if ((int)attributes == -1) return false;
        if ((attributes & FileAttributes.ReparsePoint) != 0) throw Invalid($"it writes into '{path}', a symbolic link");
        if ((attributes & FileAttributes.Directory) == 0) throw Invalid($"it writes '{path}' where a file is");
        return true;
    }

    private static long WriteFile(Item item, string full, long written, CancellationToken cancellation)
    {
        var options = new FileStreamOptions
        {
            // Never over anything there, a link included.
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        };
        using (var output = new FileStream(full, options))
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
        File.SetUnixFileMode(full, item.Mode);
        return written;
    }

    /// <summary>A link's target, checked: relative, and within the bundle when followed from where the link is.</summary>
    private static string LinkTarget(Item item, string bundle)
    {
        if (item.Entry.Length is 0 or > MaxLinkLength) throw Invalid($"the link '{item.Path}' has a target of {item.Entry.Length} bytes");
        var bytes = new byte[item.Entry.Length];
        using (var input = item.Entry.Open())
        {
            if (input.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) != bytes.Length || input.ReadByte() >= 0)
            {
                throw Invalid($"the link '{item.Path}' isn't the length the archive says");
            }
        }
        string target;
        try
        {
            target = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw Invalid($"the link '{item.Path}' has a target that isn't text");
        }
        if (target.StartsWith('/') || target.Contains('\0', StringComparison.Ordinal)) throw Invalid($"the link '{item.Path}' points to '{target}', outside the bundle");
        // Followed from the link's folder, step by step: never above the bundle's folder.
        var depth = item.Path.Split('/').Length - 1;
        foreach (var segment in target.Split('/'))
        {
            if (segment == "..") depth--;
            else if (segment is not ("" or ".")) depth++;
            if (depth < 1) throw Invalid($"the link '{item.Path}' points to '{target}', outside the bundle {bundle}");
        }
        return target;
    }

    /// <summary>
    /// Checks, once everything is written, that each link leads to something in the bundle with every link on the way
    /// followed: <see cref="LinkTarget"/> reads a target by its names alone, which a link through a link (to <c>.</c>,
    /// then <c>..</c> from there) can lead above. A link that leads nowhere is refused too: no bundle needs one, and
    /// what it names could be made later.
    /// </summary>
    private static void CheckLinksLeadIntoBundle(string root, string bundle, List<Item> items)
    {
        var top = UpdatePosix.ResolvedPath(Path.Combine(root, bundle)) ?? throw new IOException($"The unpacked bundle can't be found at {Path.Combine(root, bundle)}.");
        foreach (var item in items)
        {
            if (item.Kind != Kind.Link) continue;
            var leads = UpdatePosix.ResolvedPath(Path.Combine(root, item.Path)) ?? throw Invalid($"the link '{item.Path}' leads to nothing in the bundle");
            if (leads != top && !leads.StartsWith(top + "/", StringComparison.Ordinal)) throw Invalid($"the link '{item.Path}' leads outside the bundle");
        }
    }

    private static bool IsAppleDouble(ZipArchiveEntry entry)
    {
        if (entry.Length is < 26 or > MaxAppleDoubleLength) return false;
        Span<byte> head = stackalloc byte[4];
        using var input = entry.Open();
        return input.ReadAtLeast(head, 4, throwOnEndOfStream: false) == 4 && BinaryPrimitives.ReadUInt32BigEndian(head) == AppleDoubleMagic;
    }

    private const uint AppleDoubleMagic = 0x00051607;
    private const uint AttributesMagic = 0x41545452; // "ATTR"

    private static void RestoreSignatureAttributes(string root, string path, ZipArchiveEntry entry)
    {
        if (entry.Length > MaxAppleDoubleLength) throw Invalid($"the attributes of '{path}' are too long");
        var data = new byte[entry.Length];
        using (var input = entry.Open())
        {
            if (input.ReadAtLeast(data, data.Length, throwOnEndOfStream: false) != data.Length) throw Invalid($"the attributes of '{path}' are cut short");
        }
        var full = Path.Combine(root, path);
        foreach (var (name, value) in AppleDoubleAttributes(data, path))
        {
            if (!name.StartsWith(SignatureAttributePrefix, StringComparison.Ordinal)) continue;
            SetAttribute(full, name, value);
        }
    }

    private static unsafe void SetAttribute(string path, string name, ReadOnlySpan<byte> value)
    {
        fixed (byte* bytes = value)
        {
            if (UpdatePosix.setxattr(path, name, bytes, (nuint)value.Length, 0, UpdatePosix.NoFollow) != 0)
            {
                throw new IOException($"The attribute {name} of {path} can't be set: {UpdatePosix.Describe(System.Runtime.InteropServices.Marshal.GetLastPInvokeError())}");
            }
        }
    }

    /// <summary>
    /// The extended attributes in an AppleDouble file as macOS writes it (xnu's vfs_xattr.c): a header and entries, the
    /// Finder information entry (9) holding, after its 32 bytes and 2 of padding, an <c>ATTR</c> header and the
    /// attributes, each an offset, a length, flags and a name, aligned to 4 bytes. Offsets are from the file's start.
    /// </summary>
    internal static List<(string Name, byte[] Value)> AppleDoubleAttributes(ReadOnlySpan<byte> data, string path)
    {
        var attributes = new List<(string, byte[])>();
        if (data.Length < 26 || BinaryPrimitives.ReadUInt32BigEndian(data) != AppleDoubleMagic) throw Invalid($"the attributes of '{path}' aren't AppleDouble");
        var count = BinaryPrimitives.ReadUInt16BigEndian(data[24..]);
        if (26 + (count * 12) > data.Length) throw Invalid($"the attributes of '{path}' are cut short");
        for (var i = 0; i < count; i++)
        {
            var entry = data.Slice(26 + (i * 12), 12);
            if (BinaryPrimitives.ReadUInt32BigEndian(entry) != 9) continue;
            var offset = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            if (offset > data.Length || length > data.Length - offset) throw Invalid($"the attributes of '{path}' point outside their file");
            // Finder information alone, with no attributes after it.
            if (length < 32 + 2 + 36) return attributes;
            var header = data.Slice((int)offset + 34, 36);
            if (BinaryPrimitives.ReadUInt32BigEndian(header) != AttributesMagic) return attributes;
            var attributeCount = BinaryPrimitives.ReadUInt16BigEndian(header[34..]);
            var at = (int)offset + 34 + 36;
            for (var a = 0; a < attributeCount; a++)
            {
                if (at + 11 > data.Length) throw Invalid($"the attributes of '{path}' are cut short");
                var valueOffset = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
                var valueLength = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 4)..]);
                var nameLength = data[at + 10];
                if (nameLength == 0 || at + 11 + nameLength > data.Length) throw Invalid($"the attributes of '{path}' are cut short");
                var nameBytes = data.Slice(at + 11, nameLength);
                if (nameBytes[^1] == 0) nameBytes = nameBytes[..^1];
                if (valueOffset > data.Length || valueLength > data.Length - valueOffset) throw Invalid($"the attributes of '{path}' point outside their file");
                string name;
                try
                {
                    name = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(nameBytes);
                }
                catch (DecoderFallbackException)
                {
                    throw Invalid($"an attribute of '{path}' has a name that isn't text");
                }
                if (name.Length == 0 || name.Contains('\0', StringComparison.Ordinal)) throw Invalid($"an attribute of '{path}' has no name");
                attributes.Add((name, data.Slice((int)valueOffset, (int)valueLength).ToArray()));
                at += (11 + nameLength + 3) & ~3;
            }
            return attributes;
        }
        return attributes;
    }

    private static UpdateInstallException Invalid(string why) =>
        new(UpdateInstallProblem.InvalidArchive, $"The update's archive can't be installed: {why}.");

    private static UpdateInstallException Failed(Exception ex) =>
        new(UpdateInstallProblem.Failed, $"The update couldn't be unpacked: {ex.Message}", ex);
}
