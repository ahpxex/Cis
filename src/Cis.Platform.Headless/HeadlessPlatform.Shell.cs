namespace Cis.Platform.Headless;

public sealed partial class HeadlessPlatform
{
    private readonly List<string> _revealedFiles = new();
    private readonly List<string> _openedFiles = new();
    private readonly List<HeadlessTrashedItem> _trashed = new();
    private readonly Lock _servicesLock = new();
    private HeadlessRecentDocuments? _recentDocuments;
    private HeadlessGlobalShortcuts? _globalShortcuts;
    private HeadlessLaunchAtLogin? _launchAtLogin;
    private HeadlessFileBookmarks? _fileBookmarks;
    private HeadlessPermissions? _permissions;
    private HeadlessSpellChecker? _spellChecker;
    private HeadlessUserAuthentication? _userAuthentication;
    private HeadlessUpdateInstaller? _updates;
    private HeadlessScreenCapture? _screenCapture;
    private HeadlessMedia? _media;
    private HeadlessNowPlaying? _nowPlaying;
    private HeadlessSpeech? _speech;
    private HeadlessGamepads? _gamepads;
    private HeadlessFileImages? _fileImages;
    private HeadlessDefaultApps? _defaultApps;
    private HeadlessPrinters? _printers;
    private HeadlessLocation? _location;
    private HeadlessWebViews? _webViews;
    private HeadlessBrowserSignIn? _browserSignIn;
    private HeadlessHid? _hid;

    /// <summary>The files and folders the app showed in the file manager (<see cref="IPlatform.RevealFile"/>), in order.</summary>
    public IReadOnlyList<string> RevealedFiles => _revealedFiles;

    /// <summary>The files the app opened with the system's app for them (<see cref="IPlatform.OpenFile"/>), in order.</summary>
    public IReadOnlyList<string> OpenedFiles => _openedFiles;

    /// <summary>What the app moved to the trash (<see cref="IPlatform.MoveToTrashAsync"/>), in order: where from and where to.</summary>
    public IReadOnlyList<HeadlessTrashedItem> Trashed => _trashed;

    /// <inheritdoc/>
    /// <remarks>Nothing shows: the path is recorded in <see cref="RevealedFiles"/> if something is there.</remarks>
    public bool RevealFile(string path)
    {
        CheckFullPath(path);
        Dispatcher.VerifyAccess();
        if (!File.Exists(path) && !Directory.Exists(path)) return false;
        _revealedFiles.Add(path);
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Nothing opens: the path is recorded in <see cref="OpenedFiles"/> if something is there, and the answer is
    /// <see cref="HeadlessOptions.OpensUrls"/> (whether the system has an app for what the app opens).
    /// </remarks>
    public bool OpenFile(string path)
    {
        CheckFullPath(path);
        Dispatcher.VerifyAccess();
        if (!File.Exists(path) && !Directory.Exists(path)) return false;
        _openedFiles.Add(path);
        return Options.OpensUrls;
    }

    /// <summary>The pictures files are shown by, the same on every machine.</summary>
    public HeadlessFileImages FileImages => _fileImages ??= new HeadlessFileImages(this);

    IFileImages IPlatform.FileImages => FileImages;

    /// <summary>Which apps open files and links, kept in memory.</summary>
    public HeadlessDefaultApps DefaultApps => _defaultApps ??= new HeadlessDefaultApps(this);

    IDefaultApps IPlatform.DefaultApps => DefaultApps;

    /// <summary>The computer's printers, for the test to install; null without <see cref="HeadlessOptions.HasPrinters"/>.</summary>
    public HeadlessPrinters? Printers => Options.HasPrinters ? _printers ??= new HeadlessPrinters(this) : null;

    IPrinters? IPlatform.Printers => Printers;

    /// <inheritdoc/>
    /// <remarks>
    /// The item is moved into <see cref="HeadlessOptions.TrashFolder"/> (a folder of the temporary directory unless
    /// set), renamed as a real trash renames one whose name it holds already, and recorded in <see cref="Trashed"/>
    /// once moved. The move happens on the thread pool; the task completes in posted work.
    /// </remarks>
    public Task<string?> MoveToTrashAsync(string path)
    {
        CheckFullPath(path);
        Dispatcher.VerifyAccess();
        var folder = Options.TrashFolder ?? Path.Combine(Path.GetTempPath(), "cis-headless-trash");
        return Dispatcher.Complete(Task.Run(() => MoveInto(path, folder)), where =>
        {
            _trashed.Add(new HeadlessTrashedItem(path, where));
            return (string?)where;
        });
    }

    /// <summary>Moves <paramref name="path"/> into <paramref name="folder"/>, under a name not taken there.</summary>
    private static string MoveInto(string path, string folder)
    {
        var isFile = File.Exists(path);
        if (!isFile && !Directory.Exists(path)) throw new FileNotFoundException($"There is nothing at \"{path}\" to move to the trash.", path);
        Directory.CreateDirectory(folder);
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        var where = Path.Combine(folder, name + extension);
        for (var copy = 2; File.Exists(where) || Directory.Exists(where); copy++) where = Path.Combine(folder, $"{name} {copy}{extension}");
        if (isFile) File.Move(path, where);
        else Directory.Move(path, where);
        return where;
    }

    /// <summary>The recent documents, kept in memory; null without <see cref="HeadlessOptions.RecentDocumentCapacity"/>.</summary>
    public HeadlessRecentDocuments? RecentDocuments =>
        Options.RecentDocumentCapacity is { } capacity ? _recentDocuments ??= new HeadlessRecentDocuments(this, capacity) : null;

    IRecentDocuments? IPlatform.RecentDocuments => RecentDocuments;

    /// <summary>The global shortcuts, held in memory; null without <see cref="HeadlessOptions.HasGlobalShortcuts"/>.</summary>
    public HeadlessGlobalShortcuts? GlobalShortcuts =>
        Options.HasGlobalShortcuts ? _globalShortcuts ??= new HeadlessGlobalShortcuts(this) : null;

    IGlobalShortcuts? IPlatform.GlobalShortcuts => GlobalShortcuts;

    /// <summary>Whether the app opens at login, kept in memory; null without <see cref="HeadlessOptions.HasLaunchAtLogin"/>.</summary>
    public HeadlessLaunchAtLogin? LaunchAtLogin =>
        Options.HasLaunchAtLogin ? _launchAtLogin ??= new HeadlessLaunchAtLogin(this) : null;

    ILaunchAtLogin? IPlatform.LaunchAtLogin => LaunchAtLogin;

    /// <summary>Bookmarks of files, kept in memory; null without <see cref="HeadlessOptions.HasFileBookmarks"/>.</summary>
    public HeadlessFileBookmarks? FileBookmarks
    {
        get
        {
            if (!Options.HasFileBookmarks) return null;
            lock (_servicesLock) return _fileBookmarks ??= new HeadlessFileBookmarks();
        }
    }

    IFileBookmarks? IPlatform.FileBookmarks => FileBookmarks;

    /// <summary>The spell checker, knowing the words of <see cref="HeadlessOptions.SpellingWords"/>; null without them.</summary>
    public HeadlessSpellChecker? SpellChecker
    {
        get
        {
            if (Options.SpellingWords is not { } words) return null;
            lock (_servicesLock) return _spellChecker ??= new HeadlessSpellChecker(this, words);
        }
    }

    ISpellChecker? IPlatform.SpellChecker => SpellChecker;

    /// <summary>The permissions the user grants the app, kept in memory; null without <see cref="HeadlessOptions.HasPermissions"/>.</summary>
    public HeadlessPermissions? Permissions
    {
        get
        {
            if (!Options.HasPermissions) return null;
            lock (_servicesLock) return _permissions ??= new HeadlessPermissions(this);
        }
    }

    IPermissions? IPlatform.Permissions => Permissions;

    /// <summary>Asking the user to authenticate, played by the test; null without <see cref="HeadlessOptions.HasUserAuthentication"/>.</summary>
    public HeadlessUserAuthentication? UserAuthentication =>
        Options.HasUserAuthentication ? _userAuthentication ??= new HeadlessUserAuthentication(this) : null;

    IUserAuthentication? IPlatform.UserAuthentication => UserAuthentication;

    /// <summary>The app's updater, in memory; null without <see cref="HeadlessOptions.HasUpdateInstaller"/>.</summary>
    public HeadlessUpdateInstaller? Updates
    {
        get
        {
            if (!Options.HasUpdateInstaller) return null;
            lock (_servicesLock) return _updates ??= new HeadlessUpdateInstaller(Options);
        }
    }

    IUpdateInstaller? IPlatform.Updates => Updates;

    /// <summary>Capturing the screens, played by the test; null without <see cref="HeadlessOptions.HasScreenCapture"/>.</summary>
    public HeadlessScreenCapture? ScreenCapture
    {
        get
        {
            if (!Options.HasScreenCapture) return null;
            lock (_servicesLock) return _screenCapture ??= new HeadlessScreenCapture(this);
        }
    }

    IScreenCapture? IPlatform.ScreenCapture => ScreenCapture;

    /// <summary>Where the device is, as the test says; null without <see cref="HeadlessOptions.HasLocation"/>.</summary>
    public HeadlessLocation? Location => Options.HasLocation ? _location ??= new HeadlessLocation(this) : null;

    ILocationService? IPlatform.Location => Location;

    /// <summary>A permission changed (<see cref="HeadlessPermissions.SetStatus"/>): what depends on it follows.</summary>
    internal void PermissionChanged()
    {
        HeadlessScreenCapture? capture;
        lock (_servicesLock) capture = _screenCapture;
        capture?.PermissionChanged();
        _location?.PermissionChanged();
    }

    /// <summary>The app's run ended: its screen recordings stop.</summary>
    private void EndScreenRecordings()
    {
        HeadlessScreenCapture? capture;
        lock (_servicesLock) capture = _screenCapture;
        capture?.EndWithRun();
    }

    /// <summary>Media players, cameras and the microphone, played by the test; null without <see cref="HeadlessOptions.HasMedia"/>.</summary>
    public HeadlessMedia? Media
    {
        get
        {
            if (!Options.HasMedia) return null;
            lock (_servicesLock) return _media ??= new HeadlessMedia(this);
        }
    }

    IMedia? IPlatform.Media => Media;

    /// <summary>What the app shows as playing, and the media keys a test presses; null without <see cref="HeadlessOptions.HasNowPlaying"/>.</summary>
    public HeadlessNowPlaying? NowPlaying
    {
        get
        {
            if (!Options.HasNowPlaying) return null;
            lock (_servicesLock) return _nowPlaying ??= new HeadlessNowPlaying(Dispatcher);
        }
    }

    INowPlaying? IPlatform.NowPlaying => NowPlaying;

    /// <summary>Speech read at the clock's pace, a word at a time; null without <see cref="HeadlessOptions.HasSpeech"/>.</summary>
    public HeadlessSpeech? Speech
    {
        get
        {
            if (!Options.HasSpeech) return null;
            lock (_servicesLock) return _speech ??= new HeadlessSpeech(this);
        }
    }

    ISpeech? IPlatform.Speech => Speech;

    /// <summary>Gamepads the test connects and holds; null without <see cref="HeadlessOptions.HasGamepads"/>.</summary>
    public HeadlessGamepads? Gamepads
    {
        get
        {
            if (!Options.HasGamepads) return null;
            lock (_servicesLock) return _gamepads ??= new HeadlessGamepads(Dispatcher);
        }
    }

    IGamepads? IPlatform.Gamepads => Gamepads;

    /// <summary>Web views, their pages played by the test; null without <see cref="HeadlessOptions.HasWebViews"/>.</summary>
    public HeadlessWebViews? WebViews => Options.HasWebViews ? _webViews ??= new HeadlessWebViews(this) : null;

    IWebViews? IPlatform.WebViews => WebViews;

    /// <summary>The system's sign-in through the browser, played by the test; null without <see cref="HeadlessOptions.HasBrowserSignIn"/>.</summary>
    public HeadlessBrowserSignIn? BrowserSignIn => Options.HasBrowserSignIn ? _browserSignIn ??= new HeadlessBrowserSignIn(this) : null;

    IBrowserSignIn? IPlatform.BrowserSignIn => BrowserSignIn;

    /// <summary>The human interface devices connected, played by the test, none at first; null without <see cref="HeadlessOptions.HasHid"/>.</summary>
    public HeadlessHid? Hid
    {
        get
        {
            if (!Options.HasHid) return null;
            lock (_servicesLock) return _hid ??= new HeadlessHid(this);
        }
    }

    IHidDevices? IPlatform.Hid => Hid;

    private static void CheckFullPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" is not a full path.", nameof(path));
    }
}

/// <summary>An item the app moved to the trash (<see cref="HeadlessPlatform.Trashed"/>).</summary>
/// <param name="Path">Where it was.</param>
/// <param name="TrashedPath">Where it is in the trash.</param>
public readonly record struct HeadlessTrashedItem(string Path, string TrashedPath);

/// <summary>
/// The recent documents of a <see cref="HeadlessPlatform"/>, kept in memory for the platform's life, as the system keeps
/// them across runs (<see cref="IRecentDocuments"/>).
/// </summary>
public sealed class HeadlessRecentDocuments : IRecentDocuments
{
    private readonly HeadlessPlatform _platform;
    private readonly List<string> _paths = new();

    internal HeadlessRecentDocuments(HeadlessPlatform platform, int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _platform = platform;
        Capacity = capacity;
    }

    public IReadOnlyList<string> Paths => _paths;

    public int Capacity { get; }

    public void Add(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" is not a full path.", nameof(path));
        _platform.Dispatcher.VerifyAccess();
        // Only what exists is listed, as the system lists it.
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        _ = _paths.Remove(path);
        _paths.Insert(0, path);
        if (_paths.Count > Capacity) _paths.RemoveAt(_paths.Count - 1);
    }

    public void Clear()
    {
        _platform.Dispatcher.VerifyAccess();
        _paths.Clear();
    }

    /// <summary>Chooses the document at <paramref name="path"/> where the system lists it: the app is asked to open it.</summary>
    /// <exception cref="InvalidOperationException">It isn't listed.</exception>
    public void Choose(string path)
    {
        if (!_paths.Contains(path)) throw new InvalidOperationException($"\"{path}\" is not among the recent documents: {string.Join(", ", _paths)}.");
        _platform.OpenFiles(path);
    }
}
