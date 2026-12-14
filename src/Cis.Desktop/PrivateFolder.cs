using System.Diagnostics.CodeAnalysis;

namespace Cis.Desktop;

/// <summary>
/// The folder of the user's alone in the temporary folder, where the app's private sockets go: those development serves
/// automation on (<see cref="DevelopmentServer"/>) and a single instance's (<see cref="SingleInstance"/>).
/// </summary>
/// <remarks>
/// The temporary folder is the user's own on macOS (<c>$TMPDIR</c>), never a shared one such as <c>/tmp</c>, where
/// another user could make the folder first. The folder must be a real one, not a link, and only the user may open it;
/// one another user made can't be opened by this one at all, so whatever would go there fails rather than go somewhere
/// it doesn't own.
/// </remarks>
internal static class PrivateFolder
{
    /// <summary>Makes <paramref name="folder"/> (mode 700) unless it is there, and checks it is a real folder.</summary>
    /// <param name="problem">Why it can't be used, to say after what is off.</param>
    public static bool TryCreate(string folder, [NotNullWhen(false)] out string? problem)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
            else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (new DirectoryInfo(folder).LinkTarget is not null)
            {
                problem = $"{folder} is a link, not a folder of the user's own";
                return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"no folder of the user's own to put a socket in ({e.Message})";
            return false;
        }
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            var mode = File.GetUnixFileMode(folder);
            if ((mode & Others) != 0)
            {
                problem = $"{folder} is open to other users (mode {Convert.ToString((int)mode, 8)})";
                return false;
            }
        }
        problem = null;
        return true;
    }
}
