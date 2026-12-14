using Cis.Platform;

namespace Cis.UI;

// Lasting access to the files and folders the user chose (IPlatform.FileBookmarks): bookmarks the app keeps with its
// data, to reach the item again in a later run, where a sandboxed app has no other way, and wherever it was moved.
public partial class Application
{
    /// <summary>
    /// Whether the platform keeps bookmarks of files (<see cref="CreateBookmarkAsync"/>, <see cref="UseBookmarkAsync"/>);
    /// false before launch.
    /// </summary>
    public bool KeepsBookmarks => _platform?.FileBookmarks is not null;

    /// <summary>
    /// A bookmark of the file or folder at <paramref name="path"/>, made off the UI thread and given on it, for the app
    /// to keep with its data. Make it while the app has access to the item: just after the user chose it (a file
    /// dialog's answer, a drop, a file the system opened with the app), or inside <see cref="UseBookmarkAsync"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The platform keeps no bookmarks (<see cref="KeepsBookmarks"/>).</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> isn't a full path.</exception>
    /// <remarks>The task fails with an <see cref="IOException"/> when there's nothing at the path or the system made no bookmark.</remarks>
    public Task<byte[]> CreateBookmarkAsync(string path)
    {
        var bookmarks = Bookmarks();
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" is not a full path.", nameof(path));
        return Dispatcher.Complete(Task.Run(() => bookmarks.Create(path)));
    }

    /// <summary>
    /// Runs <paramref name="use"/> off the UI thread on the item <paramref name="bookmark"/> was made of, given its path
    /// now, with access to it until <paramref name="use"/> returns, and gives the result on the UI thread; null when the
    /// item can't be found any more. The bookmark is made again once <paramref name="use"/> returns, while access lasts
    /// (<see cref="BookmarkedFile{T}.Bookmark"/> is the one to keep from then on): a bookmark follows the file it was
    /// made of, not its path, and the work may have put a new file in the old one's place, as an all-or-nothing write
    /// does (<see cref="Cis.Storage.AtomicFile"/>); the one made again follows the file there now, and isn't stale.
    /// </summary>
    /// <exception cref="InvalidOperationException">The platform keeps no bookmarks (<see cref="KeepsBookmarks"/>).</exception>
    /// <remarks>What <paramref name="use"/> throws fails the task.</remarks>
    public Task<BookmarkedFile<T>?> UseBookmarkAsync<T>(byte[] bookmark, Func<string, T> use)
    {
        var bookmarks = Bookmarks();
        ArgumentNullException.ThrowIfNull(bookmark);
        ArgumentNullException.ThrowIfNull(use);
        return Dispatcher.Complete(Task.Run(() => Use(bookmarks, bookmark, use)));
    }

    private static BookmarkedFile<T>? Use<T>(IFileBookmarks bookmarks, byte[] bookmark, Func<string, T> use)
    {
        using var access = bookmarks.Resolve(bookmark);
        if (access is null) return null;
        var result = use(access.Path);
        try
        {
            return new BookmarkedFile<T>(access.Path, result, bookmarks.Create(access.Path), Renewed: true);
        }
        catch (IOException)
        {
            // The work removed the item, or the system made no bookmark: the one given is kept, and still finds the
            // item if the work left it in place.
            return new BookmarkedFile<T>(access.Path, result, bookmark, Renewed: false);
        }
    }

    private IFileBookmarks Bookmarks() =>
        Platform.FileBookmarks ?? throw new InvalidOperationException("The platform keeps no bookmarks of files.");
}

/// <summary>What <see cref="Application.UseBookmarkAsync"/> did with a bookmarked file or folder.</summary>
/// <param name="Path">The item's full path now: where it was moved or renamed to, if it was.</param>
/// <param name="Result">What the app's work on it returned.</param>
/// <param name="Bookmark">The bookmark to keep from now on: the one made again after the work, or the one given if none could be.</param>
/// <param name="Renewed">Whether <paramref name="Bookmark"/> is a new one, which the app keeps in place of the one it gave.</param>
public sealed record BookmarkedFile<T>(string Path, T Result, byte[] Bookmark, bool Renewed);
