namespace Cis.Storage;

/// <summary>Writes a file all or nothing: a reader (or the app after a crash) finds the old content or the new, never part of it.</summary>
public static class AtomicFile
{
    /// <summary>
    /// Writes <paramref name="content"/> over the file at <paramref name="path"/>, making its folder if needed: into a
    /// file beside it first, on disk before it replaces the old one (so a power cut can't leave the new name with
    /// nothing in it), then renamed over it.
    /// </summary>
    public static void Write(string path, ReadOnlySpan<byte> content) => Write(path, content, inPlaceIfFolderIsClosed: false);

    /// <summary>
    /// Writes <paramref name="content"/> to a file the user chose (in a save dialog, through a bookmark), all or nothing
    /// as <see cref="Write(string, ReadOnlySpan{byte})"/> where its folder takes a new file beside it; where it doesn't
    /// (a sandboxed app is given the file and not its folder, a folder the user may not add to), over the file itself:
    /// the old content is replaced whole, but a crash midway can leave part of the new. Its folder is the user's
    /// choice too, so it isn't made: one that's gone fails the write.
    /// </summary>
    public static void WriteChosen(string path, ReadOnlySpan<byte> content) => Write(path, content, inPlaceIfFolderIsClosed: true);

    private static void Write(string path, ReadOnlySpan<byte> content, bool inPlaceIfFolderIsClosed)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        // A chosen file's folder is left alone: a sandboxed app may not even look at it.
        if (!inPlaceIfFolderIsClosed) Directory.CreateDirectory(folder);
        // In the same folder, so the rename stays on one volume; named for the process, so two never share it.
        var temporary = Path.Combine(folder, $".{Path.GetFileName(path)}.{Environment.ProcessId}.tmp");
        FileStream file;
        try
        {
            file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None);
        }
        catch (UnauthorizedAccessException) when (inPlaceIfFolderIsClosed)
        {
            WriteInPlace(path, content);
            return;
        }
        try
        {
            using (file)
            {
                file.Write(content);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void WriteInPlace(string path, ReadOnlySpan<byte> content)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        file.Write(content);
        file.Flush(flushToDisk: true);
    }

    /// <summary>
    /// Moves an unreadable file aside (to <c>name.unreadable</c>, replacing an older one there) so the app can start
    /// afresh without losing it: the user, or support, can still look at it.
    /// </summary>
    /// <returns>Where it went.</returns>
    public static string SetAside(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var aside = path + ".unreadable";
        File.Move(path, aside, overwrite: true);
        return aside;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
