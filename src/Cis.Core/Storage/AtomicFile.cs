namespace Cis.Storage;

/// <summary>Writes a file all or nothing: a reader (or the app after a crash) finds the old content or the new, never part of it.</summary>
public static class AtomicFile
{
    /// <summary>
    /// Writes <paramref name="content"/> over the file at <paramref name="path"/>, making its folder if needed: into a
    /// file beside it first, on disk before it replaces the old one (so a power cut can't leave the new name with
    /// nothing in it), then renamed over it.
    /// </summary>
    public static void Write(string path, ReadOnlySpan<byte> content)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        // In the same folder, so the rename stays on one volume; named for the process, so two never share it.
        var temporary = Path.Combine(folder, $".{Path.GetFileName(path)}.{Environment.ProcessId}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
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
