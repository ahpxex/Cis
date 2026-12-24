using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.Windows;
using Cis.Threading;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>The Windows backend: Win32 windows drawn with the CPU renderer (Direct3D 11 to come, roadmap 2.2).</summary>
/// <remarks>
/// <para>
/// <see cref="Run"/> runs the message loop, which is also the UI thread's <see cref="Dispatcher"/> loop: posted work
/// wakes it with a message to a hidden window, so it is delivered inside the system's modal loops too (moving or
/// resizing a window, a menu, a message box), which run their own loops and dispatch only messages sent to windows.
/// Each window renders on its own render thread.
/// </para>
/// <para>
/// The UI thread is the thread that calls <see cref="Run"/>, as on every platform: the app's state, made before it
/// runs (its signals among it), belongs to that thread. It must also be a single-threaded COM apartment, as OLE drag
/// and drop, the clipboard, the file dialogs and the text services need, and .NET makes a program's main thread a
/// multithreaded one unless <c>Main</c> says <c>[STAThread]</c>, which top-level statements can't. The runtime lets
/// go of that apartment when asked, so <see cref="Run"/> makes the thread a single-threaded one; a thread whose
/// apartment something else chose (native code that initialized COM on it) can't be changed, and <see cref="Run"/> says
/// so rather than running the app elsewhere. The thread stays a single-threaded apartment after the run, as one marked
/// <c>[STAThread]</c> does: UI Automation keeps what it made for a thread's providers for as long as the thread lives,
/// and with the apartment that belongs to gone, clients find every window of a later run on the thread empty (seen with
/// Narrator running; <c>UiaDisconnectAllProviders</c> doesn't make it forget).
/// </para>
/// <para>
/// Exceptions never cross into the system. One thrown by the application into the platform (from a window's message,
/// a posted callback or timer, or a render thread) is a failure the app doesn't come back from: the platform writes it
/// to the debugger's output, stops the message loop and from then on calls nothing of the app but
/// <see cref="IViewHandler.OnClosed"/>; once the loop stopped it tells the application
/// (<see cref="IApplication.OnUnhandledException"/>), closes the views and <see cref="Run"/> rethrows it.
/// </para>
/// <para>
/// Windows draw with the Direct3D 11 renderer into a swap chain, or with the CPU renderer where no device at feature
/// level 11_0 can be made (each window's render thread finds out when it makes its renderer). The <c>CIS_RENDERER</c>
/// environment variable set to <c>software</c> forces the CPU renderer.
/// </para>
/// </remarks>
public sealed partial class WinPlatform : IPlatform
{
    private const uint WakeMessage = WM_APP + 1;
    private const uint TickMessage = WM_APP + 2;
    private const uint StopMessage = WM_APP + 3;

    private static WinPlatform? s_current;

    private readonly IApplication _application;
    private readonly List<WinView> _views = [];
    private readonly WinAppIcon _appIcon = WinAppIcon.OfProcess();
    private readonly MessageSink _sink;
    private WinGlobalShortcuts? _globalShortcuts;
    private WinLaunchAtLogin? _launchAtLogin;
    private bool _launchAtLoginChecked;
    private WinSpellChecker? _spellChecker;
    private WinPermissions? _permissions;
    private WinLocation? _location;
    private WinUserAuthentication? _userAuthentication;
    private bool _spellCheckerChecked;
    private Dispatcher? _dispatcher;
    private FrameClock? _clock;
    private WinClipboard? _clipboard;
    private ExceptionDispatchInfo? _failure;
    private bool _stopping;
    private bool _exited;
    private bool _launched;
    private bool _active;
    // Whether Windows says the app is active (WM_ACTIVATEAPP); IsActive also asks which of its windows is.
    private bool _foreground;
    private bool _quitsWithLastView = true;
    private int _wakePosted;
    private nint _cloakHook;

    private WinPlatform(IApplication application)
    {
        _application = application;
        UsesGpu = !string.Equals(Environment.GetEnvironmentVariable("CIS_RENDERER"), "software", StringComparison.OrdinalIgnoreCase);
        _sink = new MessageSink(this);
    }

    /// <summary>
    /// The installed fonts, the same as a running platform's <see cref="IPlatform.Fonts"/>: usable from any thread
    /// without the message loop (a test giving a headless platform the machine's fonts).
    /// </summary>
    public static ISystemFonts InstalledFonts { get; } = new WinSystemFonts();

    private static readonly Lazy<ActivationContext?> s_commonControls = new(() =>
        System.IO.Path.Combine(AppContext.BaseDirectory, "Cis.Platform.Windows.dll") is var library && File.Exists(library)
            ? ActivationContext.FromResource(library, CommonControlsManifest)
            : null);

    /// <summary>The resource the common controls' manifest is in this library (<c>CommonControls.manifest</c>): a library's manifest is resource 2.</summary>
    private const int CommonControlsManifest = 2;

    /// <summary>
    /// The activation context of version 6 of the common controls, which the system's dialogs are shown in
    /// (<see cref="WinDialog"/>): from the manifest in this library, for an app run by the <c>dotnet</c> host, whose
    /// executable asks for no version. Null where this library isn't a file of its own beside the app (NativeAOT, a
    /// single-file app), whose executable is built with Cis's manifest, which asks for version 6 for the whole process.
    /// One for the process, never freed.
    /// </summary>
    internal static ActivationContext? CommonControls => s_commonControls.Value;

    /// <summary>Whether windows try the Direct3D 11 renderer first (not when <c>CIS_RENDERER=software</c>).</summary>
    internal bool UsesGpu { get; set; }

    private bool? _canCompose;

    /// <summary>
    /// Whether see-through windows can be shown (<see cref="WinView.IsComposed"/>): a Direct3D 11 device and a
    /// composition swap chain can be made in this session. Found out once, when the first window that would need it opens.
    /// </summary>
    internal bool CanCompose => _canCompose ??= Rendering.D3D11.CompositionUploader.CanCompose();

    /// <summary>Whether the DWM draws materials under windows (<c>DWMWA_SYSTEMBACKDROP_TYPE</c>): Windows 11 22H2 (build 22621) and later.</summary>
    internal static bool HasBackdrops => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    /// <summary>
    /// Runs <paramref name="application"/> on the calling thread until its last view closed (the user closed the
    /// windows, or the application disposed them), the thread a single-threaded COM apartment from then on (see the
    /// remarks). Once it returned, it may be called again.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// An application is already running, or the calling thread is a multithreaded apartment that can't be changed.
    /// </exception>
    /// <exception cref="Exception">
    /// The first exception the application threw into the platform, rethrown with its stack trace (see
    /// <see cref="IApplication.OnUnhandledException"/>). Its render threads have stopped and its views are closed.
    /// </exception>
    public static void Run(IApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);
        if (Volatile.Read(ref s_current) is not null) throw new InvalidOperationException("An application is already running.");
        var thread = Thread.CurrentThread;
        var apartment = thread.GetApartmentState();
        if (apartment != ApartmentState.STA && !(thread.TrySetApartmentState(ApartmentState.Unknown) && thread.TrySetApartmentState(ApartmentState.STA)))
        {
            Restore(thread, apartment);
            throw new InvalidOperationException(
                $"Windows runs an app's UI on a single-threaded COM apartment, and the thread calling Run is a {apartment} apartment that can't be changed "
                + "(something else initialized COM on it). Call Run from the program's main thread, or mark Main [STAThread].");
        }
        var platform = new WinPlatform(application);
        platform.RunOnThisThread();
        platform._failure?.Throw();
    }

    /// <summary>Puts the thread, which can't be a single-threaded apartment, back in the one it was in before <see cref="Run"/>.</summary>
    private static void Restore(Thread thread, ApartmentState apartment)
    {
        if (thread.GetApartmentState() == apartment || !thread.TrySetApartmentState(ApartmentState.Unknown) || apartment == ApartmentState.Unknown) return;
        _ = thread.TrySetApartmentState(apartment);
    }

    private bool _oleInitialized;
    private WinTextServices? _textServices;

    /// <summary>The text services framework on the UI thread while the platform runs; null where it couldn't start.</summary>
    internal WinTextServices? TextServices => _textServices;

    private unsafe void RunOnThisThread()
    {
        if (Interlocked.CompareExchange(ref s_current, this, null) is not null) throw new InvalidOperationException("An application is already running.");
        try
        {
            EnablePerMonitorDpi();
            // OLE, for drag and drop and the clipboard's data objects; the thread is a single-threaded apartment already.
            var ole = Ole32.OleInitialize(0);
            if (ole < 0) throw new InvalidOperationException($"OLE could not be initialized on the UI thread: 0x{ole:X8}.");
            _oleInitialized = true;
            // The text services framework, which input methods edit the views' text through; without it, typing comes as characters.
            _textServices = WinTextServices.Start();
            WindowClass.Register();
            // Hidden and top-level, not message-only: the system's broadcasts (a setting changed) go to top-level windows.
            WindowClass.Create(_sink, MessageWindowTitle, WS_POPUP, WS_EX_TOOLWINDOW, 0, 0, 0, 0, 0);
            _dispatcher = new Dispatcher(Wake);
            Dispatcher.InitializeUIThread(_dispatcher);
            StartSettings();
            StartSystemState();
            _clock = new FrameClock(PostTick);
            // The DWM cloaking and uncloaking this thread's windows (another virtual desktop shown): they are hidden.
            _cloakHook = SetWinEventHook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED, 0, &OnCloakEvent, (uint)Environment.ProcessId,
                Kernel32.GetCurrentThreadId(), WINEVENT_OUTOFCONTEXT);
            StartSystemRuns();
            StartTaskbar();
            StartNotificationArea();
            StartNotifications();
            // Read off the UI thread, told once it answers: the launch doesn't wait for Windows Hello's service.
            _userAuthentication = WinUserAuthentication.Start(_dispatcher, PromptOwner, () => Tell(SystemEvent.UserAuthenticationChanged));
            _dispatcher.Post(OnLaunched);
            try
            {
                MSG message;
                while (GetMessageW(&message, 0, 0, 0) > 0)
                {
                    _ = TranslateMessage(&message);
                    _ = DispatchMessageW(&message);
                }
            }
            finally
            {
                _stopping = true;
                // The loop ended as it should (the last view closed): the app is told it is ending, unless it failed.
                TellExiting();
                // Views still open here only if the application failed, and it is told before they close.
                TellFailure();
                // What the app set on its taskbar button goes while the windows are there to take it off.
                StopTaskbar();
                StopNotificationArea();
                StopNotifications();
                // Recordings end with the run (as Ended.RunEnded), and images still being taken are given up, before the windows they may show close.
                _screenCapture?.EndWithRun();
                EndShellWorker();
                _media?.EndWithRun();
                _nowPlaying?.TakeDown();
                _nowPlaying = null;
                _gamepads?.Dispose();
                _gamepads = null;
                _hid?.Dispose();
                _hid = null;
                foreach (var view in _views.ToArray()) view.Dispose();
                _webViews?.End();
                _webViews = null;
                _appIcon.Reset();
                // A drag automation's mouse had is given up with the app.
                InAppDrag?.Cancel();
                InAppDrag = null;
                _alert?.Abandon();
                _alert = null;
                _clock.Stop();
                _globalShortcuts?.ReleaseAll();
                _globalShortcuts = null;
                _userAuthentication?.Dispose();
                _userAuthentication = null;
                StopSystemState();
                StopSettings();
                if (_cloakHook != 0) _ = UnhookWinEvent(_cloakHook);
                _cloakHook = 0;
                Dispatcher.ResetUIThread();
                if (_sink.Handle != 0) _ = DestroyWindow(_sink.Handle);
            }
        }
        finally
        {
            _textServices?.Dispose();
            _textServices = null;
            Com.Release(ref _dropHelper);
            _dropHelperMade = false;
            if (_oleInitialized) Ole32.OleUninitialize();
            _oleInitialized = false;
            Volatile.Write(ref s_current, null);
        }
    }

    /// <summary>
    /// Makes the process aware of each monitor's DPI (Per-Monitor V2), as the framework's application manifest does
    /// for an app's executable; a process started from another (<c>dotnet</c>, a test host) has none of its own.
    /// Once set, the process keeps it, so a later call fails harmlessly.
    /// </summary>
    internal static void EnablePerMonitorDpi() => _ = SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

    private void OnLaunched()
    {
        if (Failed) return;
        _launched = true;
        _application.OnLaunched(this);
        TellSystemRun();
        TellLaunchResponses();
        if (!Failed && _views.Count == 0 && _quitsWithLastView) Stop();
    }

    /// <summary>A window of this thread was cloaked or uncloaked: its view reads which and tells its handler.</summary>
    [UnmanagedCallersOnly]
    private static void OnCloakEvent(nint hook, uint kind, nint hwnd, int objectId, int childId, uint thread, uint time)
    {
        try
        {
            if (objectId != OBJID_WINDOW || Volatile.Read(ref s_current) is not { } platform) return;
            foreach (var view in platform._views)
            {
                if (view.Handle != hwnd) continue;
                view.OnCloakChanged();
                break;
            }
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
        }
    }

    /// <summary>Wakes the message loop to run posted work: from any thread, coalesced until the work ran.</summary>
    private void Wake()
    {
        if (Interlocked.Exchange(ref _wakePosted, 1) == 1) return;
        if (_sink.Handle == 0 || PostMessageW(_sink.Handle, WakeMessage, 0, 0) == 0) Volatile.Write(ref _wakePosted, 0);
    }

    private void PostTick()
    {
        if (_sink.Handle == 0 || PostMessageW(_sink.Handle, TickMessage, 0, 0) == 0) _clock?.Taken();
    }

    private void RunPending()
    {
        Volatile.Write(ref _wakePosted, 0);
        // Once the application failed, posted work no longer runs (the dispatcher is shut down): only the loop stops.
        if (Failed)
        {
            Stop();
            return;
        }
        _dispatcher?.RunPending();
    }

    /// <summary>A refresh came: each view that asked for a frame produces one; the clock stops once none asks.</summary>
    private void OnTick()
    {
        var clock = _clock!;
        clock.Taken();
        if (Failed) return;
        var timing = new FrameTiming(clock.Target, clock.Interval);
        var wanted = false;
        foreach (var view in _views.ToArray()) wanted |= view.OnTick(timing);
        if (!wanted) clock.Running = false;
    }

    /// <summary>A view asked for frames: the clock ticks until none asks.</summary>
    internal void WantFrames()
    {
        if (_clock is { } clock && !_stopping) clock.Running = true;
    }

    /// <summary>The time between refreshes, as the display last said.</summary>
    internal TimeSpan RefreshInterval => _clock?.Interval ?? TimeSpan.FromSeconds(1.0 / 60);

    /// <summary>The longest the DWM took to compose since this was last asked (<see cref="FrameClock.TakeLongestFlush"/>; for the window tests).</summary>
    internal TimeSpan TakeLongestComposition() => _clock?.TakeLongestFlush() ?? TimeSpan.Zero;

    /// <summary>The refreshes' ticks posted since this was last asked and the longest one waited to be taken (<see cref="FrameClock.TakeTicks"/>; for the window tests).</summary>
    internal (long Posted, TimeSpan LongestDelivery) TakeTicks() => _clock?.TakeTicks() ?? default;

    // The view Windows last activated, which the app's activation brings forward (TryActivate).
    private WinView? _lastActivated;

    /// <summary>Stops the message loop, from the UI thread.</summary>
    private void Stop()
    {
        if (_stopping) return;
        _stopping = true;
        PostQuitMessage(0);
    }

    internal void OnViewClosed(WinView view)
    {
        _views.Remove(view);
        _gamepads?.SetInFront(IsInFront);
        if (_lastActivated == view) _lastActivated = null;
        _ = _taskbarButtons.Remove(view.Handle);
        // Panels and popup windows don't keep the app running: they close with it.
        if (_quitsWithLastView && _launched && !HasStandardView) Stop();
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

    /// <summary>Ends focus automation holds on every view but <paramref name="except"/>: the keyboard is one view's at a time.</summary>
    internal void ReleaseHeldFocus(WinView except)
    {
        foreach (var view in _views.ToArray())
        {
            if (view != except) view.ReleaseFocus();
        }
    }

    /// <summary>Whether the application failed: nothing of it but <see cref="IViewHandler.OnClosed"/> is called anymore.</summary>
    internal bool Failed => Volatile.Read(ref _failure) is not null;

    /// <summary>
    /// Records <paramref name="exception"/>, which the application threw into the platform, and if it is the first, as
    /// the failure <see cref="Run"/> rethrows, and stops the message loop. Callable from any thread; never throws, as it
    /// is what the platform's native entry points call when they catch one.
    /// </summary>
    internal static void ReportFailure(Exception exception)
    {
        var platform = Volatile.Read(ref s_current);
        var first = platform is not null && Interlocked.CompareExchange(ref platform._failure, ExceptionDispatchInfo.Capture(exception), null) is null;
        Log(first ? "The application failed and stops" : "The application threw again as it stopped", exception);
        if (platform is null) return;
        // Posted work stops at once; the loop is stopped on its thread.
        platform._dispatcher?.Shutdown();
        if (platform._dispatcher?.CheckAccess() == true) platform.Stop();
        else if (platform._sink.Handle != 0) _ = PostMessageW(platform._sink.Handle, StopMessage, 0, 0);
    }

    /// <summary>Writes <paramref name="exception"/> to the debugger's output and the standard error, as best it can: never throws.</summary>
    private static void Log(string what, Exception exception)
    {
        string text;
        try
        {
            text = exception.ToString();
        }
        catch (Exception)
        {
            text = exception.GetType().FullName ?? "an exception";
        }
        try
        {
            System.Diagnostics.Debug.WriteLine($"cis: {what}: {text}");
            Console.Error.WriteLine($"cis: {what}: {text}");
        }
        catch (Exception)
        {
            // Out of memory, most likely: what failed is still rethrown by Run.
        }
    }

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

    /// <summary>
    /// <c>WM_QUERYENDSESSION</c>: Windows asks whether the session may end (logging off, restarting, shutting down), or an
    /// installer's Restart Manager whether it may close the app. Each view's handler is asked, as the user closing it
    /// does (an app with unsaved work may say no, and Windows then lists it as preventing the shutdown, for the user to
    /// decide); nothing closes yet, as another app may still refuse. Where the system says the session ends whatever the
    /// app answers (<c>ENDSESSION_CRITICAL</c>), nothing is asked.
    /// </summary>
    private bool OnSessionEndQueried(nint flags)
    {
        if (_stopping || Failed || (flags & ENDSESSION_CRITICAL) != 0) return true;
        foreach (var view in _views.ToArray())
        {
            if (!view.AskToClose()) return false;
        }
        // Failed as it was asked (a handler that threw), it ends through Run, which tells it and rethrows.
        return !Failed;
    }

    /// <summary>
    /// <c>WM_ENDSESSION</c> with the session ending (or the Restart Manager closing the app): the process may be ended
    /// as soon as this returns, so all of the app's ending happens here, as the loop ending would do it after. The views
    /// close (their handlers having been asked already, or not at all where the end is critical: the system decided),
    /// posted work stops and the app is told it is ending (<see cref="IApplication.OnExiting"/>); the loop then stops,
    /// should the process live on. What the app throws there is its failure, which <see cref="Run"/> rethrows if the
    /// process lives that long: the session can no longer be kept from ending by then.
    /// </summary>
    /// <param name="sessionEnds">Whether the user's session ends, rather than an installer closing the app: told first (<see cref="SystemEvent.SessionEnding"/>).</param>
    private void OnSessionEnding(bool sessionEnds)
    {
        if (_stopping) return;
        if (sessionEnds) Tell(SystemEvent.SessionEnding);
        foreach (var view in _views.ToArray()) view.Dispose();
        TellExiting();
        Stop();
    }

    /// <summary>Tells the application it is ending, once, unless it failed. Posted work stops first, as the docs promise.</summary>
    private void TellExiting()
    {
        if (_exited || Failed || !_launched) return;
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

    // ---- IPlatform -----------------------------------------------------------------------------------------

    public bool SupportsMultipleViews => true;

    public KeyBindingStyle KeyBindings => KeyBindingStyle.Pc;

    public SystemNames SystemNames => SystemNames.Windows;

    /// <summary>The platform's hidden window, which posted work and the clock's ticks come to; 0 before <c>Run</c> made it.</summary>
    internal nint SinkHandle => _sink.Handle;

    public IClipboard Clipboard => _clipboard ??= new WinClipboard(_sink.Handle);

    /// <summary>Windows has no primary selection.</summary>
    public IClipboard? PrimarySelection => null;

    public ISystemFonts Fonts => InstalledFonts;

    public Dispatcher Dispatcher => _dispatcher ?? throw new InvalidOperationException("The platform is not running.");

    /// <inheritdoc/>
    /// <remarks>
    /// An executable built with an icon of its own, which <c>Cis.targets</c> puts in its resources from
    /// <c>CisWindowsIcon</c>; not the <c>dotnet</c> host, whose icon is its own (<see cref="WinAppIcon"/>).
    /// </remarks>
    public bool HasInstalledIcon => _appIcon.IsInstalled;

    /// <inheritdoc/>
    /// <remarks>
    /// The windows' icon (<c>WM_SETICON</c>), which the title bar, the taskbar button and Alt+Tab show: each made at the
    /// sizes the window's DPI asks for, now and as it moves to another monitor. Put back to the installed icon as the
    /// run ends.
    /// </remarks>
    public void SetApplicationIcon(Bitmap? icon)
    {
        Dispatcher.VerifyAccess();
        if (ReferenceEquals(icon, _appIcon.Picture)) return;
        var stale = _appIcon.Set(icon);
        foreach (var view in _views) view.ApplyIcon();
        WinAppIcon.Destroy(stale);
    }

    /// <summary>The app's icon on its windows, which each view asks at its sizes.</summary>
    internal WinAppIcon AppIcon => _appIcon;

    /// <inheritdoc/>
    /// <remarks>
    /// The app the URL's scheme has, as a click on a link in Explorer opens it (<see cref="WinShell.OpenUrl"/>), asked
    /// first whether there is one: for a scheme no app has, the shell would put up its own question.
    /// </remarks>
    public bool OpenUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri) throw new ArgumentException($"'{url}' is not an absolute URL.", nameof(url));
        Dispatcher.VerifyAccess();
        return WinShell.OpenUrl(url);
    }

    /// <inheritdoc/>
    /// <remarks>Null: an app's menus are drawn in its windows on Windows (<see cref="MenusInWindows"/>).</remarks>
    public INativeMenuBar? MenuBar => null;

    /// <inheritdoc/>
    /// <remarks>
    /// A row of titles, as Windows apps show their menus. The views give their handlers Alt and F10 alone, and
    /// never open the window's system menu for them (<c>SC_KEYMENU</c> without a key is dropped).
    /// </remarks>
    public WindowMenuStyle MenusInWindows => WindowMenuStyle.Titles;

    /// <inheritdoc/>
    /// <remarks>The user's Credential Manager (<see cref="WinSecretStore"/>).</remarks>
    public ISecretStore Secrets { get; } = new WinSecretStore();

    ISecretStore? IPlatform.Secrets => Secrets;

    /// <inheritdoc/>
    /// <remarks>
    /// True: a popup window is an owned pop-up window that doesn't activate (see <see cref="WindowKind.Popup"/>). Cis.UI
    /// shows one only where it is see-through, so where the desktop can't compose (<see cref="CanCompose"/>) its popups
    /// stay in their windows.
    /// </remarks>
    public bool SupportsPopupWindows => true;

    /// <inheritdoc/>
    /// <remarks>False: the app places popup windows on the desktop itself.</remarks>
    public bool PlacesPopupWindows => false;

    /// <inheritdoc/>
    /// <remarks>False: Windows shows no file with a window, nor a mark for its unsaved changes; its apps put them in their titles.</remarks>
    public bool ShowsWindowDocuments => false;

    /// <inheritdoc/>
    /// <remarks>False: Windows has no tabs of its own.</remarks>
    public bool SupportsWindowTabs => false;

    public IReadOnlyList<Screen> Screens => WinScreens.Screens();

    public unsafe Point? PointerPosition
    {
        get
        {
            POINT point;
            return GetCursorPos(&point) != 0 ? WinScreens.ToLogical(point) : null;
        }
    }

    public bool IsActive => _active;

    public void Beep() => _ = MessageBeep(MB_OK);

    public void RegisterDataTypes(IReadOnlyList<string> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        foreach (var type in types)
        {
            if (!ClipboardContent.IsDataType(type)) throw new ArgumentException($"'{type}' isn't a kind of data an app names: reverse DNS, as 'com.example.note'.", nameof(types));
        }
        foreach (var type in types) _dataTypes.Add(type);
    }

    private readonly HashSet<string> _dataTypes = new(StringComparer.Ordinal);

    private unsafe IDropTargetHelper* _dropHelper;
    private bool _dropHelperMade;

    /// <summary>The drag the app started from automation's mouse that follows it (<see cref="InAppDrag"/>), until it is dropped or given up.</summary>
    internal InAppDrag? InAppDrag { get; set; }

    /// <summary>
    /// The shell's drop target helper, which shows a drag's image over the app's windows, made the first time a drag
    /// comes over one and kept while the app runs; null where the shell has none.
    /// </summary>
    internal unsafe IDropTargetHelper* DropHelper
    {
        get
        {
            if (_dropHelperMade) return _dropHelper;
            _dropHelperMade = true;
            var clsid = Shell32.CLSID_DragDropHelper;
            var iid = IDropTargetHelper.IID;
            IDropTargetHelper* helper;
            if (Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&helper) >= 0) _dropHelper = helper;
            return _dropHelper;
        }
    }

    /// <summary>The app's own kinds of data drags onto its windows may carry (<see cref="RegisterDataTypes"/>).</summary>
    internal IReadOnlySet<string> DataTypes => _dataTypes;

    public ActivationPolicy ActivationPolicy => ActivationPolicy.Regular;

    /// <inheritdoc/>
    /// <remarks>
    /// False: Windows keeps every app with windows on the taskbar and in Alt+Tab, and has no app without a face to show; an
    /// app of the notification area alone is one without windows that stays running (<see cref="QuitsWithLastView"/>,
    /// <see cref="CreateStatusItem"/>).
    /// </remarks>
    public bool TrySetActivationPolicy(ActivationPolicy policy) => false;

    public bool IsHidden => false;

    /// <inheritdoc/>
    /// <remarks>
    /// False: Windows hides no apps. Its apps minimize their windows instead, which the user gets back from the taskbar;
    /// hidden windows would have no button there to get them back by.
    /// </remarks>
    public bool TryHide(bool hidden) => false;

    /// <inheritdoc/>
    /// <remarks>
    /// Windows activates windows, not apps: the app's window last active comes forward (restored if minimized), or, when
    /// that one closed or the app hid it, another of its windows the app shows, standard ones first. False when the app
    /// shows no window. While the user works in another app, Windows may keep that one in front and flash the window's
    /// taskbar button instead (its foreground lock).
    /// </remarks>
    public bool TryActivate()
    {
        Dispatcher.VerifyAccess();
        var view = _lastActivated is { IsHidden: false } last ? last : null;
        foreach (var candidate in _views)
        {
            if (view is not null) break;
            if (candidate.Kind == WindowKind.Standard && !candidate.IsHidden) view = candidate;
        }
        foreach (var candidate in _views)
        {
            if (view is not null) break;
            if (candidate.Kind != WindowKind.Popup && !candidate.IsHidden) view = candidate;
        }
        return view is not null && view.TryActivate();
    }

    public bool QuitsWithLastView
    {
        get => _quitsWithLastView;
        set
        {
            _quitsWithLastView = value;
            if (value && _launched && !HasStandardView) Stop();
        }
    }

    public bool Quit()
    {
        Dispatcher.VerifyAccess();
        foreach (var view in _views.ToArray())
        {
            if (!view.AskToClose()) return false;
        }
        foreach (var view in _views.ToArray()) view.Dispose();
        Stop();
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The jump list's Recent category (<see cref="WinRecentDocuments"/>): null unless the app declares the documents it
    /// opens and runs as its own executable, allowed to write the shell's keys.
    /// </remarks>
    public IRecentDocuments? RecentDocuments
    {
        get
        {
            if (!_recentDocumentsChecked)
            {
                _recentDocumentsChecked = true;
                _recentDocuments = WinRecentDocuments.Create(Identity.Name);
            }
            return _recentDocuments;
        }
    }

    private WinRecentDocuments? _recentDocuments;
    private bool _recentDocumentsChecked;


    /// <inheritdoc/>
    /// <remarks>Windows' hot keys, to the hidden window (<see cref="WinGlobalShortcuts"/>).</remarks>
    public IGlobalShortcuts GlobalShortcuts => _globalShortcuts ??= new WinGlobalShortcuts(this);

    IGlobalShortcuts? IPlatform.GlobalShortcuts => GlobalShortcuts;

    /// <inheritdoc/>
    /// <remarks>The user's <c>Run</c> key (<see cref="WinLaunchAtLogin"/>): null when the <c>dotnet</c> host runs the app.</remarks>
    public ILaunchAtLogin? LaunchAtLogin
    {
        get
        {
            if (!_launchAtLoginChecked)
            {
                _launchAtLoginChecked = true;
                _launchAtLogin = WinLaunchAtLogin.Create(this);
            }
            return _launchAtLogin;
        }
    }

    public IFileBookmarks? FileBookmarks => null;

    /// <summary>
    /// The system's spell checker (<see cref="WinSpellChecker"/>), the one Windows' own text boxes use; null where the
    /// system has none.
    /// </summary>
    public ISpellChecker? SpellChecker
    {
        get
        {
            if (!_spellCheckerChecked)
            {
                _spellCheckerChecked = true;
                _spellChecker = WinSpellChecker.IsAvailable ? new WinSpellChecker(this) : null;
            }
            return _spellChecker;
        }
    }

    /// <summary>The Windows Runtime's geolocator (<see cref="WinLocation"/>).</summary>
    public ILocationService? Location => _location ??= new WinLocation(Dispatcher);

    /// <summary>The camera, microphone and location switches of Settings' Privacy &amp; security (<see cref="WinPermissions"/>).</summary>
    public IPermissions? Permissions => _permissions ??= new WinPermissions(this);

    /// <summary>
    /// Windows Hello's prompt (<see cref="WinUserAuthentication"/>), what it says read off the UI thread as the run
    /// starts and told as it changes (<see cref="SystemEvent.UserAuthenticationChanged"/>); null before the run starts
    /// and once it ends.
    /// </summary>
    public IUserAuthentication? UserAuthentication
    {
        get
        {
            _dispatcher?.VerifyAccess();
            return _userAuthentication;
        }
    }

    /// <summary>
    /// The window a prompt of the system's (Windows Hello's) sits over: the app's window last active, else one it shows,
    /// standard ones first; null when it shows none.
    /// </summary>
    internal nint? PromptOwner()
    {
        if (_lastActivated is { IsHidden: false } last) return last.Handle;
        foreach (var view in _views)
        {
            if (view.Kind == WindowKind.Standard && !view.IsHidden) return view.Handle;
        }
        foreach (var view in _views)
        {
            if (view.Kind != WindowKind.Popup && !view.IsHidden) return view.Handle;
        }
        return null;
    }

    public IMedia? Media => _media ??= new WinMedia(this);
    private WinMedia? _media;

    /// <inheritdoc/>
    /// <remarks>The system's media controls (<see cref="WinNowPlaying"/>); null on a system without them (an edition without media features).</remarks>
    public INowPlaying? NowPlaying
    {
        get
        {
            if (_nowPlaying is not null || _nowPlayingLooked || _stopping) return _nowPlaying;
            Dispatcher.VerifyAccess();
            _nowPlayingLooked = true;
            try
            {
                _nowPlaying = new WinNowPlaying(Dispatcher, HiddenWindow);
            }
            catch (WindowsException)
            {
                // Said by the null.
            }
            return _nowPlaying;
        }
    }

    private WinNowPlaying? _nowPlaying;
    private bool _nowPlayingLooked;

    /// <inheritdoc/>
    /// <remarks><c>Windows.Media.SpeechSynthesis</c> (<see cref="WinSpeech"/>).</remarks>
    public ISpeech? Speech => _speech ??= new WinSpeech(Dispatcher);
    private WinSpeech? _speech;

    /// <inheritdoc/>
    /// <remarks>XInput's (<see cref="WinGamepads"/>), looked for the first time this is read.</remarks>
    public IGamepads? Gamepads => _stopping ? null : _gamepads ??= new WinGamepads(Dispatcher, IsInFront);
    private WinGamepads? _gamepads;

    // Whether a gamepad is the app's to read: it is active, or has no window.
    private bool IsInFront => _active || _views.Count == 0;

    /// <inheritdoc/>
    public IHidDevices? Hid => _hid ??= new WinHid(Dispatcher);
    private WinHid? _hid;

    /// <inheritdoc/>
    /// <remarks>
    /// The running app's folder's (<see cref="WinUpdateInstaller"/>), read once: null where the process isn't run from
    /// its app's folder (<see cref="WinAppFolder"/>).
    /// </remarks>
    public IUpdateInstaller? Updates
    {
        get
        {
            if (!_updatesRead)
            {
                _updates = WinUpdateInstaller.Create();
                _updatesRead = true;
            }
            return _updates;
        }
    }

    private WinUpdateInstaller? _updates;
    private bool _updatesRead;

    private WinScreenCapture? _screenCapture;

    /// <inheritdoc/>
    public IWebViews? WebViews => _webViews ??= new WinWebViews(this);
    private WinWebViews? _webViews;

    public IBrowserSignIn? BrowserSignIn => null;

    public IScreenCapture? ScreenCapture => WinScreenCapture.IsSupported ? _screenCapture ??= new WinScreenCapture(this) : null;

    // The app's message box while it is up.
    private WinDialog? _alert;

    /// <summary>Whether the app's message box is up: the app's windows take no input meanwhile.</summary>
    internal bool IsAlertUp => _alert is not null;

    /// <summary>The app's message box while it is up, for the window tests.</summary>
    internal WinDialog? AlertDialog => _alert;

    public bool HasAlerts => true;

    /// <inheritdoc/>
    /// <remarks>
    /// A task dialog of no window's (<see cref="WinAlert"/>), captioned with the app's name, on a thread of its own as a
    /// view's is (<see cref="WinDialog"/>): the app's windows are disabled while it is up, the system then giving them
    /// no input, as an owned dialog disables its owner. Given up as the app's run ends.
    /// </remarks>
    public Task<AlertResult> ShowAlertAsync(AlertOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        Dispatcher.VerifyAccess();
        if (_alert is not null) throw new InvalidOperationException("The app's message box is up already.");
        var caption = Identity.Name;
        var views = _views.ToArray();
        (_alert, var answer) = WinDialog.Start(this, 0, "Cis message box", Comctl32.TDM_CLICK_BUTTON, (nuint)WinAlert.ButtonId(options.Buttons, 0),
            dialog => WinAlert.Show(dialog, options, caption, closing: () => EnableAsAlertCloses(views)), new AlertResult(-1, false), () =>
            {
                _alert = null;
                foreach (var view in _views.ToArray()) view.UpdateEnabled();
            });
        foreach (var view in views) view.UpdateEnabled();
        return answer;
    }

    /// <summary>
    /// Gives the windows their input back as the app's message box closes, from its thread before its window goes:
    /// Windows activates a window as an active one is destroyed, and passes over disabled ones, so enabled only after,
    /// the user's answer would bring another app forward. A window with a dialog of its own up stays disabled.
    /// </summary>
    private static void EnableAsAlertCloses(WinView[] views)
    {
        foreach (var view in views)
        {
            if (!view.HasOwnDialog) _ = EnableWindow(view.Handle, 1);
        }
    }

    /// <inheritdoc/>
    /// <remarks>None: see <see cref="WinView"/>'s dialogs.</remarks>
    public IColorPanel? ColorPanel => null;

    /// <inheritdoc/>
    /// <remarks>None: see <see cref="WinView"/>'s dialogs.</remarks>
    public IFontPanel? FontPanel => null;

    /// <inheritdoc/>
    /// <remarks>None: Windows' own (<c>ShellAbout</c>) tells of Windows, with a line of the app's.</remarks>
    public IAboutPanel? AboutPanel => null;

    AppIdentity IPlatform.Identity => Identity;

    public IPlatformView CreateView(ViewOptions options, IViewHandler handler)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handler);
        Dispatcher.VerifyAccess();
        if (_stopping) throw new InvalidOperationException("The application is shutting down.");
        var view = new WinView(this, options, handler);
        _views.Add(view);
        _gamepads?.SetInFront(IsInFront);
        // A window opened under the app's message box takes no input either until it is answered.
        if (IsAlertUp) view.UpdateEnabled();
        return view;
    }

    /// <summary>The platform's hidden window, which the system's broadcasts reach (for the window tests, which send it one).</summary>
    internal nint HiddenWindow => _sink.Handle;

    /// <summary>
    /// Windows made the app the active one, or stopped (<c>WM_ACTIVATEAPP</c>, sent to each of its windows). Whether the
    /// app is active then depends also on which of its windows was activated (<see cref="UpdateActive"/>).
    /// </summary>
    internal void OnActivateApp(bool active)
    {
        _foreground = active;
        UpdateActive(GetForegroundWindow());
        // The user may have changed what Windows doesn't broadcast (the caret's blink rate, Windows Hello) in another app meanwhile.
        if (active && !Failed)
        {
            UpdateInputSettings();
            _ = _userAuthentication?.Refresh();
        }
    }

    /// <summary>One of the app's views was activated (<c>WM_ACTIVATE</c>), which follows <see cref="OnActivateApp"/> as the app becomes active.</summary>
    internal void OnViewActivated(WinView view)
    {
        _lastActivated = view;
        UpdateActive(view.Handle);
    }

    /// <summary>
    /// Whether the app is active: Windows says it is, and the window activated isn't a non-activating panel's, which
    /// takes the keyboard without making the app active, as on macOS. The utility panels hide and come back with it.
    /// </summary>
    private void UpdateActive(nint activated)
    {
        var active = _foreground && !IsNonActivatingPanel(activated);
        if (active == _active) return;
        _active = active;
        if (active) _appTile?.OnAppActivated();
        _gamepads?.SetInFront(IsInFront);
        foreach (var view in _views.ToArray()) view.OnAppActiveChanged(active);
    }

    private bool IsNonActivatingPanel(nint window)
    {
        foreach (var view in _views)
        {
            if (view.Handle == window) return view.Kind == WindowKind.NonActivating;
        }
        return false;
    }

    /// <summary>
    /// The platform's hidden window: posted work, refresh ticks, stopping from another thread, and the system's
    /// broadcasts of a changed setting, of its power and of the session; the app's hot keys.
    /// </summary>
    private sealed class MessageSink(WinPlatform platform) : WindowTarget
    {
        protected internal override nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam)
        {
            if (message == TaskbarCreatedMessage && message != 0)
            {
                platform.OnTaskbarCreated();
                return 0;
            }
            switch (message)
            {
                case StatusItemMessage:
                    platform.OnStatusItemMessage(wParam, lParam);
                    return 0;
                case WakeMessage:
                    platform.RunPending();
                    return 0;
                case TickMessage:
                    platform.OnTick();
                    return 0;
                case StopMessage:
                    platform.Stop();
                    return 0;
                case WM_SETTINGCHANGE:
                    platform.OnSettingChange(wParam, lParam);
                    return DefWindowProcW(hwnd, message, wParam, lParam);
                case WM_SYSCOLORCHANGE:
                    platform.UpdateContrast();
                    return 0;
                case WM_DEVICECHANGE:
                    // A device came or went (a fingerprint reader, a face camera): whether Windows Hello can ask may have changed.
                    if (wParam == DBT_DEVNODES_CHANGED) _ = platform._userAuthentication?.Refresh();
                    return DefWindowProcW(hwnd, message, wParam, lParam);
                case WM_POWERBROADCAST:
                    platform.OnPowerBroadcast(wParam, lParam);
                    return 1;
                case WM_WTSSESSION_CHANGE:
                    platform.OnSessionChange();
                    return 0;
                case WM_QUERYENDSESSION:
                    return platform.OnSessionEndQueried(lParam) ? 1 : 0;
                case WM_ENDSESSION:
                    if (wParam != 0) platform.OnSessionEnding(sessionEnds: (lParam & ENDSESSION_CLOSEAPP) == 0);
                    return 0;
                case WM_HOTKEY:
                    platform._globalShortcuts?.Pressed((int)wParam);
                    return 0;
                case Taskbar.WM_COPYDATA:
                    return platform.OnCopyData(lParam);
                default:
                    return DefWindowProcW(hwnd, message, wParam, lParam);
            }
        }
    }
}
