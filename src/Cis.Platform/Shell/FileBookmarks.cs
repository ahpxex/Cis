namespace Cis.Platform;

/// <summary>
/// Lasting access to files and folders the user chose (in a file dialog, by dropping them, by opening them with the
/// app): a bookmark the app keeps with its data and resolves in a later run to reach the item again, wherever it went
/// meanwhile. On macOS a security-scoped bookmark: what a sandboxed app needs to open again, in another run, what the
/// user gave it (its project declares <c>com.apple.security.files.bookmarks.app-scope</c>); in any app it follows the
/// item when the user moves or renames it.
/// </summary>
/// <remarks>Callable from any thread: making and resolving a bookmark reads the file system, so off the UI thread.</remarks>
public interface IFileBookmarks
{
    /// <summary>
    /// A bookmark of the file or folder at <paramref name="path"/>, for the app to keep. A sandboxed app can make one
    /// only while it has access to the item: just given by the user, or through a bookmark in use. It follows the item
    /// itself, not the path: once another file is put in its place (an all-or-nothing write renames a new file over
    /// it), make the bookmark again, or it goes on naming the file that's gone.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> isn't a full path.</exception>
    /// <exception cref="IOException">There is nothing at <paramref name="path"/>, or the system made no bookmark, saying why.</exception>
    byte[] Create(string path);

    /// <summary>
    /// The item <paramref name="bookmark"/> was made of, and access to it until the result is disposed; null when it
    /// can't be found any more (deleted, on a volume that isn't there) or the bytes aren't a bookmark of this app's.
    /// </summary>
    BookmarkAccess? Resolve(byte[] bookmark);
}

/// <summary>
/// A resolved bookmark (<see cref="IFileBookmarks.Resolve"/>): where the item is now, and access to it, which a
/// sandboxed app has until this is disposed. Dispose it once done with the item (each resolve starts access once).
/// </summary>
/// <param name="release">Ends the access the platform started; null where it started none.</param>
public sealed class BookmarkAccess(string path, bool isStale, Action? release) : IDisposable
{
    private Action? _release = release;

    /// <summary>The item's full path now: where it was moved or renamed to, if it was.</summary>
    public string Path { get; } = path;

    /// <summary>
    /// Whether the bookmark should be made again (<see cref="IFileBookmarks.Create"/> of <see cref="Path"/>, while this
    /// access lasts) and kept in place of the old: the system found the item another way than the bookmark says.
    /// </summary>
    public bool IsStale { get; } = isStale;

    /// <summary>Ends the access; a second call does nothing.</summary>
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}
