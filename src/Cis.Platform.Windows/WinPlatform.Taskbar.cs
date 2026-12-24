using System.Security.Cryptography;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.Taskbar;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

public sealed partial class WinPlatform
{
    /// <summary>The runtime option the app's user model id is in (<c>Cis.targets</c> writes it from <c>CisBundleIdentifier</c>).</summary>
    internal const string AppIdOption = "Cis.AppId";

    private static readonly Lazy<uint> s_taskbarButtonCreated = new(() => RegisterWindowMessageW("TaskbarButtonCreated"));
    private static bool s_appIdSet;

    private readonly HashSet<nint> _taskbarButtons = [];
    private WinAppTile? _appTile;

    /// <inheritdoc/>
    /// <remarks>The taskbar button of each of the app's windows (<see cref="WinAppTile"/>); null while the platform isn't running.</remarks>
    public IAppTile? AppTile => _appTile;

    /// <summary>The taskbar (<see cref="WinAppTile"/>), for the window tests.</summary>
    internal WinAppTile? Tile => _appTile;

    /// <summary>
    /// The app's user model id (<c>AppUserModelID</c>), which the taskbar groups its windows by, pins it by and keeps its
    /// jump list under: the identifier it declares (<c>CisBundleIdentifier</c>), when it is one (at most 128 characters,
    /// no blanks) and the app runs as its own executable; null otherwise, the system then making one from the executable's
    /// path. Not for the <c>dotnet</c> host: a run of the app in development would group with the published app pinned.
    /// </summary>
    internal static string? AppId =>
        WinSystemRun.ThisExecutable() is null ? null : AppIdOf(AppContext.GetData(AppIdOption) as string);

    /// <summary><paramref name="identifier"/> as an app user model id, or null if it can't be one.</summary>
    internal static string? AppIdOf(string? identifier) =>
        identifier is { Length: > 0 and <= 128 } && !identifier.AsSpan().ContainsAny(" \t\r\n") ? identifier : null;

    /// <summary>Gives the process the app's user model id before its first window (once: the process keeps it).</summary>
    private static void SetAppId()
    {
        if (s_appIdSet || AppId is not { } appId) return;
        s_appIdSet = true;
        var hr = SetCurrentProcessExplicitAppUserModelID(appId);
        if (hr < 0) Console.Error.WriteLine($"cis: the app's user model id '{appId}' wasn't set: 0x{hr:X8}.");
    }

    /// <summary>The message Explorer sends a window once its taskbar button exists, again when Explorer restarts.</summary>
    internal static uint TaskbarButtonCreatedMessage => s_taskbarButtonCreated.Value;

    /// <summary>
    /// Lets the taskbar's messages reach the window <paramref name="hwnd"/> when the app runs elevated, as Explorer
    /// doesn't: that its button exists.
    /// </summary>
    internal static unsafe void AllowTaskbarMessages(nint hwnd)
    {
        if (TaskbarButtonCreatedMessage != 0) _ = ChangeWindowMessageFilterEx(hwnd, TaskbarButtonCreatedMessage, MSGFLT_ALLOW, null);
    }

    /// <summary>The window <paramref name="hwnd"/>'s taskbar button exists (anew): it shows the app's progress and badge.</summary>
    internal void OnTaskbarButtonCreated(nint hwnd)
    {
        _ = _taskbarButtons.Add(hwnd);
        _appTile?.OnButtonCreated(hwnd);
    }

    /// <summary>Whether Explorer said the window <paramref name="hwnd"/> has a taskbar button.</summary>
    internal bool HasTaskbarButton(nint hwnd) => _taskbarButtons.Contains(hwnd);

    /// <summary>The windows with a taskbar button, in no order.</summary>
    internal IEnumerable<nint> TaskbarButtons
    {
        get
        {
            foreach (var view in _views)
            {
                if (view.Handle != 0 && _taskbarButtons.Contains(view.Handle)) yield return view.Handle;
            }
        }
    }

    /// <summary>The window whose button flashes for the app's attention: the last opened of those with a button; 0 if none has one.</summary>
    internal nint AttentionWindow()
    {
        for (var i = _views.Count - 1; i >= 0; i--)
        {
            if (_views[i].Handle != 0 && _taskbarButtons.Contains(_views[i].Handle)) return _views[i].Handle;
        }
        return 0;
    }

    private void StartTaskbar()
    {
        SetAppId();
        _appTile = new WinAppTile(this);
        _appTile.DeleteStaleList();
        // WM_COPYDATA keeps Windows' filter: a process of lower integrity (sandboxed code) can't send an elevated app
        // the command a jump list entry names (its value is in a file the user can read, no secret from such a process).
        // A run that isn't elevated, as one Explorer starts for an elevated app's entry, then hands nothing over and
        // runs as the app itself.
    }

    private void StopTaskbar()
    {
        _appTile?.Stop();
        _appTile = null;
        _taskbarButtons.Clear();
    }

    /// <summary>
    /// What this process's jump list entries carry before a command's id, so a run hands a command only to the process
    /// that wrote it: a list left by a run that ended without deleting it (it failed, it was killed) names ids another
    /// run gives its own commands.
    /// </summary>
    internal static string TileCommandToken { get; } = RandomNumberGenerator.GetHexString(16, lowercase: true);

    /// <summary>The argument of a jump list entry for the command <paramref name="id"/>.</summary>
    internal static string TileCommandValue(int id) => $"{TileCommandToken}-{id}";

    /// <summary>The id of the command of this process's that <paramref name="value"/> (an entry's argument) names; null if it names none of this process's.</summary>
    internal static int? TileCommandId(ReadOnlySpan<char> value)
    {
        var token = TileCommandToken;
        if (value.Length <= token.Length + 1 || !value.StartsWith(token, StringComparison.Ordinal) || value[token.Length] != '-') return null;
        return int.TryParse(value[(token.Length + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    /// <summary>
    /// A run handed a jump list entry's command over (<see cref="HandOverToRunningApp()"/>): 1 if it names one of this
    /// process's, chosen once the message has been answered if it is still there, shown and enabled; 0 if it isn't this
    /// process's (the run then tries another).
    /// </summary>
    private unsafe nint OnCopyData(nint lParam)
    {
        var data = (COPYDATASTRUCT*)lParam;
        if (data is null) return 0;
        if (data->dwData == RewriteListData)
        {
            // Not while the stopping run waits: the list is written on the writer's thread, after the turn.
            if (_appTile is { } rewriting && !Failed) _dispatcher?.Post(rewriting.RewriteList);
            return 1;
        }
        if (data->dwData != WinAppTile.TileCommandData || data->cbData > 256 || data->cbData % 2 != 0) return 0;
        var value = new ReadOnlySpan<char>(data->lpData, (int)(data->cbData / 2));
        if (TileCommandId(value) is not { } id || _appTile is not { } tile || Failed || !_launched) return 0;
        // Not while the other run waits for the answer: the command runs app code, which may open a window or a dialog.
        _dispatcher?.Post(() =>
        {
            if (!Failed && _appTile == tile) tile.Commands.Find(id)?.Choose();
        });
        return 1;
    }

    /// <summary>
    /// When this process runs the app's installer (<see cref="WinSetup"/>: the app's executable with the app's folder
    /// behind it, which <c>dotnet publish -p:CisPackages=setup</c> makes), installs the app and ends the process with how
    /// it went as its exit code, so the app never starts; returns for any other run.
    /// </summary>
    public static void InstallIfAsked()
    {
        if (WinSetup.RunIfAsked() is { } result) Environment.Exit((int)result);
    }

    /// <summary>
    /// When Settings started this process to uninstall the app (<see cref="WinSystemRun.UninstallSwitch"/>), uninstalls it
    /// (<see cref="WinUninstall"/>), saying in a message box what went wrong: true for that run, which has nothing more
    /// to do and doesn't start the app; false for any other. Called before <see cref="Run"/>, from <c>DesktopApp.Run</c>.
    /// </summary>
    public static bool UninstallIfAsked() => WinUninstall.RunIfAsked();

    /// <summary>
    /// When the system started this process for an entry of the app's jump list (<see cref="WinSystemRun.TileCommandSwitch"/>),
    /// hands the entry's command to the run of the app that wrote it and lets it come forward: true once it took it, and
    /// this run has nothing more to do. False for any other run, and for an entry no run of the app answers for (one left
    /// by a run that ended): this run then starts as the app, as the user asked of its button. Called before
    /// <see cref="Run"/>, from <c>DesktopApp.Run</c>.
    /// </summary>
    public static unsafe bool HandOverToRunningApp() =>
        WinSystemRun.ThisExecutable() is { } executable && HandOverToRunningApp(new string(Kernel32.GetCommandLineW()), executable);

    /// <summary>
    /// <see cref="HandOverToRunningApp()"/> for the run with <paramref name="commandLine"/>, handing the command to a run
    /// of <paramref name="executable"/> other than this process (the window tests' child, run by the <c>dotnet</c> host,
    /// hands its parent one).
    /// </summary>
    internal static unsafe bool HandOverToRunningApp(string commandLine, string executable)
    {
        var run = WinSystemRun.Read(commandLine);
        if (run is not { Switch: WinSystemRun.TileCommandSwitch, Value: { Length: <= 128 } value }) return false;
        var bytes = (uint)(value.Length * 2);
        foreach (var window in OtherRuns(executable))
        {
            uint processId;
            _ = GetWindowThreadProcessId(window, &processId);
            // The user asked this run for the command; the one that takes it may bring a window forward for it.
            _ = AllowSetForegroundWindow(processId);
            fixed (char* text = value)
            {
                var data = new COPYDATASTRUCT { dwData = WinAppTile.TileCommandData, cbData = bytes, lpData = text };
                nuint result;
                if (SendMessageTimeoutW(window, WM_COPYDATA, 0, (nint)(&data), SMTO_ABORTIFHUNG, 5000, &result) != 0 && result == 1) return true;
            }
        }
        return false;
    }

    /// <summary>What a <see cref="WM_COPYDATA"/> asking a run to write the app's jump list again says it is: another run stopped.</summary>
    private const nuint RewriteListData = 0x4349534A; // "CISJ"

    /// <summary>The hidden windows of the other runs of <paramref name="executable"/> (processes running it, not this one).</summary>
    internal static unsafe IReadOnlyList<nint> OtherRuns(string executable)
    {
        var runs = new List<nint>();
        nint window = 0;
        while ((window = FindWindowExW(0, window, WindowClass.Name, MessageWindowTitle)) != 0)
        {
            uint processId;
            _ = GetWindowThreadProcessId(window, &processId);
            if (processId != (uint)Environment.ProcessId && RunsExecutable(processId, executable)) runs.Add(window);
        }
        return runs;
    }

    /// <summary>Asks the runs of the app whose hidden windows are <paramref name="runs"/> to write its jump list again (see <see cref="WinAppTile.RewriteList"/>).</summary>
    internal static unsafe void AskToRewriteList(IReadOnlyList<nint> runs)
    {
        foreach (var window in runs)
        {
            var data = new COPYDATASTRUCT { dwData = RewriteListData };
            nuint result;
            _ = SendMessageTimeoutW(window, WM_COPYDATA, 0, (nint)(&data), SMTO_ABORTIFHUNG, 1000, &result);
        }
    }

    /// <summary>The title of the platform's hidden window, which a run finds another run's by.</summary>
    internal const string MessageWindowTitle = "Cis messages";

    /// <summary>Whether process <paramref name="processId"/> runs <paramref name="executable"/>.</summary>
    private static unsafe bool RunsExecutable(uint processId, string executable)
    {
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, processId);
        if (process == 0) return false;
        try
        {
            var path = stackalloc char[1024];
            var length = 1024u;
            return QueryFullProcessImageNameW(process, 0, path, &length) != 0
                && new ReadOnlySpan<char>(path, (int)length).Equals(executable, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            _ = Kernel32.CloseHandle(process);
        }
    }
}
