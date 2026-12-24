using Cis.Interop.ObjC;
using Cis.Platform.Printing;

namespace Cis.Platform.MacOS;

public sealed unsafe partial class MacPlatform
{
    // NSCocoaErrorDomain's NSFileNoSuchFileError (FoundationErrors.h).
    private const nint NSFileNoSuchFileError = 4;

    private readonly MacFileBookmarks _fileBookmarks = new();
    private MacPermissions? _permissions;
    private MacLocation? _location;
    private MacSpellChecker? _spellChecker;
    private MacUserAuthentication? _userAuthentication;
    private MacUpdateInstaller? _updates;
    private bool _updatesRead;
    private MacScreenCapture? _screenCapture;
    private MacMedia? _media;
    private MacNowPlaying? _nowPlaying;
    private MacSpeech? _speech;
    private MacGamepads? _gamepads;
    private MacWebViews? _webViews;
    private MacBrowserSignIn? _browserSignIn;
    private MacHid? _hid;
    private MacRecentDocuments? _recentDocuments;
    private string[]? _urlSchemes;
    private MacGlobalShortcuts? _globalShortcuts;
    private MacLaunchAtLogin? _launchAtLogin;
    private bool _launchAtLoginChecked;
    private bool _recentDocumentsChecked;
    private MacFileImages? _fileImages;
    private MacDefaultApps? _defaultApps;
    private CupsPrinters? _printers;

    /// <inheritdoc/>
    /// <remarks>
    /// <c>-[NSWorkspace activateFileViewerSelectingURLs:]</c>: the Finder opens a window on the folder holding the item,
    /// the item selected, and comes forward.
    /// </remarks>
    public bool RevealFile(string path)
    {
        CheckFullPath(path);
        Dispatcher.VerifyAccess();
        if (!File.Exists(path) && !Directory.Exists(path)) return false;
        using var pool = AutoreleasePool.Push();
        var urls = Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"), FileUrl(path));
        Msg.SendVoid(Workspace, Sel.Get("activateFileViewerSelectingURLs:"), urls);
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <c>-[NSWorkspace openURL:]</c> with the file's URL, asked first which app that is
    /// (<c>URLForApplicationToOpenURL:</c>), as <see cref="OpenUrl"/> is: for a file no app opens, <c>openURL:</c> would
    /// put up the system's alert, which is the app's to say or not.
    /// </remarks>
    public bool OpenFile(string path)
    {
        CheckFullPath(path);
        Dispatcher.VerifyAccess();
        if (!File.Exists(path) && !Directory.Exists(path)) return false;
        using var pool = AutoreleasePool.Push();
        var url = FileUrl(path);
        if (Msg.Send(Workspace, Sel.Get("URLForApplicationToOpenURL:"), url) == 0) return false;
        return Msg.SendBool(Workspace, Sel.Get("openURL:"), url);
    }

    /// <inheritdoc/>
    /// <remarks>The workspace's icons, and Quick Look (<see cref="MacFileImages"/>).</remarks>
    public IFileImages FileImages => _fileImages ??= new MacFileImages(this);

    /// <summary>What Quick Look's panel shows, while it shows files of the app's.</summary>
    internal MacFileImages? PreviewsInUse => _fileImages is { HasPreviews: true } previews ? previews : null;

    /// <inheritdoc/>
    /// <remarks>Launch Services', through the workspace (<see cref="MacDefaultApps"/>).</remarks>
    public IDefaultApps DefaultApps => _defaultApps ??= new MacDefaultApps(this);

    /// <inheritdoc/>
    /// <remarks>
    /// The printing system's (<see cref="CupsPrinters"/>). AppKit's print operation without its panel runs on the main
    /// thread until the job is spooled, holding the windows; this doesn't. In a sandbox it takes the entitlement
    /// <c>com.apple.security.print</c>, as the panel does.
    /// </remarks>
    public IPrinters? Printers => _printers ??= Cups.Load("/usr/lib/libcups.2.dylib") is { } cups ? new CupsPrinters(Dispatcher, cups) : null;

    /// <inheritdoc/>
    /// <remarks>
    /// <c>-[NSFileManager trashItemAtURL:resultingItemURL:error:]</c> on the thread pool (the default file manager may be
    /// used from any thread): the item goes to the Trash of its volume, renamed there as the Finder renames one whose
    /// name is taken, and can be put back from it.
    /// </remarks>
    public Task<string?> MoveToTrashAsync(string path)
    {
        CheckFullPath(path);
        Dispatcher.VerifyAccess();
        return Dispatcher.Complete(Task.Run(() => Trash(path)));
    }

    private static string? Trash(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException($"There is nothing at \"{path}\" to move to the trash.", path);
        using var pool = AutoreleasePool.Push();
        var manager = Msg.Send(ObjCRuntime.GetClass("NSFileManager"), Sel.Get("defaultManager"));
        nint resulting = 0, error = 0;
        if (Msg.SendBool(manager, Sel.Get("trashItemAtURL:resultingItemURL:error:"), FileUrl(path), &resulting, &error))
            return resulting == 0 ? null : MacFilePanel.PathOf(resulting);
        var description = error == 0 ? "no reason given" : NSString.ToManaged(Msg.Send(error, Sel.Get("localizedDescription")));
        if (error != 0 && Msg.Send(error, Sel.Get("code")) == NSFileNoSuchFileError
            && NSString.ToManaged(Msg.Send(error, Sel.Get("domain"))) == "NSCocoaErrorDomain")
        {
            throw new FileNotFoundException($"There is nothing at \"{path}\" to move to the trash: {description}", path);
        }
        throw new IOException($"\"{path}\" couldn't be moved to the Trash: {description}");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The shared <c>NSDocumentController</c>'s list, which the Dock menu, the Finder's Recent and the Apple menu's Recent
    /// Items show. AppKit lists only documents of the types the bundle declares (<c>CFBundleDocumentTypes</c>), so outside
    /// a bundle that declares some there is no list.
    /// </remarks>
    public IRecentDocuments? RecentDocuments
    {
        get
        {
            if (_recentDocumentsChecked) return _recentDocuments;
            _recentDocumentsChecked = true;
            using var pool = AutoreleasePool.Push();
            var bundle = Msg.Send(ObjCRuntime.GetClass("NSBundle"), Sel.Get("mainBundle"));
            var types = Msg.Send(bundle, Sel.Get("objectForInfoDictionaryKey:"), NSString.Create("CFBundleDocumentTypes"));
            if (types != 0 && Msg.Send(types, Sel.Get("count")) > 0) _recentDocuments = new MacRecentDocuments(this);
            return _recentDocuments;
        }
    }

    /// <inheritdoc/>
    /// <remarks>Read once from the main bundle's Info.plist: each <c>CFBundleURLTypes</c> entry's <c>CFBundleURLSchemes</c>.</remarks>
    public IReadOnlyList<string> UrlSchemes => _urlSchemes ??= ReadUrlSchemes();

    /// <inheritdoc/>
    /// <remarks>Carbon's hot keys (<see cref="MacGlobalShortcuts"/>).</remarks>
    public IGlobalShortcuts GlobalShortcuts => _globalShortcuts ??= new MacGlobalShortcuts(this);

    IGlobalShortcuts? IPlatform.GlobalShortcuts => GlobalShortcuts;

    /// <inheritdoc/>
    /// <remarks>ServiceManagement's main app service (<see cref="MacLaunchAtLogin"/>): null outside an app bundle and before macOS 13.</remarks>
    public ILaunchAtLogin? LaunchAtLogin
    {
        get
        {
            if (!_launchAtLoginChecked)
            {
                _launchAtLoginChecked = true;
                _launchAtLogin = MacLaunchAtLogin.Create(this);
            }
            return _launchAtLogin;
        }
    }

    /// <inheritdoc/>
    /// <remarks>Security-scoped bookmarks (<see cref="MacFileBookmarks"/>).</remarks>
    public IFileBookmarks FileBookmarks => _fileBookmarks;

    IFileBookmarks? IPlatform.FileBookmarks => FileBookmarks;

    /// <inheritdoc/>
    /// <remarks><c>NSSpellChecker</c> (<see cref="MacSpellChecker"/>).</remarks>
    public ISpellChecker SpellChecker => _spellChecker ??= new MacSpellChecker(this);

    ISpellChecker? IPlatform.SpellChecker => SpellChecker;

    /// <inheritdoc/>
    /// <remarks>Core Location's (<see cref="MacLocation"/>).</remarks>
    ILocationService? IPlatform.Location => Location;

    /// <summary>Where the Mac is, with the permission for it.</summary>
    internal MacLocation Location => _location ??= new MacLocation(Dispatcher);

    /// <inheritdoc/>
    /// <remarks>TCC's privacy permissions (<see cref="MacPermissions"/>).</remarks>
    public IPermissions Permissions => _permissions ??= new MacPermissions(this);

    IPermissions? IPlatform.Permissions => Permissions;

    /// <inheritdoc/>
    /// <remarks>
    /// LocalAuthentication (<see cref="MacUserAuthentication"/>), read as it is first asked for and again as the app
    /// becomes active, changes told (<see cref="SystemEvent.UserAuthenticationChanged"/>).
    /// </remarks>
    public IUserAuthentication UserAuthentication => _userAuthentication ??= new MacUserAuthentication(Dispatcher, () => TellSystem(SystemEvent.UserAuthenticationChanged));

    IUserAuthentication? IPlatform.UserAuthentication => UserAuthentication;

    /// <inheritdoc/>
    /// <remarks>
    /// The running bundle's (<see cref="MacUpdateInstaller"/>), read once: null where the process's code isn't an app
    /// bundle's.
    /// </remarks>
    public IUpdateInstaller? Updates
    {
        get
        {
            if (!_updatesRead)
            {
                _updates = MacUpdateInstaller.Create();
                _updatesRead = true;
            }
            return _updates;
        }
    }

    /// <inheritdoc cref="IPlatform.WebViews"/>
    /// <remarks>WebKit (<see cref="MacWebViews"/>), loaded with the first page.</remarks>
    public IWebViews WebViews => _webViews ??= new MacWebViews(this);

    IWebViews? IPlatform.WebViews => WebViews;

    /// <inheritdoc cref="IPlatform.BrowserSignIn"/>
    /// <remarks><c>ASWebAuthenticationSession</c> (<see cref="MacBrowserSignIn"/>).</remarks>
    public IBrowserSignIn BrowserSignIn => _browserSignIn ??= new MacBrowserSignIn(this);

    IBrowserSignIn? IPlatform.BrowserSignIn => BrowserSignIn;

    /// <inheritdoc/>
    /// <remarks>ScreenCaptureKit (<see cref="MacScreenCapture"/>), from macOS 14; null before.</remarks>
    public IScreenCapture? ScreenCapture => MacScreenCapture.IsSupported ? _screenCapture ??= new MacScreenCapture(this) : null;

    /// <inheritdoc cref="IPlatform.Media"/>
    /// <remarks>AVFoundation (<see cref="MacMedia"/>).</remarks>
    public IMedia Media => _media ??= new MacMedia(this);

    IMedia? IPlatform.Media => Media;

    /// <inheritdoc cref="IPlatform.NowPlaying"/>
    /// <remarks>MediaPlayer's info and command centers (<see cref="MacNowPlaying"/>).</remarks>
    public INowPlaying NowPlaying => _nowPlaying ??= new MacNowPlaying(this);

    INowPlaying? IPlatform.NowPlaying => NowPlaying;

    /// <inheritdoc cref="IPlatform.Speech"/>
    /// <remarks><c>AVSpeechSynthesizer</c> (<see cref="MacSpeech"/>).</remarks>
    public ISpeech Speech => _speech ??= new MacSpeech(this);

    ISpeech? IPlatform.Speech => Speech;

    /// <inheritdoc cref="IPlatform.Gamepads"/>
    /// <remarks>GameController (<see cref="MacGamepads"/>).</remarks>
    public IGamepads Gamepads => _gamepads ??= new MacGamepads(this);

    IGamepads? IPlatform.Gamepads => Gamepads;

    // What the system shows of the app's media, and what it tells of devices, ends with the run.
    private void TakeDownMedia()
    {
        _nowPlaying?.TakeDown();
        _media?.TakeDown();
        _gamepads?.TakeDown();
        _gamepads = null;
    }

    /// <inheritdoc cref="IPlatform.Hid"/>
    /// <remarks>IOKit (<see cref="MacHid"/>).</remarks>
    public IHidDevices Hid => _hid ??= new MacHid(Dispatcher);

    IHidDevices? IPlatform.Hid => Hid;

    private static string[] ReadUrlSchemes()
    {
        using var pool = AutoreleasePool.Push();
        var bundle = Msg.Send(ObjCRuntime.GetClass("NSBundle"), Sel.Get("mainBundle"));
        var types = bundle == 0 ? 0 : Msg.Send(bundle, Sel.Get("objectForInfoDictionaryKey:"), NSString.Create("CFBundleURLTypes"));
        var schemes = new List<string>();
        foreach (var type in Items(types, "NSDictionary"))
        {
            foreach (var scheme in Items(Msg.Send(type, Sel.Get("objectForKey:"), NSString.Create("CFBundleURLSchemes")), "NSString"))
            {
                var name = NSString.ToManaged(scheme).ToLowerInvariant();
                if (name.Length > 0 && !schemes.Contains(name)) schemes.Add(name);
            }
        }
        return [.. schemes];

        // The items of an array that are of the class named: none of what a hand-written Info.plist has wrong.
        static IEnumerable<nint> Items(nint array, string className)
        {
            if (array == 0 || !Msg.SendBool(array, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSArray"))) yield break;
            var itemClass = ObjCRuntime.GetClass(className);
            var count = Msg.Send(array, Sel.Get("count"));
            for (nint i = 0; i < count; i++)
            {
                var item = Msg.Send(array, Sel.Get("objectAtIndex:"), i);
                if (Msg.SendBool(item, Sel.Get("isKindOfClass:"), itemClass)) yield return item;
            }
        }
    }

    private static nint Workspace => Msg.Send(ObjCRuntime.GetClass("NSWorkspace"), Sel.Get("sharedWorkspace"));

    /// <summary>An autoreleased file URL of <paramref name="path"/>.</summary>
    internal static nint FileUrl(string path) => Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(path));

    private static void CheckFullPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" is not a full path.", nameof(path));
    }
}

/// <summary>The recent documents (<see cref="IRecentDocuments"/>): the shared <c>NSDocumentController</c>'s.</summary>
internal sealed class MacRecentDocuments(MacPlatform platform) : IRecentDocuments
{
    private static nint Controller => Msg.Send(ObjCRuntime.GetClass("NSDocumentController"), Sel.Get("sharedDocumentController"));

    public IReadOnlyList<string> Paths
    {
        get
        {
            platform.Dispatcher.VerifyAccess();
            using var pool = AutoreleasePool.Push();
            var urls = Msg.Send(Controller, Sel.Get("recentDocumentURLs"));
            var count = urls == 0 ? 0 : (int)Msg.Send(urls, Sel.Get("count"));
            var paths = new List<string>(count);
            for (var i = 0; i < count; i++)
            {
                if (MacFilePanel.PathOf(Msg.Send(urls, Sel.Get("objectAtIndex:"), i)) is { } path) paths.Add(path);
            }
            return paths;
        }
    }

    public int Capacity
    {
        get
        {
            platform.Dispatcher.VerifyAccess();
            return Math.Max(1, (int)Msg.Send(Controller, Sel.Get("maximumRecentDocumentCount")));
        }
    }

    public void Add(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" is not a full path.", nameof(path));
        platform.Dispatcher.VerifyAccess();
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(Controller, Sel.Get("noteNewRecentDocumentURL:"), MacPlatform.FileUrl(path));
    }

    public void Clear()
    {
        platform.Dispatcher.VerifyAccess();
        Msg.SendVoid(Controller, Sel.Get("clearRecentDocuments:"), 0);
    }
}
