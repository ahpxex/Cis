using System.Text;

namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    [Fact]
    public void A_bookmark_follows_its_file_when_the_user_moves_it_and_is_null_once_the_file_is_gone()
    {
        var folder = Directory.CreateTempSubdirectory("cis-bookmarks-");
        try
        {
            var export = System.IO.Path.Combine(folder.FullName, "Reminders.json");
            File.WriteAllText(export, "[]");
            var platform = new HeadlessPlatform();
            var bookmarks = Assert.IsAssignableFrom<IFileBookmarks>(((IPlatform)platform).FileBookmarks);
            var bookmark = bookmarks.Create(export);

            using (var access = bookmarks.Resolve(bookmark))
            {
                Assert.NotNull(access);
                Assert.Equal(export, access.Path);
                Assert.False(access.IsStale);
                Assert.Equal(1, platform.FileBookmarks!.OpenAccesses);
            }
            Assert.Equal(0, platform.FileBookmarks.OpenAccesses);

            var moved = System.IO.Path.Combine(folder.FullName, "Old reminders.json");
            platform.FileBookmarks.Move(export, moved);
            Assert.True(File.Exists(moved));
            var after = bookmarks.Resolve(bookmark);
            Assert.NotNull(after);
            Assert.Equal(moved, after.Path);
            Assert.True(after.IsStale);
            after.Dispose();
            after.Dispose();
            Assert.Equal(0, platform.FileBookmarks.OpenAccesses);

            // Made again, as a stale one should be: not stale.
            using (var renewed = bookmarks.Resolve(bookmarks.Create(moved)))
                Assert.False(renewed!.IsStale);

            // The folder moves: what's in it follows.
            var archive = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cis-bookmarks-moved-" + Guid.NewGuid().ToString("N"));
            platform.FileBookmarks.Move(folder.FullName, archive);
            folder = new DirectoryInfo(archive);
            using (var inFolder = bookmarks.Resolve(bookmark))
                Assert.Equal(System.IO.Path.Combine(archive, "Old reminders.json"), inFolder!.Path);

            File.Delete(System.IO.Path.Combine(archive, "Old reminders.json"));
            Assert.Null(bookmarks.Resolve(bookmark));
            Assert.Null(bookmarks.Resolve(Encoding.UTF8.GetBytes("not a bookmark")));
            Assert.Null(bookmarks.Resolve([0xff, 0xfe]));
            Assert.Null(bookmarks.Resolve([]));
            Assert.Throws<IOException>(() => bookmarks.Create(System.IO.Path.Combine(archive, "gone.json")));
            Assert.Throws<ArgumentException>(() => bookmarks.Create("Reminders.json"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_platform_can_keep_no_bookmarks() =>
        Assert.Null(((IPlatform)new HeadlessPlatform(new HeadlessOptions { HasFileBookmarks = false })).FileBookmarks);
}
