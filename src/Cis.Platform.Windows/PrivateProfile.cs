namespace Cis.Platform.Windows;

/// <summary>
/// The profile of a web view that keeps nothing (<see cref="WebViewOptions.KeepsData"/>), as WebView2 has it: private
/// ("InPrivate"), so what its pages keep is in memory, under a name nobody else's ever has.
/// </summary>
/// <remarks>
/// <para>
/// Private views of one name share what they keep, those of another process on the same folder too; hence the name.
/// </para>
/// <para>
/// The engine still makes a folder for each, with nothing of the pages' in it, which it deletes with the profile once the
/// view closes. One whose app or engine was ended before that stays, so the next run deletes those nobody has: a view has
/// its profile while a mutex named for it is there, which Windows takes away with the process.
/// </para>
/// </remarks>
internal sealed class PrivateProfile : IDisposable
{
    private const string Prefix = "Private-";

    // Where the engine puts a profile in the user data folder's EBWebView. Not documented: named otherwise, none is found.
    private const string FolderPrefix = "WV2Profile_private-";

    private readonly Mutex _held;

    public PrivateProfile()
    {
        var id = $"{Guid.NewGuid():N}";
        Name = Prefix + id;
        _held = new Mutex(false, MutexName(id));
    }

    public string Name { get; }

    public void Dispose() => _held.Dispose();

    // Of every session: the user's folder is the same in each.
    private static string MutexName(string id) => $@"Global\Cis.WebView.{id}";

    /// <summary>Deletes the folders of private profiles in <paramref name="folder"/>, the engine's in a user data folder, that no view has.</summary>
    public static void DeleteLeft(string folder)
    {
        try
        {
            foreach (var profile in Directory.EnumerateDirectories(folder, FolderPrefix + "*"))
            {
                var id = System.IO.Path.GetFileName(profile)[FolderPrefix.Length..];
                if (Guid.TryParseExact(id, "N", out var guid) && !IsHeld($"{guid:N}")) DeleteFolder(profile);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No folder yet, or not one to read: nothing is left there that this can delete.
        }
    }

    private static bool IsHeld(string id)
    {
        try
        {
            if (!Mutex.TryOpenExisting(MutexName(id), out var held)) return false;
            held.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // Another's, there all the same.
            return true;
        }
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An engine still ending has files of it open: the next run's.
        }
    }
}
