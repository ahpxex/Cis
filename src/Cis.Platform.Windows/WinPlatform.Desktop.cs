using System.Diagnostics;
using System.Runtime.InteropServices;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

// What an app's entry point needs of Windows outside a run: the app's identity, where its logs go, the system's own
// crash reports, and bringing another process's app to the front.
public sealed partial class WinPlatform
{
    /// <summary>
    /// The app as its executable names it: the product name and version in its version resource (which the .NET SDK
    /// writes from the project's <c>Product</c> and <c>InformationalVersion</c>); run by the <c>dotnet</c> host, the
    /// app's assembly name and no version, as the host's resource names the host. The identifier is the app's user
    /// model id (<see cref="AppId"/>), when it declares one. Readable on any thread, before <see cref="Run"/>.
    /// </summary>
    public static AppIdentity Identity
    {
        get
        {
            var path = Environment.ProcessPath;
            if (path is null || IsDotnetHost(path)) return new AppIdentity(AppDomain.CurrentDomain.FriendlyName, null, null);
            FileVersionInfo info;
            try
            {
                info = FileVersionInfo.GetVersionInfo(path);
            }
            catch (FileNotFoundException)
            {
                return new AppIdentity(Path.GetFileNameWithoutExtension(path), null, null);
            }
            var name = info.ProductName is { Length: > 0 } product ? product.Trim() : Path.GetFileNameWithoutExtension(path);
            var version = info.ProductVersion is { Length: > 0 } productVersion ? productVersion.Trim() : null;
            return new AppIdentity(name, version, AppId);
        }
    }

    internal static bool IsDotnetHost(string path) =>
        string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Where the app named <paramref name="appName"/> keeps its logs: <c>%LOCALAPPDATA%\&lt;name&gt;\Logs</c>, beside
    /// what else it keeps for this user on this machine (local, not roaming: logs are of this machine).
    /// </summary>
    public static string LogsFolder(string appName) => Path.Combine(StateFolder(appName), "Logs");

    /// <summary>
    /// Where the app named <paramref name="appName"/> keeps what it remembers between runs on this machine (where its
    /// windows were): <c>%LOCALAPPDATA%\&lt;name&gt;</c>.
    /// </summary>
    public static string StateFolder(string appName)
    {
        ArgumentException.ThrowIfNullOrEmpty(appName);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), FolderName(appName));
    }

    /// <summary><paramref name="appName"/> as one folder's name: what a file name can't hold is a '-'.</summary>
    internal static string FolderName(string appName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = appName.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0 || chars[i] is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|') chars[i] = '-';
        }
        // Windows drops a name's trailing dots and spaces, so "App." would be the folder "App".
        var name = new string(chars).Trim().TrimEnd('.');
        return name.Length == 0 ? "App" : name;
    }

    /// <summary>
    /// The system's own report of a crash of a process run as <paramref name="executable"/> (its file name, as
    /// <c>dotnet.exe</c>) that started at <paramref name="started"/> and has ended: the newest <c>Report.wer</c> Windows
    /// Error Reporting wrote since then for it, in the user's or the machine's report archive or queue; null if there is
    /// none. A report names the process in it (<c>AppPath</c>, else <c>NsAppName</c>), which is read, as the folder's
    /// name carries a shortened one; a report of another process of the same name could be taken for it. The newest
    /// rather than the first, as on macOS: a run's crash is the last thing it does.
    /// </summary>
    public static string? FindCrashLog(string executable, DateTimeOffset started)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var machine = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string[] folders =
        [
            Path.Combine(local, "Microsoft", "Windows", "WER", "ReportArchive"),
            Path.Combine(local, "Microsoft", "Windows", "WER", "ReportQueue"),
            Path.Combine(machine, "Microsoft", "Windows", "WER", "ReportArchive"),
            Path.Combine(machine, "Microsoft", "Windows", "WER", "ReportQueue"),
        ];
        return FindCrashLog(folders, executable, started);
    }

    /// <summary>As the other overload, in the report folders <paramref name="folders"/> (each report a folder in one).</summary>
    internal static string? FindCrashLog(IEnumerable<string> folders, string executable, DateTimeOffset started)
    {
        ArgumentException.ThrowIfNullOrEmpty(executable);
        string? found = null;
        var foundTime = DateTime.MinValue;
        foreach (var folder in folders)
        {
            IEnumerable<string> reports;
            try
            {
                if (!Directory.Exists(folder)) continue;
                reports = Directory.EnumerateDirectories(folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var report in reports)
            {
                var path = Path.Combine(report, "Report.wer");
                DateTime written;
                try
                {
                    if (!File.Exists(path)) continue;
                    written = File.GetLastWriteTimeUtc(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                if (written < started.UtcDateTime || written <= foundTime) continue;
                if (!IsCrashReportOf(path, executable)) continue;
                found = path;
                foundTime = written;
            }
        }
        return found;
    }

    /// <summary>The most of a report that is read: they are a few kilobytes, with the modules loaded listed.</summary>
    private const int ReportLimit = 1 << 20;

    /// <summary>Whether the <c>Report.wer</c> at <paramref name="path"/> tells of a crash of a process run as <paramref name="executable"/>.</summary>
    private static bool IsCrashReportOf(string path, string executable)
    {
        string text;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > ReportLimit) return false;
            // UTF-16 with a byte order mark, as Windows writes them; the reader goes by the mark.
            using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return IsCrashReportOf(text.AsSpan(), executable);
    }

    /// <summary>
    /// Whether a report's text <paramref name="report"/> tells of a crash (its <c>EventType</c> is one of a process
    /// ending: <c>APPCRASH</c>, <c>BEX</c>/<c>BEX64</c>, <c>CLR20r3</c>, <c>MoAppCrash</c>, <c>MoBEX</c>) of a process run
    /// as <paramref name="executable"/> (<c>AppPath</c>'s file name, else <c>NsAppName</c>).
    /// </summary>
    internal static bool IsCrashReportOf(ReadOnlySpan<char> report, string executable)
    {
        ReadOnlySpan<char> eventType = default, appPath = default, appName = default;
        foreach (var line in report.EnumerateLines())
        {
            var equals = line.IndexOf('=');
            if (equals <= 0) continue;
            var key = line[..equals];
            var value = line[(equals + 1)..].Trim();
            if (key.SequenceEqual("EventType")) eventType = value;
            else if (key.SequenceEqual("AppPath")) appPath = value;
            else if (key.SequenceEqual("NsAppName")) appName = value;
        }
        if (!IsCrashEvent(eventType)) return false;
        var name = !appPath.IsEmpty ? appPath[(appPath.LastIndexOfAny('\\', '/') + 1)..] : appName;
        return name.Equals(executable, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCrashEvent(ReadOnlySpan<char> eventType) =>
        eventType.Equals("APPCRASH", StringComparison.OrdinalIgnoreCase)
        || eventType.Equals("BEX", StringComparison.OrdinalIgnoreCase)
        || eventType.Equals("BEX64", StringComparison.OrdinalIgnoreCase)
        || eventType.Equals("CLR20r3", StringComparison.OrdinalIgnoreCase)
        || eventType.Equals("MoAppCrash", StringComparison.OrdinalIgnoreCase)
        || eventType.Equals("MoBEX", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Brings the app of process <paramref name="processId"/> to the front on the user's behalf: for an app the user
    /// asked this one to open (developer tools opened with their shortcut). Windows lets only the process the user is
    /// working in (the foreground one, as this is while handling the user's key) bring another's window to the front;
    /// this does, and lets that process bring its own windows forward too (<c>AllowSetForegroundWindow</c>). Any thread.
    /// </summary>
    /// <returns>
    /// False while the process has no window up yet that the user can see (a visible top-level window of its own, not
    /// owned by another): ask again later. True once asked, whether or not Windows granted it.
    /// </returns>
    public static unsafe bool ActivateProcess(int processId)
    {
        var search = new WindowSearch { ProcessId = (uint)processId };
        _ = EnumWindows(&FindMainWindow, (nint)(&search));
        if (search.Found == 0) return false;
        _ = AllowSetForegroundWindow((uint)processId);
        if (IsIconic(search.Found) != 0) _ = ShowWindow(search.Found, SW_RESTORE);
        _ = SetForegroundWindow(search.Found);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowSearch
    {
        public uint ProcessId;
        public nint Found;
    }

    /// <summary>The first (frontmost) visible, unowned top-level window of the process searched for; stops there.</summary>
    [UnmanagedCallersOnly]
    private static unsafe int FindMainWindow(nint hwnd, nint data)
    {
        var search = (WindowSearch*)data;
        uint process;
        _ = GetWindowThreadProcessId(hwnd, &process);
        if (process != search->ProcessId || IsWindowVisible(hwnd) == 0 || GetWindow(hwnd, GW_OWNER) != 0) return 1;
        search->Found = hwnd;
        return 0;
    }
}
