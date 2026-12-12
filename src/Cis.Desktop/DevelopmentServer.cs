using System.Text;
using Cis.UI;
using Cis.UI.Automation;

namespace Cis.Desktop;

/// <summary>
/// Where a development build serves automation when nothing says where (no <c>CIS_AUTOMATION</c>): for the DevTools its
/// shortcut opens. A folder of the user's alone in the temporary folder, and a socket named after the app, so that the
/// app restarted (by <c>dotnet watch</c>) serves at the same path and the DevTools it opened connects again.
/// </summary>
/// <remarks>
/// The temporary folder is the user's own on macOS (<c>$TMPDIR</c>), never a shared one such as <c>/tmp</c>, where
/// another user could make the folder first. The folder must be a real one, not a link, and only the user may open it
/// (<see cref="AutomationServer.Start"/> checks the mode); one another user made can't be opened by this one at all, so
/// serving fails rather than serve somewhere it doesn't own.
/// </remarks>
internal static class DevelopmentServer
{
    // A socket's path is limited by sockaddr_un (104 bytes on macOS, 108 on Linux), less the terminating zero.
    private const int MaxPathBytes = 103;

    /// <summary>
    /// Serves <paramref name="app"/>'s automation at <c>&lt;temp&gt;/cis-&lt;user&gt;/&lt;app&gt;.sock</c>, or, while
    /// another run of the app serves there, at <c>&lt;app&gt;-&lt;process id&gt;.sock</c>. Null, having said why on the
    /// standard error, when it can't: the app runs on without DevTools rather than fail over a development aid.
    /// </summary>
    public static AutomationServer? Start(Application app, string appName, int processId, string temporaryFolder, string userName)
    {
        var folder = Folder(temporaryFolder, userName);
        if (NameRoom(folder) is not { } room)
        {
            Console.Error.WriteLine($"cis: DevTools is off: the temporary folder's path is too long for a socket in it ({folder}).");
            return null;
        }
        try
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
            else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (new DirectoryInfo(folder).LinkTarget is not null)
            {
                Console.Error.WriteLine($"cis: DevTools is off: {folder} is a link, not a folder of the user's own.");
                return null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"cis: DevTools is off: no folder to serve automation in ({e.Message}).");
            return null;
        }
        var name = SocketName(appName, room);
        try
        {
            return AutomationServer.Start(app, Path.Combine(folder, name + ".sock"));
        }
        catch (InvalidOperationException) when (File.Exists(Path.Combine(folder, name + ".sock")))
        {
            // Another run of the app serves at the shared path (or it isn't ours to remove): this one has its own.
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
        {
            Console.Error.WriteLine($"cis: DevTools is off: {e.Message}");
            return null;
        }
        try
        {
            return AutomationServer.Start(app, Path.Combine(folder, $"{name}-{processId}.sock"));
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
        {
            Console.Error.WriteLine($"cis: DevTools is off: {e.Message}");
            return null;
        }
    }

    /// <summary>The folder: <c>cis-&lt;user&gt;</c> in the temporary folder.</summary>
    internal static string Folder(string temporaryFolder, string userName) => Path.Combine(temporaryFolder, "cis-" + SocketName(userName));

    /// <summary>
    /// How long the app's part of a socket's name in <paramref name="folder"/> may be, leaving room for a dash, a process
    /// id and ".sock" within a socket path's limit; null when there is no room for a name of a few characters.
    /// </summary>
    internal static int? NameRoom(string folder)
    {
        var room = MaxPathBytes - Encoding.UTF8.GetByteCount(Path.Combine(folder, $"-{int.MaxValue}.sock"));
        return room >= MinNameLength ? Math.Min(room, MaxNameLength) : null;
    }

    private const int MinNameLength = 4;
    private const int MaxNameLength = 40;

    /// <summary>
    /// A name made safe for a file: letters, digits, dots, dashes and underscores kept, anything else a dash, and cut to
    /// <paramref name="length"/> characters (all of them ASCII, so as many bytes) to fit in a socket's path.
    /// </summary>
    internal static string SocketName(string name, int length = MaxNameLength)
    {
        var safe = new StringBuilder(Math.Min(name.Length, length));
        foreach (var c in name)
        {
            if (safe.Length == length) break;
            safe.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-');
        }
        return safe.Length == 0 ? "app" : safe.ToString();
    }
}
