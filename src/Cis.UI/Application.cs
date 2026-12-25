using System.Diagnostics.CodeAnalysis;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// An app built from windows of elements: it receives the platform's lifecycle and opens its main window once the
/// platform is ready. Run it with the desktop entry point (<c>DesktopApp.Run</c>).
/// </summary>
[SuppressMessage("Reliability", "CA1001:Types that own disposable fields should be disposable",
    Justification = "An app ends with the platform's run, not when disposed: what it shows outside its windows comes down then (IApplication.OnExiting).")]
public partial class Application : IApplication
{
    private readonly Func<Application, Window>? _createMainWindow;
    private readonly List<Window> _windows = new();
    private IPlatform? _platform;
    private FontLibrary? _fonts;
    private Bitmap? _icon;
    private readonly List<StatusItem> _statusItems = [];
    private Content? _menuBar;
    private Menu? _builtMenuBar;
    private NativeMenuMirror? _menuBarMirror;
    // The menu bar kept for its shortcuts alone, where the platform shows none.
    private MenuBarModel? _menuBarModel;
    // The menu bar the windows draw, where it belongs in them (IPlatform.MenusInWindows); a signal, so each window's
    // bar follows it being built again (the app setting MenuBar, hot reload) or taken down.
    private readonly Signal<MenuBarModel?> _windowMenuBar = new(null);

    /// <param name="createMainWindow">Builds the window opened at launch; null to open windows in <see cref="OnStarted"/>.</param>
    public Application(Func<Window>? createMainWindow = null)
    {
        if (createMainWindow is not null) _createMainWindow = _ => createMainWindow();
        Tile = new AppTile(this);
        Notifications = new NotificationCenter(this);
        Permissions = new PermissionCenter(this);
        ScreenCapture = new ScreenCaptureCenter(this);
        WindowPlacements = new WindowPlacements(this);
        Hid = new HidCenter(this);
    }

    /// <param name="createMainWindow">
    /// Builds the window opened at launch from the application, which by then has its <see cref="Platform"/> and
    /// <see cref="Dispatcher"/>.
    /// </param>
    public Application(Func<Application, Window> createMainWindow)
    {
        ArgumentNullException.ThrowIfNull(createMainWindow);
        _createMainWindow = createMainWindow;
        Tile = new AppTile(this);
        Notifications = new NotificationCenter(this);
        Permissions = new PermissionCenter(this);
        ScreenCapture = new ScreenCaptureCenter(this);
        WindowPlacements = new WindowPlacements(this);
        Hid = new HidCenter(this);
    }

    /// <summary>The running platform.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public IPlatform Platform => _platform ?? throw new InvalidOperationException("The app hasn't launched yet.");

    /// <summary>The UI thread's work queue, and the timers on it: the platform's (<see cref="IPlatform.Dispatcher"/>).</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public Dispatcher Dispatcher => Platform.Dispatcher;

    /// <summary>The fonts the app's text is set in: the system's, with its fallback lists.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public FontLibrary Fonts => _fonts ?? throw new InvalidOperationException("The app hasn't launched yet.");

    /// <summary>
    /// The picture the system shows for the app while it runs if the app wasn't installed with an icon of its own: the
    /// Dock and the app switcher on macOS (<see cref="IPlatform.SetApplicationIcon"/>), for an app run outside a bundle
    /// (<c>dotnet run</c>, a bare executable), which would otherwise show a generic icon. Set before launch, it shows
    /// from the start. An app installed with an icon (<see cref="IPlatform.HasInstalledIcon"/>, a bundle's on macOS)
    /// keeps that one, which the system draws as it draws other apps' icons, so the app looks the same running as it
    /// does in Finder and in the Dock before it starts. Null, the default, leaves the installed or generic icon.
    /// </summary>
    /// <remarks>A square picture, drawn as it is to be shown, 512 or 1024 pixels on a side: the system scales it down.</remarks>
    public Bitmap? Icon
    {
        get => _icon;
        set
        {
            if (ReferenceEquals(_icon, value)) return;
            _icon = value;
            if (_platform is { HasInstalledIcon: false }) _platform.SetApplicationIcon(value);
        }
    }

    /// <summary>
    /// The developer tools the user opens from any of the app's windows with their shortcut
    /// (<see cref="DeveloperToolsShortcut"/>), which the windows take before their elements while this is set; null,
    /// the default, leaves the shortcut to the elements. <c>DesktopApp.Run</c> sets it in a development build of an
    /// app that allows automation, to tools that inspect the app from a process of their own.
    /// </summary>
    public IDeveloperTools? DeveloperTools { get; set; }

    /// <summary>The window opened at launch, if one was made there.</summary>
    public Window? MainWindow { get; private set; }

    /// <summary>
    /// The app's open windows (those opened with <see cref="Window.Open(Application)"/>), in the order they opened: a
    /// window joins as it opens and leaves once it has closed.
    /// </summary>
    public IReadOnlyList<Window> Windows => _windows;

    /// <summary>The UI thread's dispatcher once the app launched; null before.</summary>
    internal Dispatcher? LaunchedDispatcher => _platform?.Dispatcher;

    /// <summary>The running platform once the app launched; null before.</summary>
    internal IPlatform? LaunchedPlatform => _platform;

    /// <summary>
    /// The block that builds the app's menu bar (on macOS, the menus along the top of the screen while the app is in
    /// front): its menus, each a <c>MenuItem</c> with a <c>submenu:</c> block of commands as a context menu's, the
    /// platform's own Edit and Window menus where they go (<c>EditMenu()</c>, <c>WindowMenu()</c>), and the app's
    /// commands in the application menu (<c>ApplicationMenu(...)</c>). Null, the default, leaves the platform's own
    /// (on macOS, the application menu, Edit and Window).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Built once, at launch or when set, and kept up to date as the signals it read change: an item's
    /// <c>isChecked:</c>, <c>enabled:</c> and <c>visible:</c>, its text, and what <c>Show</c> and <c>For</c> blocks build
    /// in a menu (a list of recent files). A command's <c>shortcut:</c> chooses it wherever the app is in front, once the
    /// focused element leaves the keys: a window that handles the same keys itself has them first. What a command does
    /// runs once the menu has closed. Built again when hot reload changes the app's code.
    /// </para>
    /// <para>
    /// On a platform that shows no menu bar it is built all the same, for its shortcuts: a window offers the app's
    /// commands a key its elements leave, so a command's keys are declared once, here, and work wherever the app runs.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// app.MenuBar = () =&gt;
    /// {
    ///     ApplicationMenu(() =&gt; MenuItem("Settings…", shortcut: KeyGesture.Shortcut(Key.Comma), onClick: openSettings));
    ///     MenuItem("File", submenu: () =&gt;
    ///     {
    ///         MenuItem("New Reminder", shortcut: KeyGesture.Shortcut(Key.N), onClick: add);
    ///     });
    ///     EditMenu();
    ///     MenuItem("View", submenu: () =&gt; MenuItem("Show Completed", isChecked: showCompleted, onClick: toggle));
    ///     WindowMenu();
    /// };
    /// </code>
    /// </example>
    public Content? MenuBar
    {
        get => _menuBar;
        set
        {
            _menuBar = value;
            BuildMenuBar();
        }
    }

    /// <summary>
    /// The app's icon where the system shows the running app (the Dock on macOS), and what it shows on it: a badge, a
    /// progress bar, a menu; and a way to ask for the user's attention.
    /// </summary>
    public AppTile Tile { get; }

    /// <summary>The notifications the app posts, which the system shows outside its windows (Notification Center on macOS).</summary>
    public NotificationCenter Notifications { get; }

    /// <summary>
    /// The user responded to one of the app's notifications: pressed it (<see cref="NotificationResponse.ActionId"/>
    /// null) or one of its buttons, or typed an answer (<see cref="NotificationResponse.Text"/>). Raised on the UI thread, by <see cref="OnNotificationResponse"/>; a response that
    /// launched the app comes once it has launched, so subscribe before then (in the constructor or
    /// <see cref="OnStarted"/>).
    /// </summary>
    public event Action<NotificationResponse>? NotificationResponded;

    /// <summary>
    /// The user dismissed one of the app's notifications without responding to it, told by its id. Raised on the UI thread,
    /// by <see cref="OnNotificationDismissed"/>. Not every system tells of every one
    /// (<see cref="IApplication.OnNotificationDismissed"/>): a hint, not to be counted on.
    /// </summary>
    public event Action<string>? NotificationDismissed;

    /// <summary>
    /// The system asked the app to open files: on macOS, the user opened documents of a type the app declares (in the
    /// Finder, or with Open With) or dropped them on its Dock icon. Raised on the UI thread, by <see cref="OnOpenFiles"/>,
    /// with at least one file; files that launched the app come once it has launched, so subscribe before then (in the
    /// constructor or <see cref="OnStarted"/>). The arguments the process was started with never come here.
    /// </summary>
    /// <remarks>
    /// A published macOS app declares the types it opens in its bundle (<c>CisDocumentType</c> items, which
    /// <c>Cis.targets</c> writes into its Info.plist); the system offers it no others.
    /// </remarks>
    public event Action<IReadOnlyList<PickedFile>>? FilesOpened;

    /// <summary>
    /// The system asked the app to open links of a scheme it declares (<see cref="UrlSchemes"/>): another app or a web
    /// page opened <c>myapp://...</c>. Raised on the UI thread, by <see cref="OnOpenUrls"/>, with at least one absolute
    /// URL, none of them a file's; links that launched the app come once it has launched, so subscribe before then (in
    /// the constructor or <see cref="OnStarted"/>).
    /// </summary>
    /// <remarks>
    /// A published macOS app declares its schemes in its bundle (<c>CisUrlScheme</c> items, which <c>Cis.targets</c>
    /// writes into its Info.plist). Anyone can write a link to the app: read what is in it as untrusted input, and ask
    /// the user before doing what they would not want done for them.
    /// </remarks>
    public event Action<IReadOnlyList<Uri>>? UrlsOpened;

    /// <summary>
    /// Another run of the app started while this one runs and handed over its arguments and folder, then quit (an app
    /// run as a single instance: on the desktop, <c>DesktopOptions.SingleInstance</c>). Raised by
    /// <see cref="OnSecondInstance"/>, on the UI thread; a run started before launch is told once the app has launched.
    /// </summary>
    /// <remarks>
    /// Show what the user asked for: open the files among the arguments (<see cref="SecondInstance.ResolvePath"/>), or
    /// bring a window forward (<see cref="Window.Activate"/>). Any process of the user's can hand a run over: read the
    /// arguments as untrusted input.
    /// </remarks>
    public event Action<SecondInstance>? SecondInstanceStarted;

    /// <summary>
    /// The URL schemes the system sends the app links of (<see cref="UrlsOpened"/>), in lower case: those it declares
    /// that are its own (<see cref="IPlatform.UrlSchemes"/>). Empty before launch, where it declares none, or run outside
    /// its bundle or by the <c>dotnet</c> host.
    /// </summary>
    public IReadOnlyList<string> UrlSchemes => _platform?.UrlSchemes ?? [];

    /// <summary>The status items shown (<see cref="ShowStatusItem"/>), in the order they were.</summary>
    public IReadOnlyList<StatusItem> StatusItems => _statusItems;

    /// <summary>
    /// Puts <paramref name="item"/> in the system's bar (on macOS, at the right of the menu bar) until it is removed
    /// (<see cref="StatusItem.Remove"/>) or the app ends; one shown before launch shows from launch. Where the platform
    /// has no such bar it shows nowhere (<see cref="StatusItem.IsShown"/> false).
    /// </summary>
    /// <returns><paramref name="item"/>.</returns>
    /// <exception cref="InvalidOperationException">It is shown already.</exception>
    public StatusItem ShowStatusItem(StatusItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_statusItems.Contains(item)) throw new InvalidOperationException("The status item is shown already.");
        _statusItems.Add(item);
        item.ShownBy(this);
        if (_platform is not null) item.Attach();
        return item;
    }

    internal void OnStatusItemRemoved(StatusItem item) => _statusItems.Remove(item);

    /// <summary>
    /// The app's menu bar as each window draws it, where the platform puts it in the windows
    /// (<see cref="IPlatform.MenusInWindows"/>); null where it doesn't, or the app has none. Tracked.
    /// </summary>
    internal MenuBarModel? WindowMenuBar => _windowMenuBar.Value;

    private void BuildMenuBar()
    {
        _windowMenuBar.Value = null;
        _menuBarMirror?.Dispose();
        _builtMenuBar?.Dispose();
        _menuBarMirror = null;
        _builtMenuBar = null;
        _menuBarModel = null;
        if (_platform is null || _menuBar is not { } block) return;
        var bar = _platform.MenuBar ?? (_menuBarModel = new MenuBarModel(_platform.MenusInWindows, () => ShowAbout()));
        ApplyAbout();
        _builtMenuBar = ShellMenus.Build(block);
        try
        {
            _menuBarMirror = new NativeMenuMirror(_builtMenuBar, bar.Menus, _platform.KeyBindings, bar.ApplicationItems);
            if (_platform.MenusInWindows != WindowMenuStyle.None) _windowMenuBar.Value = _menuBarModel;
        }
        catch
        {
            _builtMenuBar.Dispose();
            _builtMenuBar = null;
            _menuBarModel = null;
            throw;
        }
    }

    /// <summary>
    /// Chooses the app's menu bar command whose shortcut <paramref name="e"/> is, where the platform shows no menu bar
    /// (where it does, the system chooses it): a window offers it the keys its elements left.
    /// </summary>
    internal bool PerformMenuShortcut(in KeyEvent e) =>
        e.Kind == KeyEventKind.Down && _menuBarModel is { } keys && keys.Perform(new MenuShortcut(e.Key, e.Modifiers));

    /// <summary>Takes down what the app showed outside its windows: the menu bar, the icon's badge, progress and menu, the status items.</summary>
    private void DetachShell()
    {
        _windowMenuBar.Value = null;
        _menuBarMirror?.Dispose();
        _builtMenuBar?.Dispose();
        _menuBarMirror = null;
        _builtMenuBar = null;
        _menuBarModel = null;
        Tile.Detach();
        foreach (var item in _statusItems) item.Detach();
    }

    /// <summary>
    /// Opens <paramref name="url"/> in the app the system has for it, a browser for a web address
    /// (<see cref="IPlatform.OpenUrl"/>); false when the system has nothing to open it with.
    /// </summary>
    /// <exception cref="ArgumentException">The URL is relative.</exception>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public bool OpenUrl(Uri url) => Platform.OpenUrl(url);

    /// <summary>How many times hot reload rebuilt the app (<see cref="Reload"/>).</summary>
    internal int Reloads { get; private set; }

    /// <summary>What a development tool listening to the app is told (see <see cref="IAppWatcher"/>); null while none listens.</summary>
    internal IAppWatcher? Watcher { get; set; }

    /// <summary>Where the app's named windows were last (<see cref="Window.PlacementName"/>), and the file that is kept in.</summary>
    public WindowPlacements WindowPlacements { get; }

    internal void OnWindowOpened(Window window)
    {
        _windows.Add(window);
        Watcher?.OnWindowsChanged();
    }

    internal void OnWindowClosed(Window window)
    {
        _windows.Remove(window);
        if (window.PlacementName is not null) WindowPlacements.Flush();
        Watcher?.OnWindowsChanged();
    }

    /// <summary>Takes the platform and opens the main window: override <see cref="OnStarted"/> rather than this.</summary>
    public void OnLaunched(IPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        _platform = platform;
        _fonts = new FontLibrary(new SystemFontSource(platform.Fonts));
        if (_icon is not null && !platform.HasInstalledIcon) platform.SetApplicationIcon(_icon);
        HotReload.Register(this);
        ApplyAbout();
        BuildMenuBar();
        Tile.Attach(platform);
        foreach (var item in _statusItems.ToArray()) item.Attach();
        ReadSystem(platform);
        _updates?.Attach(this, platform);
        Hid.ReadAgain();
        if (_dataTypes.Count > 0) platform.RegisterDataTypes(_dataTypes);
        OnStarted();
    }

    private readonly List<string> _dataTypes = [];

    /// <summary>
    /// Registers the app's own kinds of data, by type identifier in reverse DNS (<c>com.example.todo.reminder</c>), so
    /// drags carrying them from another app (another copy of this one, say) show them to its windows
    /// (<see cref="DragEventArgs.DataTypes"/>), as a drag the app started itself always does. Before the app launches
    /// or after.
    /// </summary>
    /// <exception cref="ArgumentException">A type isn't an app's own (<see cref="ClipboardContent.IsDataType"/>).</exception>
    public void RegisterDataTypes(params string[] types)
    {
        ArgumentNullException.ThrowIfNull(types);
        foreach (var type in types)
        {
            if (!ClipboardContent.IsDataType(type)) throw new ArgumentException($"'{type}' isn't a kind of data an app names: reverse DNS, as 'com.example.note'.", nameof(types));
        }
        foreach (var type in types)
        {
            if (!_dataTypes.Contains(type)) _dataTypes.Add(type);
        }
        _platform?.RegisterDataTypes(types);
    }

    /// <summary>
    /// Hot reload changed the code of <paramref name="types"/> (none listed: unknown): each open window made with a
    /// content block builds its content again (<see cref="Window.Reload"/>). On the UI thread. A window whose block now
    /// throws keeps what it showed, and the failure is written to the standard error, where <c>dotnet watch</c> shows
    /// it, rather than ending the app over code that is still being written.
    /// </summary>
    internal void Reload(IReadOnlyList<Type> types)
    {
        var windows = _windows.ToArray();
        var reloads = new WindowReload[windows.Length];
        for (var i = 0; i < windows.Length; i++)
        {
            reloads[i] = windows[i].Reload();
            if (reloads[i].Error is { } error)
            {
                Console.Error.WriteLine($"Cis hot reload: window \"{windows[i].Title}\" couldn't build its content again, and shows what it showed: {error}");
            }
        }
        // What the app shows outside its windows is built from blocks too.
        BuildMenuBar();
        Tile.Reload();
        foreach (var item in _statusItems) item.Reload();
        Reloads++;
        Watcher?.OnReloaded(new ReloadReport(Reloads, types, reloads));
    }

    /// <summary>The platform is ready: the default opens the window <c>createMainWindow</c> builds.</summary>
    protected virtual void OnStarted()
    {
        if (_createMainWindow is null) return;
        MainWindow = _createMainWindow(this);
        MainWindow.Open(this);
    }

    /// <inheritdoc/>
    public virtual void OnSuspended()
    {
    }

    /// <inheritdoc/>
    public virtual void OnResumed()
    {
    }

    /// <inheritdoc/>
    public virtual void OnLowMemory()
    {
    }

    /// <inheritdoc/>
    public virtual void OnExiting()
    {
    }

    /// <summary>The app is ending: <see cref="OnExiting"/>, then what it showed outside its windows comes down.</summary>
    void IApplication.OnExiting()
    {
        try
        {
            OnExiting();
        }
        finally
        {
            CloseSettings();
            // After the app's own: what it saved as it ended goes with the version it saved it with.
            _updates?.OnExiting();
            WindowPlacements.Close();
            DetachShell();
            ReleaseSleepPreventions();
            ReleaseGlobalShortcuts();
            ScreenCapture.StopAll();
            EndMedia();
            Hid.Stop();
        }
    }

    /// <summary>
    /// The user responded to one of the app's notifications (<see cref="IApplication.OnNotificationResponse"/>): the
    /// default raises <see cref="NotificationResponded"/>.
    /// </summary>
    protected virtual void OnNotificationResponse(NotificationResponse response) => NotificationResponded?.Invoke(response);

    void IApplication.OnNotificationResponse(NotificationResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        OnNotificationResponse(response);
    }

    /// <summary>
    /// The user dismissed one of the app's notifications (<see cref="IApplication.OnNotificationDismissed"/>): the default
    /// raises <see cref="NotificationDismissed"/>.
    /// </summary>
    protected virtual void OnNotificationDismissed(string notificationId) => NotificationDismissed?.Invoke(notificationId);

    void IApplication.OnNotificationDismissed(string notificationId)
    {
        ArgumentException.ThrowIfNullOrEmpty(notificationId);
        OnNotificationDismissed(notificationId);
    }

    /// <summary>
    /// The system asked the app to open <paramref name="files"/> (<see cref="IApplication.OnOpenFiles"/>): the default
    /// raises <see cref="FilesOpened"/>.
    /// </summary>
    protected virtual void OnOpenFiles(IReadOnlyList<PickedFile> files) => FilesOpened?.Invoke(files);

    void IApplication.OnOpenFiles(IReadOnlyList<PickedFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count > 0) OnOpenFiles(files);
    }

    /// <summary>
    /// The system asked the app to open <paramref name="urls"/> (<see cref="IApplication.OnOpenUrls"/>): the default
    /// raises <see cref="UrlsOpened"/>.
    /// </summary>
    protected virtual void OnOpenUrls(IReadOnlyList<Uri> urls) => UrlsOpened?.Invoke(urls);

    void IApplication.OnOpenUrls(IReadOnlyList<Uri> urls)
    {
        ArgumentNullException.ThrowIfNull(urls);
        urls = TakeSignInAnswer(urls);
        if (urls.Count > 0) OnOpenUrls(urls);
    }

    /// <summary>
    /// Another run of the app handed itself over (<see cref="IApplication.OnSecondInstance"/>): the default raises
    /// <see cref="SecondInstanceStarted"/>.
    /// </summary>
    protected virtual void OnSecondInstance(SecondInstance instance) => SecondInstanceStarted?.Invoke(instance);

    void IApplication.OnSecondInstance(SecondInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        OnSecondInstance(instance);
    }

    /// <inheritdoc/>
    public virtual void OnUnhandledException(Exception exception)
    {
    }

    /// <summary>
    /// The platform tells of the failure: development tools hear of it first (an automation server shows it with the
    /// app's console output), then <see cref="OnUnhandledException"/>.
    /// </summary>
    void IApplication.OnUnhandledException(Exception exception)
    {
        Failed?.Invoke(exception);
        OnUnhandledException(exception);
    }

    /// <summary>The app failed (see <see cref="IApplication.OnUnhandledException"/>); raised on the thread the platform tells it on.</summary>
    internal event Action<Exception>? Failed;
}
