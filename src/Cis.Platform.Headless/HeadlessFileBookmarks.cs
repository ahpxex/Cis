using System.Text;

namespace Cis.Platform.Headless;

/// <summary>
/// Bookmarks of files (<see cref="IPlatform.FileBookmarks"/>) kept in memory, of real files: a bookmark names an entry
/// here, which follows the file when the test plays the user moving it in the Finder (<see cref="Move"/>). Like macOS, a
/// bookmark this platform didn't make resolves to null, as does one of a file that's gone; one resolved after a move is
/// stale. It counts the access each resolve starts, so a test can check the app ends it (<see cref="OpenAccesses"/>).
/// An entry follows a path, so a file replaced at its path is the same file here, where macOS's bookmark would name
/// the old one.
/// </summary>
public sealed class HeadlessFileBookmarks : IFileBookmarks
{
    private const string Prefix = "cis-headless-bookmark:";
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = new();
    private int _openAccesses;

    internal HeadlessFileBookmarks()
    {
    }

    /// <summary>How many resolved bookmarks' access hasn't ended yet (<see cref="BookmarkAccess.Dispose"/>).</summary>
    public int OpenAccesses
    {
        get
        {
            lock (_lock) return _openAccesses;
        }
    }

    /// <summary>How many bookmarks the app made (<see cref="Create"/>).</summary>
    public int Created
    {
        get
        {
            lock (_lock) return _entries.Count;
        }
    }

    /// <inheritdoc/>
    public byte[] Create(string path)
    {
        CheckFullPath(path);
        if (!File.Exists(path) && !Directory.Exists(path)) throw new IOException($"There is nothing at \"{path}\" to make a bookmark of.");
        var id = Guid.NewGuid().ToString("N");
        lock (_lock) _entries[id] = new Entry(Path.GetFullPath(path));
        return Encoding.UTF8.GetBytes(Prefix + id);
    }

    /// <inheritdoc/>
    public BookmarkAccess? Resolve(byte[] bookmark)
    {
        ArgumentNullException.ThrowIfNull(bookmark);
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bookmark);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        lock (_lock)
        {
            if (!_entries.TryGetValue(text[Prefix.Length..], out var entry)) return null;
            if (!File.Exists(entry.Path) && !Directory.Exists(entry.Path)) return null;
            _openAccesses++;
            return new BookmarkAccess(entry.Path, entry.Moved, EndAccess);
        }
    }

    /// <summary>
    /// The user moves or renames a file or folder in the Finder: it moves on disk, and bookmarks of it (or of what's in
    /// the folder) follow it, stale from then on, as macOS finds a moved item by its file id.
    /// </summary>
    public void Move(string from, string to)
    {
        CheckFullPath(from);
        CheckFullPath(to);
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
        lock (_lock)
        {
            foreach (var entry in _entries.Values)
            {
                if (string.Equals(entry.Path, from, StringComparison.Ordinal))
                {
                    entry.Path = to;
                    entry.Moved = true;
                }
                else if (entry.Path.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    entry.Path = to + entry.Path[from.Length..];
                    entry.Moved = true;
                }
            }
        }
    }

    private void EndAccess()
    {
        lock (_lock) _openAccesses--;
    }

    private static void CheckFullPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" is not a full path.", nameof(path));
    }

    private sealed class Entry(string path)
    {
        public string Path { get; set; } = path;

        public bool Moved { get; set; }
    }
}
