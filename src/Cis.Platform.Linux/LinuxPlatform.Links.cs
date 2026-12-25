using Cis.Interop.Linux;
using Cis.Platform.Printing;

namespace Cis.Platform.Linux;

/// <summary>
/// The links and documents the desktop sends the app (<see cref="LinuxSystemRun"/>, <see cref="LinuxLinks"/>), and the
/// documents it opened lately (<see cref="LinuxRecentDocuments"/>).
/// </summary>
public sealed partial class LinuxPlatform
{
    private static IReadOnlyList<string>? s_declaredUrlSchemes;
    private static LinuxDocumentTypes? s_declaredDocumentTypes;

    /// <summary>The files and links the desktop started this run to open, told once the app has launched.</summary>
    private IReadOnlyList<PickedFile> _launchFiles = [];
    private IReadOnlyList<Uri> _launchLinks = [];
    private LinuxRecentDocuments? _recentDocuments;
    private bool _recentDocumentsMade;

    /// <summary>The schemes the app declares (<see cref="LinuxSystemRun.DeclaredSchemes"/>).</summary>
    private static IReadOnlyList<string> DeclaredUrlSchemes => s_declaredUrlSchemes ??= LinuxSystemRun.DeclaredSchemes(AppContext.GetData);

    /// <summary>The document types the app declares (<see cref="LinuxDocumentTypes.Declared"/>).</summary>
    private static LinuxDocumentTypes DeclaredDocumentTypes => s_declaredDocumentTypes ??= LinuxDocumentTypes.Declared(AppContext.GetData);

    /// <inheritdoc/>
    /// <remarks>
    /// Those of the app's declared schemes the desktop opens with the app's desktop entry, whose command runs this
    /// executable (<see cref="LinuxLinks.Served"/>): none when the <c>dotnet</c> host runs the app, and not one another
    /// app is the default of.
    /// </remarks>
    public IReadOnlyList<string> UrlSchemes =>
        LinuxLinks.Served(DeclaredUrlSchemes, LinuxSystemRun.ThisProgram(), LinuxApp.Id, XdgDirectories.Current);

    /// <inheritdoc/>
    /// <remarks>
    /// The user's recently used files (<see cref="LinuxRecentDocuments"/>), for an app run as its own executable that
    /// may write to the user's desktop (see <see cref="LinuxSystemRun.RegisteringProgram"/>); null otherwise, as the
    /// bookmarks' command would start the <c>dotnet</c> host, and tests leave the user's file alone.
    /// </remarks>
    public IRecentDocuments? RecentDocuments
    {
        get
        {
            if (!_recentDocumentsMade)
            {
                _recentDocumentsMade = true;
                if (LinuxSystemRun.RegisteringProgram() is { } executable)
                {
                    var dirs = XdgDirectories.Current;
                    _recentDocuments = new LinuxRecentDocuments(Path.Combine(dirs.DataHome, "recently-used.xbel"), LinuxApp.Id, executable,
                        name => DeclaredDocumentTypes.MimeTypeOf(name) ?? LinuxMimeApps.MimeTypeOf(name, dirs), RecentFilesSetting, TimeProvider.System);
                }
            }
            return _recentDocuments;
        }
    }

    private LinuxFileImages? _fileImages;
    private LinuxDefaultApps? _defaultApps;
    private CupsPrinters? _printers;
    private bool _looksForPrinters = true;

    /// <inheritdoc/>
    /// <remarks>The user's icon theme, and the thumbnails their file managers keep (<see cref="LinuxFileImages"/>).</remarks>
    public IFileImages FileImages => FileImagesOfTheme;

    /// <inheritdoc/>
    /// <remarks>By the desktop's lists of MIME types' apps (<see cref="LinuxDefaultApps"/>).</remarks>
    public IDefaultApps DefaultApps => _defaultApps ??= new LinuxDefaultApps(Dispatcher, XdgDirectories.Current, LinuxApp.DesktopFileId,
        LinuxSystemRun.ThisExecutable() is not null, LinuxSandbox.IsSandboxed, name => DeclaredDocumentTypes.MimeTypeOf(name), FileImagesOfTheme);

    /// <inheritdoc/>
    /// <remarks>The printing system's (<see cref="CupsPrinters"/>), whose library the desktops' toolkits bring; a sandbox keeps an app from it.</remarks>
    public IPrinters? Printers
    {
        get
        {
            if (_looksForPrinters && !LinuxSandbox.IsSandboxed && Cups.Load("libcups.so.2") is { } cups) _printers = new CupsPrinters(Dispatcher, cups);
            _looksForPrinters = false;
            return _printers;
        }
    }

    private LinuxFileImages FileImagesOfTheme => _fileImages ??= new LinuxFileImages(Dispatcher, XdgDirectories.Current,
        new LinuxIconTheme(XdgDirectories.Current, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), IconThemeName, name => DeclaredDocumentTypes.MimeTypeOf(name));

    /// <summary>The user's icon theme, as GNOME's settings or KDE's name it through the portal; null where neither does.</summary>
    private string? IconThemeName() =>
        _portalSettings?.GetString(PortalSettings.GnomeInterfaceNamespace, "icon-theme") ?? _portalSettings?.GetString(LinuxSettings.KdeIconsNamespace, "Theme");

    /// <summary>The user's setting for recent files, from GNOME's privacy settings through the portal; kept, without a limit, where it says nothing.</summary>
    private RecentFilesSetting RecentFilesSetting()
    {
        var remembers = _portalSettings?.GetBoolean(LinuxRecentDocuments.PrivacyNamespace, LinuxRecentDocuments.RememberKey) != false;
        var maxAge = _portalSettings is { } settings && settings.TryGetValue(LinuxRecentDocuments.PrivacyNamespace, LinuxRecentDocuments.MaxAgeKey, out var value)
            && value.Type == DBusType.Int32 ? value.AsInt32() : -1;
        return new RecentFilesSetting(remembers && maxAge != 0, maxAge);
    }

    // Done once the app's desktop entry is as it should be, or this run writes none.
    private Task _entryWritten = Task.CompletedTask;

    /// <summary>
    /// Writes the app's desktop entry and MIME package for the user, off the UI thread (<see cref="LinuxLinks.Register"/>),
    /// and reads what the desktop started this run to open, for once the app has launched.
    /// </summary>
    private void StartSystemRuns()
    {
        if (LinuxSystemRun.RegisteringProgram() is { } program)
        {
            var (name, id) = (LinuxApp.Name, LinuxApp.Id);
            var executable = LinuxSystemRun.ThisExecutable()!;
            var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _entryWritten = written.Task;
            _ = Task.Run(() =>
            {
                try
                {
                    LinuxLinks.Register(name, id, program, DeclaredDocumentTypes, DeclaredUrlSchemes, XdgDirectories.Current, written.SetResult, executable);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    Console.Error.WriteLine($"cis: the app's desktop entry wasn't written: {e.Message}");
                }
                finally
                {
                    written.TrySetResult();
                }
            });
        }
        if (SystemRunArguments is { } arguments) _ = OpenedBySystem(arguments, out _launchFiles, out _launchLinks);
    }

    /// <summary>
    /// Names the app to the desktop portal for <paramref name="bus"/>, before anything else is asked of the portal on
    /// it (<see cref="HostRegistry"/>): its dialogs and the jobs it hands on (a print's) then say which app asked.
    /// Waits for the app's desktop entry, by which the portal knows the id; on a run after the first it is there.
    /// </summary>
    private async Task RegisterWithPortalAsync(DBusConnection bus)
    {
        await _entryWritten.ConfigureAwait(true);
        await HostRegistry.RegisterAsync(bus, LinuxApp.Id).ConfigureAwait(true);
    }

    /// <summary>Tells the app what the desktop started this run to open, once it has launched: files first, as on macOS.</summary>
    private void TellSystemRun()
    {
        if (!Failed && _launchFiles.Count > 0) _application.OnOpenFiles(_launchFiles);
        if (!Failed && _launchLinks.Count > 0) _application.OnOpenUrls(_launchLinks);
    }

    /// <summary>
    /// When the desktop started this process to open links or documents of the app's (its desktop entry's command, see
    /// <see cref="LinuxSystemRun"/>), the arguments that say so: the switch, then the links and the files' URIs; null for
    /// a run started any other way. The process's own arguments are then the desktop's, not the app's to read: a link can
    /// put options among them. Readable on any thread, before <see cref="Run"/>.
    /// </summary>
    public static IReadOnlyList<string>? SystemRunArguments => LinuxSystemRun.Read(Environment.GetCommandLineArgs()[1..]);

    /// <summary>
    /// What <paramref name="arguments"/> of a run (<see cref="SystemRunArguments"/>, or what another run handed over)
    /// ask the app to open as the desktop's: false when they aren't a system run's; else true, with the files there
    /// are (<paramref name="files"/>: <c>file:</c> URIs or full paths) and the absolute links of schemes the app
    /// declares (<paramref name="links"/>), in the order given.
    /// </summary>
    public static bool OpenedBySystem(IReadOnlyList<string> arguments, out IReadOnlyList<PickedFile> files, out IReadOnlyList<Uri> links)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        files = [];
        links = [];
        if (LinuxSystemRun.Read(arguments) is null) return false;
        LinuxSystemRun.Split(arguments.Skip(1), DeclaredUrlSchemes, out files, out links);
        return true;
    }
}
