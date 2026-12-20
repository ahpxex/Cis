using System.Runtime.ExceptionServices;
using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// The Linux backend: Wayland windows (xdg-shell) drawn with OpenGL, or with the CPU renderer into shared memory where
/// no OpenGL 4.5 context can be made.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Run"/> runs the event loop on the calling thread, which becomes the UI thread: it waits in <c>poll</c> on
/// the Wayland connection and on an <c>eventfd</c> that posted work writes to (<see cref="Dispatcher"/>), reads the
/// compositor's events with libwayland's prepare-read protocol (so a render thread can read its own queue at the same
/// time) and dispatches them on this thread. Each window renders on its own render thread.
/// </para>
/// <para>
/// Frames are paced by the compositor: a window that drew asks for a frame callback with the frame, and produces the
/// next one when the callback comes, so a window the compositor doesn't show (on another workspace, minimized) costs
/// nothing.
/// </para>
/// <para>
/// Exceptions never cross into libwayland. One thrown by the application into the platform (from an event, a posted
/// callback or timer, a frame, or a render thread) is a failure the app doesn't come back from: the platform writes it
/// to the standard error, stops the event loop and from then on calls nothing of the app but
/// <see cref="IViewHandler.OnClosed"/>; once the loop stopped it tells the application
/// (<see cref="IApplication.OnUnhandledException"/>), closes the views and <see cref="Run"/> rethrows it. Losing the
/// connection to the compositor (it ended, or it found an error in what the platform sent) is a failure too.
/// </para>
/// <para>
/// The <c>CIS_RENDERER</c> environment variable set to <c>software</c> forces the CPU renderer.
/// </para>
/// </remarks>
public sealed partial class LinuxPlatform : IPlatform
{
    private static LinuxPlatform? s_current;

    private readonly IApplication _application;
    private readonly List<LinuxView> _views = [];
    private Dispatcher? _dispatcher;
    private WaylandConnection? _wayland;
    private int _wakeFd = -1;
    private int _wakePosted;
    private ExceptionDispatchInfo? _failure;
    private bool _stopping;
    private bool _exited;
    private bool _launched;
    private bool _quitsWithLastView = true;

    private LinuxPlatform(IApplication application)
    {
        _application = application;
        UsesGpu = !string.Equals(Environment.GetEnvironmentVariable("CIS_RENDERER"), "software", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether windows try the OpenGL renderer first (not when <c>CIS_RENDERER=software</c>).</summary>
    internal bool UsesGpu { get; set; }

    /// <summary>The connection to the compositor and the globals bound on it, while the platform runs.</summary>
    internal WaylandConnection Wayland => _wayland ?? throw new InvalidOperationException("The platform is not running.");

    /// <summary>
    /// Runs <paramref name="application"/> on the calling thread until its last view closed (the user closed the
    /// windows, or the application disposed them). Once it returned, it may be called again.
    /// </summary>
    /// <exception cref="InvalidOperationException">An application is already running.</exception>
    /// <exception cref="PlatformNotSupportedException">
    /// There is no Wayland compositor to connect to (<c>WAYLAND_DISPLAY</c>), or it lacks what every window needs.
    /// </exception>
    /// <exception cref="Exception">
    /// The first exception the application threw into the platform, rethrown with its stack trace (see
    /// <see cref="IApplication.OnUnhandledException"/>). Its render threads have stopped and its views are closed.
    /// </exception>
    public static void Run(IApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);
        var platform = new LinuxPlatform(application);
        if (Interlocked.CompareExchange(ref s_current, platform, null) is not null) throw new InvalidOperationException("An application is already running.");
        try
        {
            platform.RunOnThisThread();
        }
        finally
        {
            Volatile.Write(ref s_current, null);
        }
        platform._failure?.Throw();
    }

    private unsafe void RunOnThisThread()
    {
        _wayland = WaylandConnection.Connect();
        try
        {
            _wakeFd = Libc.eventfd(0, Libc.EFD_CLOEXEC | Libc.EFD_NONBLOCK);
            if (_wakeFd < 0) throw new InvalidOperationException($"No eventfd for the event loop: {Libc.Describe(Libc.Errno)}.");
            _dispatcher = new Dispatcher(Wake);
            Dispatcher.InitializeUIThread(_dispatcher);
            _wayland.Start(this);
            _dispatcher.Post(OnLaunched);
            try
            {
                Loop();
            }
            finally
            {
                _stopping = true;
                // The loop ended as it should (the last view closed): the app is told it is ending, unless it failed.
                TellExiting();
                // Views still open here only if the application failed, and it is told before they close.
                TellFailure();
                foreach (var view in _views.ToArray()) view.Dispose();
                Dispatcher.ResetUIThread();
            }
        }
        finally
        {
            if (_wakeFd >= 0) _ = Libc.close(_wakeFd);
            _wakeFd = -1;
            _wayland.Dispose();
            _wayland = null;
        }
    }

    /// <summary>
    /// The event loop: runs posted work, produces the frames that are due, sends what was asked of the compositor, and
    /// waits for its events or for posted work, until <see cref="Stop"/>.
    /// </summary>
    private unsafe void Loop()
    {
        var display = _wayland!.Display;
        var fds = stackalloc Libc.PollFd[2];
        fds[0].Fd = WaylandClient.wl_display_get_fd(display);
        fds[1].Fd = _wakeFd;
        while (!_stopping)
        {
            RunPending();
            if (_stopping) break;
            ProduceDueFrames();
            if (_stopping) break;
            Dispatch();
            if (_stopping) break;

            // Read the compositor's events: first whatever libwayland already queued, then from the socket.
            while (WaylandClient.wl_display_prepare_read(display) != 0)
            {
                Dispatch();
                if (_stopping) break;
            }
            if (_stopping) break;
            var flushed = WaylandClient.wl_display_flush(display);
            if (flushed < 0 && Libc.Errno != Libc.EAGAIN)
            {
                WaylandClient.wl_display_cancel_read(display);
                Lost();
                break;
            }
            fds[0].Events = (short)(Libc.POLLIN | (flushed < 0 ? Libc.POLLOUT : 0));
            fds[1].Events = Libc.POLLIN;
            fds[0].Revents = fds[1].Revents = 0;
            var timeout = HasDueFrames ? 0 : -1;
            var ready = Libc.poll(fds, 2, timeout);
            if (ready < 0 && Libc.Errno != Libc.EINTR)
            {
                WaylandClient.wl_display_cancel_read(display);
                throw new InvalidOperationException($"poll failed: {Libc.Describe(Libc.Errno)}.");
            }
            if (ready > 0 && (fds[0].Revents & (Libc.POLLIN | Libc.POLLERR | Libc.POLLHUP)) != 0)
            {
                if (WaylandClient.wl_display_read_events(display) < 0)
                {
                    Lost();
                    break;
                }
            }
            else
            {
                WaylandClient.wl_display_cancel_read(display);
            }
            Dispatch();
        }
    }

    /// <summary>Dispatches the events libwayland queued for the UI thread, rethrowing what a handler threw.</summary>
    private void Dispatch()
    {
        if (WaylandClient.wl_display_dispatch_pending(_wayland!.Display) < 0)
        {
            Lost();
            return;
        }
        try
        {
            WaylandProxies.ThrowIfDispatchFailed();
        }
        catch (Exception e)
        {
            ReportFailure(e);
        }
    }

    /// <summary>The connection to the compositor broke: a failure, which says why when the compositor said.</summary>
    private void Lost()
    {
        if (_stopping) return;
        ReportFailure(_wayland!.DescribeError());
        Stop();
    }

    private unsafe void Wake()
    {
        if (Interlocked.Exchange(ref _wakePosted, 1) == 1) return;
        var fd = _wakeFd;
        if (fd < 0)
        {
            Volatile.Write(ref _wakePosted, 0);
            return;
        }
        var one = 1UL;
        _ = Libc.write(fd, &one, sizeof(ulong));
    }

    private unsafe void RunPending()
    {
        if (Volatile.Read(ref _wakePosted) == 1)
        {
            ulong count;
            _ = Libc.read(_wakeFd, &count, sizeof(ulong));
            Volatile.Write(ref _wakePosted, 0);
        }
        // Once the application failed, posted work no longer runs (the dispatcher is shut down): only the loop stops.
        if (Failed)
        {
            Stop();
            return;
        }
        _dispatcher?.RunPending();
    }

    /// <summary>Whether some view has a frame to produce now, so the loop only looks for events before it does.</summary>
    private bool HasDueFrames
    {
        get
        {
            foreach (var view in _views)
            {
                if (view.HasDueFrame) return true;
            }
            return Volatile.Read(ref _wakePosted) == 1;
        }
    }

    private void ProduceDueFrames()
    {
        if (Failed) return;
        foreach (var view in _views.ToArray())
        {
            if (view.HasDueFrame) view.ProduceDueFrame();
            if (_stopping) return;
        }
    }

    private void OnLaunched()
    {
        if (Failed) return;
        _launched = true;
        _application.OnLaunched(this);
        if (!Failed && _views.Count == 0 && _quitsWithLastView) Stop();
    }

    private void TellExiting()
    {
        if (_exited || Failed || !_launched) return;
        _exited = true;
        _application.OnExiting();
    }

    private void TellFailure()
    {
        if (_failure is not { } failure) return;
        try
        {
            _application.OnUnhandledException(failure.SourceException);
        }
        catch (Exception e)
        {
            Log("The application threw while told it failed", e);
        }
    }

    /// <summary>Stops the event loop, from the UI thread.</summary>
    internal void Stop() => _stopping = true;

    internal void OnViewOpened(LinuxView view) => _views.Add(view);

    internal void OnViewClosed(LinuxView view)
    {
        _views.Remove(view);
        // Panels and popup windows don't keep the app running: they close with it.
        if (_quitsWithLastView && _launched && !HasStandardView) Stop();
    }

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

    /// <summary>The views open now.</summary>
    internal IReadOnlyList<LinuxView> Views => _views;

    /// <summary>Ends focus automation holds on every view but <paramref name="except"/>: the keyboard is one view's at a time.</summary>
    internal void ReleaseHeldFocus(LinuxView except)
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
    /// the failure <see cref="Run"/> rethrows, and stops the event loop. Callable from any thread; never throws.
    /// </summary>
    internal static void ReportFailure(Exception exception)
    {
        var platform = Volatile.Read(ref s_current);
        var first = platform is not null && Interlocked.CompareExchange(ref platform._failure, ExceptionDispatchInfo.Capture(exception), null) is null;
        Log(first ? "The application failed and stops" : "The application threw again as it stopped", exception);
        if (platform is null) return;
        platform._dispatcher?.Shutdown();
        if (platform._dispatcher?.CheckAccess() == true) platform.Stop();
        else platform.Wake();
    }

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
            Console.Error.WriteLine($"cis: {what}: {text}");
        }
        catch (Exception)
        {
            // Nowhere left to write it.
        }
    }

    // ---- IPlatform -----------------------------------------------------------------------------------------

    public bool SupportsMultipleViews => true;

    public KeyBindingStyle KeyBindings => KeyBindingStyle.Pc;

    public SystemNames SystemNames => LinuxDesktop.Names;

    public IClipboard Clipboard => _wayland?.Clipboard ?? throw new InvalidOperationException("The platform is not running.");

    public ISystemFonts Fonts => InstalledFonts;

    public Dispatcher Dispatcher => _dispatcher ?? throw new InvalidOperationException("The platform is not running.");

    public bool HasInstalledIcon => false;

    public void SetApplicationIcon(Bitmap? icon)
    {
    }

    public bool OpenUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return false;
    }

    public INativeMenuBar? MenuBar => null;

    public bool MenuBarInWindows => true;

    public IAppTile? AppTile => null;

    public INotifications? Notifications => null;

    public ISecretStore? Secrets => null;

    public bool SupportsPopupWindows => false;

    public bool ShowsWindowDocuments => false;

    public bool SupportsWindowTabs => false;

    public bool SupportsStatusItems => false;

    public IStatusItem CreateStatusItem(Action? pressed) => throw new NotSupportedException("There is no status area on this platform yet.");

    public IReadOnlyList<Screen> Screens => _wayland?.Screens ?? [];

    public Point? PointerPosition => null;

    public SystemColors? GetSystemColors(ColorScheme scheme) => null;

    /// <summary>
    /// The user's light or dark appearance, which the views report: the desktop portal's <c>color-scheme</c> setting
    /// (roadmap 2.3 item 8); light until it is read.
    /// </summary>
    internal ColorScheme ColorScheme { get; private set; } = ColorScheme.Light;

    public InputSettings InputSettings => InputSettings.Default;

    public bool IsActive
    {
        get
        {
            foreach (var view in _views)
            {
                if (view.IsActivated) return true;
            }
            return false;
        }
    }

    public bool IsSessionLocked => false;

    public PowerState Power => default;

    public IDisposable? PreventSleep(SleepPrevention what, string reason) => null;

    public void Beep()
    {
    }

    public void RegisterDataTypes(IReadOnlyList<string> types) => ArgumentNullException.ThrowIfNull(types);

    public ActivationPolicy ActivationPolicy => ActivationPolicy.Regular;

    public bool TrySetActivationPolicy(ActivationPolicy policy) => false;

    public bool IsHidden => false;

    public bool TryHide(bool hidden) => false;

    public bool TryActivate() => false;

    public bool QuitsWithLastView
    {
        get => _quitsWithLastView;
        set => _quitsWithLastView = value;
    }

    public bool Quit()
    {
        Dispatcher.VerifyAccess();
        foreach (var view in _views.ToArray())
        {
            if (!view.AskToClose()) return false;
        }
        Stop();
        return true;
    }

    public bool RevealFile(string path) => false;

    public bool OpenFile(string path) => false;

    public Task<string?> MoveToTrashAsync(string path) => Task.FromException<string?>(new IOException("Moving to the trash isn't there yet on Linux (roadmap 2.3 item 10)."));

    public IRecentDocuments? RecentDocuments => null;

    public IReadOnlyList<string> UrlSchemes => [];

    public IGlobalShortcuts? GlobalShortcuts => null;

    public ILaunchAtLogin? LaunchAtLogin => null;

    public IFileBookmarks? FileBookmarks => null;

    public ISpellChecker? SpellChecker => null;

    public IPermissions? Permissions => null;

    public IUserAuthentication? UserAuthentication => null;

    public IMedia? Media => null;

    public IUpdateInstaller? Updates => null;

    public IScreenCapture? ScreenCapture => null;

    public Task<AlertResult> ShowAlertAsync(AlertOptions options) =>
        throw new NotSupportedException("The system's message box isn't there yet on Linux (roadmap 2.3 item 10).");

    public IColorPanel? ColorPanel => null;

    public IFontPanel? FontPanel => null;

    public IPlatformView CreateView(ViewOptions options, IViewHandler handler)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handler);
        Dispatcher.VerifyAccess();
        if (Failed) throw new InvalidOperationException("The application failed; no more views open.");
        return new LinuxView(this, options, handler);
    }
}
