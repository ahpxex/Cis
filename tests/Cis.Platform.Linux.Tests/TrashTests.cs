using System.Globalization;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux.Tests;

/// <summary>Moving into the freedesktop trash (<see cref="FreedesktopTrash"/>), in folders of the tests' own.</summary>
public sealed class TrashTests : IDisposable
{
    private static readonly DateTime s_now = new(2026, 12, 21, 9, 30, 15, DateTimeKind.Local);

    private readonly string _root = Directory.CreateTempSubdirectory("cis-trash-").FullName;

    public TrashTests() => LinuxOnly();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Trash => Path.Join(_root, "Trash");

    private static void LinuxOnly()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The trash is Linux's.");
    }

    [Fact]
    public void An_item_goes_into_the_home_trash_with_where_it_came_from_and_when()
    {
        var folder = Directory.CreateDirectory(Path.Join(_root, "Some folder")).FullName;
        var file = Path.Join(folder, "Grocery list #1.txt");
        File.WriteAllText(file, "milk");
        var trashed = FreedesktopTrash.Trash(file, Trash, s_now);
        Assert.Equal(Path.Join(Trash, "files", "Grocery list #1.txt"), trashed);
        Assert.False(File.Exists(file));
        Assert.Equal("milk", File.ReadAllText(trashed));
        var info = File.ReadAllText(Path.Join(Trash, "info", "Grocery list #1.txt.trashinfo"));
        Assert.Equal($"[Trash Info]\nPath={FreedesktopTrash.Escape(file)}\nDeletionDate=2026-12-21T09:30:15\n", info);
        Assert.Contains("Some%20folder/Grocery%20list%20%231.txt", info, StringComparison.Ordinal);
        // The trash's folders are the user's alone.
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.Join(Trash, "files")));
    }

    [Fact]
    public void A_name_the_trash_holds_already_is_numbered_and_a_folder_goes_whole()
    {
        for (var i = 0; i < 3; i++)
        {
            var file = Path.Join(_root, "same.txt");
            File.WriteAllText(file, i.ToString(CultureInfo.InvariantCulture));
            FreedesktopTrash.Trash(file, Trash, s_now);
        }
        Assert.Equal("0", File.ReadAllText(Path.Join(Trash, "files", "same.txt")));
        Assert.Equal("1", File.ReadAllText(Path.Join(Trash, "files", "same.txt.2")));
        Assert.Equal("2", File.ReadAllText(Path.Join(Trash, "files", "same.txt.3")));
        Assert.True(File.Exists(Path.Join(Trash, "info", "same.txt.3.trashinfo")));

        var folder = Directory.CreateDirectory(Path.Join(_root, "album")).FullName;
        File.WriteAllText(Path.Join(folder, "photo.png"), "p");
        var trashed = FreedesktopTrash.Trash(folder + "/", Trash, s_now);
        Assert.Equal(Path.Join(Trash, "files", "album"), trashed);
        Assert.True(File.Exists(Path.Join(trashed, "photo.png")));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void A_link_goes_itself_not_what_it_points_to()
    {
        var target = Path.Join(_root, "target.txt");
        File.WriteAllText(target, "t");
        var link = Path.Join(_root, "link.txt");
        File.CreateSymbolicLink(link, target);
        var trashed = FreedesktopTrash.Trash(link, Trash, s_now);
        Assert.True(File.Exists(target));
        Assert.Equal(target, new FileInfo(trashed).LinkTarget);
    }

    [Fact]
    public void Nothing_there_and_the_trash_itself_fail()
    {
        Assert.Throws<FileNotFoundException>(() => FreedesktopTrash.Trash(Path.Join(_root, "missing"), Trash, s_now));
        var file = Path.Join(_root, "once.txt");
        File.WriteAllText(file, "x");
        var trashed = FreedesktopTrash.Trash(file, Trash, s_now);
        Assert.Throws<IOException>(() => FreedesktopTrash.Trash(trashed, Trash, s_now));
        Assert.True(File.Exists(trashed));
        Assert.Throws<ArgumentException>(() => FreedesktopTrash.Trash("relative", Trash, s_now));
    }

    [Fact]
    public void An_item_on_another_file_system_goes_into_that_ones_own_trash()
    {
        // /dev/shm is a file system of its own (tmpfs) where the tests' folder isn't on it.
        const string Shm = "/dev/shm";
        if (!Directory.Exists(Shm) || Libc.StatOf(Shm, true, out _) is not { } shm || Libc.StatOf(_root, true, out _) is not { } root
            || (shm.DeviceMajor, shm.DeviceMinor) == (root.DeviceMajor, root.DeviceMinor))
        {
            Assert.Skip("There is no second file system (/dev/shm) to move from here.");
            return;
        }
        var uid = Libc.getuid().ToString(CultureInfo.InvariantCulture);
        var mountTrash = Path.Join(Shm, ".Trash-" + uid);
        if (Directory.Exists(mountTrash) || Directory.Exists(Path.Join(Shm, ".Trash"))) Assert.Skip($"{Shm} has a trash already, which the test leaves alone.");
        var folder = Directory.CreateDirectory(Path.Join(Shm, "cis-trash-test-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var file = Path.Join(folder, "far.txt");
            File.WriteAllText(file, "far");
            var trashed = FreedesktopTrash.Trash(file, Trash, s_now);
            Assert.Equal(Path.Join(mountTrash, "files", "far.txt"), trashed);
            var info = File.ReadAllText(Path.Join(mountTrash, "info", "far.txt.trashinfo"));
            // Relative to the mount's top, so the trash still works mounted elsewhere.
            Assert.Contains($"\nPath={Path.GetFileName(folder)}/far.txt\n", info, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Join(Trash, "files")) && File.Exists(Path.Join(Trash, "files", "far.txt")));
        }
        finally
        {
            if (Directory.Exists(mountTrash)) Directory.Delete(mountTrash, recursive: true);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("/home/u/a b.txt", "/home/u/a%20b.txt")]
    [InlineData("/home/u/résumé #2", "/home/u/r%C3%A9sum%C3%A9%20%232")]
    [InlineData("rel/x~y_z-1.2", "rel/x~y_z-1.2")]
    public void Paths_are_url_escaped(string path, string escaped) => Assert.Equal(escaped, FreedesktopTrash.Escape(path));
}
