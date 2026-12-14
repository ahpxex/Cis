namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// Security-scoped bookmarks of real files in a temporary folder. This test host isn't sandboxed, so the scope grants
/// nothing here; what it checks is that the system makes and resolves them, and that they follow a moved file.
/// </summary>
public sealed class FileBookmarkTests
{
    [Fact]
    public void A_bookmark_resolves_to_its_file_wherever_the_file_was_moved_and_to_null_once_it_is_gone()
    {
        var folder = Directory.CreateTempSubdirectory("cis-bookmarks-");
        try
        {
            var bookmarks = new MacFileBookmarks();
            var file = System.IO.Path.Combine(folder.FullName, "Reminders.json");
            File.WriteAllText(file, "[]");
            var bookmark = bookmarks.Create(file);
            Assert.NotEmpty(bookmark);

            using (var access = bookmarks.Resolve(bookmark))
            {
                Assert.NotNull(access);
                Assert.Equal(Canonical(file), Canonical(access.Path));
                Assert.Equal("[]", File.ReadAllText(access.Path));
            }

            var moved = System.IO.Path.Combine(folder.FullName, "Moved", "Old reminders.json");
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(moved)!);
            File.Move(file, moved);
            using (var access = bookmarks.Resolve(bookmark))
            {
                Assert.NotNull(access);
                Assert.Equal(Canonical(moved), Canonical(access.Path));
                // Made again of where it is now, the bookmark resolves there.
                using var renewed = bookmarks.Resolve(bookmarks.Create(access.Path));
                Assert.Equal(Canonical(moved), Canonical(renewed!.Path));
                Assert.False(renewed.IsStale);
            }

            File.Delete(moved);
            Assert.Null(bookmarks.Resolve(bookmark));
            Assert.Null(bookmarks.Resolve([1, 2, 3, 4]));
            Assert.Null(bookmarks.Resolve([]));
            Assert.Throws<IOException>(() => bookmarks.Create(System.IO.Path.Combine(folder.FullName, "gone.json")));
            Assert.Throws<ArgumentException>(() => bookmarks.Create("Reminders.json"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_bookmark_follows_the_file_it_was_made_of_so_one_made_again_after_a_replacing_write_follows_the_new_file()
    {
        var folder = Directory.CreateTempSubdirectory("cis-bookmarks-");
        try
        {
            var bookmarks = new MacFileBookmarks();
            var file = System.IO.Path.Combine(folder.FullName, "Reminders.json");
            File.WriteAllText(file, "first");
            var bookmark = bookmarks.Create(file);
            // A new file renamed over the old one, as AtomicFile writes: another file at the same path.
            Cis.Storage.AtomicFile.Write(file, "second"u8);
            byte[] renewed;
            using (var access = bookmarks.Resolve(bookmark))
            {
                // Still found by its path, which the new file has.
                Assert.Equal("second", File.ReadAllText(access!.Path));
                renewed = bookmarks.Create(access.Path);
            }

            // Moved, the new file is found by the bookmark made of it; the old one named the file that's gone.
            var moved = System.IO.Path.Combine(folder.FullName, "Moved.json");
            File.Move(file, moved);
            Assert.Null(bookmarks.Resolve(bookmark));
            using var after = bookmarks.Resolve(renewed);
            Assert.NotNull(after);
            Assert.Equal(Canonical(moved), Canonical(after.Path));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // The system answers with the path through /private (where /var and /tmp lead).
    private static string Canonical(string path) =>
        path.StartsWith("/private/", StringComparison.Ordinal) ? path["/private".Length..] : path;
}
