using System.Text;
using Cis.UI;
using Cis.UI.Automation;

namespace Cis.Desktop;

/// <summary>
/// Where a development build serves automation when nothing says where (no <c>CIS_AUTOMATION</c>): for the DevTools its
/// shortcut opens. A folder of the user's alone in the temporary folder, and a socket named after the app, so that the
/// app restarted (by <c>dotnet watch</c>) serves at the same path and the DevTools it opened connects again.
/// </summary>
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
        string folder;
        try
        {
            folder = Folder(temporaryFolder, userName, appName);
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
            else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"cis: DevTools is off: no folder to serve automation in ({e.Message}).");
            return null;
        }
        var name = SocketName(appName);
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

    /// <summary>
    /// The folder: <c>cis-&lt;user&gt;</c> in the temporary folder (macOS's is the user's own already; elsewhere it may
    /// be shared, hence the user's name), or in <c>/tmp</c> when a socket's path there would be too long.
    /// </summary>
    internal static string Folder(string temporaryFolder, string userName, string appName)
    {
        var folder = Path.Combine(temporaryFolder, "cis-" + SocketName(userName));
        // Room for the longest name a socket gets there: the app's, a dash, a process id, ".sock".
        var longest = Path.Combine(folder, $"{SocketName(appName)}-{int.MaxValue}.sock");
        if (Encoding.UTF8.GetByteCount(longest) <= MaxPathBytes || OperatingSystem.IsWindows()) return folder;
        return Path.Combine("/tmp", "cis-" + SocketName(userName));
    }

    /// <summary>
    /// A name made safe for a file: letters, digits, dots, dashes and underscores kept, anything else a dash, and cut
    /// to 40 characters so that a long one leaves room in a socket's path.
    /// </summary>
    internal static string SocketName(string name)
    {
        var safe = new StringBuilder(Math.Min(name.Length, 40));
        foreach (var c in name)
        {
            if (safe.Length == 40) break;
            safe.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-');
        }
        return safe.Length == 0 ? "app" : safe.ToString();
    }
}
