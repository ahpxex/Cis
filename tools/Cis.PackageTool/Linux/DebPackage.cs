using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Cis.PackageTool;

/// <summary>
/// A Debian package (deb(5)): an <c>ar</c> archive of the format's version, a tar of what is said about the package and
/// a tar of its files. It has no scripts of its own: dpkg's triggers bring the desktop's caches of desktop entries, MIME
/// types and icons up to date when files in their folders change.
/// </summary>
internal static class DebPackage
{
    public static string Write(AppDescription app, PackageTree tree, string folder, DateTimeOffset time, Action<string> say)
    {
        var architecture = PackageTree.Architecture(app, ("amd64", "arm64"));
        var version = PackageTree.PackageVersion(app.Version);
        var path = Path.Combine(folder, $"{app.PackageName}_{version}_{architecture}.deb");
        tree.AddContent($"usr/share/doc/{app.PackageName}/copyright", Encoding.UTF8.GetBytes(Copyright(app)));

        long size = 0;
        var sums = new StringBuilder();
        foreach (var entry in tree.Entries)
        {
            // As dpkg counts Installed-Size: files in whole kibibytes, anything else as one.
            size += entry.IsFile ? (entry.Length + 1023) / 1024 : 1;
            if (!entry.IsFile) continue;
            using var content = entry.Open();
#pragma warning disable CA5351 // The format's own checksum, which debsums finds damaged files by; nothing trusts it.
            sums.Append(CultureInfo.InvariantCulture, $"{Convert.ToHexStringLower(MD5.HashData(content))}  {entry.Path}\n");
#pragma warning restore CA5351
        }
        var control = Tar(time,
        [
            new PackageEntry("control", PackageEntry.PlainMode) { Content = Encoding.UTF8.GetBytes(Control(app, tree, architecture, version, size, say)) },
            new PackageEntry("md5sums", PackageEntry.PlainMode) { Content = Encoding.UTF8.GetBytes(sums.ToString()) },
        ]);

        // The files' archive goes to disk first: ar wants its length before it.
        var data = $"{path}.data";
        try
        {
            using (var file = File.Create(data)) Tar(file, time, tree.Entries);
            using var output = File.Create(path);
            output.Write("!<arch>\n"u8);
            Member(output, "debian-binary", time, new MemoryStream("2.0\n"u8.ToArray()));
            Member(output, "control.tar.gz", time, new MemoryStream(control));
            using var written = File.OpenRead(data);
            Member(output, "data.tar.gz", time, written);
        }
        finally
        {
            File.Delete(data);
        }
        return path;
    }

    private static string Control(AppDescription app, PackageTree tree, string architecture, string version, long size, Action<string> say)
    {
        var control = new StringBuilder();
        void Field(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value)) control.Append(CultureInfo.InvariantCulture, $"{name}: {value}\n");
        }
        Field("Package", app.PackageName);
        Field("Version", version);
        Field("Architecture", architecture);
        Field("Maintainer", app.Maintainer);
        Field("Installed-Size", size.ToString(CultureInfo.InvariantCulture));
        Field("Depends", string.Join(", ", Depends(app, tree, say)));
        Field("Recommends", string.Join(", ", SystemLibraries.DebianRecommended));
        Field("Suggests", string.Join(", ", SystemLibraries.DebianSuggested));
        Field("Section", "misc");
        Field("Priority", "optional");
        Field("Homepage", app.Homepage);
        // The first line is the summary; the others are indented by a blank, an empty one a lone '.'.
        var lines = app.Text().Split('\n').Skip(1).Select(l => l.TrimEnd()).ToList();
        while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        Field("Description", string.Join("\n ", lines.Select(l => l.Length == 0 ? "." : l).Prepend(app.Summary)));
        return control.ToString();
    }

    /// <summary>What it needs installed, from what its code is linked to and what the framework loads.</summary>
    public static IReadOnlyList<string> Depends(AppDescription app, PackageTree tree, Action<string> say)
    {
        var (libraries, versions) = tree.Needs();
        var depends = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var library in libraries)
        {
            if (SystemLibraries.Debian(library) is not { } package)
            {
                say($"Note: the app is linked to {library}, whose Debian package cis-package doesn't know: name it in CisDebianDepends.");
            }
            else if (package != "libc6")
            {
                depends.Add(package);
            }
        }
        var glibc = versions.Where(v => v.Version.StartsWith("GLIBC_", StringComparison.Ordinal)).Select(v => Version.TryParse(v.Version[6..], out var parsed) ? parsed : new Version(0, 0)).DefaultIfEmpty(new Version(0, 0)).Max()!;
        depends.Add(glibc.Major > 0 ? $"libc6 (>= {glibc})" : "libc6");
        depends.UnionWith(SystemLibraries.Loaded.Select(l => l.Debian));
        if (!app.InvariantGlobalization) depends.Add(SystemLibraries.DebianIcu);
        if (tree.NeedsRuntime) depends.Add($"dotnet-runtime-{tree.RuntimeVersion(app)}");
        var all = depends.ToList();
        if (app.DebianDepends is { } more) all.AddRange(more.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return all;
    }

    private static string Copyright(AppDescription app) => $"""
        Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/
        Upstream-Name: {app.Name}{(app.Homepage is { } homepage ? $"\nSource: {homepage}" : "")}

        Files: *
        Copyright: {app.Publisher}
        License: {app.License ?? "proprietary"}

        """.ReplaceLineEndings("\n");

    private static byte[] Tar(DateTimeOffset time, IReadOnlyCollection<PackageEntry> entries)
    {
        var output = new MemoryStream();
        Tar(output, time, entries);
        return output.ToArray();
    }

    private static void Tar(Stream output, DateTimeOffset time, IReadOnlyCollection<PackageEntry> entries) => TarGz.Write(output, time, entries, prefix: "./");

    private static void Member(Stream output, string name, DateTimeOffset time, Stream content)
    {
        var header = string.Create(CultureInfo.InvariantCulture, $"{name,-16}{time.ToUnixTimeSeconds(),-12}{"0",-6}{"0",-6}{"100644",-8}{content.Length,-10}`\n");
        output.Write(Encoding.ASCII.GetBytes(header));
        content.CopyTo(output);
        // Members start on even bytes.
        if (content.Length % 2 != 0) output.WriteByte((byte)'\n');
    }
}
