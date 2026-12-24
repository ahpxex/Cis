using System.Runtime.ExceptionServices;
using Cis.Graphics;
using Cis.Interop.ObjC;
using Cis.Rendering.Metal;
using Cis.Threading;

namespace Cis.Platform.MacOS;

/// <summary>The macOS backend: AppKit windows drawn with Metal (or the CPU renderer where Metal is unavailable).</summary>
/// <remarks>
/// <para>
/// <see cref="Run"/> owns the main thread: it runs AppKit's event loop, which is also the UI thread's
/// <see cref="Dispatcher"/> loop (posted work wakes it through a run loop source). Each window renders on its own
/// render thread.
/// </para>
/// <para>
/// Exceptions never cross into AppKit. One thrown by the application into the platform (from a handler, a posted
/// callback or timer, or a render thread) is a failure the app doesn't come back from: the platform records it in the
/// system log, stops the event loop and from then on calls nothing of the app but <see cref="IViewHandler.OnClosed"/>;
/// once the loop stopped it tells the application (<see cref="IApplication.OnUnhandledException"/>), closes the views
/// and <see cref="Run"/> rethrows it.
/// </para>
/// <para>
/// The <c>CIS_RENDERER</c> environment variable set to <c>software</c> forces the CPU renderer, for diagnosing
/// GPU-specific problems.
/// </para>
/// </remarks>
public sealed partial class MacPlatform : IPlatform
{
    private static MacPlatform? s_current;

    /// <summary>
    /// Whether AppKit finished launching in this process: it says so once (<c>applicationDidFinishLaunching:</c>), on
    /// the first <see cref="Run"/>, so a later one launches its application itself.
    /// </summary>
    private static bool s_finishedLaunching;

    private readonly IApplication _application;
    private readonly List<MacView> _views = [];
    private readonly HashSet<string> _dataTypes = new(StringComparer.Ordinal);

    /// <summary>The app's own kinds of data its views take in drags (<see cref="RegisterDataTypes"/>).</summary>
    internal IReadOnlySet<string> DataTypes => _dataTypes;

    /// <inheritdoc/>
    /// <remarks>Each view registers them for drags (<c>registerForDraggedTypes:</c>), the ones open now and those opened later.</remarks>
    public void RegisterDataTypes(IReadOnlyList<string> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        foreach (var type in types)
        {
            if (!ClipboardContent.IsDataType(type)) throw new ArgumentException($"'{type}' isn't a kind of data an app names: reverse DNS, as 'com.example.note'.", nameof(types));
        }
        var added = false;
        foreach (var type in types) added |= _dataTypes.Add(type);
        if (added)
        {
            foreach (var view in _views) view.RegisterDraggedTypes();
        }
    }
    private ColorScheme _colorScheme;
    private readonly bool _useMetal;
    private readonly Action _stop;
    private readonly Action _releaseDeferred;
    private readonly List<nint> _deferredReleases = [];
    private MacClipboard? _clipboard;
    private nint _app;
    private nint _delegate;
    private Dispatcher? _dispatcher;
    private ExceptionDispatchInfo? _failure;
    private bool _stopping;
    // The application was told it is ending (TellExiting).
    private bool _exited;
    private bool _screensAsleep;
    private ScrollBarStyle _scrollBarStyle;
    private bool _reducesMotion;
    private ContrastPreference _contrast;
    private bool _screenLocked;
    private bool _sessionInactive;
    private bool _iconSet;
    // What the app shows outside its windows: the menu bar's menus, the Dock icon, status items, notifications.
    private MacMenuBar? _menuBar;
    private MacAppTile? _appTile;
    private MacNotifications? _notifications;
    private readonly List<MacStatusItem> _statusItems = [];
    private readonly Dictionary<nint, MacMenuItem> _menuItems = [];
    // The platform's own items of the main menu the bar arranges (+1 references, so they outlive being taken out).
    private nint _editMenuItem;
    private nint _windowMenuItem;
    private nint _applicationMenu;
    private nint _applicationTrailer;
    // Whether the application heard it launched: what the system tells it before then (a notification response, files
    // to open, either of which may have launched the app) waits for it, in order.
    private bool _launched;
    private readonly List<Action> _untilLaunched = [];

    private MacPlatform(IApplication application)
    {
        _application = application;
        _useMetal = !string.Equals(Environment.GetEnvironmentVariable("CIS_RENDERER"), "software", StringComparison.OrdinalIgnoreCase)
            && MetalRenderer.IsSupported;
        _stop = Stop;
        _releaseDeferred = ReleaseDeferred;
    }

    /// <summary>
    /// The installed fonts as CoreText lists them, the same as a running platform's <see cref="IPlatform.Fonts"/>:
    /// usable from any thread without the event loop (a test giving a headless platform the machine's fonts).
    /// </summary>
    public static ISystemFonts InstalledFonts { get; } = new MacSystemFonts();

    /// <summary>
    /// Runs <paramref name="application"/> on the calling thread, which must be the process's main thread. Returns once
    /// its last view closed (the user closed the windows or chose Quit, or the application disposed them). Once it
    /// returned, it may be called again, with the same application or another.
    /// </summary>
    /// <remarks>
    /// When macOS itself ends the app (log out, restart), the views are asked and closed as for Quit, the app is told it
    /// is exiting (<see cref="IApplication.OnExiting"/>), then the process exits without returning, as macOS expects; a
    /// view refusing to close cancels the logout.
    /// </remarks>
    /// <exception cref="Exception">
    /// The first exception the application threw into the platform, rethrown with its stack trace (see
    /// <see cref="IApplication.OnUnhandledException"/>). Its render threads have stopped and its views are closed.
    /// </exception>
    public static void Run(IApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);
        if (Native.pthread_main_np() == 0) throw new InvalidOperationException("AppKit runs on the main thread only: call Run from Main.");
        if (s_current is not null) throw new InvalidOperationException("An application is already running.");
        Frameworks.EnsureAppKitLoaded();
        Frameworks.EnsureQuartzCoreLoaded();
        var platform = new MacPlatform(application);
        s_current = platform;
        try
        {
            platform.RunEventLoop();
        }
        finally
        {
            s_current = null;
        }
        platform._failure?.Throw();
    }

    /// <summary>
    /// Brings the app of process <paramref name="processId"/> to the front, with all its windows, on the user's behalf:
    /// for an app the user asked this one to open (developer tools opened with their shortcut). From macOS 14 an app
    /// may hand activation on only while it is active itself, as it is while handling the user's key; an app that
    /// tried to activate itself on launching would be refused while another is active. On the main thread.
    /// </summary>
    /// <returns>
    /// False while the process isn't yet an app that has finished launching (its windows may not be up), or isn't one
    /// at all: ask again later. True once asked, whether or not macOS granted it.
    /// </returns>
    public static bool ActivateProcess(int processId)
    {
        if (Native.pthread_main_np() == 0) throw new InvalidOperationException("AppKit runs on the main thread only.");
        Frameworks.EnsureAppKitLoaded();
        var running = Msg.Send(ObjCRuntime.GetClass("NSRunningApplication"), Sel.Get("runningApplicationWithProcessIdentifier:"), processId);
        if (running == 0 || !Msg.SendBool(running, Sel.Get("isFinishedLaunching"))) return false;
        const nint ActivateAllWindows = 1;
        var activateFrom = Sel.Get("activateFromApplication:options:");
        if (Msg.SendBool(running, Sel.Get("respondsToSelector:"), activateFrom))
        {
            var current = Msg.Send(ObjCRuntime.GetClass("NSRunningApplication"), Sel.Get("currentApplication"));
            Msg.SendBool(running, activateFrom, current, ActivateAllWindows);
        }
        else
        {
            Msg.SendBool(running, Sel.Get("activateWithOptions:"), ActivateAllWindows);
        }
        return true;
    }

    public bool SupportsMultipleViews => true;

    public KeyBindingStyle KeyBindings => KeyBindingStyle.Apple;

    public SystemNames SystemNames => SystemNames.MacOS;

    public IClipboard Clipboard => _clipboard ??= MacClipboard.General();

    /// <summary>A Mac has no primary selection.</summary>
    public IClipboard? PrimarySelection => null;

    public ISystemFonts Fonts => InstalledFonts;

    public Dispatcher Dispatcher => _dispatcher ?? throw new InvalidOperationException("The platform is not running.");

    /// <inheritdoc/>
    public bool HasInstalledIcon => BundleNamesIcon(Msg.Send(ObjCRuntime.GetClass("NSBundle"), Sel.Get("mainBundle")));

    /// <summary>Whether a bundle's Info.plist names an icon (<c>CFBundleIconFile</c> or <c>CFBundleIconName</c>).</summary>
    internal static bool BundleNamesIcon(nint bundle)
    {
        if (bundle == 0) return false;
        foreach (var key in (ReadOnlySpan<string>)["CFBundleIconFile", "CFBundleIconName"])
        {
            if (InfoString(bundle, key) is { Length: > 0 }) return true;
        }
        return false;
    }

    /// <summary>A string from a bundle's Info.plist, or null when it has none there under the key.</summary>
    private static string? InfoString(nint bundle, string key)
    {
        var value = Msg.Send(bundle, Sel.Get("objectForInfoDictionaryKey:"), NSString.Create(key));
        return value != 0 && Msg.SendBool(value, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSString")) ? NSString.ToManaged(value) : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The Dock and the app switcher show it while the app runs; null goes back to the bundle's icon, or the generic
    /// one of an app run outside a bundle. A run that ends puts the default back, so a later run starts from it.
    /// AppKit keeps a copy drawn at the main screen's scale, as large in points as the image it is given: the bitmap's
    /// pixels are given as that many points, so the copy has them as they are, neither scaled up nor down.
    /// </remarks>
    public void SetApplicationIcon(Bitmap? icon)
    {
        Dispatcher.VerifyAccess();
        var screen = Msg.Send(ObjCRuntime.GetClass("NSScreen"), Sel.Get("mainScreen"));
        var scale = screen == 0 ? 1 : Msg.SendDouble(screen, Sel.Get("backingScaleFactor"));
        var image = icon is null ? 0 : Images.CreateNSImage(icon, scale);
        Msg.SendVoid(_app, Sel.Get("setApplicationIconImage:"), image);
        if (image != 0) ObjCRuntime.objc_release(image);
        _iconSet = icon is not null;
        _appTile?.OnIconChanged();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <c>-[NSWorkspace openURL:]</c>: Launch Services finds the app for the URL's scheme (or, for a file URL, the
    /// file's type) and opens it there, bringing that app forward. It is asked first which app that is
    /// (<c>URLForApplicationToOpenURL:</c>): for a URL no app claims, <c>openURL:</c> doesn't just answer no, it puts up
    /// the system's "There is no application set to open the URL" alert, which is the app's to say or not (it is told
    /// by the false returned).
    /// </remarks>
    public bool OpenUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri) throw new ArgumentException($"'{url}' is not an absolute URL.", nameof(url));
        Dispatcher.VerifyAccess();
        using var pool = AutoreleasePool.Push();
        var nsUrl = Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("URLWithString:"), NSString.Create(url.AbsoluteUri));
        if (nsUrl == 0) return false;
        var workspace = Msg.Send(ObjCRuntime.GetClass("NSWorkspace"), Sel.Get("sharedWorkspace"));
        if (Msg.Send(workspace, Sel.Get("URLForApplicationToOpenURL:"), nsUrl) == 0) return false;
        return Msg.SendBool(workspace, Sel.Get("openURL:"), nsUrl);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The main menu: the application menu (About, the app's commands, Services, Hide, Quit), the app's menus, Edit
    /// and Window. The app's commands are targeted at the application delegate, which finds them by their item
    /// (<see cref="MenuItemFor"/>).
    /// </remarks>
    public INativeMenuBar? MenuBar => _menuBar;

    /// <inheritdoc/>
    /// <remarks>None: the system shows the app's menus along the top of the screen (<see cref="MenuBar"/>).</remarks>
    public WindowMenuStyle MenusInWindows => WindowMenuStyle.None;

    /// <inheritdoc/>
    public IAppTile? AppTile => _appTile;

    /// <inheritdoc/>
    /// <remarks>Null outside an app bundle with a bundle identifier (see <see cref="MacNotifications.IsAvailable"/>).</remarks>
    public INotifications? Notifications => _notifications;

    /// <inheritdoc/>
    /// <remarks>The user's keychain (<see cref="MacSecretStore"/>).</remarks>
    public ISecretStore Secrets { get; } = new MacSecretStore();

    ISecretStore? IPlatform.Secrets => Secrets;

    /// <inheritdoc/>
    /// <remarks>Borderless non-activating panels, child windows of their owners' (see <see cref="WindowKind.Popup"/>).</remarks>
    public bool SupportsPopupWindows => true;

    /// <inheritdoc/>
    /// <remarks>False: the app places popup windows on the desktop itself.</remarks>
    public bool PlacesPopupWindows => false;

    public bool ShowsWindowDocuments => true;

    public bool SupportsWindowTabs => true;

    public bool SupportsStatusItems => true;

    public IStatusItem CreateStatusItem(Action<StatusItemPress>? pressed, Func<DragEvent, DropEffects>? dragged = null)
    {
        Dispatcher.VerifyAccess();
        if (_stopping) throw new InvalidOperationException("The application is shutting down.");
        var item = new MacStatusItem(this, pressed, dragged);
        _statusItems.Add(item);
        return item;
    }

    internal void OnStatusItemDisposed(MacStatusItem item) => _statusItems.Remove(item);

    /// <summary>The application delegate: the target of the app's menu commands and status items.</summary>
    internal nint DelegateHandle => _delegate;

    internal void RegisterMenuItem(MacMenuItem item) => _menuItems[item.Handle] = item;

    internal void UnregisterMenuItem(MacMenuItem item) => _menuItems.Remove(item.Handle);

    /// <summary>The app's command whose <c>NSMenuItem</c> <paramref name="handle"/> is, if it is one of the app's.</summary>
    internal MacMenuItem? MenuItemFor(nint handle) => _menuItems.GetValueOrDefault(handle);

    /// <summary>The app's command <paramref name="sender"/> was chosen (or its shortcut pressed).</summary>
    internal void OnMenuItemChosen(nint sender) => MenuItemFor(sender)?.OnChosen();

    /// <summary>Whether AppKit may enable <paramref name="item"/>: an app's command as the app has it; any other, as its menu has it.</summary>
    internal bool ValidateMenuItem(nint item) => MenuItemFor(item) is not { } mine || (mine.IsEnabled && mine.IsVisible);

    /// <summary>The Dock's menu for the app (<c>applicationDockMenu:</c>): its commands, or none.</summary>
    internal nint DockMenu => _appTile?.DockMenu ?? 0;

    /// <summary>A status item's button was pressed.</summary>
    internal void OnStatusItemPressed(nint sender)
    {
        foreach (var item in _statusItems.ToArray())
        {
            if (item.Button == sender) item.OnPressed();
        }
    }

    /// <summary>
    /// The user responded to a notification (on a thread of the notification center's): told to the application on the
    /// UI thread, once it heard it launched.
    /// </summary>
    internal void PostNotificationResponse(NotificationResponse response)
    {
        _dispatcher?.Post(() => TellOnceLaunched(() => _application.OnNotificationResponse(response)));
    }

    /// <summary>The user dismissed one of the app's notifications: told as a response is.</summary>
    internal void PostNotificationDismissed(string id) =>
        _dispatcher?.Post(() => TellOnceLaunched(() => _application.OnNotificationDismissed(id)));

    /// <summary>
    /// The system asks the app to open <paramref name="urls"/> (an <c>NSArray</c> of <c>NSURL</c>; on the main thread,
    /// before AppKit finishes launching when they launched the app): their files, then the links of the schemes the
    /// app declares (which LaunchServices sends it alone), told to the application once it heard it launched. A link
    /// that isn't an absolute URL .NET reads is left out; none at all is no request.
    /// </summary>
    internal void OnOpenUrls(nint urls)
    {
        var files = new List<PickedFile>();
        var links = new List<Uri>();
        using (AutoreleasePool.Push())
        {
            var count = urls == 0 ? 0 : Msg.Send(urls, Sel.Get("count"));
            for (nint i = 0; i < count; i++)
            {
                var url = Msg.Send(urls, Sel.Get("objectAtIndex:"), i);
                if (MacFilePanel.PathOf(url) is { } path) files.Add(new PickedFile(path));
                else if (LinkOf(url) is { } link) links.Add(link);
            }
        }
        if (files.Count > 0) TellOnceLaunched(() => _application.OnOpenFiles(files));
        if (links.Count > 0) TellOnceLaunched(() => _application.OnOpenUrls(links));
    }

    /// <summary>An <c>NSURL</c> that isn't a file's, as .NET reads its text: null for one that isn't absolute.</summary>
    internal static Uri? LinkOf(nint url)
    {
        if (url == 0 || Msg.SendBool(url, Sel.Get("isFileURL"))) return null;
        var text = Msg.Send(url, Sel.Get("absoluteString"));
        return text != 0 && Uri.TryCreate(NSString.ToManaged(text), UriKind.Absolute, out var link) && !link.IsFile ? link : null;
    }

    /// <summary>Calls <paramref name="tell"/> now if the application heard it launched, or once it has (in order), unless it failed.</summary>
    private void TellOnceLaunched(Action tell)
    {
        if (Failed) return;
        if (_launched) tell();
        else _untilLaunched.Add(tell);
    }

    /// <summary>
    /// Whether anything on screen can be seen: the displays are awake, the screen is not locked and this login session
    /// is the one on the console. AppKit reports none of these as window occlusion, yet no frames come while they last.
    /// </summary>
    internal bool ScreensShown => !_screensAsleep && !_screenLocked && !_sessionInactive;

    /// <summary>Why <see cref="ScreensShown"/> is false, or that it isn't, for diagnostics: read from any thread.</summary>
    internal string DescribeScreens() => ScreensShown
        ? "screens shown"
        : string.Join(", ", new[] { _screensAsleep ? "screens asleep" : null, _screenLocked ? "screen locked" : null, _sessionInactive ? "session not on the console" : null }.OfType<string>());

    public IPlatformView CreateView(ViewOptions options, IViewHandler handler)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handler);
        Dispatcher.VerifyAccess();
        if (_stopping) throw new InvalidOperationException("The application is shutting down.");
        var view = new MacView(this, options, handler, _useMetal);
        _views.Add(view);
        return view;
    }

    /// <summary>Whether the application failed: nothing of it but <see cref="IViewHandler.OnClosed"/> is called anymore.</summary>
    internal bool Failed => Volatile.Read(ref _failure) is not null;

    /// <summary>
    /// Records <paramref name="exception"/>, which the application threw into the platform, in the system log and, if
    /// it is the first, as the failure <see cref="Run"/> rethrows, and stops the event loop. Callable from any thread;
    /// never throws, as it is what the platform's native entry points call when they catch one.
    /// </summary>
    internal static void ReportFailure(Exception exception)
    {
        var platform = s_current;
        var first = platform is not null && Interlocked.CompareExchange(ref platform._failure, ExceptionDispatchInfo.Capture(exception), null) is null;
        Log(first ? "The application failed and stops" : "The application threw again as it stopped", exception);
        if (platform is null) return;
        // Posted work stops at once, even in the middle of a drain on the UI thread while another thread fails; a post
        // still wakes the loop, and RunPending then stops it.
        platform._dispatcher?.Shutdown();
        if (platform._dispatcher?.CheckAccess() == true) platform.Stop();
        else platform._dispatcher?.Post(platform._stop);
    }

    /// <summary>Writes <paramref name="exception"/> to the system log, as best it can: never throws.</summary>
    private static void Log(string what, Exception exception)
    {
        string text;
        try
        {
            text = exception.ToString();
        }
        catch (Exception)
        {
            // Its message or stack trace threw: the type is all there is.
            text = exception.GetType().FullName ?? "an exception";
        }
        try
        {
            SystemLog.Write($"{what}: {text}");
        }
        catch (Exception)
        {
            // Out of memory, most likely: what failed is still rethrown by Run, or was already recorded.
        }
    }

    /// <summary>
    /// Tells the application of its failure, if it failed, after the event loop stopped. What it throws is logged; the
    /// failure stays the one <see cref="Run"/> rethrows.
    /// </summary>
    private void TellFailure()
    {
        if (_failure is not { } failure) return;
        try
        {
            _application.OnUnhandledException(failure.SourceException);
        }
        catch (Exception ex)
        {
            Log("The application threw from OnUnhandledException", ex);
        }
    }

    private void RunEventLoop()
    {
        using var pool = AutoreleasePool.Push();
        RegisterDefaults();
        _app = Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));
        // As the bundle declares the app: an agent of the menu bar's right (LSUIElement) or without a face
        // (LSBackgroundOnly) starts so, rather than showing in the Dock for a moment; any other as an ordinary app.
        Msg.SendBool(_app, Sel.Get("setActivationPolicy:"), DeclaredActivationPolicy());
        _delegate = CocoaClasses.AppDelegate.CreateInstance(this);
        Msg.SendVoid(_app, Sel.Get("setDelegate:"), _delegate);
        BuildMainMenu();
        ObserveScreens();
        ObserveSystem();

        using var source = new RunLoopSource(CoreFoundation.CFRunLoopGetMain(), RunPending, ReportFailure);
        _dispatcher = new Dispatcher(source.Signal);
        Dispatcher.InitializeUIThread(_dispatcher);
        _appTile = new MacAppTile(this, _app);
        // Before AppKit finishes launching, so a notification that launched the app reaches it.
        _notifications = MacNotifications.Start(this);
        using var memory = new MemoryPressure(OnLowMemory, ReportFailure);
        // The first run launches the application from applicationDidFinishLaunching:; AppKit doesn't send it again.
        if (s_finishedLaunching) _dispatcher.Post(OnLaunched);
        try
        {
            // Returns after Stop.
            Msg.SendVoid(_app, Sel.Get("run"));
        }
        finally
        {
            _stopping = true;
            // The loop ended as it should (the last view closed, or Quit): the app is told it is ending, unless it failed.
            TellExiting();
            // Views still open here only if the application failed (Stop is called once the last view closed, and
            // Quit closes them all first), and it is told before they close.
            TellFailure();
            foreach (var view in _views.ToArray()) view.Dispose();
            // What the app put on the pasteboard and only promised is handed over, so it outlives the app (failed or not).
            MacPromisedImage.ProvideAll();
            // A drag automation's mouse had is given up with the app.
            InAppDrag?.Cancel();
            InAppDrag = null;
            // What the app showed outside its windows comes down, so the next run starts from the platform's own.
            TakeDownShell();
            // The event loop is over, so no AppKit callback is running: what is left can go now.
            ReleaseDeferred();
            Dispatcher.ResetUIThread();
            StopObservingScreens();
            StopObservingSystem();
            if (_iconSet) Msg.SendVoid(_app, Sel.Get("setApplicationIconImage:"), 0);
            _iconSet = false;
            Msg.SendVoid(_app, Sel.Get("setDelegate:"), 0);
            CocoaClasses.AppDelegate.ClearPeer(_delegate);
            ObjCRuntime.objc_release(_delegate);
            _clipboard?.Dispose();
        }
    }

    private void RunPending()
    {
        // Once the application failed, posted work no longer runs (the dispatcher is shut down): only the loop stops,
        // which is what ReportFailure posts from other threads.
        if (Failed)
        {
            Stop();
            return;
        }
        _dispatcher?.RunPending();
    }

    private void OnLowMemory()
    {
        if (!Failed) _application.OnLowMemory();
    }

    // ---- screens -------------------------------------------------------------------------------------------

    private void ObserveScreens()
    {
        var session = Native.CGSessionCopyCurrentDictionary();
        _screenLocked = Native.SessionFlag(session, "CGSSessionScreenIsLocked");
        // Without a window server session (a remote shell) there is no dictionary: nothing to say about the console.
        _sessionInactive = session != 0 && !Native.SessionFlag(session, "kCGSSessionOnConsoleKey");
        if (session != 0) CoreFoundation.CFRelease(session);
        _screensAsleep = Native.CGDisplayIsAsleep(Native.CGMainDisplayID()) != 0;

        var workspace = WorkspaceCenter();
        foreach (var (selector, name) in s_workspaceNotifications)
            Msg.SendVoid(workspace, Sel.Get("addObserver:selector:name:object:"), _delegate, Sel.Get(selector), Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, name), 0);
        // Locking is announced only to the whole system, as distributed notifications.
        var distributed = DistributedCenter();
        foreach (var (selector, name) in s_lockNotifications)
            Msg.SendVoid(distributed, Sel.Get("addObserver:selector:name:object:"), _delegate, Sel.Get(selector), NSString.Create(name), 0);

        // How scroll bars show: the user's setting, which when automatic changes as a mouse comes and goes.
        _scrollBarStyle = ReadScrollBarStyle();
        Msg.SendVoid(DefaultCenter(), Sel.Get("addObserver:selector:name:object:"), _delegate, Sel.Get("cisScrollerStyleChanged:"),
            Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSPreferredScrollerStyleDidChangeNotification"), 0);

        // Less motion and more contrast: two of the display options the workspace announces together (contrast,
        // transparency, motion).
        _reducesMotion = ReadReducesMotion();
        _contrast = ReadContrast();
        Msg.SendVoid(workspace, Sel.Get("addObserver:selector:name:object:"), _delegate, Sel.Get("cisDisplayOptionsChanged:"),
            Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSWorkspaceAccessibilityDisplayOptionsDidChangeNotification"), 0);

        // Light or dark: the user's setting as the app has it, observed on NSApp (its effectiveAppearance is key-value
        // observable) rather than on each view, whose appearance changes too when its window is given one.
        _colorScheme = ReadColorScheme(_app);
        Msg.SendVoid(_app, Sel.Get("addObserver:forKeyPath:options:context:"), _delegate, NSString.Create(AppearanceKeyPath), 0, 0);
    }

    private void StopObservingScreens()
    {
        Msg.SendVoid(WorkspaceCenter(), Sel.Get("removeObserver:"), _delegate);
        Msg.SendVoid(DistributedCenter(), Sel.Get("removeObserver:"), _delegate);
        Msg.SendVoid(DefaultCenter(), Sel.Get("removeObserver:"), _delegate);
        Msg.SendVoid(_app, Sel.Get("removeObserver:forKeyPath:"), _delegate, NSString.Create(AppearanceKeyPath));
    }

    private const string AppearanceKeyPath = "effectiveAppearance";

    /// <summary>Whether the system asks the app to look light or dark now, as the views report it (<see cref="IPlatformView.ColorScheme"/>).</summary>
    internal ColorScheme ColorScheme => _colorScheme;

    /// <summary>NSApp's effective appearance changed: the user switched between light and dark, or it switched itself.</summary>
    internal void OnAppearanceChanged()
    {
        var scheme = ReadColorScheme(_app);
        if (scheme == _colorScheme) return;
        _colorScheme = scheme;
        foreach (var view in _views.ToArray()) view.OnColorSchemeChanged(scheme);
    }

    /// <summary>
    /// Whether <paramref name="owner"/>'s effective appearance is closer to dark or to light: asked by name, so the
    /// high-contrast and vibrant variants count as the one they are based on.
    /// </summary>
    private static unsafe ColorScheme ReadColorScheme(nint owner)
    {
        using var pool = AutoreleasePool.Push();
        var dark = Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSAppearanceNameDarkAqua");
        var names = stackalloc nint[] { Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSAppearanceNameAqua"), dark };
        // A CFArray is an NSArray (toll-free bridged).
        var array = CoreFoundation.CFArrayCreate(0, names, 2, CoreFoundation.TypeArrayCallBacks);
        try
        {
            var appearance = Msg.Send(owner, Sel.Get("effectiveAppearance"));
            var best = appearance == 0 ? 0 : Msg.Send(appearance, Sel.Get("bestMatchFromAppearancesWithNames:"), array);
            return best != 0 && Msg.SendBool(best, Sel.Get("isEqualToString:"), dark) ? ColorScheme.Dark : ColorScheme.Light;
        }
        finally
        {
            CoreFoundation.CFRelease(array);
        }
    }

    private static nint DefaultCenter() => Msg.Send(ObjCRuntime.GetClass("NSNotificationCenter"), Sel.Get("defaultCenter"));

    /// <summary>How the system shows scroll bars now, as the views report it (<see cref="IPlatformView.ScrollBarStyle"/>).</summary>
    internal ScrollBarStyle ScrollBarStyle => _scrollBarStyle;

    /// <summary><c>+[NSScroller preferredScrollerStyle]</c>: NSScrollerStyleOverlay (1), or legacy scrollers (0), always shown.</summary>
    private static ScrollBarStyle ReadScrollBarStyle() =>
        Msg.Send(ObjCRuntime.GetClass("NSScroller"), Sel.Get("preferredScrollerStyle")) == 1 ? ScrollBarStyle.Overlay : ScrollBarStyle.Always;

    /// <summary>The user changed how scroll bars show, or a mouse came or went: each view tells its handler.</summary>
    internal void OnScrollerStyleChanged()
    {
        var style = ReadScrollBarStyle();
        if (style == _scrollBarStyle) return;
        _scrollBarStyle = style;
        foreach (var view in _views.ToArray()) view.OnScrollBarStyleChanged(style);
    }

    /// <summary>Whether the user asks for less motion now, as the views report it (<see cref="IPlatformView.ReducesMotion"/>).</summary>
    internal bool ReducesMotion => _reducesMotion;

    /// <summary><c>-[NSWorkspace accessibilityDisplayShouldReduceMotion]</c>: Reduce motion in the Accessibility settings.</summary>
    private static bool ReadReducesMotion() =>
        Msg.SendBool(Msg.Send(ObjCRuntime.GetClass("NSWorkspace"), Sel.Get("sharedWorkspace")), Sel.Get("accessibilityDisplayShouldReduceMotion"));

    /// <summary>What the user asks of contrast now, as the views report it (<see cref="IPlatformView.Contrast"/>).</summary>
    internal ContrastPreference Contrast => _contrast;

    /// <summary>
    /// <c>-[NSWorkspace accessibilityDisplayShouldIncreaseContrast]</c>: Increase contrast in the Accessibility
    /// settings. macOS gives no colors for it (AppKit's own controls draw a high contrast variant of their look), so it
    /// is more contrast in the app's own look.
    /// </summary>
    private static ContrastPreference ReadContrast() =>
        Msg.SendBool(Msg.Send(ObjCRuntime.GetClass("NSWorkspace"), Sel.Get("sharedWorkspace")), Sel.Get("accessibilityDisplayShouldIncreaseContrast"))
            ? ContrastPreference.Increased
            : ContrastPreference.Standard;

    /// <summary>
    /// The user changed one of the display options the Accessibility settings have: each view tells its handler of
    /// those it follows that changed, asking for less motion and for more contrast.
    /// </summary>
    internal void OnDisplayOptionsChanged()
    {
        var reduces = ReadReducesMotion();
        if (reduces != _reducesMotion)
        {
            _reducesMotion = reduces;
            foreach (var view in _views.ToArray()) view.OnReducesMotionChanged(reduces);
        }
        var contrast = ReadContrast();
        if (contrast != _contrast)
        {
            _contrast = contrast;
            foreach (var view in _views.ToArray()) view.OnContrastChanged(contrast);
        }
    }

    private static nint WorkspaceCenter() =>
        Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSWorkspace"), Sel.Get("sharedWorkspace")), Sel.Get("notificationCenter"));

    private static nint DistributedCenter() => Msg.Send(ObjCRuntime.GetClass("NSDistributedNotificationCenter"), Sel.Get("defaultCenter"));

    private static readonly (string Selector, string Name)[] s_workspaceNotifications =
    [
        ("cisScreensSlept:", "NSWorkspaceScreensDidSleepNotification"),
        ("cisScreensWoke:", "NSWorkspaceScreensDidWakeNotification"),
        ("cisSessionResigned:", "NSWorkspaceSessionDidResignActiveNotification"),
        ("cisSessionActivated:", "NSWorkspaceSessionDidBecomeActiveNotification"),
    ];

    private static readonly (string Selector, string Name)[] s_lockNotifications =
    [
        ("cisScreenLocked:", "com.apple.screenIsLocked"),
        ("cisScreenUnlocked:", "com.apple.screenIsUnlocked"),
    ];

    /// <summary>One of the notifications observed in <see cref="ObserveScreens"/> arrived (its selector names which).</summary>
    internal void OnScreenNotification(nint selector)
    {
        var wasAsleep = _screensAsleep;
        var wasLocked = IsSessionLocked;
        if (selector == Sel.Get("cisScreensSlept:")) _screensAsleep = true;
        else if (selector == Sel.Get("cisScreensWoke:")) _screensAsleep = false;
        else if (selector == Sel.Get("cisSessionResigned:")) _sessionInactive = true;
        else if (selector == Sel.Get("cisSessionActivated:")) _sessionInactive = false;
        else if (selector == Sel.Get("cisScreenLocked:")) _screenLocked = true;
        else if (selector == Sel.Get("cisScreenUnlocked:")) _screenLocked = false;
        foreach (var view in _views.ToArray()) view.UpdateVisibility();
        TellScreenChange(wasAsleep, wasLocked);
    }

    /// <summary>
    /// Releases <paramref name="handle"/> once the current AppKit callback returned: from the next dispatcher pass, or
    /// when the event loop ends.
    /// </summary>
    internal void ReleaseLater(nint handle)
    {
        if (handle == 0) return;
        _deferredReleases.Add(handle);
        // Once the loop is stopping, posted work no longer runs: the end of the run releases them.
        if (_deferredReleases.Count == 1 && !_stopping) Dispatcher.Post(_releaseDeferred);
    }

    /// <summary>
    /// Takes down what the app showed outside its windows, as the run ends: its status items, its global shortcuts, its
    /// menus and commands in the menu bar, the Dock's badge, progress and menu, and the notification center's delegate;
    /// and the main menu. Its screen recordings stop too, what it shows as playing goes, and the devices it opened are let go.
    /// </summary>
    private void TakeDownShell()
    {
        // Recordings the app left going stop with the run.
        _screenCapture?.EndWithRun();
        TakeDownMedia();
        _hid?.Dispose();
        _hid = null;
        foreach (var item in _statusItems.ToArray()) item.Dispose();
        TakeDownPanels();
        _globalShortcuts?.ReleaseAll();
        _globalShortcuts = null;
        _menuBar?.ReleaseAll();
        _menuBar = null;
        _appTile?.Reset();
        _appTile = null;
        _notifications?.Stop();
        _notifications = null;
        _untilLaunched.Clear();
        _launched = false;
        Msg.SendVoid(_app, Sel.Get("setMainMenu:"), 0);
        Msg.SendVoid(_app, Sel.Get("setServicesMenu:"), 0);
        foreach (var handle in (ReadOnlySpan<nint>)[_editMenuItem, _windowMenuItem, _applicationMenu, _applicationTrailer])
        {
            if (handle != 0) ObjCRuntime.objc_release(handle);
        }
        _editMenuItem = _windowMenuItem = _applicationMenu = _applicationTrailer = 0;
    }

    private void ReleaseDeferred()
    {
        foreach (var handle in _deferredReleases) ObjCRuntime.objc_release(handle);
        _deferredReleases.Clear();
    }

    /// <summary>
    /// Asks for the app to become the active one (macOS 14's cooperative activation: refused while the user works in
    /// another app, unless that app handed activation on).
    /// </summary>
    internal void Activate() => Msg.SendVoid(_app, Sel.Get("activate"));

    internal void OnLaunched()
    {
        s_finishedLaunching = true;
        Msg.SendVoid(_app, Sel.Get("activate"));
        _application.OnLaunched(this);
        _launched = true;
        // What the system told before (a response or files that launched the app), in order.
        var pending = _untilLaunched.ToArray();
        _untilLaunched.Clear();
        foreach (var tell in pending)
        {
            if (Failed) return;
            tell();
        }
    }

    /// <summary>Ends the focus the app's views other than <paramref name="except"/> hold for automation: the keyboard is one view's.</summary>
    internal void ReleaseHeldFocus(MacView except)
    {
        foreach (var view in _views.ToArray())
        {
            if (view != except) view.ReleaseFocus();
        }
    }

    /// <summary>Whether a standard window is open: the app ends as the last one closes (<see cref="WindowKind"/>).</summary>
    private bool HasStandardView
    {
        get
        {
            foreach (var view in _views)
            {
                if (view.Kind == WindowKind.Standard) return true;
            }
            return false;
        }
    }

    internal void OnViewClosed(MacView view)
    {
        _views.Remove(view);
        // Panels don't keep the app running: they close with it.
        if (_quitsWithLastView && !HasStandardView) Stop();
    }

    /// <inheritdoc/>
    /// <remarks>What the Quit menu item does: once the views closed, <see cref="Run"/> returns.</remarks>
    public bool Quit()
    {
        Dispatcher.VerifyAccess();
        if (_stopping) return true;
        if (!CloseAllViews()) return false;
        Stop();
        return true;
    }

    /// <summary>applicationShouldTerminate: macOS (or something calling <c>terminate:</c>) wants the app to end.</summary>
    internal nint OnTerminationRequested()
    {
        // Failed, before the views close or as they do (an OnClosed that throws), the app ends through Run, which tells
        // it and rethrows: ending the process here would lose both. The logout is cancelled, and can be tried again
        // once the app is gone.
        if (Failed || !CloseAllViews() || Failed) return NS.TerminateCancel;
        // The views are closed and their render threads stopped. The app finishes its work, failing (and so ending
        // through Run) if it throws; then AppKit exits the process.
        TellExiting();
        if (Failed) return NS.TerminateCancel;
        // What the app put on the pasteboard and only promised is handed over before the process goes.
        MacPromisedImage.ProvideAll();
        Dispatcher.ResetUIThread();
        return NS.TerminateNow;
    }

    /// <summary>
    /// Tells the application it is ending (<see cref="IApplication.OnExiting"/>), once, unless it failed. Posted work
    /// stops first, as the docs promise; what the application throws is its failure.
    /// </summary>
    private void TellExiting()
    {
        if (_exited || Failed) return;
        _exited = true;
        _dispatcher?.Shutdown();
        try
        {
            _application.OnExiting();
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
        }
    }

    /// <summary>The drag the app started from automation's mouse that follows it (<see cref="InAppDrag"/>), until it is dropped or given up.</summary>
    internal InAppDrag? InAppDrag { get; set; }

    private bool CloseAllViews()
    {
        foreach (var view in _views.ToArray())
        {
            if (!view.OnCloseRequested()) return false;
        }
        foreach (var view in _views.ToArray()) view.Dispose();
        return true;
    }

    private void Stop()
    {
        if (_stopping || _app == 0) return;
        _stopping = true;
        using var pool = AutoreleasePool.Push();
        // stop: takes effect once the current event is handled; the posted event makes sure there is one.
        Msg.SendVoid(_app, Sel.Get("stop:"), 0);
        Msg.SendVoid(_app, Sel.Get("postEvent:atStart:"), AppKitMsg.WakeUpEvent(), true);
    }

    /// <summary>
    /// The app's name as the menu bar shows it: its bundle's (<c>CFBundleDisplayName</c>, else <c>CFBundleName</c>), as
    /// the Dock and Finder show it, or the process's for an app run outside a bundle.
    /// </summary>
    internal static string ApplicationName()
    {
        var bundle = Msg.Send(ObjCRuntime.GetClass("NSBundle"), Sel.Get("mainBundle"));
        foreach (var key in (ReadOnlySpan<string>)["CFBundleDisplayName", "CFBundleName"])
        {
            if (bundle != 0 && InfoString(bundle, key) is { Length: > 0 } name) return name;
        }
        return NSString.ToManaged(Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSProcessInfo"), Sel.Get("processInfo")), Sel.Get("processName")));
    }

    /// <summary>
    /// Registers AppKit's defaults the platform relies on (registered, so the user's own defaults are left as they are):
    /// <list type="bullet">
    /// <item><c>ApplePersistenceIgnoreState</c>: AppKit ignores the state it keeps to reopen an app's windows, as Xcode
    /// has it for the apps it launches. The app makes its own windows, and its views aren't restorable; but after an app
    /// quit abnormally (a crash, a kill), its next launch would otherwise stop on a modal alert offering to reopen its
    /// windows, before the app hears it launched.</item>
    /// <item><c>NSTreatUnknownArgumentsAsOpen</c> off: the process's arguments are the app's to read, and AppKit doesn't
    /// take one that names a file for a document to open (<see cref="IApplication.OnOpenFiles"/> is for what the system
    /// asks). macOS 26 was seen to open none even without this; the contract doesn't rest on that.</item>
    /// </list>
    /// </summary>
    private static void RegisterDefaults()
    {
        var defaults = Msg.Send(ObjCRuntime.GetClass("NSUserDefaults"), Sel.Get("standardUserDefaults"));
        var yes = Frameworks.ReadPointerConstant(Frameworks.CoreFoundationHandle, "kCFBooleanTrue");
        var no = Frameworks.ReadPointerConstant(Frameworks.CoreFoundationHandle, "kCFBooleanFalse");
        var registered = Msg.Send(ObjCRuntime.GetClass("NSMutableDictionary"), Sel.Get("dictionary"));
        Msg.SendVoid(registered, Sel.Get("setObject:forKey:"), yes, NSString.Create("ApplePersistenceIgnoreState"));
        Msg.SendVoid(registered, Sel.Get("setObject:forKey:"), no, NSString.Create("NSTreatUnknownArgumentsAsOpen"));
        Msg.SendVoid(defaults, Sel.Get("registerDefaults:"), registered);
    }

    /// <summary>
    /// Builds the main menu: the application menu (About, a place for the app's commands, Services, Hide, Quit), Edit
    /// (the editing commands of the editable with focus, which the view validates and carries out; AppKit adds
    /// dictation and the character viewer to a menu titled Edit) and Window; and the menu bar the app adds its own
    /// menus to (<see cref="MenuBar"/>), which keeps the platform's items it arranges.
    /// </summary>
    private void BuildMainMenu()
    {
        var name = ApplicationName();
        var mainMenu = NewMenu("");

        var appMenu = NewMenu(name);
        var about = AddItem(appMenu, $"About {name}", "cisAbout:", "");
        Msg.SendVoid(about, Sel.Get("setTarget:"), _delegate);
        AddSeparator(appMenu);
        // The app's commands go here (after About and its separator), followed by a separator of their own.
        const int ApplicationOffset = 2;
        var services = NewMenu("Services");
        AddSubmenu(appMenu, services, "Services");
        Msg.SendVoid(_app, Sel.Get("setServicesMenu:"), services);
        // The view serves services plain text (MacView.ServesService).
        var stringTypes = Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"), MacView.StringType);
        Msg.SendVoid(_app, Sel.Get("registerServicesMenuSendTypes:returnTypes:"), stringTypes, stringTypes);
        AddSeparator(appMenu);
        AddItem(appMenu, $"Hide {name}", "hide:", "h");
        var hideOthers = AddItem(appMenu, "Hide Others", "hideOtherApplications:", "h");
        Msg.SendVoid(hideOthers, Sel.Get("setKeyEquivalentModifierMask:"), NS.ModifierOption | NS.ModifierCommand);
        AddItem(appMenu, "Show All", "unhideAllApplications:", "");
        AddSeparator(appMenu);
        var quit = AddItem(appMenu, $"Quit {name}", "cisQuit:", "q");
        Msg.SendVoid(quit, Sel.Get("setTarget:"), _delegate);
        AddSubmenu(mainMenu, appMenu, name);

        var editMenu = NewMenu("Edit");
        AddItem(editMenu, "Undo", "undo:", "z");
        AddItem(editMenu, "Redo", "redo:", "Z");
        AddSeparator(editMenu);
        AddItem(editMenu, "Cut", "cut:", "x");
        AddItem(editMenu, "Copy", "copy:", "c");
        AddItem(editMenu, "Paste", "paste:", "v");
        AddItem(editMenu, "Select All", "selectAll:", "a");
        var editItem = AddSubmenu(mainMenu, editMenu, "Edit");

        var windowMenu = NewMenu("Window");
        AddItem(windowMenu, "Minimize", "performMiniaturize:", "m");
        AddItem(windowMenu, "Zoom", "performZoom:", "");
        AddSeparator(windowMenu);
        AddItem(windowMenu, "Close Window", "performClose:", "w");
        AddSeparator(windowMenu);
        AddItem(windowMenu, "Bring All to Front", "arrangeInFront:", "");
        var windowItem = AddSubmenu(mainMenu, windowMenu, "Window");
        Msg.SendVoid(_app, Sel.Get("setWindowsMenu:"), windowMenu);

        Msg.SendVoid(_app, Sel.Get("setMainMenu:"), mainMenu);
        _editMenuItem = ObjCRuntime.objc_retain(editItem);
        _windowMenuItem = ObjCRuntime.objc_retain(windowItem);
        _applicationMenu = ObjCRuntime.objc_retain(appMenu);
        _applicationTrailer = ObjCRuntime.objc_retain(Msg.Send(ObjCRuntime.GetClass("NSMenuItem"), Sel.Get("separatorItem")));
        _menuBar = new MacMenuBar(this, mainMenu, _editMenuItem, _windowMenuItem, _applicationMenu, ApplicationOffset, _applicationTrailer);
        foreach (var menu in (ReadOnlySpan<nint>)[mainMenu, appMenu, services, editMenu, windowMenu]) ObjCRuntime.objc_release(menu);
    }

    private static void AddSeparator(nint menu) =>
        Msg.SendVoid(menu, Sel.Get("addItem:"), Msg.Send(ObjCRuntime.GetClass("NSMenuItem"), Sel.Get("separatorItem")));

    private static nint NewMenu(string title) =>
        Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSMenu"), Sel.Get("alloc")), Sel.Get("initWithTitle:"), NSString.Create(title));

    private static nint AddItem(nint menu, string title, string action, string key) =>
        Msg.Send(menu, Sel.Get("addItemWithTitle:action:keyEquivalent:"), NSString.Create(title), Sel.Get(action), NSString.Create(key));

    /// <summary>Adds an item opening <paramref name="submenu"/>, titled as it, and returns it (the menu holds it).</summary>
    private static nint AddSubmenu(nint menu, nint submenu, string title)
    {
        var item = Msg.Send(menu, Sel.Get("addItemWithTitle:action:keyEquivalent:"), NSString.Create(title), 0, NSString.Create(""));
        Msg.SendVoid(item, Sel.Get("setSubmenu:"), submenu);
        return item;
    }
}
