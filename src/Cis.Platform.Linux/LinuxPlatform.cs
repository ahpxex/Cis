using System.Runtime.ExceptionServices;
using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Threading;
using Microsoft.Win32.SafeHandles;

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
    // The views that are windows to assistive technology: all but popup windows, whose content is read in their owner's.
    private readonly List<LinuxView> _windows = [];
    private Dispatcher? _dispatcher;
    private FreedMemory? _freedMemory;
    private WaylandConnection? _wayland;
    private int _wakeFd = -1;
    private int _wakePosted;
    private ExceptionDispatchInfo? _failure;
    private bool _stopping;
    private bool _exited;
    private bool _launched;
    private bool _quitsWithLastView = true;
    private LinuxMedia? _media;
    private LinuxNowPlaying? _nowPlaying;
    private LinuxSpeech? _speech;
    private bool _speechLooked;
    private LinuxGamepads? _gamepads;
    private bool _mediaLoaded;
    private LinuxHid? _hid;
    private LinuxSpellChecker? _spellChecker;
    private bool _spellCheckerLoaded;
    private LinuxUserAuthentication? _userAuthentication;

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
        // Before any window's threads: see FreedMemory.
        _ = Libc.KeepLittleFreedMemory();
        _wayland = WaylandConnection.Connect();
        // The settings a run before this one read: the session read again tells only what changes from them.
        _wayland.ConfigureCursorTheme(_settings.CursorTheme, _settings.CursorSize);
        try
        {
            _wakeFd = Libc.eventfd(0, Libc.EFD_CLOEXEC | Libc.EFD_NONBLOCK);
            if (_wakeFd < 0) throw new InvalidOperationException($"No eventfd for the event loop: {Libc.Describe(Libc.Errno)}.");
            _dispatcher = new Dispatcher(Wake);
            Dispatcher.InitializeUIThread(_dispatcher);
            _freedMemory = new FreedMemory(_dispatcher);
            _wayland.Start(this);
            _dispatcher.Post(() => _dispatcher.Observe(StartSessionAsync()));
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
                EndDrags();
                StopSession();
                _freedMemory.Dispose();
                _freedMemory = null;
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
        TellSystemRun();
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

    internal void OnViewOpened(LinuxView view)
    {
        _views.Add(view);
        if (view.Kind != WindowKind.Popup) _windows.Add(view);
        _accessibility?.OnWindowsChanged();
        _gamepads?.SetInFront(IsInFront);
        view.UpdateIdleInhibitor();
    }

    internal void OnViewClosed(LinuxView view)
    {
        _views.Remove(view);
        _windows.Remove(view);
        _freedMemory?.OnRendererClosed();
        _accessibility?.OnWindowsChanged();
        _gamepads?.SetInFront(IsInFront);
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
        Log($"{what}: {text}");
    }

    private static void Log(string text)
    {
        try
        {
            Console.Error.WriteLine($"cis: {text}");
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

    public INativeMenuBar? MenuBar => null;

    /// <summary>One button in the title bar, as the desktops' own apps have it (a main menu, no row of titles).</summary>
    public WindowMenuStyle MenusInWindows => WindowMenuStyle.Button;


    /// <summary>True: popup windows are <c>xdg_popup</c>s (see <see cref="LinuxView"/>), which the compositor places.</summary>
    public bool SupportsPopupWindows => true;

    /// <summary>True: a Wayland client knows neither where its windows nor where the screens are; the compositor places its popups.</summary>
    public bool PlacesPopupWindows => true;

    public bool ShowsWindowDocuments => false;

    public bool SupportsWindowTabs => false;

    public IReadOnlyList<Screen> Screens => _wayland?.Screens ?? [];

    public Point? PointerPosition => null;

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


    public void Beep()
    {
    }

    public ActivationPolicy ActivationPolicy => ActivationPolicy.Regular;

    public bool TrySetActivationPolicy(ActivationPolicy policy) => false;

    public bool IsHidden => false;

    public bool TryHide(bool hidden) => false;

    public bool TryActivate()
    {
        // The window the user was last in, else the newest shown (see ActivateForApp).
        var view = _lastActivatedView is { IsMapped: true } last && _views.Contains(last) ? last : NewestMappedView();
        if (view is null || _wayland is not { Activation: not 0 }) return false;
        ActivateForApp(view);
        return true;
    }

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


    public IFileBookmarks? FileBookmarks => null;

    /// <summary>
    /// The system's spell checker: Enchant 2 (<see cref="LinuxSpellChecker"/>), loaded the first time it is asked for;
    /// null where Enchant (<c>libenchant-2.so.2</c>) isn't installed or has no dictionary, which is written to the
    /// standard error once.
    /// </summary>
    public ISpellChecker? SpellChecker
    {
        get
        {
            if (!_spellCheckerLoaded)
            {
                _spellChecker = LinuxSpellChecker.TryCreate(() => Dispatcher, out var why);
                _spellCheckerLoaded = true;
                if (_spellChecker is null) Console.Error.WriteLine($"cis: The platform checks no spelling: {why}.");
            }
            return _spellChecker;
        }
    }

    /// <summary>
    /// Asking the user to authenticate through polkit and the desktop's authentication agent
    /// (<see cref="LinuxUserAuthentication"/>), with the actions the app's package installs, read on the system bus as
    /// the run starts and told as it changes (<see cref="SystemEvent.UserAuthenticationChanged"/>); null before the run
    /// starts and once it ends.
    /// </summary>
    public IUserAuthentication? UserAuthentication
    {
        get
        {
            if (_dispatcher is null || _stopping) return null;
            _dispatcher.VerifyAccess();
            return StartUserAuthentication();
        }
    }

    /// <summary>Starts reading what polkit and fprintd say, once in the run.</summary>
    private LinuxUserAuthentication StartUserAuthentication() =>
        _userAuthentication ??= LinuxUserAuthentication.Start(_dispatcher!, LinuxApp.Id, SystemBusAsync, PamStack.System, () => TellSystem(SystemEvent.UserAuthenticationChanged));

    /// <summary>
    /// Playing, the cameras and recording through GStreamer 1.x (<see cref="LinuxMedia"/>), loaded the first time they
    /// are asked for; null where GStreamer (<c>libgstreamer-1.0.so.0</c>, with its <c>libgstapp</c>) isn't installed or
    /// doesn't start, which is written to the standard error once. What a player can open depends on the plugins
    /// installed: <c>gst-plugins-base</c> and <c>-good</c> for the pipelines and MP4, <c>gst-libav</c> for H.264 and AAC.
    /// </summary>
    public IMedia? Media
    {
        get
        {
            if (!_mediaLoaded)
            {
                _media = LinuxMedia.TryCreate(() => Dispatcher, permission => PermissionModel.Read(permission), () => PermissionModel.HasPortalCameras, new PortalCameras(OpenCameraRemoteAsync), out var why);
                _mediaLoaded = true;
                if (_media is null) Console.Error.WriteLine($"cis: The platform plays no media: {why}");
            }
            return _media;
        }
    }

    /// <inheritdoc/>
    /// <remarks>As an MPRIS player on the session bus (<see cref="LinuxNowPlaying"/>).</remarks>
    public INowPlaying? NowPlaying => _stopping ? null : _nowPlaying ??= new LinuxNowPlaying(this, XdgDirectories.Current.CacheHome);

    /// <inheritdoc/>
    /// <remarks>Through Speech Dispatcher (<see cref="LinuxSpeech"/>); null where it isn't installed.</remarks>
    public ISpeech? Speech
    {
        get
        {
            if (!_speechLooked)
            {
                _speech = LinuxSpeech.TryCreate(Dispatcher);
                _speechLooked = true;
            }
            return _speech;
        }
    }

    /// <inheritdoc/>
    /// <remarks>The kernel's input devices (<see cref="LinuxGamepads"/>), looked for the first time this is read.</remarks>
    public IGamepads? Gamepads => _stopping ? null : _gamepads ??= new LinuxGamepads(this);

    /// <summary>Whether a gamepad is the app's to read: one of its windows is active, or it has none (a game run full screen without a desktop, a tool).</summary>
    internal bool IsInFront => _views.Count == 0 || IsActive;

    /// <inheritdoc/>
    public IHidDevices? Hid => _hid ??= new LinuxHid(Dispatcher);

    /// <summary>
    /// Opens the portal's PipeWire connection for the cameras, on a bus connection of its own that delivers on its own
    /// thread: the app may be waiting for it on the UI thread, where the run's connection delivers.
    /// </summary>
    private async Task<SafeFileHandle> OpenCameraRemoteAsync()
    {
        using var bus = await (_sessionBusAddress is { } address ? DBusConnection.ConnectAsync(address) : DBusConnection.ConnectSessionBusAsync()).ConfigureAwait(false);
        return await CameraPortal.OpenPipeWireRemoteAsync(bus).ConfigureAwait(false);
    }

    /// <summary>
    /// The running app's updater (<see cref="LinuxUpdateInstaller"/>), read once: its folder's, where the process is run
    /// from its app's folder (<see cref="LinuxAppFolder"/>); one that only says why for an AppImage, a Flatpak or a Snap,
    /// which their own tools update; null otherwise (run by the <c>dotnet</c> host, say).
    /// </summary>
    public IUpdateInstaller? Updates
    {
        get
        {
            if (!_updatesRead)
            {
                _updates = LinuxUpdateInstaller.Create();
                _updatesRead = true;
            }
            return _updates;
        }
    }

    private IUpdateInstaller? _updates;
    private bool _updatesRead;

    /// <summary>False: Linux's desktops offer apps no message box (see <see cref="IPlatform.HasAlerts"/>), so the UI draws its alerts.</summary>
    public bool HasAlerts => false;

    public Task<AlertResult> ShowAlertAsync(AlertOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        throw new NotSupportedException("Linux's desktops have no message box for apps (IPlatform.HasAlerts is false): the UI draws its alerts.");
    }

    public IColorPanel? ColorPanel => null;

    public IFontPanel? FontPanel => null;

    public IAboutPanel? AboutPanel => null;

    AppIdentity IPlatform.Identity => Identity;

    public IPlatformView CreateView(ViewOptions options, IViewHandler handler)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handler);
        Dispatcher.VerifyAccess();
        if (Failed) throw new InvalidOperationException("The application failed; no more views open.");
        return new LinuxView(this, options, handler);
    }
}
