namespace Cis.Gallery;

/// <summary>
/// A folder for the files a page writes, made the first time one is asked for: in the temporary folder, which other users
/// of the computer may write in too, so with a name nobody can have taken and open to this user alone.
/// </summary>
internal sealed class RunFolder
{
    private string? _path;

    /// <summary>The full path of the file <paramref name="name"/> in it.</summary>
    /// <exception cref="IOException">The folder can't be made.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder can't be made.</exception>
    public string File(string name) => Path.Combine(_path ??= Directory.CreateTempSubdirectory("cis-gallery-").FullName, name);

    /// <summary>Deletes it and what is in it; one still being read stays, in the temporary folder, which the system clears.</summary>
    public void Delete()
    {
        if (_path is not { } folder) return;
        _path = null;
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
