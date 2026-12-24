using System.Buffers.Binary;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Cis.PackageTool.Tests;

/// <summary>
/// The Linux packages read back by what each format says, on any system. That dpkg, rpm and the AppImage runtime take
/// them is checked by installing them (CI's linux-gallery job; the roadmap's 2.5 has the distributions tried).
/// </summary>
public sealed class LinuxPackageTests : IDisposable
{
    private const string AppFolder = "usr/lib/notes";

    /// <summary>Every path a package has, and its mode; a folder's ends in a slash.</summary>
    private static readonly string[] s_tree =
    [
        "usr/", "usr/bin/", "usr/bin/Notes -> ../lib/notes/Notes", "usr/lib/", "usr/lib/notes/", "usr/lib/notes/Help/", "usr/lib/notes/Help/Read me.txt 644",
        "usr/lib/notes/Notes 755", "usr/lib/notes/cis-app.json 644",
    ];

    private readonly TestApp _app = new TestApp().ForLinux();

    private readonly List<string> _said = [];

    public void Dispose() => _app.Dispose();

    private string Make(string format, string runtimeIdentifier = "linux-x64", params (string, string?)[] values)
    {
        var app = _app.Describe(runtimeIdentifier, [("formats", format), .. values]);
        var tree = new PackageTree(app);
        return format switch
        {
            "deb" => DebPackage.Write(app, tree, _app.Output, TestApp.Time, _said.Add),
            "rpm" => RpmPackage.Write(app, tree, _app.Output, TestApp.Time),
            _ => AppImage.Write(app, tree, _app.Output, TestApp.Time, _ => TestApp.Elf(program: true, [], [])),
        };
    }

    // ---- what is in them -------------------------------------------------------------------------------------------

    [Fact]
    public void A_deb_is_an_archive_of_its_control_file_and_its_files()
    {
        var path = Make("deb", values: [("description", "Keeps notes\n\nEverywhere.\n\nAlways."), ("maintainer", "Ann <ann@example.org>"), ("homepage", "https://example.org"), ("version", "1.2.0-beta.1")]);
        Assert.Equal("notes_1.2.0~beta.1_amd64.deb", Path.GetFileName(path));
        var members = ReadAr(File.ReadAllBytes(path));
        Assert.Equal(["debian-binary", "control.tar.gz", "data.tar.gz"], members.Select(m => m.Name));
        Assert.Equal("2.0\n", Encoding.ASCII.GetString(members[0].Content));

        var control = ReadTar(members[1].Content).ToDictionary(e => e.Name, e => Encoding.UTF8.GetString(e.Content));
        Assert.Equal(["./", "./control", "./md5sums"], control.Keys);
        var fields = control["./control"];
        Assert.StartsWith("Package: notes\nVersion: 1.2.0~beta.1\nArchitecture: amd64\nMaintainer: Ann <ann@example.org>\nInstalled-Size: ", fields, StringComparison.Ordinal);
        Assert.Contains("\nHomepage: https://example.org\n", fields, StringComparison.Ordinal);
        Assert.EndsWith("\nDescription: Keeps notes\n Everywhere.\n .\n Always.\n", fields, StringComparison.Ordinal);
        // The newest symbol version its code needs, compared as versions: 2.35 is after 2.4.
        Assert.Contains("libc6 (>= 2.35), ", fields, StringComparison.Ordinal);
        Assert.Contains("libwayland-client0", fields, StringComparison.Ordinal);
        Assert.Contains("libicu76 | ", fields, StringComparison.Ordinal);
        Assert.Empty(_said);

        var files = ReadTar(members[2].Content);
        foreach (var line in s_tree) Assert.Contains("./" + line, files.Select(f => f.Line));
        Assert.Contains("./usr/share/applications/org.example.notes.desktop 644", files.Select(f => f.Line));
        Assert.Contains("./usr/share/icons/hicolor/48x48/apps/org.example.notes.png 644", files.Select(f => f.Line));
        Assert.Contains("./usr/share/doc/notes/copyright 644", files.Select(f => f.Line));
        // debsums' list has each file, by its content.
#pragma warning disable CA5351 // The format's own checksum.
        var sums = files.Where(f => f.Content.Length > 0).Select(f => $"{Convert.ToHexStringLower(MD5.HashData(f.Content))}  {f.Name[2..]}");
#pragma warning restore CA5351
        Assert.Equal(sums, control["./md5sums"].TrimEnd('\n').Split('\n'));
    }

    [Fact]
    public void An_rpm_has_its_headers_digests_and_files()
    {
        var path = Make("rpm", "linux-arm64", ("version", "1.2.0-beta.1"), ("license", "MIT"));
        Assert.Equal("notes-1.2.0~beta.1-1.aarch64.rpm", Path.GetFileName(path));
        var package = File.ReadAllBytes(path);
        Assert.Equal([0xED, 0xAB, 0xEE, 0xDB, 3], package[..5]);

        var signature = ReadHeader(package, 96, out var signatureEnd);
        var start = (signatureEnd + 7) / 8 * 8;
        var header = ReadHeader(package, start, out var payload);
        // What rpm checks before it reads on: the header's digest, and the payload's in the header.
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(package.AsSpan(start, payload - start))), signature[273].Texts[0]);
        Assert.Equal(package.Length - start, signature[1000].Numbers[0]);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(package.AsSpan(payload))), header[5092].Texts[0]);

        Assert.Equal(("notes", "1.2.0~beta.1", "1"), (header[1000].Texts[0], header[1001].Texts[0], header[1002].Texts[0]));
        Assert.Equal(("aarch64", "linux", "MIT"), (header[1022].Texts[0], header[1021].Texts[0], header[1014].Texts[0]));
        var requires = header[1049].Texts;
        Assert.Contains("libc.so.6(GLIBC_2.35)(64bit)", requires);
        Assert.Contains("libwayland-client.so.0()(64bit)", requires);
        Assert.Contains("rpmlib(TildeInVersions)", requires);
        Assert.Equal(requires.Count, header[1048].Numbers.Count);
        Assert.Equal(requires.Order(StringComparer.Ordinal), requires);

        var paths = header[1117].Texts.Select((name, i) => header[1118].Texts[header[1116].Numbers[i]] + name).ToList();
        // The folders every package shares aren't this one's: removing it would take them, or fail on them.
        Assert.DoesNotContain("/usr/bin", paths);
        Assert.Contains("/usr/lib/notes", paths);
        Assert.Contains("/usr/bin/Notes", paths);

        using var gzip = new GZipStream(new MemoryStream(package, payload, package.Length - payload), CompressionMode.Decompress);
        var files = ReadCpio(gzip);
        Assert.Equal(paths, files.Select(f => f.Name[1..]));
        for (var i = 0; i < files.Count; i++)
        {
            Assert.Equal(header[1030].Numbers[i], files[i].Mode);
            Assert.Equal(header[1035].Texts[i], files[i].Mode >> 12 == 8 ? Convert.ToHexStringLower(SHA256.HashData(files[i].Content)) : "");
        }
        Assert.Equal("../lib/notes/Notes", Encoding.UTF8.GetString(files.Single(f => f.Name == "./usr/bin/Notes").Content));
        Assert.Equal(0x81ED, files.Single(f => f.Name == "./usr/lib/notes/Notes").Mode);
    }

    [Fact]
    public void An_AppImage_is_the_runtime_with_a_file_system_of_the_app()
    {
        // A file of several blocks, one of them that doesn't get smaller.
        var large = new byte[300_000];
        new Random(1).NextBytes(large.AsSpan(0, 140_000));
        _ = _app.Write("large.bin", large);
        var path = Make("appimage");
        Assert.Equal("Cis-Notes-1.2.0-x86_64.AppImage", Path.GetFileName(path));
        if (!OperatingSystem.IsWindows()) Assert.Equal(PackageEntry.ProgramMode, File.GetUnixFileMode(path));

        var runtime = TestApp.Elf(program: true, [], []);
        var image = File.ReadAllBytes(path);
        Assert.True(image.AsSpan().StartsWith(runtime));
        var files = new SquashReader(image[runtime.Length..]).Read();
        foreach (var line in s_tree) Assert.Contains(line, files.Select(f => f.Line));
        Assert.Contains($"AppRun -> {AppFolder}/Notes", files.Select(f => f.Line));
        Assert.Contains("org.example.notes.desktop -> usr/share/applications/org.example.notes.desktop", files.Select(f => f.Line));
        Assert.Contains(files, f => f.Line.StartsWith(".DirIcon -> ", StringComparison.Ordinal) && f.Line.Contains("256x256", StringComparison.Ordinal));
        Assert.Equal(large, files.Single(f => f.Line == $"{AppFolder}/large.bin 644").Content);
        Assert.Equal(TestApp.Picture(256).Length, files.Single(f => f.Line == "usr/share/pixmaps/org.example.notes.png 644").Content.Length);
    }

    [Theory]
    [InlineData("deb")]
    [InlineData("rpm")]
    [InlineData("appimage")]
    public void The_same_app_and_time_make_the_same_bytes(string format)
    {
        var first = File.ReadAllBytes(Make(format));
        Assert.Equal(first, File.ReadAllBytes(Make(format)));
    }

    // ---- what they need ----------------------------------------------------------------------------------------------

    [Fact]
    public void An_app_that_needs_the_runtime_depends_on_it_and_one_that_brings_it_does_not()
    {
        _ = _app.Write("Notes.dll", [1]);
        _ = _app.Write("Notes.runtimeconfig.json", """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}}""");
        var app = _app.Describe("linux-x64", ("debian-depends", "sqlite3 (>= 3.40), fonts-noto"), ("rpm-requires", "sqlite >= 3.40, (a or b)"), ("invariant-globalization", "true"));
        var depends = DebPackage.Depends(app, new PackageTree(app), _said.Add);
        Assert.Contains("dotnet-runtime-10.0", depends);
        Assert.DoesNotContain(depends, d => d.StartsWith("libicu", StringComparison.Ordinal));
        Assert.Equal(["sqlite3 (>= 3.40)", "fonts-noto"], depends.TakeLast(2));
        var requires = RpmPackage.Requires(app, new PackageTree(app));
        Assert.Contains(("sqlite", 12, "3.40"), requires);
        Assert.Contains(("(a or b)", 0, ""), requires);

        _ = _app.Write("libhostfxr.so", TestApp.Elf(program: false, ["libstdc++.so.6"], []));
        depends = DebPackage.Depends(app, new PackageTree(app), _said.Add);
        Assert.DoesNotContain("dotnet-runtime-10.0", depends);
        Assert.Contains("libstdc++6", depends);
    }

    [Fact]
    public void A_library_of_the_apps_own_is_not_asked_of_the_system_and_an_unknown_one_is_said()
    {
        _ = _app.Write("libown.so", TestApp.Elf(program: false, ["libc.so.6", "libstrange.so.3"], []));
        _ = _app.Write("libplugin.so", TestApp.Elf(program: false, ["libown.so"], []));
        var app = _app.Describe("linux-x64");
        var tree = new PackageTree(app);
        Assert.Equal(["libc.so.6", "libm.so.6", "libstrange.so.3"], tree.Needs().Libraries);
        _ = DebPackage.Depends(app, tree, _said.Add);
        Assert.Contains("libstrange.so.3", Assert.Single(_said), StringComparison.Ordinal);
        // A library is read by what loads it, not run.
        Assert.Equal(PackageEntry.PlainMode, tree.Find($"{AppFolder}/libown.so")!.Mode);
    }

    [Fact]
    public void What_is_not_a_Linux_program_or_is_damaged_is_refused()
    {
        _ = _app.Write("Notes", TestApp.Pe(0));
        Assert.Contains("isn't a Linux program", Assert.Throws<PackageException>(() => Make("deb")).Message, StringComparison.Ordinal);
        var whole = TestApp.Elf(program: true, ["libc.so.6"], [("libc.so.6", ["GLIBC_2.17"])]);
        for (var length = 64; length < whole.Length; length++)
        {
            var path = _app.Write("Notes", whole[..length]);
            _ = Assert.Throws<PackageException>(() => Elf.Read(path));
        }
        _ = Assert.Throws<PackageException>(() => Make("deb", "linux-riscv64"));
    }

    // ---- the AppImage runtime --------------------------------------------------------------------------------------

    [Fact]
    public void A_runtime_that_is_not_the_one_pinned_is_not_used_nor_kept()
    {
        var cache = Path.Combine(_app.Root, "cache");
        Uri? asked = null;
        var refused = Assert.Throws<PackageException>(() => AppImageRuntime.Get("x86_64", given: null, cache, address =>
        {
            asked = address;
            return TestApp.Elf(program: true, [], []);
        }));
        Assert.Contains("its SHA-256 is", refused.Message, StringComparison.Ordinal);
        Assert.Equal("https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-x86_64", asked!.AbsoluteUri);
        Assert.False(Directory.Exists(cache));

        // One in the cache that was changed is downloaded again; without a network, the project can name a file.
        _ = Directory.CreateDirectory(cache);
        File.WriteAllBytes(Path.Combine(cache, "appimage-runtime-20251108-x86_64"), [1, 2, 3]);
        var offline = Assert.Throws<PackageException>(() => AppImageRuntime.Get("x86_64", given: null, cache, _ => throw new HttpRequestException("no route")));
        Assert.Contains("CisAppImageRuntime", offline.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_runtime_the_project_names_is_taken_as_it_is()
    {
        var own = TestApp.Elf(program: true, [], []);
        Assert.Equal(own, AppImageRuntime.Get("x86_64", _app.Write("runtime", own), _app.Root, _ => throw new InvalidOperationException()));
        _ = Assert.Throws<PackageException>(() => AppImageRuntime.Get("x86_64", _app.Write("runtime", "a page"), _app.Root, _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void The_update_archive_has_the_folder_under_the_apps_name()
    {
        var app = _app.Describe("linux-x64");
        var files = ReadTar(File.ReadAllBytes(UpdateArchive.WriteLinux(app, _app.Output, TestApp.Time)));
        Assert.Equal("Cis Notes/", files[0].Line);
        Assert.Contains("Cis Notes/Notes 755", files.Select(f => f.Line));
        Assert.Contains("Cis Notes/share/applications/org.example.notes.desktop 644", files.Select(f => f.Line));
    }

    // ---- readers of the formats ------------------------------------------------------------------------------------

    /// <summary>One thing in an archive; its line is its path, then its mode, its link's target, or a slash for a folder.</summary>
    private sealed record Item(string Name, string Line, int Mode, byte[] Content);

    private static List<(string Name, byte[] Content)> ReadAr(byte[] archive)
    {
        Assert.True(archive.AsSpan().StartsWith("!<arch>\n"u8));
        var members = new List<(string, byte[])>();
        for (var at = 8; at < archive.Length;)
        {
            Assert.Equal("`\n", Encoding.ASCII.GetString(archive, at + 58, 2));
            var length = int.Parse(Encoding.ASCII.GetString(archive, at + 48, 10), CultureInfo.InvariantCulture);
            members.Add((Encoding.ASCII.GetString(archive, at, 16).TrimEnd(), archive[(at + 60)..(at + 60 + length)]));
            at += 60 + length + (length % 2);
        }
        return members;
    }

    private static List<Item> ReadTar(byte[] archive)
    {
        using var reader = new TarReader(new GZipStream(new MemoryStream(archive), CompressionMode.Decompress));
        var items = new List<Item>();
        while (reader.GetNextEntry(copyData: true) is { } entry)
        {
            Assert.Equal((0, 0), (entry.Uid, entry.Gid));
            Assert.Equal(TestApp.Time, entry.ModificationTime);
            var content = new MemoryStream();
            entry.DataStream?.CopyTo(content);
            var line = entry.EntryType switch
            {
                TarEntryType.Directory => entry.Name.TrimEnd('/') + "/",
                TarEntryType.SymbolicLink => $"{entry.Name} -> {entry.LinkName}",
                _ => $"{entry.Name} {Convert.ToString((int)entry.Mode, 8)}",
            };
            items.Add(new Item(entry.Name, line, (int)entry.Mode, content.ToArray()));
        }
        return items;
    }

    private static List<Item> ReadCpio(Stream stream)
    {
        var archive = new MemoryStream();
        stream.CopyTo(archive);
        var bytes = archive.ToArray();
        var items = new List<Item>();
        for (var at = 0; ;)
        {
            int Field(int index) => int.Parse(Encoding.ASCII.GetString(bytes, at + 6 + (index * 8), 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            Assert.Equal("070701", Encoding.ASCII.GetString(bytes, at, 6));
            var (mode, length, nameLength) = (Field(1), Field(6), Field(11));
            var name = Encoding.UTF8.GetString(bytes, at + 110, nameLength - 1);
            if (name == "TRAILER!!!") return items;
            var content = (at + 110 + nameLength + 3) / 4 * 4;
            items.Add(new Item(name, name, mode, bytes[content..(content + length)]));
            at = (content + length + 3) / 4 * 4;
        }
    }

    /// <summary>One of an rpm's headers: each tag's texts or numbers. Its region must cover it, as rpm checks.</summary>
    private static Dictionary<int, (List<string> Texts, List<int> Numbers)> ReadHeader(byte[] package, int at, out int end)
    {
        int Big(int place) => BinaryPrimitives.ReadInt32BigEndian(package.AsSpan(place));
        Assert.Equal([0x8E, 0xAD, 0xE8, 1], package[at..(at + 4)]);
        var (count, length) = (Big(at + 8), Big(at + 12));
        var store = at + 16 + (count * 16);
        end = store + length;
        var values = new Dictionary<int, (List<string>, List<int>)>();
        for (var i = 0; i < count; i++)
        {
            var entry = at + 16 + (i * 16);
            var (tag, type, place, items) = (Big(entry), Big(entry + 4), store + Big(entry + 8), Big(entry + 12));
            if (i == 0)
            {
                // The region's own entry: its trailer says how far back the index starts.
                Assert.Equal((7, 16, -count * 16), (type, items, Big(place + 8)));
                Assert.Equal(end, place + 16);
                continue;
            }
            var texts = new List<string>();
            var numbers = new List<int>();
            for (var j = 0; j < items; j++)
            {
                if (type == 3)
                {
                    numbers.Add(BinaryPrimitives.ReadUInt16BigEndian(package.AsSpan(place + (j * 2))));
                }
                else if (type == 4)
                {
                    numbers.Add(Big(place + (j * 4)));
                }
                else if (type is 6 or 8 or 9)
                {
                    var zero = Array.IndexOf(package, (byte)0, place);
                    texts.Add(Encoding.UTF8.GetString(package, place, zero - place));
                    place = zero + 1;
                }
            }
            values.Add(tag, (texts, numbers));
        }
        return values;
    }

    /// <summary>Reads a squashfs 4.0 of zlib blocks without fragments, from what the format's description says.</summary>
    private sealed class SquashReader(byte[] image)
    {
        private readonly int _blockSize = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(12));

        private long Long(int at) => BinaryPrimitives.ReadInt64LittleEndian(image.AsSpan(at));

        public List<Item> Read()
        {
            Assert.True(image.AsSpan().StartsWith("hsqs"u8));
            Assert.Equal((4, 0), (image[28], image[30]));
            Assert.Equal(1 << image[22], _blockSize);
            Assert.True(Long(40) <= image.Length);
            Assert.Equal(0, image.Length % 4096);
            // The owners' table: one id, of root.
            Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(Table((int)Long((int)Long(48)))));
            var items = new List<Item>();
            Folder(Long(32), "", items);
            Assert.Equal(BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(4)), items.Count + 1);
            return items;
        }

        private static byte[] Inflate(byte[] data)
        {
            using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
            var output = new MemoryStream();
            zlib.CopyTo(output);
            return output.ToArray();
        }

        /// <summary>A table's metadata blocks from the one at <paramref name="at"/>, as far as they go on.</summary>
        private byte[] Table(int at)
        {
            var data = new MemoryStream();
            while (at + 2 <= image.Length)
            {
                int header = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(at));
                var length = header & 0x7FFF;
                if (length == 0 || at + 2 + length > image.Length) break;
                var block = image[(at + 2)..(at + 2 + length)];
                try
                {
                    var unpacked = (header & 0x8000) != 0 ? block : Inflate(block);
                    data.Write(unpacked);
                    // Every block but a table's last is full.
                    if (unpacked.Length < 8192) break;
                }
                catch (InvalidDataException)
                {
                    break;
                }
                at += 2 + length;
            }
            return data.ToArray();
        }

        private void Folder(long reference, string path, List<Item> items)
        {
            var inode = Table((int)(Long(64) + (reference >> 16))).AsSpan((int)(reference & 0xFFFF));
            int type = BinaryPrimitives.ReadUInt16LittleEndian(inode);
            // A folder's inode, basic or extended: where its listing is, and how long.
            var (block, length, offset) = type == 1
                ? (BinaryPrimitives.ReadInt32LittleEndian(inode[16..]), BinaryPrimitives.ReadUInt16LittleEndian(inode[24..]), BinaryPrimitives.ReadUInt16LittleEndian(inode[26..]))
                : (BinaryPrimitives.ReadInt32LittleEndian(inode[24..]), BinaryPrimitives.ReadInt32LittleEndian(inode[20..]), BinaryPrimitives.ReadUInt16LittleEndian(inode[34..]));
            var listing = Table((int)Long(72) + block).AsSpan(offset, length - 3).ToArray();
            string? before = null;
            for (var at = 0; at < listing.Length;)
            {
                var count = BinaryPrimitives.ReadInt32LittleEndian(listing.AsSpan(at)) + 1;
                Assert.InRange(count, 1, 256);
                var start = BinaryPrimitives.ReadInt32LittleEndian(listing.AsSpan(at + 4));
                at += 12;
                for (; count > 0; count--)
                {
                    int place = BinaryPrimitives.ReadUInt16LittleEndian(listing.AsSpan(at));
                    var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(listing.AsSpan(at + 6)) + 1;
                    var name = Encoding.UTF8.GetString(listing, at + 8, nameLength);
                    at += 8 + nameLength;
                    // Sorted: the kernel stops looking at the first name past the one it wants.
                    Assert.True(string.CompareOrdinal(before, name) < 0);
                    before = name;
                    Entry(((long)start << 16) | (uint)place, path + name, items);
                }
            }
        }

        private void Entry(long reference, string path, List<Item> items)
        {
            var inode = Table((int)(Long(64) + (reference >> 16))).AsSpan((int)(reference & 0xFFFF)).ToArray();
            int type = BinaryPrimitives.ReadUInt16LittleEndian(inode);
            int mode = BinaryPrimitives.ReadUInt16LittleEndian(inode.AsSpan(2));
            if (type is 1 or 8)
            {
                items.Add(new Item(path, path + "/", mode, []));
                Folder(reference, path + "/", items);
            }
            else if (type == 3)
            {
                var target = Encoding.UTF8.GetString(inode, 24, BinaryPrimitives.ReadInt32LittleEndian(inode.AsSpan(20)));
                items.Add(new Item(path, $"{path} -> {target}", mode, []));
            }
            else
            {
                Assert.Equal(2, type);
                var at = BinaryPrimitives.ReadInt32LittleEndian(inode.AsSpan(16));
                Assert.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(inode.AsSpan(20)));
                var length = BinaryPrimitives.ReadInt32LittleEndian(inode.AsSpan(28));
                var content = new MemoryStream();
                for (var i = 0; i < (length + _blockSize - 1) / _blockSize; i++)
                {
                    var size = BinaryPrimitives.ReadInt32LittleEndian(inode.AsSpan(32 + (i * 4)));
                    var stored = (size & (1 << 24)) != 0;
                    size &= (1 << 24) - 1;
                    // A block of zeros takes no place.
                    if (size == 0) content.Write(new byte[Math.Min(_blockSize, length - (i * _blockSize))]);
                    else content.Write(stored ? image[at..(at + size)] : Inflate(image[at..(at + size)]));
                    at += size;
                }
                Assert.Equal(length, content.Length);
                items.Add(new Item(path, $"{path} {Convert.ToString(mode, 8)}", mode, content.ToArray()));
            }
        }
    }
}
