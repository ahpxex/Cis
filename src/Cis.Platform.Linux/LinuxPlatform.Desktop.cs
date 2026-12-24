namespace Cis.Platform.Linux;

// What an app's entry point needs of Linux outside a run: the app's identity, where its logs go, the system's own
// crash reports, and bringing another process's app to the front.
public sealed partial class LinuxPlatform
{
    /// <summary>
    /// The app as its process names it: its executable's file name, or run by the <c>dotnet</c> host, the app's
    /// assembly's name; no version or identifier, as an executable on Linux carries neither (the name, version and app id
    /// of an installed app are its desktop entry's, which comes with roadmap 2.3's desktop integration). Readable on any
    /// thread, before a run.
    /// </summary>
    public static AppIdentity Identity
    {
        get
        {
            var name = LinuxSystemRun.ThisExecutable() is { } executable ? Path.GetFileName(executable) : AppDomain.CurrentDomain.FriendlyName;
            return new AppIdentity(name.Length > 0 ? name : "App", null, null);
        }
    }

    /// <summary>
    /// Where the app named <paramref name="appName"/> keeps its logs: <c>$XDG_STATE_HOME/&lt;name&gt;/logs</c>
    /// (<c>~/.local/state</c> unless the variable names an absolute path), which the XDG Base Directory Specification
    /// gives for what an app keeps between runs that isn't worth backing up, logs named among it; beside what else it
    /// keeps for this user on this machine, as on Windows.
    /// </summary>
    public static string LogsFolder(string appName)
    {
        ArgumentException.ThrowIfNullOrEmpty(appName);
        return LogsFolder(appName, XdgDirectories.Current);
    }

    /// <summary>As the other overload, in <paramref name="dirs"/>' state folder.</summary>
    internal static string LogsFolder(string appName, XdgDirectories dirs) => Path.Combine(StateFolder(appName, dirs), "logs");

    /// <summary>
    /// Where the app named <paramref name="appName"/> keeps what it remembers between runs that isn't the user's data (where
    /// its windows were): <c>$XDG_STATE_HOME/&lt;name&gt;</c>.
    /// </summary>
    public static string StateFolder(string appName)
    {
        ArgumentException.ThrowIfNullOrEmpty(appName);
        return StateFolder(appName, XdgDirectories.Current);
    }

    /// <summary>As the other overload, in <paramref name="dirs"/>' state folder.</summary>
    internal static string StateFolder(string appName, XdgDirectories dirs) => Path.Combine(dirs.StateHome, FolderName(appName));

    /// <summary><paramref name="appName"/> as one folder's name: '/' (which would make it a path) and the NUL byte are '-'.</summary>
    internal static string FolderName(string appName)
    {
        var name = appName.Replace('/', '-').Replace('\0', '-').Trim();
        return name.Length == 0 || name is "." or ".." ? "App" : name;
    }

    /// <summary>
    /// The system's own report of a crash of a process run as <paramref name="executable"/>: always null. Linux keeps
    /// no file of the kind macOS and Windows write for a crash: systemd-coredump keeps a core dump and a journal entry,
    /// read through its own tools rather than as a report, and Ubuntu's apport writes reports only of programs its
    /// packages installed. What the app's crash reporter writes itself is the report.
    /// </summary>
    public static string? FindCrashLog(string executable, DateTimeOffset started)
    {
        ArgumentException.ThrowIfNullOrEmpty(executable);
        return null;
    }

    /// <summary>
    /// Brings the app of process <paramref name="processId"/> to the front on the user's behalf: on Wayland, which
    /// lets no client raise another's window, nothing to do here, so true at once (asked, as the contract has it,
    /// though not granted). A window comes forward by a token the compositor gives the app the user is working in,
    /// handed to the other app (xdg-activation): at its launch, and to a running app through the channel a later run
    /// hands over by, which comes with roadmap 2.3's windows and single instance.
    /// </summary>
    /// <returns>True: there is nothing to wait for.</returns>
    public static bool ActivateProcess(int processId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        return true;
    }
}
