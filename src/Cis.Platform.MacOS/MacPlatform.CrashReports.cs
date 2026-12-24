using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

// What crash reports need of macOS: the app's identity, where its logs go, and the system's own crash logs.
public sealed partial class MacPlatform
{
    /// <summary>
    /// The app as its bundle names it: its name (<see cref="ApplicationName"/>), version (<c>CFBundleShortVersionString</c>
    /// and <c>CFBundleVersion</c>) and bundle identifier; run outside a bundle, the process's name and neither of the
    /// others. Readable on any thread, before <see cref="Run"/>.
    /// </summary>
    public static AppIdentity Identity
    {
        get
        {
            Frameworks.EnsureAppKitLoaded();
            using var pool = AutoreleasePool.Push();
            var bundle = Msg.Send(ObjCRuntime.GetClass("NSBundle"), Sel.Get("mainBundle"));
            string? identifier = null;
            string? version = null;
            if (bundle != 0)
            {
                var id = Msg.Send(bundle, Sel.Get("bundleIdentifier"));
                if (id != 0) identifier = NSString.ToManaged(id) is { Length: > 0 } text ? text : null;
                var shortVersion = InfoString(bundle, "CFBundleShortVersionString");
                var build = InfoString(bundle, "CFBundleVersion");
                version = (shortVersion, build) switch
                {
                    ({ Length: > 0 }, { Length: > 0 }) when shortVersion != build => $"{shortVersion} ({build})",
                    ({ Length: > 0 }, _) => shortVersion,
                    (_, { Length: > 0 }) => build,
                    _ => null,
                };
            }
            return new AppIdentity(ApplicationName(), version, identifier);
        }
    }

    /// <summary>
    /// Where the app named <paramref name="appName"/> keeps its logs: <c>~/Library/Logs/&lt;name&gt;</c>, which Console
    /// lists under Log Reports. A sandboxed app's home is its container, so the folder is in there, where it may write.
    /// </summary>
    public static string LogsFolder(string appName)
    {
        ArgumentException.ThrowIfNullOrEmpty(appName);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Logs", FolderName(appName));
    }

    /// <summary>
    /// Where the app named <paramref name="appName"/> keeps what it remembers between runs (where its windows were):
    /// <c>~/Library/Application Support/&lt;name&gt;</c>, in a sandboxed app's container.
    /// </summary>
    public static string StateFolder(string appName)
    {
        ArgumentException.ThrowIfNullOrEmpty(appName);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", FolderName(appName));
    }

    /// <summary>A file name: '/' would make it a path, ':' is how the Finder shows '/'.</summary>
    private static string FolderName(string appName)
    {
        var name = appName.Replace('/', '-').Replace(':', '-').Trim();
        return name.Length == 0 || name is "." or ".." ? "App" : name;
    }

    /// <summary>
    /// The system's own crash log of a process run as <paramref name="executable"/> that started at
    /// <paramref name="started"/> and has ended: the newest in <c>~/Library/Logs/DiagnosticReports</c> named for it and
    /// written since then; null if there is none. Only the file's name and time are read, so a log of another process of
    /// the same name could be taken for it. The newest rather than the first: a run's crash is the last it does, while
    /// the system writes the log of a run before it a moment after that one ended, which can be after a run started at
    /// once (seen with a run started within a second of the last one's crash). A sandboxed app sees only its
    /// container's folder, which has none.
    /// </summary>
    public static string? FindCrashLog(string executable, DateTimeOffset started) =>
        FindCrashLog(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Logs", "DiagnosticReports"), executable, started);

    /// <summary>As the other overload, in <paramref name="folder"/>.</summary>
    internal static string? FindCrashLog(string folder, string executable, DateTimeOffset started)
    {
        ArgumentException.ThrowIfNullOrEmpty(executable);
        if (!Directory.Exists(folder)) return null;
        string? found = null;
        var foundTime = DateTime.MinValue;
        // The system names them "<process>-<yyyy-MM-dd-HHmmss>[.<n>].ips" (".crash" before macOS 12).
        foreach (var path in Directory.EnumerateFiles(folder, executable + "-*"))
        {
            if (!IsCrashLogOf(Path.GetFileName(path), executable)) continue;
            DateTime written;
            try
            {
                written = File.GetLastWriteTimeUtc(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            if (written < started.UtcDateTime || written <= foundTime) continue;
            found = path;
            foundTime = written;
        }
        return found;
    }

    /// <summary>Whether <paramref name="name"/> is a crash log's name for a process run as <paramref name="executable"/>.</summary>
    internal static bool IsCrashLogOf(string name, string executable)
    {
        if (!name.StartsWith(executable + "-", StringComparison.Ordinal)) return false;
        var rest = name.AsSpan(executable.Length + 1);
        if (rest.EndsWith(".ips", StringComparison.Ordinal)) rest = rest[..^4];
        else if (rest.EndsWith(".crash", StringComparison.Ordinal)) rest = rest[..^6];
        else return false;
        // "yyyy-MM-dd-HHmmss", then perhaps ".<n>": the time, not more of another process's name.
        const string Pattern = "0000-00-00-000000";
        if (rest.Length < Pattern.Length) return false;
        for (var i = 0; i < Pattern.Length; i++)
        {
            if (Pattern[i] == '0' ? !char.IsAsciiDigit(rest[i]) : rest[i] != '-') return false;
        }
        rest = rest[Pattern.Length..];
        if (rest.IsEmpty) return true;
        return rest[0] == '.' && rest.Length > 1 && !rest[1..].ContainsAnyExceptInRange('0', '9');
    }
}
