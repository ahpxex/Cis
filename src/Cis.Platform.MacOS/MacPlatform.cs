using System.Runtime.ExceptionServices;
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
/// Exceptions never cross into AppKit: one thrown by the application on the UI thread, or by a render thread, stops
/// the event loop and is rethrown by <see cref="Run"/>.
/// </para>
/// <para>
/// The <c>CIS_RENDERER</c> environment variable set to <c>software</c> forces the CPU renderer, for diagnosing
/// GPU-specific problems.
/// </para>
/// </remarks>
public sealed class MacPlatform : IPlatform
{
    private static MacPlatform? s_current;

    private readonly IApplication _application;
    private readonly List<MacView> _views = [];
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

    private MacPlatform(IApplication application)
    {
        _application = application;
        _useMetal = !string.Equals(Environment.GetEnvironmentVariable("CIS_RENDERER"), "software", StringComparison.OrdinalIgnoreCase)
            && MetalRenderer.IsSupported;
        _stop = Stop;
        _releaseDeferred = ReleaseDeferred;
    }

    /// <summary>
    /// Runs <paramref name="application"/> on the calling thread, which must be the process's main thread. Returns once
    /// its last view closed (the user closed the windows or chose Quit, or the application disposed them).
    /// </summary>
    /// <remarks>
    /// When macOS itself ends the app (log out, restart), the views are asked and closed as for Quit, then the process
    /// exits without returning, as macOS expects; a view refusing to close cancels the logout.
    /// </remarks>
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

    public bool SupportsMultipleViews => true;

    public IClipboard Clipboard => _clipboard ??= MacClipboard.General();

    internal Dispatcher Dispatcher => _dispatcher ?? throw new InvalidOperationException("The platform is not running.");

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

    /// <summary>
    /// Records <paramref name="exception"/> (the first one wins) and stops the event loop, so <see cref="Run"/>
    /// rethrows it. Callable from any thread.
    /// </summary>
    internal static void ReportFailure(Exception exception)
    {
        var platform = s_current;
        if (platform is null) return;
        Interlocked.CompareExchange(ref platform._failure, ExceptionDispatchInfo.Capture(exception), null);
        if (platform._dispatcher?.CheckAccess() == true) platform.Stop();
        else platform._dispatcher?.Post(platform._stop);
    }

    private void RunEventLoop()
    {
        using var pool = AutoreleasePool.Push();
        _app = Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));
        Msg.SendBool(_app, Sel.Get("setActivationPolicy:"), NS.ApplicationActivationPolicyRegular);
        _delegate = CocoaClasses.AppDelegate.CreateInstance(this);
        Msg.SendVoid(_app, Sel.Get("setDelegate:"), _delegate);
        BuildMainMenu();

        using var source = new RunLoopSource(CoreFoundation.CFRunLoopGetMain(), RunPending, ReportFailure);
        _dispatcher = new Dispatcher(source.Signal);
        Dispatcher.InitializeUIThread(_dispatcher);
        using var memory = new MemoryPressure(_application.OnLowMemory, ReportFailure);
        try
        {
            // Returns after Stop; OnLaunched is called from applicationDidFinishLaunching:.
            Msg.SendVoid(_app, Sel.Get("run"));
        }
        finally
        {
            _stopping = true;
            foreach (var view in _views.ToArray()) view.Dispose();
            // The event loop is over, so no AppKit callback is running: what is left can go now.
            ReleaseDeferred();
            Dispatcher.ResetUIThread();
            Msg.SendVoid(_app, Sel.Get("setDelegate:"), 0);
            CocoaClasses.AppDelegate.ClearPeer(_delegate);
            ObjCRuntime.objc_release(_delegate);
            _clipboard?.Dispose();
        }
    }

    private void RunPending() => _dispatcher?.RunPending();

    /// <summary>
    /// Releases <paramref name="handle"/> once the current AppKit callback returned: from the next dispatcher pass, or
    /// when the event loop ends.
    /// </summary>
    internal void ReleaseLater(nint handle)
    {
        if (handle == 0) return;
        _deferredReleases.Add(handle);
        if (_deferredReleases.Count == 1) Dispatcher.Post(_releaseDeferred);
    }

    private void ReleaseDeferred()
    {
        foreach (var handle in _deferredReleases) ObjCRuntime.objc_release(handle);
        _deferredReleases.Clear();
    }

    internal void OnLaunched()
    {
        Msg.SendVoid(_app, Sel.Get("activate"));
        _application.OnLaunched(this);
    }

    internal void OnViewClosed(MacView view)
    {
        _views.Remove(view);
        if (_views.Count == 0) Stop();
    }

    /// <summary>The Quit menu item: ask every view, close them all if they agree, and return from <see cref="Run"/>.</summary>
    internal void Quit()
    {
        if (!CloseAllViews()) return;
        Stop();
    }

    /// <summary>applicationShouldTerminate: macOS (or something calling <c>terminate:</c>) wants the app to end.</summary>
    internal nint OnTerminationRequested()
    {
        if (!CloseAllViews()) return NS.TerminateCancel;
        // The views are closed and their render threads stopped; AppKit now exits the process.
        Dispatcher.ResetUIThread();
        return NS.TerminateNow;
    }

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

    private void BuildMainMenu()
    {
        var name = NSString.ToManaged(Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSProcessInfo"), Sel.Get("processInfo")), Sel.Get("processName")));
        var mainMenu = NewMenu("");

        var appMenu = NewMenu(name);
        AddItem(appMenu, $"Hide {name}", "hide:", "h");
        var hideOthers = AddItem(appMenu, "Hide Others", "hideOtherApplications:", "h");
        Msg.SendVoid(hideOthers, Sel.Get("setKeyEquivalentModifierMask:"), NS.ModifierOption | NS.ModifierCommand);
        AddItem(appMenu, "Show All", "unhideAllApplications:", "");
        Msg.SendVoid(appMenu, Sel.Get("addItem:"), Msg.Send(ObjCRuntime.GetClass("NSMenuItem"), Sel.Get("separatorItem")));
        var quit = AddItem(appMenu, $"Quit {name}", "cisQuit:", "q");
        Msg.SendVoid(quit, Sel.Get("setTarget:"), _delegate);
        AddSubmenu(mainMenu, appMenu);

        var windowMenu = NewMenu("Window");
        AddItem(windowMenu, "Minimize", "performMiniaturize:", "m");
        AddItem(windowMenu, "Zoom", "performZoom:", "");
        AddSubmenu(mainMenu, windowMenu);
        Msg.SendVoid(_app, Sel.Get("setWindowsMenu:"), windowMenu);

        Msg.SendVoid(_app, Sel.Get("setMainMenu:"), mainMenu);
        foreach (var menu in (ReadOnlySpan<nint>)[mainMenu, appMenu, windowMenu]) ObjCRuntime.objc_release(menu);
    }

    private static nint NewMenu(string title) =>
        Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSMenu"), Sel.Get("alloc")), Sel.Get("initWithTitle:"), NSString.Create(title));

    private static nint AddItem(nint menu, string title, string action, string key) =>
        Msg.Send(menu, Sel.Get("addItemWithTitle:action:keyEquivalent:"), NSString.Create(title), Sel.Get(action), NSString.Create(key));

    private static void AddSubmenu(nint menu, nint submenu)
    {
        var item = Msg.Send(menu, Sel.Get("addItemWithTitle:action:keyEquivalent:"), NSString.Create(""), 0, NSString.Create(""));
        Msg.SendVoid(item, Sel.Get("setSubmenu:"), submenu);
    }
}
