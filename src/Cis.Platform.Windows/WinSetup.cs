using System.IO.Compression;
using System.Security.Cryptography;
using Cis.Interop.Windows;
using Microsoft.Win32;

namespace Cis.Platform.Windows;

/// <summary>How a run of the app's installer ended: its process's exit code.</summary>
internal enum SetupResult
{
    /// <summary>The app is installed.</summary>
    Installed = 0,

    /// <summary>It couldn't be: what went wrong is on standard error, and in a message box unless the run is silent.</summary>
    Failed = 1,

    /// <summary>The command line isn't one the installer takes.</summary>
    WrongArguments = 2,

    /// <summary>The app is open, and a silent run asks nobody to quit it.</summary>
    Running = 3,

    /// <summary>A newer version is installed, and a silent run wasn't told to replace it (<c>--downgrade</c>).</summary>
    NewerInstalled = 4,

    /// <summary>The user cancelled.</summary>
    Cancelled = 5,
}

/// <summary>What the installer's command line asks for (<see cref="WinSetup"/>).</summary>
/// <param name="Silent">Ask and show nothing.</param>
/// <param name="Folder">The folder to install the app as, by its full path; null for where it is, or the user's programs.</param>
/// <param name="DesktopShortcut">Add a shortcut to the desktop.</param>
/// <param name="Launch">Open the app once it is installed: unless said otherwise, when the run isn't silent.</param>
/// <param name="Downgrade">Replace a newer version without asking.</param>
internal sealed record SetupOptions(bool Silent, string? Folder, bool DesktopShortcut, bool Launch, bool Downgrade)
{
    /// <summary>Reads <paramref name="arguments"/> (without the program); <paramref name="problem"/> says what isn't one of the installer's.</summary>
    public static SetupOptions? Read(IReadOnlyList<string> arguments, out string? problem)
    {
        problem = null;
        bool silent = false, desktop = false, downgrade = false;
        bool? launch = null;
        string? folder = null;
        for (var i = 0; i < arguments.Count; i++)
        {
            switch (arguments[i])
            {
                case "--silent": silent = true; break;
                case "--desktop-shortcut": desktop = true; break;
                case "--launch": launch = true; break;
                case "--no-launch": launch = false; break;
                case "--downgrade": downgrade = true; break;
                case "--folder" when i + 1 < arguments.Count:
                    folder = arguments[++i];
                    if (!Path.IsPathFullyQualified(folder) || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)) is null)
                    {
                        problem = $"--folder wants the full path of the app's own folder, not '{folder}'.";
                        return null;
                    }
                    folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                    break;
                default:
                    problem = $"'{arguments[i]}' isn't one of the installer's options: --silent, --folder <path>, --desktop-shortcut, --launch, --no-launch, --downgrade.";
                    return null;
            }
        }
        return new SetupOptions(silent, folder, desktop, launch ?? !silent, downgrade);
    }
}

/// <summary>Where the installer puts what it installs; the tests give folders and keys of their own.</summary>
/// <param name="Programs">The folder the user's programs are in, each in a folder of its own.</param>
/// <param name="StartMenu">The user's Start menu programs.</param>
/// <param name="Desktop">The user's desktop.</param>
/// <param name="Keys">The registry's keys.</param>
internal sealed record SetupPlaces(string Programs, string StartMenu, string Desktop, WinRegistrationKeys Keys)
{
    /// <summary>The user's own.</summary>
    public static SetupPlaces User { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        WinRegistrationKeys.User);

    /// <summary>The folders the app's shortcuts are in.</summary>
    public IReadOnlyList<string> Shortcuts => [StartMenu, Desktop];
}

/// <summary>What the app declares, which the installer registers for the executable it installed.</summary>
/// <param name="Owner">The app's name, which its keys are marked with.</param>
/// <param name="AppId">Its user model id, which is its identifier.</param>
/// <param name="Schemes">Its URL schemes.</param>
/// <param name="Types">Its document types.</param>
internal sealed record SetupApp(string Owner, string AppId, IReadOnlyList<string> Schemes, IReadOnlyList<WinDocumentTypes.DocumentType> Types);

/// <summary>
/// Installs the app for the user, from its installer: the app's own executable with the app's folder zipped behind it
/// (<see cref="SetupPayload"/>, which <c>dotnet publish -p:CisPackages=setup</c> makes). Run, it doesn't start the app:
/// it asks the user, unpacks the folder beside where it goes, checks it, moves it into place, and adds the app to the
/// Start menu, to the installed apps Settings lists (<see cref="WinUninstall"/>) and to what opens its links and documents.
/// </summary>
/// <remarks>
/// <para>
/// For the user alone and with no administrator, into <c>%LOCALAPPDATA%\Programs\&lt;name&gt;</c>, where Windows has
/// programs installed for one user: a folder the user may change, so the app's own updates
/// (<see cref="WinUpdateInstaller"/>) replace it there just as the installer does, and installer and updates never
/// disagree about what is installed. A newer installer updates the app where the last one put it (it notes the folder in
/// the app's entry, <see cref="FolderValue"/>; the entry's own location follows whichever copy ran last). A folder that
/// holds anything else than this app is never replaced.
/// </para>
/// <para>
/// <c>Setup.exe --silent</c> asks and shows nothing, as a deployment tool wants it, and says how it went by its exit code
/// (<see cref="SetupResult"/>); <see cref="SetupOptions"/> has the other options. The entry's quiet uninstall
/// (<see cref="WinSystemRun.QuietUninstallSwitch"/>) is its counterpart.
/// </para>
/// <para>
/// The Start menu's shortcut has the app's user model id, which the taskbar and the toasts know the app by. On an update
/// only shortcuts still there are written again: one the user deleted stays deleted.
/// </para>
/// <para>
/// An installer runs from the folder it was downloaded to, where a web page may have dropped a file with a system
/// library's name, so nothing is loaded from there: the executable's own imports come from the system's folder
/// (<c>Cis.targets</c> links it so, and <c>cis-package</c> makes no installer of one that isn't), Cis's native calls too
/// (<c>Cis.Interop.Windows</c>), and .NET's and what Windows' libraries load after them from the moment the run is known
/// for an installer's (<see cref="LoadFromSystemOnly"/>). Not in other runs: an app may ship libraries of its own.
/// </para>
/// </remarks>
internal sealed class WinSetup
{
    /// <summary>The value of the app's entry that says where the installer put the app.</summary>
    internal const string FolderValue = "CisSetupFolder";

    /// <summary>What stands for the arguments of the installer's run where the app would read them (<see cref="WinPlatform.SystemRunArguments"/>): they are the installer's.</summary>
    internal const string RunSwitch = "--cis-setup";

    /// <summary>How many bytes a description in the archive may have: more than any <c>cis-app.json</c>.</summary>
    private const int MaxMarkerLength = 16 * 1024;

    private readonly SetupApp _app;
    private readonly SetupOptions _options;
    private readonly SetupPlaces _places;
    private readonly bool _registers;
    private readonly Func<string, IReadOnlyList<nint>> _otherRuns;
    private readonly Func<AlertOptions, AlertResult> _ask;
    private readonly Action _changed;
    private readonly Action<string, string> _launch;

    /// <param name="app">What the app declares.</param>
    /// <param name="options">What the command line asks for.</param>
    /// <param name="places">Where things go.</param>
    /// <param name="registers">Whether the user's shell is written to: shortcuts and keys (not with <see cref="WinSystemRun.NoRegistrationVariable"/>).</param>
    /// <param name="otherRuns">The runs of the executable given, which must end first.</param>
    /// <param name="ask">Asks the user; never called for a silent run.</param>
    /// <param name="changed">Tells the shell the classes changed.</param>
    /// <param name="launch">Opens a program in a folder once this process has ended.</param>
    internal WinSetup(SetupApp app, SetupOptions options, SetupPlaces places, bool registers, Func<string, IReadOnlyList<nint>> otherRuns,
        Func<AlertOptions, AlertResult> ask, Action changed, Action<string, string> launch)
    {
        _app = app;
        _options = options;
        _places = places;
        _registers = registers;
        _otherRuns = otherRuns;
        _ask = ask;
        _changed = changed;
        _launch = launch;
    }

    /// <summary>
    /// Installs the app in <paramref name="archive"/>, whose SHA-256 is <paramref name="sha256"/> (see the remarks).
    /// </summary>
    /// <returns>How it went; what failed is an exception, with a message for the user.</returns>
    /// <exception cref="UpdateInstallException">The archive isn't the app's, or the disk failed.</exception>
    /// <exception cref="IOException">Windows refused a change.</exception>
    /// <exception cref="UnauthorizedAccessException">Windows refused a change.</exception>
    public SetupResult Run(Stream archive, ReadOnlySpan<byte> sha256)
    {
        // Before anything is asked: a download cut short says so at once.
        if (!SHA256.HashData(archive).AsSpan().SequenceEqual(sha256))
            throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, "The installer is damaged (its contents aren't what they were when it was made). Download it again.");
        archive.Position = 0;
        var packaged = Describe(archive);
        archive.Position = 0;
        if (packaged.Identifier != _app.AppId)
            throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, $"The installer holds another app: {packaged.Identifier}, not {_app.AppId}.");

        var app = packaged with { Path = _options.Folder ?? InstalledFolder() ?? Path.Combine(_places.Programs, packaged.Name) };
        var installed = AppAt(app.Path);
        if (installed is null && Path.Exists(app.Path) && !IsEmptyFolder(app.Path))
            throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, $"{app.Path} is there already and isn't {app.Name}: move it away, or install the app elsewhere (--folder).");

        var age = installed is null ? 0 : Compare(app.Version, installed.Version);
        if (_options.Silent)
        {
            if (age < 0 && !_options.Downgrade) return SetupResult.NewerInstalled;
        }
        var desktop = _options.DesktopShortcut;
        if (!_options.Silent)
        {
            var answer = _ask(Question(app, installed, age, desktop));
            if (answer.Button != 0) return SetupResult.Cancelled;
            desktop |= answer.Suppressed;
        }
        while (installed is not null && _otherRuns(installed.ExecutablePath).Count > 0)
        {
            if (_options.Silent) return SetupResult.Running;
            var answer = _ask(new AlertOptions
            {
                Title = $"Quit {app.Name} to install this version",
                Message = $"{app.Name} is open, and it can't be replaced while it is. Quit it, then try again.",
                Buttons = [new AlertButton("Try Again"), new AlertButton("Cancel") { IsCancel = true }],
                Style = AlertStyle.Warning,
            });
            if (answer.Button != 0) return SetupResult.Cancelled;
        }

        var installer = new WinUpdateInstaller(app, () => CodeSignature.Unsigned);
        installer.CleanUp();
        installer.Install(archive, replaces: installed is not null);
        if (_registers) Register(app, installed, desktop);
        if (_options.Launch) _launch(app.ExecutablePath, app.Path);
        return SetupResult.Installed;
    }

    private static AlertOptions Question(WinAppFolder app, WinAppFolder? installed, int age, bool desktop)
    {
        var cancel = new AlertButton("Cancel") { IsCancel = true };
        if (installed is null)
        {
            return new AlertOptions
            {
                Title = $"Install {app.Name} {app.Version}?",
                Message = $"It is installed for you, without an administrator, in {app.Path}.",
                Buttons = [new AlertButton("Install"), cancel],
                SuppressionText = desktop ? null : "Add a shortcut to the desktop",
            };
        }
        return age switch
        {
            > 0 => new AlertOptions
            {
                Title = $"Update {app.Name} to {app.Version}?",
                Message = $"Version {installed.Version} is installed. Your settings and documents stay as they are.",
                Buttons = [new AlertButton("Update"), cancel],
            },
            0 => new AlertOptions
            {
                Title = $"Install {app.Name} {app.Version} again?",
                Message = "This version is installed already. Installing it again puts its files back as they were; your settings and documents stay as they are.",
                Buttons = [new AlertButton("Install Again"), cancel],
            },
            _ => new AlertOptions
            {
                Title = $"Replace {app.Name} {installed.Version} with the older {app.Version}?",
                Message = "A newer version is installed. What it saved may be more than this one can read.",
                Buttons = [new AlertButton("Install the Older Version") { IsDestructive = true }, cancel],
                Style = AlertStyle.Warning,
            },
        };
    }

    /// <summary>The description of the app in <paramref name="archive"/>, its <see cref="WinAppFolder.Path"/> empty.</summary>
    private static WinAppFolder Describe(Stream archive)
    {
        try
        {
            using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
            foreach (var entry in zip.Entries)
            {
                if (entry.Name != WinAppFolder.MarkerName || entry.FullName.AsSpan().Count('/') != 1) continue;
                using var content = entry.Open();
                var bytes = new byte[MaxMarkerLength];
                var length = content.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                return WinAppFolder.Parse("", bytes.AsSpan(0, length));
            }
        }
        catch (InvalidDataException ex)
        {
            throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, $"The installer's archive can't be read: {ex.Message}", ex);
        }
        throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, $"The installer's archive isn't an app's folder: it has no {WinAppFolder.MarkerName}.");
    }

    /// <summary>Where the installer put the app before, when it is there still; null otherwise.</summary>
    private string? InstalledFolder()
    {
        using var entry = Registry.CurrentUser.OpenSubKey($@"{_places.Keys.Uninstall}\{_app.AppId}");
        return entry?.GetValue(FolderValue) is string folder && Path.IsPathFullyQualified(folder) && AppAt(folder) is { } app ? app.Path : null;
    }

    /// <summary>This app's folder at <paramref name="folder"/>; null when there is none, or something else.</summary>
    private WinAppFolder? AppAt(string folder)
    {
        try
        {
            return WinAppFolder.Read(folder) is { } app && app.Identifier == _app.AppId ? app : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static bool IsEmptyFolder(string path) => Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any();

    /// <summary>Which of two versions is newer: positive for <paramref name="version"/>; missing parts are zero, and what isn't a version is older than any.</summary>
    internal static int Compare(string version, string other)
    {
        static Version Parse(string text) => Version.TryParse(text.Contains('.', StringComparison.Ordinal) ? text : text + ".0", out var parsed)
            ? new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0))
            : new Version(0, 0, 0, 0);
        return Parse(version).CompareTo(Parse(other));
    }

    /// <summary>
    /// Adds the app's shortcuts and keys: the Start menu's when the app is new or still has one, the desktop's when
    /// <paramref name="desktop"/> or it has one.
    /// </summary>
    private void Register(WinAppFolder app, WinAppFolder? replaced, bool desktop)
    {
        var was = replaced?.ExecutablePath;
        Shortcut(_places.StartMenu, app, was, add: replaced is null);
        Shortcut(_places.Desktop, app, was, add: desktop);

        var executable = app.ExecutablePath;
        var changed = WinUrlSchemes.Register(_app.Schemes, _app.Owner, executable, _places.Keys.Classes);
        changed |= WinDocumentTypes.Register(_app.Types, _app.Owner, executable, _app.AppId, _places.Keys.Classes);
        if (changed) _changed();
        _ = WinUninstall.Register(app, _app.AppId, _app.Owner, WinUninstall.PublisherOf(executable), WinUninstall.SizeOf(app.Path), _places.Keys.Uninstall);
        var entry = $@"{_places.Keys.Uninstall}\{_app.AppId}";
        if (WinSystemRun.IsOwnedOrMissing(entry, _app.Owner)) WinSystemRun.Set(entry, FolderValue, app.Path);
    }

    /// <summary>
    /// Writes the app's shortcut in <paramref name="folder"/>: where one is there already that opened the app
    /// (<paramref name="was"/>), or whose program is gone, or, with <paramref name="add"/>, where none is. One of the same
    /// name that opens another program stays that program's.
    /// </summary>
    private void Shortcut(string folder, WinAppFolder app, string? was, bool add)
    {
        var path = Path.Combine(folder, app.Name + ".lnk");
        if (File.Exists(path))
        {
            var target = WinShell.ShortcutTarget(path);
            if (!Same(target, was) && !Same(target, app.ExecutablePath) && File.Exists(target))
            {
                if (add) Console.Error.WriteLine($"cis: {path} opens another program, so the app has no shortcut there.");
                return;
            }
        }
        else if (!add)
        {
            return;
        }
        Directory.CreateDirectory(folder);
        WinShell.WriteShortcut(path, app.ExecutablePath, app.Path, _app.AppId);
    }

    private static bool Same(string? path, string? other) => path is not null && string.Equals(path, other, StringComparison.OrdinalIgnoreCase);

    // ---- this process ----------------------------------------------------------------------------------------------

    private static readonly Lazy<SetupPayload?> s_payload = new(static () =>
    {
        if (WinSystemRun.ThisExecutable() is not { } executable) return null;
        try
        {
            using var program = File.OpenRead(executable);
            if (SetupPayload.Find(program) is not { } payload) return null;
            // First thing, whoever asks first: the installer runs from where it was downloaded to, beside whatever else was.
            LoadFromSystemOnly();
            return payload;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.Error.WriteLine($"cis: the program couldn't be read for an app to install: {ex.Message}");
            return null;
        }
    });

    /// <summary>
    /// Has whatever this process loads from now on come from the system's folder. What is loaded by name does by
    /// <see cref="Kernel32.UseSystemLibrariesOnly"/>; but the native calls of .NET's own libraries that aren't linked into
    /// the executable (FileVersionInfo's, some of ntdll's and advapi32's) are looked for by their path in the app's
    /// folder first, which is <see cref="AppContext.BaseDirectory"/>. The installer has no files there, so that is the
    /// system's folder too.
    /// </summary>
    private static void LoadFromSystemOnly()
    {
        if (!Kernel32.UseSystemLibrariesOnly()) Console.Error.WriteLine("cis: the installer's libraries couldn't be kept to the system's folder.");
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", Environment.SystemDirectory + Path.DirectorySeparatorChar);
    }

    /// <summary>Whether this process runs the app's installer, not the app: its executable has the app's folder behind it.</summary>
    internal static bool IsThisRun => s_payload.Value is not null;

    /// <summary>
    /// When this process runs the app's installer (<see cref="IsThisRun"/>), installs the app, on a thread of its own in
    /// a single-threaded apartment (the shell's objects and the task dialog want one): how it went; null for any other
    /// run.
    /// </summary>
    internal static SetupResult? RunIfAsked()
    {
        if (s_payload.Value is not { } payload) return null;
        var result = SetupResult.Failed;
        var thread = new Thread(() => result = InstallThisApp(payload)) { Name = "Cis setup" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static SetupResult InstallThisApp(SetupPayload payload)
    {
        var cookie = WinPlatform.CommonControls?.Activate() ?? 0;
        var ole = Ole32.OleInitialize(0) >= 0;
        var owner = WinPlatform.Identity.Name;
        var arguments = Environment.GetCommandLineArgs()[1..];
        var caption = $"{owner} Setup";
        void Tell(string title, string problem)
        {
            Console.Error.WriteLine($"cis: {title}: {problem}");
            if (arguments.Contains("--silent")) return;
            try
            {
                _ = WinAlert.Show(null, new AlertOptions { Title = title, Message = problem, Style = AlertStyle.Critical }, caption);
            }
            catch (InvalidOperationException)
            {
                // No task dialog (no common controls 6): standard error is all there is.
            }
        }
        try
        {
            if (SetupOptions.Read(arguments, out var problem) is not { } options)
            {
                Tell($"{owner} couldn't be installed", problem!);
                return SetupResult.WrongArguments;
            }
            var appId = WinPlatform.AppId ?? throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, "The installer's program declares no app identifier.");
            var app = new SetupApp(owner, appId, WinUrlSchemes.Declared(AppContext.GetData), WinDocumentTypes.Declared(AppContext.GetData, owner));
            var setup = new WinSetup(app, options, SetupPlaces.User, WinSystemRun.RegisteringExecutable() is not null, WinPlatform.OtherRuns,
                question => WinAlert.Show(null, question, caption),
                () => Shell32.SHChangeNotify(Shell32.SHCNE_ASSOCCHANGED, Shell32.SHCNF_IDLIST, 0, 0),
                (program, folder) => _ = WinAfterExit.Relaunch(program, folder));
            using var file = File.OpenRead(Environment.ProcessPath!);
            using var archive = new SegmentStream(file, payload.Offset, payload.Length);
            return setup.Run(archive, payload.Sha256.Span);
        }
        catch (Exception e) when (e is UpdateInstallException or UnauthorizedAccessException or IOException or System.Security.SecurityException or InvalidOperationException)
        {
            Tell($"{owner} couldn't be installed", e.Message);
            return SetupResult.Failed;
        }
        finally
        {
            if (ole) Ole32.OleUninitialize();
            ActivationContext.Deactivate(cookie);
        }
    }
}

/// <summary>The <paramref name="length"/> bytes at <paramref name="offset"/> of <paramref name="file"/> (which stays open) as a stream to read.</summary>
internal sealed class SegmentStream(FileStream file, long offset, long length) : Stream
{
    private long _position;

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => length;

    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    public override int Read(Span<byte> buffer)
    {
        var left = Math.Max(length - _position, 0);
        if (buffer.Length > left) buffer = buffer[..(int)left];
        var read = RandomAccess.Read(file.SafeFileHandle, buffer, offset + _position);
        _position += read;
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => length + offset,
    };

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
