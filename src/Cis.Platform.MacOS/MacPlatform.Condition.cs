using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

// How the computer and its user are doing (idle, hot, saving power), the user's languages, the app's folders, and having
// the app opened again.
public sealed partial class MacPlatform
{
    private const string ConditionSelector = "cisConditionChanged:";

    private ThermalState _thermalState;
    private bool _lowPowerMode;

    /// <inheritdoc/>
    /// <remarks>
    /// <c>CGEventSourceSecondsSinceLastEventType</c> of any input in the login session, which counts what the hardware
    /// sent and what programs posted alike; it needs no permission.
    /// </remarks>
    public TimeSpan? IdleTime
    {
        get
        {
            var seconds = CGEventSourceSecondsSinceLastEventType(CombinedSessionState, AnyInputEventType);
            // Never negative or endless but for a clock set back; a day is as good an answer as any longer.
            return double.IsFinite(seconds) ? TimeSpan.FromSeconds(Math.Clamp(seconds, 0, TimeSpan.MaxValue.TotalSeconds / 2)) : null;
        }
    }

    /// <summary><c>kCGEventSourceStateCombinedSessionState</c>.</summary>
    private const int CombinedSessionState = 0;

    /// <summary><c>kCGAnyInputEventType</c>.</summary>
    private const uint AnyInputEventType = ~0u;

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial double CGEventSourceSecondsSinceLastEventType(int stateId, uint eventType);

    /// <inheritdoc/>
    /// <remarks><c>-[NSProcessInfo thermalState]</c>; a Mac that doesn't measure it reads as nominal.</remarks>
    public ThermalState ThermalState => _thermalState;

    /// <inheritdoc/>
    /// <remarks><c>-[NSProcessInfo isLowPowerModeEnabled]</c>.</remarks>
    public bool IsLowPowerMode => _lowPowerMode;

    /// <summary>
    /// Reads the thermal state and Low Power Mode, and hears of their changes. Foundation posts them on a queue of its
    /// own, so the delegate only posts the reading to the UI thread.
    /// </summary>
    private void ObserveCondition()
    {
        (_thermalState, _lowPowerMode) = ReadCondition();
        foreach (var name in new[] { "NSProcessInfoThermalStateDidChangeNotification", "NSProcessInfoPowerStateDidChangeNotification" })
        {
            Msg.SendVoid(DefaultCenter(), Sel.Get("addObserver:selector:name:object:"), _delegate, Sel.Get(ConditionSelector),
                Frameworks.ReadPointerConstant(Frameworks.FoundationHandle, name), 0);
        }
    }

    private void UpdateCondition()
    {
        if (Failed || _exited) return;
        var (thermal, lowPower) = ReadCondition();
        if (thermal != _thermalState)
        {
            _thermalState = thermal;
            TellSystem(SystemEvent.ThermalStateChanged);
        }
        if (lowPower != _lowPowerMode)
        {
            _lowPowerMode = lowPower;
            TellSystem(SystemEvent.LowPowerModeChanged);
        }
    }

    internal static (ThermalState Thermal, bool LowPower) ReadCondition()
    {
        var process = Msg.Send(ObjCRuntime.GetClass("NSProcessInfo"), Sel.Get("processInfo"));
        var thermal = Msg.Send(process, Sel.Get("thermalState")) switch
        {
            0 => ThermalState.Nominal,
            1 => ThermalState.Fair,
            2 => ThermalState.Serious,
            3 => ThermalState.Critical,
            _ => ThermalState.Unknown,
        };
        return (thermal, Msg.SendBool(process, Sel.Get("isLowPowerModeEnabled")));
    }

    /// <inheritdoc/>
    /// <remarks><c>+[NSLocale preferredLanguages]</c>: System Settings' list, or the one the user set for this app.</remarks>
    public IReadOnlyList<string> PreferredLanguages
    {
        get
        {
            using var pool = AutoreleasePool.Push();
            var languages = Msg.Send(ObjCRuntime.GetClass("NSLocale"), Sel.Get("preferredLanguages"));
            var result = new string[Msg.Send(languages, Sel.Get("count"))];
            for (var i = 0; i < result.Length; i++) result[i] = NSString.ToManaged(Msg.Send(languages, Sel.Get("objectAtIndex:"), i));
            return result;
        }
    }

    /// <inheritdoc/>
    /// <remarks><see cref="FoldersOf"/> the app's name (<see cref="Identity"/>).</remarks>
    public AppFolders Folders => FoldersOf(Identity.Name);

    /// <summary>
    /// The folders of the app named <paramref name="appName"/> in the user's Library: Application Support, Caches and Logs
    /// (<see cref="LogsFolder"/>), and the user's own temporary folder (<c>NSTemporaryDirectory</c>, which is theirs alone
    /// also where <c>TMPDIR</c> isn't set and .NET's is <c>/tmp</c>). A sandboxed app's are in its
    /// container, which the system gives as its home. Callable before a run, on any thread.
    /// </summary>
    public static AppFolders FoldersOf(string appName)
    {
        var name = FolderName(appName);
        var library = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library");
        var data = Path.Combine(library, "Application Support", name);
        return new AppFolders(data, Path.Combine(library, "Caches", name), data, LogsFolder(appName),
            Path.Combine(TemporaryFolder(), name));
    }

    private static string TemporaryFolder()
    {
        using var pool = AutoreleasePool.Push();
        return NSString.ToManaged(NSTemporaryDirectory());
    }

    [LibraryImport(Frameworks.Foundation)]
    private static partial nint NSTemporaryDirectory();

    /// <inheritdoc/>
    /// <remarks>
    /// The helper <see cref="MacRelaunch"/> an update uses: it opens the app's bundle anew (<c>open -n --args</c>), or
    /// outside one runs the same executable (the <c>dotnet</c> host with the app's assembly), without the terminal the
    /// first was run from.
    /// </remarks>
    public IRelaunch? RelaunchAfterExit(IReadOnlyList<string> arguments)
    {
        IRelaunch.CheckArguments(arguments);
        Dispatcher.VerifyAccess();
        var (program, all) = RelaunchCommand(MacUpdateInstaller.RunningBundle(), Environment.ProcessPath, Environment.GetCommandLineArgs(), arguments);
        return program is null ? null : MacRelaunch.Start(program, all);
    }

    /// <summary>What opens the app again: <paramref name="bundle"/> through Launch Services, else its <paramref name="process"/>, whose own arguments start with the app's assembly when it is the <c>dotnet</c> host.</summary>
    internal static (string? Program, IReadOnlyList<string> Arguments) RelaunchCommand(string? bundle, string? process, string[] commandLine, IReadOnlyList<string> arguments)
    {
        if (bundle is not null) return ("/usr/bin/open", arguments.Count == 0 ? ["-n", bundle] : ["-n", bundle, "--args", .. arguments]);
        if (process is null) return (null, arguments);
        return Path.GetFileName(process) == "dotnet" && commandLine.Length > 0
            ? (process, [Path.GetFullPath(commandLine[0]), .. arguments])
            : (process, arguments);
    }
}
