using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Cis.PackageTool;

/// <summary>
/// An RPM package in the format rpm 4 and 6 read (version 4: a lead, a header of digests, a header saying what the
/// package is and has, and a gzip-compressed cpio archive of its files), written without rpmbuild. Tags are rpm's own
/// (rpmtag.h). It isn't signed: a repository signs its packages (<c>rpmsign --addsign</c> adds a signature to this
/// one), and dnf installs a file given to it without one. Like the Debian package it has no scripts; the desktop's packages
/// bring their caches up to date with file triggers.
/// </summary>
internal static class RpmPackage
{
    private const int Less = 1 << 1;
    private const int Greater = 1 << 2;
    private const int Equal = 1 << 3;
    private const int RpmLibrary = 1 << 24;

    private const int Sha256 = 8;

    /// <summary>The package's own release of this version of the app.</summary>
    private const string Release = "1";

    public static string Write(AppDescription app, PackageTree tree, string folder, DateTimeOffset time)
    {
        var architecture = PackageTree.Architecture(app, ("x86_64", "aarch64"));
        var version = PackageTree.PackageVersion(app.Version);
        var name = $"{app.PackageName}-{version}-{Release}";
        var path = Path.Combine(folder, $"{name}.{architecture}.rpm");
        // Folders other packages have too (/usr/bin, the icon theme's) are theirs; rpm makes a missing one itself.
        var entries = tree.Entries.Where(e => !e.IsDirectory || tree.IsOwnFolder(e.Path)).ToList();

        var payload = $"{path}.payload";
        try
        {
            long unpacked;
            byte[] unpackedHash;
            using (var file = File.Create(payload))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
                using var counted = new HashingStream(gzip, hash);
                Cpio(counted, entries, time);
                unpacked = counted.Written;
                unpackedHash = hash.GetHashAndReset();
            }
            byte[] payloadHash;
            long payloadLength;
            using (var file = File.OpenRead(payload))
            {
                payloadLength = file.Length;
                payloadHash = SHA256.HashData(file);
            }
            var header = Header(app, tree, entries, time, architecture, version, payloadHash, unpackedHash);
            if (header.Length + payloadLength > int.MaxValue || unpacked > int.MaxValue) throw new PackageException("The app is larger than two gigabytes, which this rpm format's sizes don't hold.");

            var signature = new RpmHeader(region: 62);
#pragma warning disable CA5350, CA5351 // The format's own checksums, beside the SHA-256: older rpms look for them.
            signature.Add(269, Convert.ToHexStringLower(SHA1.HashData(header)));
            signature.Add(273, Convert.ToHexStringLower(SHA256.HashData(header)));
            signature.Add(1000, (int)(header.Length + payloadLength));
            using (var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5))
#pragma warning restore CA5350, CA5351
            using (var file = File.OpenRead(payload))
            {
                md5.AppendData(header);
                var buffer = new byte[1 << 16];
                for (int read; (read = file.Read(buffer)) > 0;) md5.AppendData(buffer, 0, read);
                signature.Add(1004, md5.GetHashAndReset());
            }
            signature.Add(1007, (int)unpacked);

            using var output = File.Create(path);
            output.Write(Lead(name));
            var digests = signature.ToArray();
            output.Write(digests);
            // The next header starts on eight bytes.
            output.Write(new byte[(8 - (digests.Length % 8)) % 8]);
            output.Write(header);
            using var written = File.OpenRead(payload);
            written.CopyTo(output);
        }
        finally
        {
            File.Delete(payload);
        }
        return path;
    }

    /// <summary>What rpm 2 read; only its magic, version and header kind still count.</summary>
    private static byte[] Lead(string name)
    {
        var lead = new byte[96];
        ((ReadOnlySpan<byte>)[0xED, 0xAB, 0xEE, 0xDB, 3, 0]).CopyTo(lead);
        BinaryPrimitives.WriteInt16BigEndian(lead.AsSpan(8), 1);
        var text = Encoding.UTF8.GetBytes(name);
        text.AsSpan(0, Math.Min(text.Length, 65)).CopyTo(lead.AsSpan(10));
        BinaryPrimitives.WriteInt16BigEndian(lead.AsSpan(76), 1);
        BinaryPrimitives.WriteInt16BigEndian(lead.AsSpan(78), 5);
        return lead;
    }

    private static byte[] Header(AppDescription app, PackageTree tree, List<PackageEntry> entries, DateTimeOffset time, string architecture, string version, byte[] payloadHash, byte[] unpackedHash)
    {
        var header = new RpmHeader(region: 63);
        var seconds = unchecked((int)(uint)time.ToUnixTimeSeconds());
        header.Add(100, ["C"]);
        header.Add(1000, app.PackageName);
        header.Add(1001, version);
        header.Add(1002, Release);
        header.AddLocalized(1004, app.Summary);
        header.AddLocalized(1005, app.Text());
        header.Add(1006, seconds);
        header.Add(1007, "localhost");
        header.Add(1009, checked((int)Math.Min(int.MaxValue, entries.Sum(e => e.Length))));
        header.Add(1011, app.Publisher);
        header.Add(1014, app.License ?? "Proprietary");
        header.Add(1015, app.Maintainer);
        header.AddLocalized(1016, "Unspecified");
        if (app.Homepage is { } homepage) header.Add(1020, homepage);
        header.Add(1021, "linux");
        header.Add(1022, architecture);
        header.Add(1044, $"{app.PackageName}-{version}-{Release}.src.rpm");
        header.Add(1064, "4.18.0");
        header.Add(1124, "cpio");
        header.Add(1125, "gzip");
        header.Add(1126, "9");
        header.Add(1132, $"{architecture}-linux");
        header.Add(5062, "utf-8");
        header.Add(5092, [Convert.ToHexStringLower(payloadHash)]);
        header.Add(5093, Sha256);
        header.Add(5097, [Convert.ToHexStringLower(unpackedHash)]);

        // Sorted: rpm looks a path up among them by halves.
        var folders = entries.Select(e => FolderOf(e.Path)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        header.Add(1028, entries.ConvertAll(e => checked((int)(e.Target is { } t ? Encoding.UTF8.GetByteCount(t) : e.Length))));
        header.AddShorts(1030, entries.ConvertAll(e => e.StatMode));
        header.AddShorts(1033, entries.ConvertAll(_ => 0));
        header.Add(1034, entries.ConvertAll(_ => seconds));
        header.Add(1035, entries.ConvertAll(Digest));
        header.Add(1036, entries.ConvertAll(e => e.Target ?? ""));
        header.Add(1037, entries.ConvertAll(_ => 0));
        header.Add(1039, entries.ConvertAll(_ => "root"));
        header.Add(1040, entries.ConvertAll(_ => "root"));
        header.Add(1045, entries.ConvertAll(_ => -1));
        header.Add(1095, entries.ConvertAll(_ => 1));
        header.Add(1096, [.. Enumerable.Range(1, entries.Count)]);
        header.Add(1097, entries.ConvertAll(_ => ""));
        header.Add(1116, entries.ConvertAll(e => folders.IndexOf(FolderOf(e.Path))));
        header.Add(1117, entries.ConvertAll(e => e.Path[(e.Path.LastIndexOf('/') + 1)..]));
        header.Add(1118, folders);
        header.Add(5011, Sha256);

        header.Add(1047, [app.PackageName, $"{app.PackageName}({(architecture == "x86_64" ? "x86-64" : "aarch-64")})"]);
        header.Add(1112, [Equal, Equal]);
        header.Add(1113, [$"{version}-{Release}", $"{version}-{Release}"]);

        Dependencies(header, Requires(app, tree), name: 1049, version: 1050, flags: 1048);
        Dependencies(header, [.. SystemLibraries.RpmRecommended.Select(r => (r, 0, ""))], name: 5046, version: 5047, flags: 5048);
        Dependencies(header, [.. SystemLibraries.RpmSuggested.Select(s => (s, 0, ""))], name: 5049, version: 5050, flags: 5051);
        return header.ToArray();
    }

    /// <summary>A path's folder as the header has it: from the root and with its slash ("/usr/bin/").</summary>
    private static string FolderOf(string path) => $"/{path[..(path.LastIndexOf('/') + 1)]}";

    private static string Digest(PackageEntry entry)
    {
        if (!entry.IsFile) return "";
        using var content = entry.Open();
        return Convert.ToHexStringLower(SHA256.HashData(content));
    }

    private static void Dependencies(RpmHeader header, IReadOnlyList<(string Name, int Flags, string Version)> list, int name, int version, int flags)
    {
        header.Add(name, [.. list.Select(d => d.Name)]);
        header.Add(flags, [.. list.Select(d => d.Flags)]);
        header.Add(version, [.. list.Select(d => d.Version)]);
    }

    /// <summary>
    /// What it needs, as rpm's own generators name it: each library by its soname, and by the symbol versions its code
    /// was linked with; then what rpm itself must understand to install the package.
    /// </summary>
    public static IReadOnlyList<(string Name, int Flags, string Version)> Requires(AppDescription app, PackageTree tree)
    {
        var (libraries, versions) = tree.Needs();
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var library in libraries.Concat(SystemLibraries.Loaded.Select(l => l.Library)))
        {
            names.Add($"{library}()(64bit)");
        }
        foreach (var (library, version) in versions) names.Add($"{library}({version})(64bit)");
        if (!app.InvariantGlobalization) names.Add(SystemLibraries.RpmIcu);
        if (tree.NeedsRuntime) names.Add($"dotnet-runtime-{tree.RuntimeVersion(app)}");
        var requires = names.Select(n => (n, 0, "")).ToList();
        if (app.RpmRequires is { } more)
        {
            requires.AddRange(more.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Parse));
        }
        foreach (var (feature, since) in (ReadOnlySpan<(string, string)>)
            [("CompressedFileNames", "3.0.4-1"), ("FileDigests", "4.6.0-1"), ("PayloadFilesHavePrefix", "4.0-1"), ("RichDependencies", "4.12.0-1"), ("TildeInVersions", "4.10.0-1")])
        {
            requires.Add(($"rpmlib({feature})", RpmLibrary | Less | Equal, since));
        }
        requires.Sort((a, b) => string.CompareOrdinal(a.Item1, b.Item1));
        return requires;
    }

    /// <summary>"name", or "name &gt;= version" as a spec file has it; a rich dependency, in parentheses, as it is.</summary>
    private static (string Name, int Flags, string Version) Parse(string text)
    {
        if (text.StartsWith('(')) return (text, 0, "");
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1) return (parts[0], 0, "");
        var flags = parts.Length == 3 ? parts[1] switch { "=" => Equal, ">=" => Greater | Equal, "<=" => Less | Equal, ">" => Greater, "<" => Less, _ => 0 } : 0;
        return flags != 0 ? (parts[0], flags, parts[2]) : throw new PackageException($"CisRpmRequires has '{text}', which isn't a package or capability, or one with a version (name >= 1.0).");
    }

    /// <summary>The files as a cpio archive of the "new" ASCII format, their names under "./".</summary>
    private static void Cpio(Stream output, List<PackageEntry> entries, DateTimeOffset time)
    {
        var inode = 0;
        var buffer = new byte[1 << 16];
        foreach (var entry in entries)
        {
            var link = entry.Target is { } target ? Encoding.UTF8.GetBytes(target) : null;
            var length = link?.Length ?? entry.Length;
            Member(output, $"./{entry.Path}", ++inode, entry.StatMode, entry.IsDirectory ? 2 : 1, time.ToUnixTimeSeconds(), length);
            if (link is not null)
            {
                output.Write(link);
            }
            else if (entry.IsFile)
            {
                using var content = entry.Open();
                long copied = 0;
                for (int read; (read = content.Read(buffer)) > 0; copied += read) output.Write(buffer, 0, read);
                if (copied != length) throw new PackageException($"{entry.Source} changed while it was packaged.");
            }
            Pad(output, length);
        }
        Member(output, "TRAILER!!!", 0, 0, 1, 0, 0);
    }

    private static void Member(Stream output, string name, int inode, int mode, int links, long time, long length)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        // Magic, inode, mode, user, group, links, time, size, device (major, minor), node's device, name's length, check.
        var header = string.Create(CultureInfo.InvariantCulture, $"070701{inode:x8}{mode:x8}{0:x8}{0:x8}{links:x8}{time:x8}{length:x8}{0:x8}{1:x8}{0:x8}{0:x8}{bytes.Length + 1:x8}{0:x8}");
        output.Write(Encoding.ASCII.GetBytes(header));
        output.Write(bytes);
        output.WriteByte(0);
        Pad(output, header.Length + bytes.Length + 1);
    }

    private static void Pad(Stream output, long length) => output.Write(new byte[(4 - (int)(length % 4)) % 4]);

    /// <summary>Passes on what is written to it, hashed and counted.</summary>
    private sealed class HashingStream(Stream inner, IncrementalHash hash) : Stream
    {
        public long Written { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            hash.AppendData(buffer);
            Written += buffer.Length;
            inner.Write(buffer);
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
