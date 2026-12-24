using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

// How the computer and its user are doing (idle, saving power), the user's languages, the app's folders, and having the
// app opened again.
public sealed partial class WinPlatform
{
    private bool _batterySaver;
    private bool _energySaver;

    /// <inheritdoc/>
    /// <remarks><c>GetLastInputInfo</c>: the session's last input, from the hardware or a program.</remarks>
    public unsafe TimeSpan? IdleTime
    {
        get
        {
            var info = new LASTINPUTINFO { cbSize = (uint)sizeof(LASTINPUTINFO) };
            if (GetLastInputInfo(&info) == 0) return null;
            // Both count milliseconds in 32 bits and wrap together; an input stamped a little ahead isn't 49 days ago.
            var elapsed = unchecked(Environment.TickCount - (int)info.dwTime);
            return elapsed is < 0 and > -60_000 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(unchecked((uint)elapsed));
        }
    }

    /// <inheritdoc/>
    /// <remarks>Always unknown: Windows slows a hot processor down itself, and tells apps nothing of it.</remarks>
    public ThermalState ThermalState => ThermalState.Unknown;

    /// <inheritdoc/>
    /// <remarks>The battery saver, and since Windows 11 24H2 the energy saver, which a computer without a battery has too.</remarks>
    public bool IsLowPowerMode => _batterySaver || _energySaver;

    private void UpdateLowPowerMode(bool batterySaver, bool energySaver)
    {
        var was = IsLowPowerMode;
        _batterySaver = batterySaver;
        _energySaver = energySaver;
        if (IsLowPowerMode != was) Tell(SystemEvent.LowPowerModeChanged);
    }

    /// <inheritdoc/>
    /// <remarks><c>GetUserPreferredUILanguages</c>: the user's display languages, then what Windows falls back on.</remarks>
    public unsafe IReadOnlyList<string> PreferredLanguages
    {
        get
        {
            uint count;
            uint length = 0;
            if (Kernel32.GetUserPreferredUILanguages(Kernel32.MUI_LANGUAGE_NAME, &count, null, &length) == 0 || length == 0) return [];
            var names = new char[length];
            fixed (char* buffer = names)
            {
                if (Kernel32.GetUserPreferredUILanguages(Kernel32.MUI_LANGUAGE_NAME, &count, buffer, &length) == 0) return [];
            }
            return new string(names, 0, (int)Math.Min(length, (uint)names.Length)).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
    }

    /// <inheritdoc/>
    /// <remarks><see cref="FoldersOf"/> the app's name (<see cref="Identity"/>).</remarks>
    public AppFolders Folders => FoldersOf(Identity.Name);

    /// <summary>
    /// The folders of the app named <paramref name="appName"/>: its own in the user's local application data, with its cache
    /// and its logs (<see cref="LogsFolder"/>) in there, and one in the user's temporary folder. For a packaged app Windows
    /// redirects them into the package's. Callable before a run, on any thread.
    /// </summary>
    public static AppFolders FoldersOf(string appName)
    {
        ArgumentException.ThrowIfNullOrEmpty(appName);
        var name = FolderName(appName);
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name);
        return new AppFolders(data, Path.Combine(data, "Cache"), data, LogsFolder(appName), Path.Combine(Path.GetTempPath(), name));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The helper <see cref="WinAfterExit"/> an update uses, running the same executable (or the <c>dotnet</c> host with the
    /// app's assembly) in the folder it is in. A line break in an argument can't be passed on.
    /// </remarks>
    public IRelaunch? RelaunchAfterExit(IReadOnlyList<string> arguments)
    {
        IRelaunch.CheckArguments(arguments);
        Dispatcher.VerifyAccess();
        if (Environment.ProcessPath is not { } process) return null;
        var commandLine = Environment.GetCommandLineArgs();
        if (IsDotnetHost(process) && commandLine.Length > 0)
        {
            var assembly = Path.GetFullPath(commandLine[0]);
            return WinAfterExit.Relaunch(process, Path.GetDirectoryName(assembly)!, [assembly, .. arguments]);
        }
        return WinAfterExit.Relaunch(process, Path.GetDirectoryName(process)!, arguments);
    }
}
