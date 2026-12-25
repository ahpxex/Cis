using System.Runtime.Versioning;
using Cis.Platform;
using Cis.Platform.Linux;
using Cis.Platform.MacOS;
using Cis.Platform.Windows;

namespace Cis.Desktop;

/// <summary>
/// What <see cref="DesktopApp"/> needs of the operating system's backend, so the rest of it is written once: running an
/// app, the installed fonts, bringing another process's app forward, and what crash reports read of the system.
/// </summary>
internal abstract class Backend
{
    /// <summary>The backend of the operating system this process runs on; null where there is none yet.</summary>
    public static Backend? Current { get; } =
        OperatingSystem.IsMacOS() ? new MacBackend()
        : OperatingSystem.IsWindows() ? new WindowsBackend()
        : OperatingSystem.IsLinux() ? new LinuxBackend()
        : null;

    /// <summary><see cref="Current"/>, or the exception that says there is none.</summary>
    public static Backend Required => Current ?? throw new PlatformNotSupportedException($"Cis has no backend for {Environment.OSVersion} yet.");

    /// <summary>Runs <paramref name="application"/> until its last view closes, rethrowing what it threw into the platform.</summary>
    public abstract void Run(IApplication application);

    /// <summary>The fonts installed on this machine, readable from any thread without running an app.</summary>
    public abstract ISystemFonts InstalledFonts { get; }

    /// <summary>
    /// Brings the app of process <paramref name="processId"/> to the front for the user; false while it isn't yet up to
    /// be (ask again later), true once asked.
    /// </summary>
    public abstract bool ActivateProcess(int processId);

    /// <summary>The app's name, version and identifier, as the system knows it.</summary>
    public abstract AppIdentity Identity { get; }

    /// <summary>Where the app named <paramref name="appName"/> keeps its logs, as is usual on the system.</summary>
    public abstract string LogsFolder(string appName);

    /// <summary>Where the app named <paramref name="appName"/> keeps its files for the user, as is usual on the system.</summary>
    public abstract AppFolders FoldersOf(string appName);

    /// <summary>The system's own crash log of a process run as the executable named that started at the time given and has ended; null if none.</summary>
    public abstract string? FindCrashLog(string executable, DateTimeOffset started);

    /// <summary>
    /// When the system started this process to open a link or a document (Windows starts a run of the app for each), or
    /// for a command on the app's taskbar button no run took,
    /// the arguments that say so, written cleanly; null for a run started any other way, and where the system hands
    /// them to the running app itself (macOS).
    /// </summary>
    public virtual IReadOnlyList<string>? SystemRunArguments => null;

    /// <summary>
    /// When the system started this process for something the platform does itself, does it: true once done, and this
    /// run returns at once, never starting the app; false for any other run. On Windows, one of the app's commands on its
    /// taskbar button (a jump list's entry starts a run of the program), handed to the run of the app that offered it
    /// (false if no run answers for it, the run then starting the app), and the app's uninstall from Settings;
    /// the app's installer, which is its own executable, installs it and ends the process.
    /// </summary>
    public virtual bool HandleSystemRun() => false;

    /// <summary>
    /// What <paramref name="arguments"/> a run handed over ask the app to open as the system's (see
    /// <see cref="SystemRunArguments"/>): false when they aren't a system run's, else true with the files and links it
    /// opens, maybe none.
    /// </summary>
    public virtual bool OpenedBySystem(IReadOnlyList<string> arguments, out IReadOnlyList<PickedFile> files, out IReadOnlyList<Uri> links)
    {
        files = [];
        links = [];
        return false;
    }

    /// <summary>
    /// Claims <paramref name="id"/> for this run the system's own way, where the backend has one: true when it decided,
    /// with this run's hold (<paramref name="held"/>), or null once <paramref name="arguments"/> and
    /// <paramref name="workingDirectory"/> were handed over to the run that holds it; false where the backend has no way
    /// of its own, or can't use it now, and the lock file and socket every system has decide.
    /// </summary>
    /// <exception cref="ArgumentException">More arguments, or longer ones, than a run hands over.</exception>
    /// <exception cref="InvalidOperationException">Another run holds the id but doesn't answer within <paramref name="wait"/>.</exception>
    public virtual bool TryClaimInstance(string id, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan wait, out IInstanceHold? held)
    {
        held = null;
        return false;
    }

    [SupportedOSPlatform("macos")]
    private sealed class MacBackend : Backend
    {
        public override void Run(IApplication application) => MacPlatform.Run(application);
        public override ISystemFonts InstalledFonts => MacPlatform.InstalledFonts;
        public override bool ActivateProcess(int processId) => MacPlatform.ActivateProcess(processId);
        public override AppIdentity Identity => MacPlatform.Identity;
        public override string LogsFolder(string appName) => MacPlatform.LogsFolder(appName);
        public override AppFolders FoldersOf(string appName) => MacPlatform.FoldersOf(appName);
        public override string? FindCrashLog(string executable, DateTimeOffset started) => MacPlatform.FindCrashLog(executable, started);
    }

    [SupportedOSPlatform("windows")]
    private sealed class WindowsBackend : Backend
    {
        public override void Run(IApplication application) => WinPlatform.Run(application);
        public override ISystemFonts InstalledFonts => WinPlatform.InstalledFonts;
        public override bool ActivateProcess(int processId) => WinPlatform.ActivateProcess(processId);
        public override AppIdentity Identity => WinPlatform.Identity;
        public override string LogsFolder(string appName) => WinPlatform.LogsFolder(appName);
        public override AppFolders FoldersOf(string appName) => WinPlatform.FoldersOf(appName);
        public override string? FindCrashLog(string executable, DateTimeOffset started) => WinPlatform.FindCrashLog(executable, started);
        public override IReadOnlyList<string>? SystemRunArguments => WinPlatform.SystemRunArguments;
        public override bool HandleSystemRun()
        {
            WinPlatform.InstallIfAsked();
            return WinPlatform.HandOverToRunningApp() || WinPlatform.UninstallIfAsked();
        }

        public override bool OpenedBySystem(IReadOnlyList<string> arguments, out IReadOnlyList<PickedFile> files, out IReadOnlyList<Uri> links) =>
            WinPlatform.OpenedBySystem(arguments, out files, out links);
    }

    [SupportedOSPlatform("linux")]
    private sealed class LinuxBackend : Backend
    {
        public override void Run(IApplication application) => LinuxPlatform.Run(application);

        public override ISystemFonts InstalledFonts => LinuxPlatform.InstalledFonts;
        public override bool ActivateProcess(int processId) => LinuxPlatform.ActivateProcess(processId);
        public override AppIdentity Identity => LinuxPlatform.Identity;
        public override string LogsFolder(string appName) => LinuxPlatform.LogsFolder(appName);
        public override AppFolders FoldersOf(string appName) => LinuxPlatform.FoldersOf(appName);
        public override string? FindCrashLog(string executable, DateTimeOffset started) => LinuxPlatform.FindCrashLog(executable, started);
        public override IReadOnlyList<string>? SystemRunArguments => LinuxPlatform.SystemRunArguments;
        public override bool OpenedBySystem(IReadOnlyList<string> arguments, out IReadOnlyList<PickedFile> files, out IReadOnlyList<Uri> links) =>
            LinuxPlatform.OpenedBySystem(arguments, out files, out links);

        /// <summary>On the session bus (<see cref="LinuxInstance"/>), where there is one, as the desktop's own apps do.</summary>
        public override bool TryClaimInstance(string id, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan wait, out IInstanceHold? held)
        {
            var instance = LinuxInstance.Claim(id, arguments, workingDirectory, wait, out var handedOver);
            held = instance is null ? null : new LinuxInstanceHold(instance);
            return instance is not null || handedOver;
        }
    }

    /// <summary>A Linux run's hold on its id, on the session bus.</summary>
    [SupportedOSPlatform("linux")]
    private sealed class LinuxInstanceHold(LinuxInstance instance) : IInstanceHold
    {
        public void Deliver(Action<SecondInstance> deliver) => instance.Deliver(deliver);

        public void Dispose() => instance.Dispose();
    }
}
