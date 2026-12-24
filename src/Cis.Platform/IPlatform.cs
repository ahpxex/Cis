using Cis.Graphics;
using Cis.Threading;

namespace Cis.Platform;

/// <summary>
/// The application side of the platform contract, implemented by the UI layer. The platform owns the process
/// lifecycle (on mobile the operating system launches, suspends and kills apps), so it calls in; every call arrives
/// on the UI thread.
/// </summary>
/// <remarks>A platform backend's entry point creates the platform, starts its event loop and calls <see cref="OnLaunched"/>.</remarks>
public interface IApplication
{
    /// <summary>The platform is ready. Create the first view here with <see cref="IPlatform.CreateView"/>.</summary>
    void OnLaunched(IPlatform platform);

    /// <summary>
    /// The app moved to the background. On mobile it may be terminated afterwards without further notice, so persist
    /// state now; rendering stops until <see cref="OnResumed"/>.
    /// </summary>
    void OnSuspended();

    void OnResumed();

    /// <summary>The system is short of memory: release caches that can be rebuilt.</summary>
    void OnLowMemory();

    /// <summary>
    /// The app is ending as it should: its last view closed, the user chose Quit, or the system ends it (logging out,
    /// restarting, shutting down). Called once, on the UI thread, once the views have closed: the place to finish what
    /// must outlive the windows (writes still queued, a database to close), as the process may exit as soon as this
    /// returns, without the platform's entry point returning to the app's <c>Main</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Not called when the app failed (<see cref="OnUnhandledException"/> is, instead), nor when the process is killed.
    /// Posted work no longer runs from here on: work still queued for the UI dispatcher, an <c>await</c> continuation
    /// among it, or posted from here, never does. So wait here for what must be finished, on work that doesn't need the
    /// UI thread.
    /// </para>
    /// <para>
    /// What this throws is the app's failure, as from any other callback: the platform tells it through
    /// <see cref="OnUnhandledException"/> and its entry point rethrows it. On macOS a logout the system asked for is then
    /// cancelled; on Windows the session ends regardless, as it was decided before the app is told (each view's handler
    /// was asked first, as the user closing it does, and could keep the session then).
    /// </para>
    /// </remarks>
    void OnExiting();

    /// <summary>
    /// The app threw <paramref name="exception"/> into the platform (from a view's handler, a callback or timer posted to
    /// the UI dispatcher, or a render thread), so it stops: whatever threw may have left the app's state half changed,
    /// so nothing of the app runs on as if it hadn't.
    /// </summary>
    /// <remarks>
    /// <para>
    /// From the moment of the failure the platform calls nothing of the app but this and
    /// <see cref="IViewHandler.OnClosed"/>, records the exception in the system log, and stops its event loop. Then it
    /// calls this, once, on the UI thread, with the first exception if several were thrown, and closes the views still
    /// open (each handler gets <see cref="IViewHandler.OnClosed"/>; a view whose <see cref="IViewHandler.OnClosed"/>
    /// threw the first exception is closed already). The platform's entry point then rethrows the exception, with its
    /// stack trace, once the views' render threads have stopped.
    /// </para>
    /// <para>
    /// Save what can be saved here, or report the failure. The event loop has stopped: work posted to the UI dispatcher
    /// (an <c>await</c> continuation among it) no longer runs. What this throws is recorded in the system log; the
    /// failure stays the first exception.
    /// </para>
    /// <para>
    /// A posted callback's exception can be handled before it gets here, with
    /// <see cref="Cis.Threading.Dispatcher.UnhandledException"/>. Exceptions on the app's own threads never reach the
    /// platform: they end the process as .NET ends it (see <see cref="AppDomain.UnhandledException"/>). A backend whose
    /// caller runs the event loop itself (the headless one) never calls this: the exception reaches that caller.
    /// </para>
    /// </remarks>
    void OnUnhandledException(Exception exception);

    /// <summary>
    /// The user responded to one of the app's notifications (<see cref="IPlatform.Notifications"/>): pressed it or one of
    /// its buttons. On the UI thread, after <see cref="OnLaunched"/>: a response that launched the app (the user pressed
    /// a notification of a run that had ended) comes once it has launched. On macOS the system brings the app forward.
    /// </summary>
    void OnNotificationResponse(NotificationResponse response);

    /// <summary>
    /// The user dismissed the app's notification <paramref name="notificationId"/> without responding to it: closed it, or
    /// cleared it from the system's list. On the UI thread, after <see cref="OnLaunched"/>. Its banner going by itself, or the
    /// app removing or replacing it, isn't told.
    /// </summary>
    /// <remarks>
    /// Told on macOS; on Windows, for a notification this run posted to show at once, when its banner is closed (not when it
    /// is cleared from the notification center later); on Linux by the desktop's notification server, not in a sandbox. So
    /// treat it as a hint (not to remind again soon), never as the only way something ends.
    /// </remarks>
    void OnNotificationDismissed(string notificationId);

    /// <summary>
    /// The system asked the app to open <paramref name="files"/>: on macOS, the user opened documents of a type the app
    /// declares (double-clicked them in the Finder, chose the app in Open With) or dropped them on its Dock icon; on
    /// Windows, the same in Explorer, which starts a run of the app for each file (with a single instance, that run hands
    /// it over to this one). On the UI thread, after <see cref="OnLaunched"/>: files that launched the app come once it
    /// has launched, in the order the system gave them. Never empty.
    /// </summary>
    /// <remarks>
    /// The arguments the process was started with are the app's own to read: none of them comes here (on Windows, a run
    /// the system started has none of the app's).
    /// </remarks>
    void OnOpenFiles(IReadOnlyList<PickedFile> files);

    /// <summary>
    /// The system asked the app to open <paramref name="urls"/>, links of a scheme the app declares
    /// (<see cref="IPlatform.UrlSchemes"/>): another app or a web page opened <c>myapp://...</c>. On the UI thread,
    /// after <see cref="OnLaunched"/>: URLs that launched the app come once it has launched, in the order the system
    /// gave them. Each is absolute and none is a file's: files asked for with them come to <see cref="OnOpenFiles"/>,
    /// first. Never empty.
    /// </summary>
    /// <remarks>
    /// Anyone can write a link to the app: read what is in it as untrusted input, and ask the user before doing what
    /// they would not want done for them.
    /// </remarks>
    void OnOpenUrls(IReadOnlyList<Uri> urls);

    /// <summary>
    /// Another run of the app started while this one runs and handed over what it was started with, then quit: an app
    /// that runs one instance at a time (on the desktop, <c>DesktopOptions.SingleInstance</c>), started again from a
    /// shell, a script, or a second copy the system opened. On the UI thread, after <see cref="OnLaunched"/>: runs that
    /// started meanwhile come once it has launched, in the order they did. The other run gave this one's process the
    /// chance to come to the front; the app shows what the user asked for (the files among the arguments), or its
    /// window.
    /// </summary>
    /// <remarks>
    /// Any process of the user's can hand a run over: read the arguments as untrusted input, as from a command line.
    /// Files and links the system itself opens with the app go to <see cref="OnOpenFiles"/> and
    /// <see cref="OnOpenUrls"/> of the run that has them, as ever; on Windows, where the system starts a run of the app
    /// for each link, that run hands the link over to this one's <see cref="OnOpenUrls"/>, not here.
    /// </remarks>
    void OnSecondInstance(SecondInstance instance);

    /// <summary>
    /// The system told the app something that changed: screens, colors, whether the app is in front, sleep, the session's
    /// lock, power. On the UI thread, after <see cref="OnLaunched"/>; what it is now is read from <see cref="IPlatform"/>
    /// (<see cref="IPlatform.Screens"/>, <see cref="IPlatform.Power"/>...). A platform tells only what it knows of.
    /// </summary>
    void OnSystemEvent(SystemEvent e);
}

/// <summary>Services of the running platform backend.</summary>
public interface IPlatform
{
    /// <summary>
    /// Whether the app can have several views at once (desktop windows). When false (phones), the first view fills
    /// the app's screen and creating another throws <see cref="NotSupportedException"/>.
    /// </summary>
    bool SupportsMultipleViews { get; }

    /// <summary>
    /// Creates a view: a window on desktop, the app's screen on mobile. The handler receives the view's events on the
    /// UI thread until <see cref="IViewHandler.OnClosed"/>.
    /// </summary>
    /// <remarks>
    /// The handler is not called during this method: the view's initial metrics are in <see cref="IPlatformView.Metrics"/>,
    /// and the view requests its first frame itself, so the first <see cref="IViewHandler.OnFrame"/> follows without a
    /// call to <see cref="IPlatformView.RequestFrame"/>.
    /// </remarks>
    IPlatformView CreateView(ViewOptions options, IViewHandler handler);

    IClipboard Clipboard { get; }

    /// <summary>
    /// The primary selection, where the system has one (Linux desktops, after X11): what the user last selected, in
    /// any app, which a press of the middle button pastes where it is pressed; null on systems without one (macOS,
    /// Windows), where selecting and the middle button do neither. A clipboard of its own, apart from
    /// <see cref="Clipboard"/>: selecting puts nothing on the clipboard, and copying selects nothing. Text boxes set it
    /// to their selection's text as the user selects (never a password's), as GTK's and Qt's do.
    /// </summary>
    /// <remarks>
    /// As with the clipboard, systems take a new primary selection only as the user works in the app (with a recent
    /// input event's serial on Wayland), and tell it only to the app with the keyboard.
    /// </remarks>
    IClipboard? PrimarySelection { get; }

    /// <summary>The fonts installed on the system; usable from any thread.</summary>
    ISystemFonts Fonts { get; }

    /// <summary>
    /// Whose conventions keys follow here: the modifier that makes app shortcuts
    /// (<see cref="KeyBindingStyleExtensions.ShortcutModifier"/>), and how keys edit text.
    /// </summary>
    KeyBindingStyle KeyBindings { get; }

    /// <summary>
    /// What the system and the places in it are called here, for what the app writes to the user about them: its file
    /// manager's “Show in Finder”, “this Mac” (see <see cref="Cis.Platform.SystemNames"/>).
    /// </summary>
    SystemNames SystemNames { get; }

    /// <summary>
    /// The UI thread's work queue: post work to it from any thread, and run timers on it
    /// (<see cref="Dispatcher.PostDelayed"/>, <see cref="Dispatcher.StartTimer"/>). On a test platform its timers run on
    /// the platform's clock.
    /// </summary>
    /// <exception cref="InvalidOperationException">The platform isn't running (its event loop hasn't started).</exception>
    Dispatcher Dispatcher { get; }

    /// <summary>
    /// Whether the app was installed with an icon of its own, which the system draws as it draws every installed app's
    /// (on macOS 26, with a glass edge): on macOS, a bundle whose Info.plist names one (<c>CFBundleIconFile</c> or
    /// <c>CFBundleIconName</c>). False for an app run outside a bundle (<c>dotnet run</c>, a bare executable).
    /// </summary>
    bool HasInstalledIcon { get; }

    /// <summary>
    /// Sets the picture shown for the app while it runs, where the system shows one: the Dock and the app switcher on
    /// macOS, the taskbar and the windows' corners on desktops that put it there. Null goes back to the picture the
    /// app was installed with, or the system's default for an app without one. Platforms that show only the
    /// installed picture (phones) ignore it. Called on the UI thread.
    /// </summary>
    /// <param name="icon">
    /// A square picture, drawn as it is to be shown: the system doesn't round its corners or add a shadow. Large
    /// (512 or 1024 pixels on a side) so that it stays sharp where it is shown big; the system scales it down.
    /// </param>
    void SetApplicationIcon(Bitmap? icon);

    /// <summary>
    /// Opens <paramref name="url"/> in the app the system has for it: a browser for <c>https</c>, the mail app for
    /// <c>mailto</c>. Returns once the system has it, not once it is open; false when the system has nothing to open it
    /// with, without the system putting up a message of its own about it (whether the user is told is the app's to
    /// decide). Called on the UI thread.
    /// </summary>
    /// <param name="url">
    /// An absolute URL. What it opens is the app's to decide: one taken from a document or a server can name any scheme
    /// the system handles, files and other apps included.
    /// </param>
    /// <exception cref="ArgumentException">The URL is relative.</exception>
    bool OpenUrl(Uri url);

    /// <summary>
    /// The menus along the top of the screen while the app is in front; null where the platform has no such bar: phones,
    /// and where the app's menu bar belongs in its windows (<see cref="MenusInWindows"/>).
    /// </summary>
    INativeMenuBar? MenuBar { get; }

    /// <summary>
    /// How the app's menu bar shows in each of its windows, drawn by the app: a row of titles (Windows) or one button in
    /// the title bar (Linux). The platform draws none itself then (<see cref="MenuBar"/> is null), and its own keys for one
    /// (Alt and F10, which on Windows would open the window's system menu otherwise) reach the views' handlers.
    /// <see cref="WindowMenuStyle.None"/> where the system shows the menu bar (macOS) and where there is none (phones).
    /// </summary>
    WindowMenuStyle MenusInWindows { get; }

    /// <summary>The app's icon where the system shows the running app (the Dock on macOS), and what it shows on it; null where there is none.</summary>
    IAppTile? AppTile { get; }

    /// <summary>
    /// The notifications the app posts; null where the app can't post any: on macOS, outside an app bundle with a
    /// bundle identifier (<c>dotnet run</c>, a bare executable), which the system's notification center requires.
    /// </summary>
    INotifications? Notifications { get; }

    /// <summary>The system's store of the user's secrets (the keychain on macOS); null where there is none.</summary>
    ISecretStore? Secrets { get; }

    /// <summary>
    /// Whether views can have windows shown over them that reach past their edges (<see cref="WindowKind.Popup"/>):
    /// desktop platforms whose windows can be owned and see-through. False where views are screens (a phone), and where
    /// the platform can't; creating one there throws <see cref="NotSupportedException"/>.
    /// </summary>
    bool SupportsPopupWindows { get; }

    /// <summary>
    /// Whether the system places popup windows itself (Wayland's compositors, which tell no window where it or the
    /// screens are): an app doesn't move or size one (<see cref="IPlatformView.TryMove"/>,
    /// <see cref="IPlatformView.TryResize"/> return false for it), it asks for it beside a rectangle of its parent
    /// (<see cref="IPlatformView.TryPlacePopup"/>), and the system puts it there, flipped, slid or made smaller to stay on
    /// the screen as the request allows, and says where (<see cref="IViewHandler.OnPopupPlaced"/>). False where the app
    /// places them on the desktop itself (macOS, Windows), and where there are no popup windows.
    /// </summary>
    bool PlacesPopupWindows { get; }

    /// <summary>
    /// Whether the system shows a desktop window's file and its unsaved changes with the window
    /// (<see cref="IPlatformView.TrySetRepresentedFile"/>, <see cref="IPlatformView.TrySetDocumentEdited"/>): on macOS, in
    /// its title bar. Where it doesn't (Windows, whose apps mark them in their own titles), those return false, and an app
    /// that wants them seen shows them itself.
    /// </summary>
    bool ShowsWindowDocuments { get; }

    /// <summary>
    /// Whether desktop windows can be the tabs of one window (<see cref="IPlatformView.TryAddTab"/>): on macOS. Where they
    /// can't, each stays a window of its own.
    /// </summary>
    bool SupportsWindowTabs { get; }

    /// <summary>Whether the platform has a bar the app can keep items in (<see cref="CreateStatusItem"/>).</summary>
    bool SupportsStatusItems { get; }

    /// <summary>
    /// Puts an item in the system's bar (on macOS, at the right of the menu bar), empty until the app sets what it
    /// shows; disposing it takes it out.
    /// </summary>
    /// <param name="pressed">
    /// What pressing it calls, on the UI thread, while its menu is empty or for a press that doesn't open it
    /// (<see cref="IStatusItem.MenuOpensOn"/>).
    /// </param>
    /// <param name="dragged">
    /// Told of a drag over it, its leaving and its drop, as <see cref="IViewHandler.OnDrag"/> is, positions being in the
    /// item, where the platform takes drops there (<see cref="IStatusItem.TakesDrops"/>); null for an item that takes none.
    /// </param>
    /// <exception cref="NotSupportedException">The platform has no such bar (<see cref="SupportsStatusItems"/>).</exception>
    IStatusItem CreateStatusItem(Action<StatusItemPress>? pressed, Func<DragEvent, DropEffects>? dragged = null);

    /// <summary>
    /// The screens the desktop is shown on, the main one first; changes are told through
    /// <see cref="IApplication.OnSystemEvent"/> (<see cref="SystemEvent.ScreensChanged"/>). A phone has the one.
    /// </summary>
    IReadOnlyList<Screen> Screens { get; }

    /// <summary>
    /// Where the mouse pointer is on the desktop now, in logical units from the main screen's top-left corner, wherever
    /// it is (over another app too); null where there is no pointer (a phone).
    /// </summary>
    Point? PointerPosition { get; }

    /// <summary>
    /// The colors the user chose for the system, as they show in <paramref name="scheme"/> (they differ between light
    /// and dark); null where the system has none for apps to follow. Changes are told through
    /// <see cref="IApplication.OnSystemEvent"/> (<see cref="SystemEvent.ColorsChanged"/>).
    /// </summary>
    SystemColors? GetSystemColors(ColorScheme scheme);

    /// <summary>
    /// The user's settings of how input behaves: the caret's blink, the drag threshold, the delays of tooltips and
    /// submenus, the repeat of a held key or button, and whether access keys are always underlined. Changes are told
    /// through <see cref="IApplication.OnSystemEvent"/> (<see cref="SystemEvent.InputSettingsChanged"/>). What a
    /// platform has no setting of is <see cref="InputSettings.Default"/>'s; each platform says what it reads.
    /// </summary>
    InputSettings InputSettings { get; }

    /// <summary>Whether the app is the active one, in front, taking the keyboard.</summary>
    bool IsActive { get; }

    /// <summary>
    /// Whether the user's session is locked, or switched away from: the user can't see or use the app. Changes are told
    /// through <see cref="IApplication.OnSystemEvent"/>.
    /// </summary>
    bool IsSessionLocked { get; }

    /// <summary>
    /// What powers the computer and how charged its battery is; changes are told through
    /// <see cref="IApplication.OnSystemEvent"/> (<see cref="SystemEvent.PowerChanged"/>).
    /// </summary>
    PowerState Power { get; }

    /// <summary>
    /// How long ago the user last used the keyboard, the mouse or another input device, in any app: what a chat app
    /// shows them as away by, or a time tracker stops by. Read when needed (from a timer); null where the platform
    /// doesn't say. Linux's desktops only tell when the user stops and starts, so the first reading there starts the
    /// watching and may be null, and later ones are up to a second short.
    /// </summary>
    TimeSpan? IdleTime { get; }

    /// <summary>How hot the computer is; <see cref="ThermalState.Unknown"/> where the platform doesn't say. Told as it changes (<see cref="SystemEvent.ThermalStateChanged"/>).</summary>
    ThermalState ThermalState { get; }

    /// <summary>
    /// Whether the system saves power now, at the price of speed (Low Power Mode on macOS, the energy saver on Windows,
    /// the power saver profile on Linux's desktops): the app does without what isn't needed too. False where the platform
    /// doesn't say. Told as it changes (<see cref="SystemEvent.LowPowerModeChanged"/>).
    /// </summary>
    bool IsLowPowerMode { get; }

    /// <summary>
    /// The languages the user reads, the one they like best first, as language tags (<c>zh-Hans-CN</c>, <c>en-GB</c>):
    /// for choosing which of the app's languages to show, or which of a document's. Read from the system each time;
    /// empty where it doesn't say. The languages of the app's own menus are the system's to choose.
    /// </summary>
    IReadOnlyList<string> PreferredLanguages { get; }

    /// <summary>
    /// Where this app keeps its files for this user, by the platform's conventions (inside its own container when it is
    /// sandboxed). The folders are the app's to make.
    /// </summary>
    AppFolders Folders { get; }

    /// <summary>
    /// Has the app opened again once this process ended, with <paramref name="arguments"/>: a helper outside the app waits
    /// for that, so the new process never meets the old one (its files, its single instance). Nothing ends here:
    /// <see cref="Quit"/> does, and if the app stays after all, the result's <see cref="IRelaunch.Cancel"/> takes it back.
    /// </summary>
    /// <param name="arguments">What the new process is given as its arguments.</param>
    /// <returns>What takes it back; null where an app can't be opened again (a phone, a sandbox without a helper).</returns>
    /// <exception cref="ArgumentException">An argument can't be passed on: it holds a null character (or on Windows, a line break).</exception>
    /// <exception cref="InvalidOperationException">The helper can't be started.</exception>
    IRelaunch? RelaunchAfterExit(IReadOnlyList<string> arguments);

    /// <summary>
    /// Keeps the computer, or its screens too, from going to sleep for want of the user while the app works on, until
    /// the result is disposed (or the app ends). The user can still put it to sleep, closing the lid or with the menu.
    /// </summary>
    /// <param name="what">The computer only, or its screens too.</param>
    /// <param name="reason">What the app is doing, which the system shows to the user who asks why it stays awake.</param>
    /// <returns>What keeps it awake; null where the platform can't (a phone keeps its screen on by other means).</returns>
    IDisposable? PreventSleep(SleepPrevention what, string reason);

    /// <summary>Plays the system's alert sound, the user's choice of it: for a refusal with nothing to show.</summary>
    void Beep();

    /// <summary>
    /// Registers the app's own kinds of data (<see cref="ClipboardContent.Data"/>) that its views take dropped on them,
    /// from other apps and other copies of this one; adds to those registered before. A drag that carries only kinds
    /// not registered doesn't come to the views (one started in this app does, whatever it carries).
    /// </summary>
    /// <exception cref="ArgumentException">A type isn't an app's own (<see cref="ClipboardContent.IsDataType"/>).</exception>
    void RegisterDataTypes(IReadOnlyList<string> types);

    /// <summary>How the app shows itself: in the Dock and app switcher, or not (<see cref="TrySetActivationPolicy"/>).</summary>
    ActivationPolicy ActivationPolicy { get; }

    /// <summary>
    /// Has the app shown as an ordinary app, as one of the menu bar's right, or not at all (see <see cref="ActivationPolicy"/>).
    /// </summary>
    /// <returns>False where apps can't change it (a phone, or a platform without a Dock).</returns>
    bool TrySetActivationPolicy(ActivationPolicy policy);

    /// <summary>Whether the app is hidden (<see cref="TryHide"/>), its windows off screen.</summary>
    bool IsHidden { get; }

    /// <summary>
    /// Hides the app, all its windows, as the user does (on macOS, Command-H), or shows them again. Told through
    /// <see cref="IApplication.OnSystemEvent"/> (<see cref="SystemEvent.Hidden"/>, <see cref="SystemEvent.Unhidden"/>).
    /// </summary>
    /// <returns>False where apps can't be hidden (a phone).</returns>
    bool TryHide(bool hidden);

    /// <summary>
    /// Asks for the app to become the active one, in front with its windows. While the user works in another app the
    /// system may keep that one in front (macOS 14 and later decides). <see cref="IPlatformView.TryActivate"/> brings a
    /// window forward with it.
    /// </summary>
    /// <returns>False where an app can't ask (a phone).</returns>
    bool TryActivate();

    /// <summary>
    /// Whether the app ends once its last view closed (true at first), as an app of windows does. False keeps it
    /// running without any, for an app of the menu bar's right (a status item) or one that opens a window again when the
    /// user asks for it (<see cref="SystemEvent.Reopened"/>); it then ends with <see cref="Quit"/>, the user's Quit or
    /// the system's ending it. Set to true while no view is open, the app ends.
    /// </summary>
    bool QuitsWithLastView { get; set; }

    /// <summary>
    /// Ends the app as the user choosing Quit does: every view is asked whether it may close; if all agree they close and
    /// the app ends (<see cref="IApplication.OnExiting"/>), once the call returned.
    /// </summary>
    /// <returns>Whether the app is ending: false if a view refused to close, which leaves every view open.</returns>
    bool Quit();

    /// <summary>
    /// Shows the file or folder at <paramref name="path"/> in the system's file manager (the Finder on macOS, Explorer on
    /// Windows), selected in the folder that holds it, the file manager brought forward. Called on the UI thread.
    /// </summary>
    /// <param name="path">The full path of a file or folder.</param>
    /// <returns>False when there is nothing at the path, or no file manager to show it in (a phone).</returns>
    bool RevealFile(string path);

    /// <summary>
    /// Opens the file at <paramref name="path"/> with the app the system has for its type, as a double-click on it in
    /// the file manager does: returns once the system has it, not once it is open. Called on the UI thread.
    /// </summary>
    /// <param name="path">
    /// The full path of a file or folder (a folder opens in the file manager). An app, a script or an installer named
    /// opens or runs as from the file manager: what is opened is the app's to decide.
    /// </param>
    /// <returns>False when there is nothing at the path or nothing to open it with, without the system saying so itself.</returns>
    bool OpenFile(string path);

    /// <summary>The icons, thumbnails and previews the system shows files by.</summary>
    IFileImages FileImages { get; }

    /// <summary>Which apps the system opens files and links with, and making this app the one that does.</summary>
    IDefaultApps DefaultApps { get; }

    /// <summary>
    /// The computer's printers, and printing on one without the system's dialog; null where an app can't (in a sandbox on
    /// Linux, where the desktop's dialog is the only way, or without the printing system). Called on the UI thread.
    /// </summary>
    IPrinters? Printers { get; }

    /// <summary>
    /// Moves the file or folder at <paramref name="path"/> into the trash (the Recycle Bin on Windows), from where the
    /// user can put it back, renamed there if the trash holds one of the same name. The move happens off the UI thread;
    /// the task completes in work posted to the UI dispatcher.
    /// </summary>
    /// <param name="path">The full path of a file or folder.</param>
    /// <returns>Where the item is in the trash now: null where the platform doesn't say (and a phone, which has none, deletes it).</returns>
    /// <exception cref="FileNotFoundException">(Through the task.) There is nothing at the path.</exception>
    /// <exception cref="IOException">(Through the task.) The system couldn't move it: the item stays where it was.</exception>
    Task<string?> MoveToTrashAsync(string path);

    /// <summary>
    /// The documents the user opened with the app lately, which the system lists for it (on macOS, in its Dock menu and
    /// at the top of Finder's Recent; on Windows, the jump list): null where there is no such list, or the app can't
    /// keep one (on macOS, outside an app bundle that declares the documents it opens).
    /// </summary>
    IRecentDocuments? RecentDocuments { get; }

    /// <summary>
    /// The URL schemes the system sends the app links of (<see cref="IApplication.OnOpenUrls"/>), in lower case: on
    /// macOS, those its bundle declares (<c>CFBundleURLTypes</c>, which <c>Cis.targets</c> writes from the app's
    /// <c>CisUrlScheme</c> items); on Windows, those of the same items whose key among the user's classes runs the app's
    /// executable (the app points them at itself as it starts, and leaves one another program holds alone). Empty where
    /// the app declares none, or runs outside its bundle or by the <c>dotnet</c> host (the system then sends it none).
    /// </summary>
    IReadOnlyList<string> UrlSchemes { get; }

    /// <summary>
    /// Shortcuts the app hears pressed while another app is in front too; null where the platform has none (a phone).
    /// Those the app holds are given up as its run ends.
    /// </summary>
    IGlobalShortcuts? GlobalShortcuts { get; }

    /// <summary>
    /// Whether the system opens the app as the user logs in; null where the app can't ask: on macOS, outside an app
    /// bundle (<c>dotnet run</c>, a bare executable), which the system's login items are made of.
    /// </summary>
    ILaunchAtLogin? LaunchAtLogin { get; }

    /// <summary>Lasting access to files and folders the user chose, kept as bookmarks; null where the platform has none.</summary>
    IFileBookmarks? FileBookmarks { get; }

    /// <summary>The system's spell checker; null where the platform has none.</summary>
    ISpellChecker? SpellChecker { get; }

    /// <summary>The permissions the user grants the app (camera, microphone, screen recording, accessibility, location); null where the platform asks none.</summary>
    IPermissions? Permissions { get; }

    /// <summary>
    /// Where the device is, if the user lets the app know; null where the platform has no way to say. A computer without
    /// a satellite receiver goes by the networks around it.
    /// </summary>
    ILocationService? Location { get; }

    /// <summary>Asking the user to authenticate (Touch ID or the device's password); null where the platform can't.</summary>
    IUserAuthentication? UserAuthentication { get; }

    /// <summary>Playing audio and video, recording the microphone and showing the cameras; null where the platform has no media frameworks.</summary>
    IMedia? Media { get; }

    /// <summary>What the app plays as the system shows it, and its media keys and controls; null where there are none.</summary>
    INowPlaying? NowPlaying { get; }

    /// <summary>The system reading text aloud; null where it can't (no speech service).</summary>
    ISpeech? Speech { get; }

    /// <summary>The gamepads connected; null where the platform reads none.</summary>
    IGamepads? Gamepads { get; }

    /// <summary>The human interface devices connected to the computer that the app speaks to itself; null where the platform gives apps none.</summary>
    IHidDevices? Hid { get; }

    /// <summary>
    /// What puts a newer version of the running app in its place and opens it again (automatic updates); null where the
    /// app can't update itself: on macOS, outside an app bundle (<c>dotnet run</c>, a bare executable), whose code is
    /// the bundle's. An app that can't be replaced where it is (opened from a disk image, a folder the user can't
    /// change) still has one, which says why (<see cref="IUpdateInstaller.Refusal"/>).
    /// </summary>
    IUpdateInstaller? Updates { get; }

    /// <summary>
    /// Capturing what the screens show: images of displays and windows, and recordings whose frames come to the app;
    /// null where the platform can't (on macOS before 14). Needs the user's permission
    /// (<see cref="PermissionKind.ScreenRecording"/>), which it never asks for itself.
    /// </summary>
    IScreenCapture? ScreenCapture { get; }

    /// <summary>
    /// Web pages inside the app's windows, by the system's browser engine; null where the system has none that shows in
    /// an app's window (Linux: see <see cref="IWebViews"/>).
    /// </summary>
    IWebViews? WebViews { get; }

    /// <summary>The system's sign-in with a web service in the user's browser; null where the app does it itself (Windows, Linux).</summary>
    IBrowserSignIn? BrowserSignIn { get; }

    /// <summary>
    /// Whether the system has a message box for apps (<see cref="ShowAlertAsync"/> and
    /// <see cref="IPlatformView.ShowAlertAsync"/>). Where it hasn't, the UI draws its alert itself, in the window: Linux's
    /// desktops offer an app none (no portal and no D-Bus service shows one, and GTK's and Qt's are drawn by each app
    /// in its own windows, as the app's is then).
    /// </summary>
    bool HasAlerts { get; }

    /// <summary>
    /// Asks the user with the system's message box, of the app rather than a window: in front of every window, the app
    /// taking no other input until it is answered. For a question about one window's content, use the view's
    /// (<see cref="IPlatformView.ShowAlertAsync"/>). The task completes in work posted to the UI dispatcher.
    /// </summary>
    /// <exception cref="ArgumentException">The options aren't an alert (<see cref="AlertOptions.Validate"/>).</exception>
    /// <exception cref="NotSupportedException">The system has no message box (<see cref="HasAlerts"/> is false).</exception>
    Task<AlertResult> ShowAlertAsync(AlertOptions options);

    /// <summary>
    /// The system's color panel; null where there is none (Windows, Linux, a phone), where Cis.UI draws the app's own.
    /// </summary>
    IColorPanel? ColorPanel { get; }

    /// <summary>The system's font panel; null where there is none (Windows, Linux, a phone), where Cis.UI draws the app's own.</summary>
    IFontPanel? FontPanel { get; }

    /// <summary>
    /// The system's window telling of the app; null where there is none (Windows, Linux, a phone), where Cis.UI draws the
    /// app's own.
    /// </summary>
    IAboutPanel? AboutPanel { get; }

    /// <summary>The app as the system knows it: its name, and its version and identifier where it has them.</summary>
    AppIdentity Identity { get; }
}

/// <summary>
/// The documents the user opened with the app lately (<see cref="IPlatform.RecentDocuments"/>), kept by the system
/// across the app's runs, the latest first. Choosing one where the system lists it opens it with the app as files
/// from outside are (<see cref="IApplication.OnOpenFiles"/>). Called on the UI thread.
/// </summary>
public interface IRecentDocuments
{
    /// <summary>The full paths of the documents, the latest first, as many as the system keeps (<see cref="Capacity"/>).</summary>
    IReadOnlyList<string> Paths { get; }

    /// <summary>How many the system keeps: the user's choice on macOS (General settings), at least one.</summary>
    int Capacity { get; }

    /// <summary>
    /// Puts the document at <paramref name="path"/> first: the user opened or saved it. One already listed moves up; the
    /// oldest falls off past <see cref="Capacity"/>.
    /// </summary>
    /// <param name="path">The full path of a file or folder that exists.</param>
    /// <exception cref="ArgumentException">The path is not a full path.</exception>
    void Add(string path);

    /// <summary>Empties the list, as the user does with Clear Menu.</summary>
    void Clear();
}

/// <summary>Initial settings of a view. Desktop backends apply them to the window; mobile backends ignore them.</summary>
public sealed record ViewOptions
{
    public string Title { get; init; } = "";

    /// <summary>Initial content size in logical units.</summary>
    public Size Size { get; init; } = new(800, 600);

    /// <summary>
    /// The smallest content size a desktop window takes, in logical units, as <see cref="IPlatformView.TrySetMinSize"/>
    /// sets it later: it opens at least this large. Zero across a side for no minimum there.
    /// </summary>
    public Size MinSize { get; init; }

    /// <summary>
    /// Where a desktop window opens and whether in full screen, as the app kept it from
    /// <see cref="IPlatformView.Placement"/>: its bounds' size takes the place of <see cref="Size"/> (kept to
    /// <see cref="MinSize"/>). Bounds on no screen now (a display since unplugged, or moved) open the window centered on
    /// the main screen instead, at that size. Null, as at first, to open it centered there. Ignored where views have no
    /// place (a phone's app screen).
    /// </summary>
    public WindowPlacement? Placement { get; init; }

    /// <summary>How a desktop window's title bar looks; ignored where views have none (a phone's app screen).</summary>
    public TitleBarStyle TitleBar { get; init; }

    /// <summary>
    /// The appearance the system draws its own parts of the view in from the start, as <see cref="IPlatformView.SetAppearance"/>
    /// sets it later: null for the user's setting.
    /// </summary>
    public ColorScheme? Appearance { get; init; }

    /// <summary>
    /// The largest content size a desktop window takes, in logical units, as <see cref="IPlatformView.TrySetMaxSize"/>
    /// sets it later: it opens at most this large. Infinite across a side, as at first, for no maximum there.
    /// </summary>
    public Size MaxSize { get; init; } = new(float.PositiveInfinity, float.PositiveInfinity);

    /// <summary>
    /// What the user may do with a desktop window from the start, as <see cref="IPlatformView.TrySetAbilities"/> sets it
    /// later: all of it at first.
    /// </summary>
    public WindowAbilities Abilities { get; init; } = WindowAbilities.All;

    /// <summary>
    /// Whether a desktop window opens hidden, shown later with <see cref="IPlatformView.TrySetHidden"/> or
    /// <see cref="IPlatformView.TryActivate"/>: for one whose content isn't ready to show yet, so that it never shows
    /// empty. Its first frame is produced as it is shown, before it appears.
    /// </summary>
    public bool Hidden { get; init; }

    /// <summary>
    /// The group of windows a desktop window may be shown as a tab of: windows of the same group can be merged into
    /// one window with a tab each (by the user, by <see cref="IPlatformView.TryAddTab"/>, or as it opens when
    /// <see cref="OpensAsTab"/> or the user's settings ask for it). Null, as at first, for a window never shown as a
    /// tab. Ignored where windows have no tabs of the system's own (only macOS has them).
    /// </summary>
    public string? TabGroup { get; init; }

    /// <summary>
    /// Whether a window of a <see cref="TabGroup"/> opens as a tab of the group's frontmost window, whatever the user's
    /// setting for tabs; otherwise, as at first, it does only when the user's setting says so (on macOS, Prefer tabs
    /// when opening documents).
    /// </summary>
    public bool OpensAsTab { get; init; }

    /// <summary>
    /// What kind of desktop window it is: a standard window of the app (as at first), or a panel, which floats and never
    /// becomes the app's main window (<see cref="WindowKind"/>). Ignored where views are screens (a phone).
    /// </summary>
    public WindowKind Kind { get; init; }

    /// <summary>
    /// The view this desktop window belongs to (a palette of a document's window, a floating tool of the main window), as
    /// the system's child windows do: it stays above its owner, moves with it, hides and minimizes with it, and closes
    /// before it does (its handler told <see cref="IViewHandler.OnClosed"/> as for any close, without being asked).
    /// Null, as at first, for a window of its own. Ignored where views are screens. On Linux the toplevel is the owner's
    /// child (<c>xdg_toplevel.set_parent</c>): the compositor keeps it above the owner and moves it where it does (clients
    /// can't place windows on Wayland).
    /// </summary>
    /// <remarks>The owner is a view of the same platform, open; a window of another kind may own or be owned.</remarks>
    public IPlatformView? Owner { get; init; }

    /// <summary>
    /// Whether a desktop window has no frame of the system's at all: no title bar or buttons, no edge, no rounded corners
    /// and no shadow: the window is the view's rectangle, and what it shows is what the view draws (with
    /// <see cref="Transparent"/>, any shape, its shadow the app's to draw inside it). It moves where the handler says
    /// (<see cref="IViewHandler.HitTestWindow"/>, asked of every press), and is resized by its edges only if
    /// <see cref="Abilities"/> allows it; it can't be minimized, maximized or put in full screen (by the user, and the
    /// view's <c>TrySet...</c> methods for them return false), nor shown as a tab. Ignored where views are screens.
    /// </summary>
    public bool Borderless { get; init; }

    /// <summary>
    /// Whether what is behind a desktop window shows through where the view draws nothing (transparent pixels) or draws
    /// translucently, the view's pixels composited over the desktop by their alpha. The platform may not be able to
    /// (<see cref="IPlatformView.IsTransparent"/> says whether it is). Ignored where views are screens.
    /// </summary>
    public bool Transparent { get; init; }

    /// <summary>
    /// A material of the system's under the view (frosted glass: what is behind the window, blurred and tinted), seen
    /// where the view draws nothing or draws translucently; <see cref="WindowBackdrop.None"/>, as at first, for none.
    /// The platform may not have it (<see cref="IPlatformView.Backdrop"/> says what it shows), and shows it only while
    /// the user hasn't asked for less transparency, a solid color then. Ignored where views are screens.
    /// </summary>
    public WindowBackdrop Backdrop { get; init; }

    /// <summary>
    /// Whether the pointer passes through the desktop window to whatever is under it (another of the app's windows,
    /// another app's, the desktop), as through a tooltip: the view gets no pointer, scroll or drag events. False, as at
    /// first, for a window that takes them. Ignored where views are screens.
    /// </summary>
    public bool IgnoresPointer { get; init; }
}

/// <summary>What kind of desktop window a view is (<see cref="ViewOptions.Kind"/>).</summary>
public enum WindowKind : byte
{
    /// <summary>
    /// A window of the app: in its Window menu and the system's window switching, it can become the main window, and
    /// the app ends once the last of these closes (<see cref="IPlatform.QuitsWithLastView"/>).
    /// </summary>
    Standard,

    /// <summary>
    /// A tool panel of the app (an inspector, a palette): it floats above the app's standard windows, hides while the
    /// app is in the background and comes back with it, and is never the main window. It doesn't keep the app running:
    /// the app ends as its last standard window closes, closing the panel. On macOS an <c>NSPanel</c> with the utility
    /// style; on Windows an owned tool window; on Linux a toplevel that is its owner's child, which stays while the app
    /// is in the background (showing it again would map a new toplevel, which Wayland compositors give the keyboard).
    /// </summary>
    Utility,

    /// <summary>
    /// A panel over whatever app the user works in (a quick entry, a launcher, a palette): a press on it doesn't bring
    /// the app forward or the app's other windows with it, it floats above other apps' windows (in front of one in full
    /// screen too) and stays while the app is in the background, and it takes the keyboard while it is in front without
    /// making the app active. Never the main window, and it doesn't keep the app running. On macOS a non-activating
    /// <c>NSPanel</c>; on Windows a topmost window that doesn't activate.
    /// </summary>
    NonActivating,

    /// <summary>
    /// A window for something shown over its <see cref="ViewOptions.Owner"/> for a moment, which may reach past the
    /// owner's edges (a menu, a list to choose from, a calendar, a tooltip): it never takes the keyboard, so keys go on
    /// to the owner, which keeps it, and a press on it neither takes the keyboard from the owner nor brings the app
    /// forward (<see cref="IPlatformView.TryActivate"/> returns false). It has no frame of the system's, as
    /// <see cref="ViewOptions.Borderless"/> (and no shadow of the system's: what it shows draws its own), but no press on
    /// it moves it: it goes where the app puts it (<see cref="IPlatformView.TryMove"/>, <see cref="IPlatformView.TryResize"/>),
    /// or, where the system places popup windows itself (<see cref="IPlatform.PlacesPopupWindows"/>), where the system
    /// puts it beside what the app names (<see cref="IPlatformView.TryPlacePopup"/>), shown only once placed.
    /// It stays just above its owner, moving, hiding and closing with it, and is in no window list or window switching. Never the main window, and it doesn't keep the app running. Only where
    /// the platform has such windows (<see cref="IPlatform.SupportsPopupWindows"/>), and only with an owner. On macOS a
    /// borderless non-activating <c>NSPanel</c>, a child window of its owner's that can't become key; on Windows an
    /// owned pop-up window that doesn't activate; on Linux an <c>xdg_popup</c> the compositor places, which takes no grab.
    /// </summary>
    Popup,
}

/// <summary>A material of the system's shown under a desktop window's view (<see cref="ViewOptions.Backdrop"/>).</summary>
public enum WindowBackdrop : byte
{
    /// <summary>None: the window's own background, which the view draws.</summary>
    None,

    /// <summary>The material of a window's background (on macOS the under-window material, on Windows 11 Mica).</summary>
    Window,

    /// <summary>The material of a sidebar beside a window's content.</summary>
    Sidebar,

    /// <summary>The material of menus and popovers, lighter and more see-through (on Windows, Acrylic).</summary>
    Menu,

    /// <summary>A dark material for a panel over other content (a heads-up display), dark in either appearance.</summary>
    Hud,
}

/// <summary>What the user may do with a desktop window (<see cref="ViewOptions.Abilities"/>): what the app does is never restricted.</summary>
[Flags]
public enum WindowAbilities : byte
{
    /// <summary>None: a window the user can only move.</summary>
    None = 0,

    /// <summary>Resize it, by its edges.</summary>
    Resize = 1 << 0,

    /// <summary>Minimize it, with its button or the system's command.</summary>
    Minimize = 1 << 1,

    /// <summary>Maximize it (on macOS, zoom) and put it in full screen, with its button or the system's commands; only with <see cref="Resize"/>.</summary>
    Maximize = 1 << 2,

    /// <summary>Close it, with its button or the system's command (the handler is still asked, <see cref="IViewHandler.OnCloseRequested"/>).</summary>
    Close = 1 << 3,

    All = Resize | Minimize | Maximize | Close,
}

/// <summary>
/// Where a desktop window is and whether it fills a screen: what an app keeps (<see cref="IPlatformView.Placement"/>)
/// to open the window as the user left it (<see cref="ViewOptions.Placement"/>).
/// </summary>
/// <param name="Bounds">
/// The window's content on the desktop, in logical units: from the top-left corner of the main screen (on macOS, the
/// one with the menu bar), y down, the other screens placed around it as the system arranges them. In full screen,
/// maximized or minimized, where the window goes back to when it leaves that.
/// </param>
/// <param name="IsFullScreen">Whether the window fills a screen of its own.</param>
/// <param name="IsMaximized">
/// Whether the window is maximized (on macOS, zoomed): as large as the screen allows, its bounds where it goes back to
/// when restored. A window opened so (<see cref="ViewOptions.Placement"/>) opens maximized, going back to its bounds.
/// </param>
/// <param name="IsMinimized">
/// Whether the window is minimized (into the Dock on macOS), its bounds where it comes back to. A window opened so opens
/// minimized: kept from a run that ended with it minimized, it is usually opened without it.
/// </param>
public readonly record struct WindowPlacement(Rect Bounds, bool IsFullScreen, bool IsMaximized = false, bool IsMinimized = false);

/// <summary>How a desktop window's title bar looks.</summary>
public enum TitleBarStyle : byte
{
    /// <summary>The system's title bar, with the title, above the content.</summary>
    Standard,

    /// <summary>
    /// None drawn: the view fills the window, and the window's buttons sit over it: on macOS the system's, at the top
    /// left; on Windows and Linux, where the system draws none over the view, the handler's, at the top right
    /// (<see cref="IPlatformView.HandlerDrawsWindowButtons"/>). The strip they are in is covered by the view's top
    /// safe-area inset, so content kept inside the safe area stays clear of it; a press there moves the window where
    /// the handler says nothing of its content uses it (<see cref="IViewHandler.HitTestWindow"/>).
    /// </summary>
    Overlay,

    /// <summary>
    /// No title bar and no window buttons: the view fills the window, which keeps the system's frame (edge, rounded
    /// corners, shadow, resizing by its edges; on Linux, where a compositor's frame comes with a title bar, only the
    /// resizing, by a band inside the view's edges). It moves where the handler says
    /// (<see cref="IViewHandler.HitTestWindow"/>, asked of every press); the user closes, minimizes and maximizes it by
    /// the system's commands and keys only.
    /// </summary>
    None,
}
