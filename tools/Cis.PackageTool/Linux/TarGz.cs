using System.Formats.Tar;
using System.IO.Compression;

namespace Cis.PackageTool;

/// <summary>A gzip-compressed tar in GNU's format, whose long names dpkg reads too (it reads no pax headers).</summary>
internal static class TarGz
{
    /// <summary>
    /// Writes <paramref name="entries"/>, each owned by root, their paths behind <paramref name="prefix"/>, which is a
    /// folder of its own where there is one ("./", as a Debian package's archives start).
    /// </summary>
    public static void Write(Stream output, DateTimeOffset time, IEnumerable<PackageEntry> entries, string prefix = "")
    {
        using var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true);
        using var tar = new TarWriter(gzip, TarEntryFormat.Gnu, leaveOpen: true);
        if (prefix.Length > 0) tar.WriteEntry(Member(TarEntryType.Directory, prefix, PackageEntry.FolderMode, time));
        foreach (var entry in entries)
        {
            if (entry.IsDirectory)
            {
                tar.WriteEntry(Member(TarEntryType.Directory, $"{prefix}{entry.Path}/", entry.Mode, time));
            }
            else if (entry.Target is { } target)
            {
                var link = Member(TarEntryType.SymbolicLink, prefix + entry.Path, entry.Mode, time);
                link.LinkName = target;
                tar.WriteEntry(link);
            }
            else
            {
                using var content = entry.Open();
                var file = Member(TarEntryType.RegularFile, prefix + entry.Path, entry.Mode, time);
                file.DataStream = content;
                tar.WriteEntry(file);
            }
        }
    }

    private static GnuTarEntry Member(TarEntryType type, string name, UnixFileMode mode, DateTimeOffset time) =>
        new(type, name) { ModificationTime = time, Mode = mode, UserName = "root", GroupName = "root" };
}
