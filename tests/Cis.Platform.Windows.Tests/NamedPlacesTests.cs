using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Cis.Interop.Windows;
using FilePath = System.IO.Path;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// Files that name a place on another computer (shortcuts, links to pages, folders' <c>desktop.ini</c>), as anyone could
/// send: saying what opens one or showing its icon asks that computer nothing. The computer is one at an address kept for
/// documentation (192.0.2.0/24, RFC 5737), which never answers, so asking it anything takes Windows many seconds.
/// </summary>
public sealed class NamedPlacesTests : IDisposable
{
    private const string Share = @"\\192.0.2.1\share";

    // Far less than a connection that isn't answered takes to be given up (about 20 seconds), and ample for the shell.
    private static readonly TimeSpan s_atOnce = TimeSpan.FromSeconds(8);

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-places-");
    private readonly UiThread _ui = new();
    private readonly WinShellWorker _shell = new();
    private readonly WinFileImages _images;

    public NamedPlacesTests() => _images = new WinFileImages(_ui.Dispatcher, () => _shell);

    public void Dispose()
    {
        _shell.Dispose();
        _ui.Dispose();
        _folder.Delete(recursive: true);
    }

    private string Write(string name, byte[] content)
    {
        var path = FilePath.Combine(_folder.FullName, name);
        Directory.CreateDirectory(FilePath.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    private string Write(string name, string content) => Write(name, Encoding.Latin1.GetBytes(content));

    // Shortcuts are read on the shell's thread.
    private bool StaysLocal(string path) => _ui.Wait(_shell.Run(() => WinNamedPlaces.StaysLocal(path)), path);

    private static T AtOnce<T>(Func<T> ask, string what)
    {
        var watch = Stopwatch.StartNew();
        var answer = ask();
        Assert.True(watch.Elapsed < s_atOnce, $"{what} took {watch.Elapsed.TotalSeconds:0.0} s, as asking {Share} does.");
        return answer;
    }

    /// <summary>
    /// A shortcut as MS-SHLLINK lays it out, each part there if it is given: the header; the target as an ID list, as
    /// every shortcut Windows makes has it (built from the path alone, so making the shortcut asks nothing either); link
    /// information giving a file on a share; the icon's location; and the block giving the target with environment variables.
    /// </summary>
    private static byte[] Shortcut(string? target = null, string? share = null, string? file = null, string? icon = null, string? expanded = null)
    {
        const uint HasLinkTargetIDList = 0x1, HasLinkInfo = 0x2, HasIconLocation = 0x40, IsUnicode = 0x80, HasExpString = 0x200;
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(0x4Cu);
        writer.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
        writer.Write(IsUnicode | (target is null ? 0 : HasLinkTargetIDList) | (share is null ? 0 : HasLinkInfo) | (icon is null ? 0 : HasIconLocation) | (expanded is null ? 0 : HasExpString));
        writer.Write(0x20u); // The target is a file (FILE_ATTRIBUTE_ARCHIVE).
        writer.Write(new byte[24]); // Its times,
        writer.Write(new byte[8]); // its size, the icon's index.
        writer.Write(1u); // SW_SHOWNORMAL
        writer.Write(new byte[12]);
        if (target is not null)
        {
            var list = IdList(target);
            writer.Write((ushort)list.Length);
            writer.Write(list);
        }
        if (share is not null)
        {
            var name = Encoding.Latin1.GetBytes(share + "\0");
            var suffix = Encoding.Latin1.GetBytes(file + "\0");
            var relative = 0x14 + name.Length;
            writer.Write((uint)(0x1C + relative + suffix.Length));
            writer.Write(0x1Cu);
            writer.Write(2u); // CommonNetworkRelativeLinkAndPathSuffix
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(0x1Cu);
            writer.Write((uint)(0x1C + relative));
            writer.Write((uint)relative);
            writer.Write(2u); // ValidNetType
            writer.Write(0x14u);
            writer.Write(0u);
            writer.Write(0x20000u); // WNNC_NET_LANMAN
            writer.Write(name);
            writer.Write(suffix);
        }
        if (icon is not null)
        {
            writer.Write((ushort)icon.Length);
            writer.Write(Encoding.Unicode.GetBytes(icon));
        }
        if (expanded is not null)
        {
            writer.Write(0x314u);
            writer.Write(0xA0000001u);
            var ansi = new byte[260];
            Encoding.Latin1.GetBytes(expanded, ansi);
            var wide = new byte[520];
            Encoding.Unicode.GetBytes(expanded, wide);
            writer.Write(ansi);
            writer.Write(wide);
        }
        writer.Write(0u);
        return bytes.ToArray();
    }

    /// <summary>The bytes of the shell's ID list of <paramref name="path"/>: items beginning with their length, up to one of none.</summary>
    private static unsafe byte[] IdList(string path)
    {
        var list = (byte*)Shell32.SHSimpleIDListFromPath(path);
        Assert.True(list is not null, path);
        try
        {
            var length = 0;
            while (*(ushort*)(list + length) is > 0 and var item) length += item;
            return new ReadOnlySpan<byte>(list, length + 2).ToArray();
        }
        finally
        {
            Ole32.CoTaskMemFree(list);
        }
    }

    [Fact]
    public void A_shortcut_to_another_computer_names_its_app_by_the_extension_and_asks_the_computer_nothing()
    {
        var apps = new WinDefaultApps(_ui.Dispatcher, () => _shell, _images, "Cis tests", null, false, static _ => false);
        var text = _ui.Wait(apps.FindAsync(DefaultAppTarget.Extension("txt")), "the app of .txt");
        Assert.NotNull(text);
        var named = Write("to.lnk", Shortcut(Share + @"\report.txt"));
        Assert.Equal(Share + @"\report.txt", AtOnce(() => _ui.Wait(_shell.Run(() => WinShell.ShortcutTarget(named)), "its target"), "Reading a shortcut"));
        Assert.Equal(text, AtOnce(() => _ui.Wait(apps.FindForFileAsync(named), "its app"), "The app of a shortcut"));
        // Another shortcut isn't read there, and a folder there, or a file no app opens, has none.
        foreach (var file in (string[])["other.lnk", "folder", "a.cisunknown"])
        {
            var path = Write("to.lnk", Shortcut($@"{Share}\{file}"));
            Assert.Null(AtOnce(() => _ui.Wait(apps.FindForFileAsync(path), "no app"), $"The app of a shortcut to {file}"));
        }
        // Shortcuts no Windows writes, which give the target only where opening one would look: either answer, but at once.
        foreach (var content in (byte[][])[Shortcut(share: Share, file: "report.txt"), Shortcut(expanded: Share + @"\report.txt"), Shortcut(expanded: @"\\?\UNC\192.0.2.1\share\report.txt")])
        {
            var path = Write("to.lnk", content);
            var app = AtOnce(() => _ui.Wait(apps.FindForFileAsync(path), "its app"), "The app of a shortcut without an ID list");
            Assert.True(app is null || app == text, app?.ToString());
        }
        // One on this computer is followed as before.
        var here = Write("here.txt", "");
        Assert.Equal(text, _ui.Wait(apps.FindForFileAsync(Write("here.lnk", Shortcut(here))), "its app"));
    }

    [Fact]
    public void What_says_its_icon_is_on_another_computer_is_shown_as_its_type_and_asks_it_nothing()
    {
        var here = Write("here.txt", "");
        var icon = Share + @"\x.ico";
        var ini = Write(@"folder\desktop.ini", $"[.ShellClassInfo]\r\nIconResource={icon},0\r\n");
        File.SetAttributes(FilePath.GetDirectoryName(ini)!, FileAttributes.ReadOnly | FileAttributes.Directory);
        try
        {
            foreach (var path in (string[])[
                Write("target.lnk", Shortcut(Share + @"\report.txt")),
                Write("information.lnk", Shortcut(here, share: Share, file: "report.txt")),
                Write("expanded.lnk", Shortcut(here, expanded: Share + @"\report.txt")),
                Write("icon.lnk", Shortcut(here, icon: icon)),
                Write("page.url", $"[InternetShortcut]\r\nURL=https://example.com/\r\nIconFile={icon}\r\nIconIndex=0\r\n"),
                Write("file.url", "[InternetShortcut]\r\nURL=file://192.0.2.1/share/report.txt\r\n"),
                Write("command.scf", $"[Shell]\r\nCommand=2\r\nIconFile={icon}\r\n"),
                FilePath.GetDirectoryName(ini)!])
            {
                Assert.False(StaysLocal(path), path);
                var shown = AtOnce(() => _ui.Wait(_images.GetIconAsync(path, 48), "an icon"), $"The icon of {path}");
                Assert.True(shown is { Width: 48, Height: 48 }, path);
                Assert.Null(AtOnce(() => _ui.Wait(_images.GetThumbnailAsync(path, 48), "no thumbnail"), $"The thumbnail of {path}"));
            }
        }
        finally
        {
            File.SetAttributes(FilePath.GetDirectoryName(ini)!, FileAttributes.Directory);
        }
    }

    [Fact]
    public void What_names_only_this_computer_is_asked_about_as_it_is()
    {
        var here = Write("here.txt", "");
        Assert.All((string[])[
            here,
            _folder.FullName,
            Write("a.lnk", Shortcut(here, icon: @"%SystemRoot%\System32\shell32.dll")),
            Write("a.url", "[InternetShortcut]\r\nURL=https://example.com/a//b\r\nIconFile=C:\\Windows\\System32\\url.dll\r\nIconIndex=0\r\n"),
            Write("b.url", "[{000214A0-0000-0000-C000-000000000046}]\r\nProp3=19,11\r\n[InternetShortcut]\r\nIDList=\r\nURL=http://example.com/\r\nIconFile=url.dll\r\n"),
            FilePath.GetDirectoryName(Write(@"plain\desktop.ini", "[.ShellClassInfo]\r\nIconResource=%SystemRoot%\\System32\\shell32.dll,3\r\n"))!],
            path => Assert.True(StaysLocal(path), path));
    }

    [Fact]
    public void Other_ways_to_name_a_place_elsewhere_are_known()
    {
        var here = Write("here.txt", "");
        Assert.All((string[])[
            Write("again.lnk", Shortcut(Write("target.lnk", Shortcut(Share + @"\a.txt")))),
            Write("itself.lnk", Shortcut(FilePath.Combine(_folder.FullName, "itself.lnk"))),
            Write("nothing.lnk", [1, 2, 3]),
            Write("slashes.lnk", Shortcut(here, icon: "//192.0.2.1/share/x.ico")),
            Write("mixed.url", "[InternetShortcut]\r\nURL=https://example.com/\r\n iconfile = /\\192.0.2.1\\share\\x.ico\r\n"),
            Write("quoted.url", "[InternetShortcut]\r\nURL=https://example.com/\r\nIconFile=\"\\\\192.0.2.1\\share\\x.ico\"\r\n"),
            Write("web.url", "[InternetShortcut]\r\nURL=https://example.com/\r\nIconFile=https://example.com/x.ico\r\n"),
            Write("encoded.url", "[InternetShortcut]\r\nURL=https://example.com/\r\n[InternetShortcut.W]\r\nIconFile=+AFwAXA-192.0.2.1+AFw-share\r\n"),
            Write("wide.url", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes($"[InternetShortcut]\r\nURL=https://example.com/\r\nIconFile={Share}\\x.ico\r\n")).ToArray()),
            FilePath.GetDirectoryName(Write(@"shortcut\desktop.ini", "[.ShellClassInfo]\r\nCLSID2={0AFACED1-E828-11D1-9187-B532F1E9575D}\r\n"))!,
            Directory.CreateDirectory(FilePath.Combine(_folder.FullName, "a.{0AFACED1-E828-11D1-9187-B532F1E9575D}")).FullName],
            path => Assert.False(StaysLocal(path), path));
    }

    [Fact]
    public void Only_a_path_on_a_drive_of_this_computer_is_local()
    {
        Assert.True(WinNamedPlaces.IsLocal(_folder.FullName));
        Assert.True(WinNamedPlaces.IsLocal(FilePath.GetPathRoot(_folder.FullName)!));
        Assert.All((string[])["", "C:", "C:x", @"\x", "x", @"\\h\s", "//h/s", @"\/h\s", @"\\?\C:\x", @"\\?\UNC\h\s", @"\\.\C:\x", @"\??\C:\x", @"é:\x"],
            path => Assert.False(WinNamedPlaces.IsLocal(path), path));
        var unused = Enumerable.Range('A', 26).Select(static letter => (char)letter).Except(DriveInfo.GetDrives().Select(static drive => drive.Name[0])).First();
        Assert.False(WinNamedPlaces.IsLocal($@"{unused}:\x"));
    }

    [Fact]
    public void Paths_are_found_in_either_encoding_at_any_offset()
    {
        foreach (var offset in (int[])[0, 1, 2])
        {
            foreach (var encoding in (Encoding[])[Encoding.Latin1, Encoding.Unicode])
            {
                Assert.True(WinNamedPlaces.NamesElsewhere([.. new byte[offset], .. encoding.GetBytes(@"\\h")]));
                Assert.False(WinNamedPlaces.NamesElsewhere([.. new byte[offset], .. encoding.GetBytes(@"a\b/c:d")]));
            }
        }
        Assert.False(WinNamedPlaces.NamesElsewhere([]));
        var guid = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(guid, 0x005C005C);
        Assert.True(WinNamedPlaces.NamesElsewhere(guid));
    }
}
