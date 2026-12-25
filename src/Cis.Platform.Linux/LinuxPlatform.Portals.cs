using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The desktop's services the app reaches over D-Bus: the desktop portal (file dialogs, opening URLs and files, the
/// trash in a sandbox, notifications, keeping awake, printing, opening at login) and the freedesktop services beside it
/// (the notification server, the secret service, the file manager, systemd-logind), as <see cref="DesktopServices"/>
/// found them when the session bus connected.
/// </summary>
/// <remarks>
/// <para>
/// What the bus offers is read as the run starts, along with the settings and within the same wait before the launch
/// (<see cref="s_settingsWait"/>); a service used before then waits for it. Outside a sandbox the services are used
/// directly where they tell or do more than the portal (where a trashed file went, a notification for any app, the
/// file selected in the file manager); in a sandbox the portal is the way (<see cref="LinuxSandbox"/>).
/// </para>
/// <para>
/// The screens are captured through the portal's ScreenCast, its PipeWire streams read with GStreamer
/// (<see cref="LinuxScreenCapture"/>): the portal's Screenshot takes one picture of what the user chooses in its own
/// dialog, which no recording comes of.
/// </para>
/// </remarks>
public sealed partial class LinuxPlatform
{
    private readonly TaskCompletionSource<DesktopServices> _services = new();
    private DesktopHost? _desktop;
    private DesktopOpener? _opener;
    private LinuxScreenCapture? _screenCapture;
    private LinuxNotifications? _notifications;
    private LinuxSecretStore? _secrets;
    private LinuxLaunchAtLogin? _launchAtLogin;
    private bool _launchAtLoginMade;
    private readonly List<SleepInhibition> _inhibitions = [];

    /// <summary>What the session bus offers, once read; <see cref="DesktopServices.None"/> without a bus.</summary>
    internal Task<DesktopServices> ServicesAsync => _services.Task;

    /// <summary>What the platform gives the desktop services.</summary>
    internal DesktopHost Desktop => _desktop ??= new DesktopHost
    {
        Dispatcher = Dispatcher,
        SessionBus = () => _sessionBus,
        Services = () => _services.Task,
        IsSandboxed = LinuxSandbox.IsSandboxed,
        Logger = Log,
        NotificationResponded = OnNotificationResponded,
        NotificationDismissed = OnNotificationDismissed,
        ActivationToken = () => _wayland is { } wayland ? ActivationToken.RequestAsync(wayland, _views) : Task.FromResult<string?>(null),
        ActiveParentWindow = ActiveParentWindowAsync,
    };

    private DesktopOpener Opener => _opener ??= new DesktopOpener(Desktop, XdgDirectories.Current);

    /// <summary>Reads what <paramref name="bus"/> offers (see the remarks); once, as the bus connects.</summary>
    private void ProbeServices(DBusConnection bus)
    {
        _dispatcher!.Observe(Probe());

        async Task Probe()
        {
            try
            {
                var services = await DesktopServices.ProbeAsync(bus, Log, LinuxSandbox.AppId).ConfigureAwait(true);
                _services.TrySetResult(services);
                if (_stopping) return;
                var session = services.Inhibit >= 3 ? WatchPortalSessionAsync(bus) : Task.CompletedTask;
                if (LinuxSandbox.IsSandboxed) await WatchPortalPowerProfileAsync(bus).ConfigureAwait(true);
                await session.ConfigureAwait(true);
            }
            catch (Exception)
            {
                _services.TrySetResult(DesktopServices.None);
                throw;
            }
        }
    }

    /// <summary>Ends what the services hold as the run ends: screen captures, inhibitions, notifications' listening, the secrets' connection, the cameras', the location's, the permissions' following.</summary>
    private void StopDesktopServices()
    {
        _services.TrySetResult(DesktopServices.None);
        _screenCapture?.EndWithRun();
        foreach (var inhibition in _inhibitions.ToArray()) inhibition.Dispose();
        _notifications?.Dispose();
        _notifications = null;
        _secrets?.Dispose();
        _secrets = null;
        _media?.Dispose();
        _gamepads?.Dispose();
        _gamepads = null;
        _hid?.Dispose();
        _hid = null;
        _permissions?.Dispose();
        _permissions = null;
        _location?.Dispose();
        _location = null;
    }

    /// <summary>What was read, or nothing while it is being read.</summary>
    private DesktopServices KnownServices => _services.Task.IsCompletedSuccessfully ? _services.Task.Result : DesktopServices.None;

    private bool ServicesKnown => _services.Task.IsCompleted;

    private Task<string> ActiveParentWindowAsync()
    {
        foreach (var view in _views)
        {
            if (view.IsActivated) return view.ParentWindowAsync();
        }
        return Task.FromResult("");
    }

    // ---- IPlatform -----------------------------------------------------------------------------------------

    /// <inheritdoc/>
    /// <remarks><c>xdg-open</c>, or the desktop portal in a sandbox (<see cref="DesktopOpener"/>).</remarks>
    public bool OpenUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        Dispatcher.VerifyAccess();
        return Opener.OpenUrl(url);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The desktop's notification server or the portal's notifications (<see cref="LinuxNotifications"/>); null when the
    /// session bus has neither.
    /// </remarks>
    public INotifications? Notifications
    {
        get
        {
            if (ServicesKnown && KnownServices is { HasNotificationServer: false, Notification: null }) return null;
            return _notifications ??= new LinuxNotifications(Desktop);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The freedesktop Secret Service (<see cref="LinuxSecretStore"/>): GNOME Keyring, KWallet, KeePassXC; null when the
    /// session bus has none, running or startable.
    /// </remarks>
    public ISecretStore? Secrets
    {
        get
        {
            if (ServicesKnown && !KnownServices.HasSecretService) return null;
            return _secrets ??= LinuxSecretStore.OnSessionBus();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The desktop portal's Inhibit, or systemd-logind and the screen saver, and for the screens Wayland idle
    /// inhibitors on the app's windows (<see cref="SleepInhibition"/>).
    /// </remarks>
    public IDisposable? PreventSleep(SleepPrevention what, string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        Dispatcher.VerifyAccess();
        var inhibition = SleepInhibition.Start(Desktop, SystemBusAsync, what, reason, released =>
        {
            _inhibitions.Remove(released);
            if (released.What == SleepPrevention.Display) UpdateIdleInhibitors();
        });
        _inhibitions.Add(inhibition);
        if (what == SleepPrevention.Display) UpdateIdleInhibitors();
        return inhibition;
    }

    /// <summary>Whether the app's windows keep the compositor from going idle: while an inhibition of the screens is held.</summary>
    internal bool InhibitsIdle
    {
        get
        {
            foreach (var inhibition in _inhibitions)
            {
                if (inhibition.What == SleepPrevention.Display) return true;
            }
            return false;
        }
    }

    /// <summary>Puts or takes the windows' idle inhibitors as <see cref="InhibitsIdle"/> says.</summary>
    private void UpdateIdleInhibitors()
    {
        foreach (var view in _views) view.UpdateIdleInhibitor();
    }

    /// <inheritdoc/>
    /// <remarks>The file manager's <c>ShowItems</c> or <c>xdg-open</c> on its folder, or the portal's <c>OpenDirectory</c> in a sandbox (<see cref="DesktopOpener"/>).</remarks>
    public bool RevealFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        Dispatcher.VerifyAccess();
        return Opener.RevealFile(path);
    }

    /// <inheritdoc/>
    /// <remarks><c>xdg-open</c>, or the portal's <c>OpenFile</c> in a sandbox (<see cref="DesktopOpener"/>).</remarks>
    public bool OpenFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        Dispatcher.VerifyAccess();
        return Opener.OpenFile(path);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Outside a sandbox, into the freedesktop trash the file managers read (<see cref="FreedesktopTrash"/>), giving where
    /// it went. In a sandbox, through the portal's <c>TrashFile</c>, which doesn't say where (null).
    /// </remarks>
    public Task<string?> MoveToTrashAsync(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" isn't a full path.", nameof(path));
        Dispatcher.VerifyAccess();
        if (Desktop.IsSandboxed && _sessionBus is { } bus && KnownServices.Trash is not null) return Dispatcher.Complete(TrashWithPortalAsync(bus, path));
        var home = FreedesktopTrash.HomeTrash;
        return Dispatcher.Complete(Task.Run<string?>(() => FreedesktopTrash.Trash(path, home, DateTime.Now)));
    }

    internal static async Task<string?> TrashWithPortalAsync(DBusConnection bus, string path)
    {
        if (!Path.Exists(path)) throw new FileNotFoundException($"There is nothing at \"{path}\".", path);
        using var handle = Libc.Open(path, Libc.O_PATH);
        var call = DBusMessageWriter.MethodCall(PortalRequest.PortalName, PortalRequest.PortalPath, PortalInterfaces.Trash, "TrashFile", "h");
        call.WriteUnixFd(handle);
        uint result;
        try
        {
            result = await bus.CallAsync(call, static reply =>
            {
                reply.ExpectSignature("u");
                return reply.GetReader().ReadUInt32();
            }).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            throw new IOException($"The desktop portal can't move \"{path}\" into the trash: {e.ErrorMessage ?? e.ErrorName}", e);
        }
        return result == 1 ? null : throw new IOException($"The desktop portal couldn't move \"{path}\" into the trash.");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// An autostart entry, or in a sandbox the portal's Background (<see cref="LinuxLaunchAtLogin"/>); null when the
    /// <c>dotnet</c> host runs the app.
    /// </remarks>
    public ILaunchAtLogin? LaunchAtLogin
    {
        get
        {
            if (!_launchAtLoginMade)
            {
                _launchAtLoginMade = true;
                _launchAtLogin = LinuxLaunchAtLogin.Create(Desktop, Opener);
            }
            return _launchAtLogin;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// None: WebKitGTK is a GTK widget, drawn inside a GTK window, and on Wayland no client's surface goes inside another
    /// client's window; WPE WebKit draws into an app's buffers, but no desktop has it installed.
    /// </remarks>
    public IWebViews? WebViews => null;

    /// <inheritdoc/>
    /// <remarks>None: the app opens the browser itself.</remarks>
    public IBrowserSignIn? BrowserSignIn => null;

    /// <inheritdoc/>
    /// <remarks>
    /// The desktop portal's ScreenCast, its PipeWire streams read with GStreamer (<see cref="LinuxScreenCapture"/>);
    /// null where the portal has no ScreenCast (once the desktop's services are read), or where GStreamer, PipeWire's
    /// GStreamer source (<c>pipewiresrc</c>), <c>videoconvert</c> or <c>appsink</c> isn't installed; and before the run.
    /// </remarks>
    public IScreenCapture? ScreenCapture
    {
        get
        {
            if (_dispatcher is null) return null;
            _dispatcher.VerifyAccess();
            if (ServicesKnown && KnownServices.ScreenCast is null) return null;
            if (!s_screenCastReadable.Value) return null;
            return _screenCapture ??= new LinuxScreenCapture(this);
        }
    }

    /// <summary>Whether GStreamer can read a screen cast's streams: it loads, and has the elements a capture is made of.</summary>
    private static readonly Lazy<bool> s_screenCastReadable = new(() =>
    {
        if (!GStreamer.TryInitialize(out var why))
        {
            Console.Error.WriteLine($"cis: The platform captures no screens: {why}");
            return false;
        }
        foreach (var element in (ReadOnlySpan<string>)["pipewiresrc", "videoconvert", "appsink"])
        {
            if (Gst.HasElement(element)) continue;
            Console.Error.WriteLine($"cis: The platform captures no screens: GStreamer's {element} isn't installed.");
            return false;
        }
        return true;
    });

    /// <summary>A response to one of the app's notifications: the app is told, and comes forward by the token that came with it.</summary>
    private void OnNotificationResponded(NotificationResponse response, string? activationToken)
    {
        if (Failed || !_launched || _stopping) return;
        if (activationToken is not null && _wayland is { Activation: not 0 } wayland)
        {
            foreach (var view in _views)
            {
                if (view.Toplevel == 0) continue;
                XdgActivationV1.Activate(wayland.Activation, activationToken, view.Surface);
                break;
            }
        }
        _application.OnNotificationResponse(response);
    }

    private void OnNotificationDismissed(string id)
    {
        if (!Failed && _launched && !_stopping) _application.OnNotificationDismissed(id);
    }
}
