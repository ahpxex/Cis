using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// Unpacking an update's archive: what <c>ditto</c> makes comes out whole (modes, links, the signatures kept in extended
/// attributes), and an archive made to write elsewhere, or to hold what no bundle should, is refused.
/// </summary>
public sealed class BundleArchiveTests : IDisposable
{
    private const int FolderMode = 0x4000 | 0b111_101_101;
    private const int FileMode = 0x8000 | 0b110_100_100;
    private const int LinkMode = 0xA000 | 0b111_101_101;

    private readonly string _root = Directory.CreateTempSubdirectory("cis-archive-").FullName;
    private int _count;

    public void Dispose()
    {
        MacUpdateInstaller.DeleteQuietly(_root);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string NewFolder(string name) => Directory.CreateDirectory(System.IO.Path.Combine(_root, $"{name}-{_count++}")).FullName;

    /// <summary>An archive of <paramref name="entries"/> as they are given: name, Unix type and mode, content (a link's is its target).</summary>
    private string Zip(params (string Name, int Mode, string Content)[] entries) =>
        Zip(entries.Select(e => (e.Name, e.Mode, Encoding.UTF8.GetBytes(e.Content))).ToArray());

    private string Zip(params (string Name, int Mode, byte[] Content)[] entries)
    {
        var path = System.IO.Path.Combine(_root, $"made-{_count++}.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var (name, mode, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                entry.ExternalAttributes = unchecked(mode << 16);
                using var stream = entry.Open();
                stream.Write(content);
            }
        }
        return path;
    }

    private string Extract(string archive) => MacBundleArchive.Extract(archive, System.IO.Path.Combine(NewFolder("out"), "new"), Token);

    private void Refused(string archive, string because)
    {
        var refusal = Assert.Throws<UpdateInstallException>(() => Extract(archive));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);
        Assert.Contains(because, refusal.Message, StringComparison.Ordinal);
        // Nothing written beside or above where it unpacks.
        Assert.False(File.Exists(System.IO.Path.Combine(_root, "escape")));
        Assert.False(Directory.Exists(System.IO.Path.Combine(_root, "escape")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_bundle_ditto_zipped_unpacks_whole_and_stays_validly_signed(bool sequester)
    {
        var source = NewFolder("source");
        var bundle = TestBundles.Make(source, "2.0");
        // An attribute other than a signature: not carried over (a quarantine flag, say).
        TestBundles.Run("/usr/bin/xattr", "-w", "com.apple.quarantine", "0081;00000000;Test;", System.IO.Path.Combine(bundle, "Contents", "Resources", "greeting.txt"));
        var zip = TestBundles.Zip(bundle, System.IO.Path.Combine(_root, "bundle.zip"), sequester);

        var unpacked = Extract(zip);

        Assert.Equal("Notes.app", System.IO.Path.GetFileName(unpacked));
        Assert.True(TestBundles.CodesignVerifies(unpacked));
        Assert.Equal("greeting.txt", new FileInfo(System.IO.Path.Combine(unpacked, "Contents", "Resources", "link.txt")).LinkTarget);
        Assert.True(File.GetUnixFileMode(System.IO.Path.Combine(unpacked, "Contents", "MacOS", "Notes")).HasFlag(UnixFileMode.UserExecute));
        var library = Attributes(System.IO.Path.Combine(unpacked, "Contents", "MacOS", "Library.dll"));
        Assert.Contains("com.apple.cs.CodeDirectory", library);
        Assert.Contains("com.apple.cs.CodeSignature", library);
        Assert.DoesNotContain("com.apple.quarantine", Attributes(System.IO.Path.Combine(unpacked, "Contents", "Resources", "greeting.txt")));
        // No AppleDouble file left behind as a file of the bundle.
        Assert.Empty(Directory.GetFiles(unpacked, "._*", SearchOption.AllDirectories));
        Assert.False(Directory.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(unpacked)!, "__MACOSX")));
    }

    private static string[] Attributes(string path)
    {
        // xattr prints the names of a file's attributes, one to a line.
        var start = new System.Diagnostics.ProcessStartInfo("/usr/bin/xattr") { RedirectStandardOutput = true };
        start.ArgumentList.Add(path);
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void Modes_are_kept_but_never_setuid_setgid_or_sticky_and_unlisted_folders_are_made()
    {
        var unpacked = Extract(Zip(
            ("A.app/Contents/MacOS/A", 0x8000 | 0b111_111_101_101, "#!"),
            ("A.app/Contents/Resources/", 0x4000 | 0b001_101_101_101, ""),
            ("A.app/Contents/Resources/r.txt", 0x8000 | 0b100_000_000, "r"),
            ("A.app/Contents/l", LinkMode, "MacOS/A")));

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute, File.GetUnixFileMode(System.IO.Path.Combine(unpacked, "Contents", "MacOS", "A")));
        // A folder the archive made read-only is still the owner's to write (and so to move).
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute, File.GetUnixFileMode(System.IO.Path.Combine(unpacked, "Contents", "Resources")));
        Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(System.IO.Path.Combine(unpacked, "Contents", "Resources", "r.txt")));
        Assert.Equal("MacOS/A", new FileInfo(System.IO.Path.Combine(unpacked, "Contents", "l")).LinkTarget);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute, File.GetUnixFileMode(unpacked));
    }

    [Theory]
    [InlineData(0b111_111_111, 0b111_101_101)]
    [InlineData(0b110_110_110, 0b110_100_100)]
    [InlineData(0b111_111_101, 0b111_101_101)]
    [InlineData(0b110_100_110, 0b110_100_100)]
    public void No_mode_from_the_archive_lets_the_group_or_others_write(int mode, int expected)
    {
        var unpacked = Extract(Zip(
            ("A.app/", 0x4000 | mode, ""),
            ("A.app/Contents/", 0x4000 | mode, ""),
            ("A.app/Contents/f", 0x8000 | mode, "f")));

        Assert.Equal((UnixFileMode)expected, File.GetUnixFileMode(System.IO.Path.Combine(unpacked, "Contents", "f")));
        // A folder is the owner's to write into besides.
        var folder = (UnixFileMode)expected | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Assert.Equal(folder, File.GetUnixFileMode(System.IO.Path.Combine(unpacked, "Contents")));
        Assert.Equal(folder, File.GetUnixFileMode(unpacked));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("A.app/../../escape")]
    [InlineData("/escape")]
    [InlineData("A.app/./x")]
    [InlineData("A.app//x")]
    public void An_entry_named_outside_or_oddly_is_refused(string name)
    {
        Refused(Zip(("A.app/Contents/x", FileMode, "x"), (name, FileMode, "x")), "entry named");
    }

    [Fact]
    public void What_isnt_one_app_bundle_is_refused()
    {
        Refused(Zip(("A.app/x", FileMode, "x"), ("B.app/x", FileMode, "x")), "an update is one app bundle");
        Refused(Zip(("x", FileMode, "x")), "isn't in an app bundle's folder");
        Refused(Zip(("A/x", FileMode, "x")), "isn't an app bundle");
        Refused(Zip((".app/x", FileMode, "x")), "isn't an app bundle");
        Refused(Zip(Array.Empty<(string, int, string)>()), "it is empty");
    }

    [Fact]
    public void Two_entries_for_one_path_are_refused()
    {
        Refused(Zip(("A.app/x", FileMode, "1"), ("A.app/x", FileMode, "2")), "twice");
        Refused(Zip(("A.app/x", FileMode, "1"), ("A.app/x", LinkMode, "y")), "twice");
    }

    [Theory]
    [InlineData(0x2000)] // character device
    [InlineData(0x6000)] // block device
    [InlineData(0x1000)] // named pipe
    [InlineData(0xC000)] // socket
    public void A_special_file_is_refused(int type)
    {
        Refused(Zip(("A.app/x", type | 0b110_110_110, "")), "special file");
    }

    [Fact]
    public void A_link_out_of_the_bundle_is_refused()
    {
        Refused(Zip(("A.app/Contents/l", LinkMode, "/etc/passwd")), "outside the bundle");
        Refused(Zip(("A.app/Contents/l", LinkMode, "../../escape")), "outside the bundle");
        Refused(Zip(("A.app/l", LinkMode, "..")), "outside the bundle");
        // By names alone inside, but through a link to '.' it leads two folders above where it unpacks.
        Refused(Zip(("A.app/k", LinkMode, "."), ("A.app/j", LinkMode, "k/k/k/../../..")), "leads outside the bundle");
        Refused(Zip(("A.app/l", LinkMode, "nothing-here")), "leads to nothing");
        Refused(Zip(("A.app/l", LinkMode, "l")), "leads to nothing");
        Refused(Zip(("A.app/l", LinkMode, new string('a', 2000))), "has a target of");
    }

    [Fact]
    public void Nothing_is_written_through_a_link_or_into_a_file()
    {
        Refused(Zip(("A.app/Contents/Resources/r", FileMode, "r"), ("A.app/l", LinkMode, "Contents"), ("A.app/l/evil", FileMode, "x")), "a symbolic link");
        Refused(Zip(("A.app/f", FileMode, "f"), ("A.app/f/x", FileMode, "x")), "where a file is");
        Refused(Zip(("A.app/f", FileMode, "f"), ("A.app/f/", FolderMode, "")), "twice");
    }

    [Fact]
    public void A_link_is_no_way_in_on_a_volume_that_folds_case()
    {
        var probe = NewFolder("case");
        File.WriteAllText(System.IO.Path.Combine(probe, "X"), "");
        var foldsCase = File.Exists(System.IO.Path.Combine(probe, "x"));
        var archive = Zip(("A.app/Contents/r", FileMode, "r"), ("A.app/L", LinkMode, "Contents"), ("A.app/l/evil", FileMode, "x"));
        if (foldsCase)
        {
            Refused(archive, "a symbolic link");
        }
        else
        {
            var unpacked = Extract(archive);
            Assert.False(File.Exists(System.IO.Path.Combine(unpacked, "Contents", "evil")));
        }
    }

    [Fact]
    public void Attributes_of_a_path_the_archive_doesnt_hold_are_refused()
    {
        Refused(Zip(("A.app/x", FileMode, "x"u8.ToArray()), ("__MACOSX/A.app/._missing", FileMode, AppleDouble([]))), "which it doesn't hold");
    }

    [Fact]
    public void Not_a_zip_is_refused()
    {
        var path = System.IO.Path.Combine(_root, "not.zip");
        File.WriteAllText(path, "PK but not really");
        Refused(path, "isn't a zip archive");
    }

    [Fact]
    public void AppleDouble_attributes_are_read_as_macOS_writes_them()
    {
        var data = AppleDouble([("com.apple.cs.CodeDirectory", [1, 2, 3]), ("com.apple.quarantine", "0081"u8.ToArray()), ("x", [])]);

        var attributes = MacBundleArchive.AppleDoubleAttributes(data, "f");

        Assert.Equal(["com.apple.cs.CodeDirectory", "com.apple.quarantine", "x"], attributes.Select(a => a.Name));
        Assert.Equal([1, 2, 3], attributes[0].Value);
        Assert.Equal("0081"u8.ToArray(), attributes[1].Value);
        Assert.Empty(attributes[2].Value);
        Assert.Empty(MacBundleArchive.AppleDoubleAttributes(AppleDouble([]), "f"));
    }

    [Fact]
    public void Damaged_AppleDouble_is_refused_never_read_past_its_end()
    {
        var data = AppleDouble([("com.apple.cs.CodeDirectory", [1, 2, 3, 4, 5, 6, 7, 8])]);
        for (var length = 0; length < data.Length; length++)
        {
            try
            {
                _ = MacBundleArchive.AppleDoubleAttributes(data.AsSpan(0, length), "f");
            }
            catch (UpdateInstallException ex)
            {
                Assert.Equal(UpdateInstallProblem.InvalidArchive, ex.Problem);
            }
        }
        var random = new Random(7);
        for (var round = 0; round < 2000; round++)
        {
            var damaged = data.ToArray();
            damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            try
            {
                _ = MacBundleArchive.AppleDoubleAttributes(damaged, "f");
            }
            catch (UpdateInstallException ex)
            {
                Assert.Equal(UpdateInstallProblem.InvalidArchive, ex.Problem);
            }
        }
        Assert.Throws<UpdateInstallException>(() => MacBundleArchive.AppleDoubleAttributes("not AppleDouble at all, though long enough"u8, "f"));
    }

    /// <summary>
    /// An AppleDouble file laid out as xnu writes one: a header with two entries (Finder information, holding the
    /// attributes, and an empty resource fork), the <c>ATTR</c> header, the attribute entries aligned to 4 bytes, then
    /// the values.
    /// </summary>
    private static byte[] AppleDouble((string Name, byte[] Value)[] attributes)
    {
        const int FinderInfoAt = 26 + (2 * 12);
        var entries = new List<byte>();
        foreach (var (name, _) in attributes)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name + "\0");
            var size = (11 + nameBytes.Length + 3) & ~3;
            var entry = new byte[size];
            entry[10] = (byte)nameBytes.Length;
            nameBytes.CopyTo(entry, 11);
            entries.AddRange(entry);
        }
        var valuesAt = FinderInfoAt + 32 + 2 + 36 + entries.Count;
        var at = valuesAt;
        var entryBytes = entries.ToArray();
        var offset = 0;
        foreach (var (name, value) in attributes)
        {
            BinaryPrimitives.WriteUInt32BigEndian(entryBytes.AsSpan(offset), (uint)at);
            BinaryPrimitives.WriteUInt32BigEndian(entryBytes.AsSpan(offset + 4), (uint)value.Length);
            at += value.Length;
            offset += (11 + Encoding.UTF8.GetByteCount(name + "\0") + 3) & ~3;
        }
        var total = at;
        var data = new byte[total];
        BinaryPrimitives.WriteUInt32BigEndian(data, 0x00051607);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), 0x00020000);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(24), 2);
        // Entry 9, Finder information: from its start to the end of the attributes.
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(26), 9);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(30), FinderInfoAt);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(34), (uint)(total - FinderInfoAt));
        // Entry 2, the resource fork: empty, at the end.
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(38), 2);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(42), (uint)total);
        var header = data.AsSpan(FinderInfoAt + 34, 36);
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x41545452);
        BinaryPrimitives.WriteUInt32BigEndian(header[8..], (uint)total);
        BinaryPrimitives.WriteUInt32BigEndian(header[12..], (uint)valuesAt);
        BinaryPrimitives.WriteUInt32BigEndian(header[16..], (uint)(total - valuesAt));
        BinaryPrimitives.WriteUInt16BigEndian(header[34..], (ushort)attributes.Length);
        entryBytes.CopyTo(data, FinderInfoAt + 34 + 36);
        at = valuesAt;
        foreach (var (_, value) in attributes)
        {
            value.CopyTo(data, at);
            at += value.Length;
        }
        return data;
    }
}
