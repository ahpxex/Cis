using System.Diagnostics.CodeAnalysis;
using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// What the app shows and hears outside its windows, over D-Bus: the dock's icon (<see cref="LinuxAppTile"/>), status
/// items in the tray, and the tokens that bring windows forward.
/// </summary>
/// <remarks>
/// Started on the session bus once it is connected, before the application is launched where that is quick enough (the
/// launch waits for the bus at most <see cref="s_settingsWait"/>), so what the app reads as it launches (whether there
/// is a tray) is already known; stopped before the bus is closed, as the run ends, which takes everything the app shows
/// outside its windows away.
/// </remarks>
[SuppressMessage("Reliability", "CA1001:Types that own disposable fields should be disposable",
    Justification = "It lasts one run: what it holds goes as Run returns (StopShell, StopSession).")]
public sealed partial class LinuxPlatform
{
    private LinuxAppTile? _appTile;
    private LinuxGlobalShortcuts? _globalShortcuts;
    // The buses to connect to, for the tests; null for the user's (see ForShell).
    private string? _sessionBusAddress;
    private string? _systemBusAddress;

    /// <inheritdoc/>
    /// <remarks>
    /// The app's icon in the dock, through the Unity launcher API (<see cref="LinuxAppTile"/>); null only before the run.
    /// </remarks>
    public IAppTile? AppTile
    {
        get
        {
            if (_dispatcher is null) return null;
            _dispatcher.VerifyAccess();
            if (_appTile is null && !_stopping)
            {
                _appTile = new LinuxAppTile(this);
                if (_sessionBus is { IsConnected: true } bus) _appTile.Start(bus);
            }
            return _appTile;
        }
    }

    /// <summary>A connection of its own to the session bus, delivering on the UI thread: for what owns a name or objects of its own on it.</summary>
    internal Task<DBusConnection> ConnectSessionBusAsync()
    {
        var options = new DBusConnectionOptions { Context = new DispatcherSynchronizationContext(Dispatcher) };
        return _sessionBusAddress is { } address ? DBusConnection.ConnectAsync(address, options) : DBusConnection.ConnectSessionBusAsync(options);
    }

    /// <summary>
    /// A connection of its own to the system bus for polkit's authority, delivering on its reader thread, so that what
    /// the authority says can be waited for on the UI thread (<see cref="LinuxUserAuthentication"/>).
    /// </summary>
    private Task<DBusConnection> ConnectAuthorityBusAsync() =>
        _systemBusAddress is { } address ? DBusConnection.ConnectAsync(address) : DBusConnection.ConnectSystemBusAsync();

    /// <summary>A connection to the system bus, delivering on the UI thread.</summary>
    internal Task<DBusConnection> ConnectSystemBusAsync()
    {
        var options = new DBusConnectionOptions { Context = new DispatcherSynchronizationContext(Dispatcher) };
        return _systemBusAddress is { } address ? DBusConnection.ConnectAsync(address, options) : DBusConnection.ConnectSystemBusAsync(options);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Through the desktop portal's GlobalShortcuts (<see cref="LinuxGlobalShortcuts"/>), where the portal has it; null
    /// elsewhere (sway, GNOME before 48), and before the launch.
    /// </remarks>
    public IGlobalShortcuts? GlobalShortcuts
    {
        get
        {
            _dispatcher?.VerifyAccess();
            return _globalShortcuts;
        }
    }

    /// <summary>
    /// Registers the app's links and reads what the desktop started the run to open (<see cref="StartSystemRuns"/>),
    /// connects the session bus and reads the settings, then starts what the app shows and hears on it.
    /// </summary>
    private async Task ConnectSessionAndShellAsync()
    {
        StartSystemRuns();
        KeepLaunchToken();
        var system = StartSystemAsync();
        await ConnectSessionAsync().ConfigureAwait(true);
        if (_stopping || Failed || _sessionBus is not { IsConnected: true } bus)
        {
            await system.ConfigureAwait(true);
            return;
        }
        await Task.WhenAll(StartShellAsync(bus), system).ConfigureAwait(true);
    }

    private async Task StartShellAsync(DBusConnection bus)
    {
        if (_portalSettings is { } settings) settings.Changed += OnShellSettingChanged;
        _appTile?.Start(bus);
        await Task.WhenAll(WatchStatusWatcherAsync(bus), OpenGlobalShortcutsAsync()).ConfigureAwait(true);
    }

    /// <summary>Opens the portal's GlobalShortcuts on a connection of their own (see <see cref="GlobalShortcutsPortal"/>), if the portal has them.</summary>
    private async Task OpenGlobalShortcutsAsync()
    {
        DBusConnection? connection = null;
        try
        {
            connection = await ConnectSessionBusAsync().ConfigureAwait(true);
            var portal = await GlobalShortcutsPortal.OpenAsync(connection, LinuxApp.Id).ConfigureAwait(true);
            if (portal is null || _stopping)
            {
                portal?.Dispose();
                connection.Dispose();
                return;
            }
            _globalShortcuts = new LinuxGlobalShortcuts(this, connection, portal);
        }
        catch (DBusException e)
        {
            connection?.Dispose();
            if (!_stopping) Log("The desktop portal's global shortcuts can't be used", e);
        }
    }

    private void OnShellSettingChanged(string @namespace, string key, DBusValue value)
    {
        if (Failed || _stopping) return;
        UpdateStatusIcons();
    }

    /// <summary>Takes away what the app shows outside its windows; the bus is still connected.</summary>
    private void StopShell()
    {
        if (_portalSettings is { } settings) settings.Changed -= OnShellSettingChanged;
        StopStatusItems();
        _appTile?.Dispose();
        _globalShortcuts?.Dispose();
        _globalShortcuts = null;
        StopSystem();
        StopActivation();
    }

    // ---- the shell without a compositor, for the tests --------------------------------------------------------------

    /// <summary>
    /// A platform whose UI thread is <paramref name="dispatcher"/>'s and whose session (and system) bus is at the
    /// address given (without a system bus address, the system bus isn't used), to run what it does over D-Bus without
    /// a compositor: <see cref="StartShellOnlyAsync"/>,
    /// <see cref="LaunchShellOnly"/>, <see cref="StopShellOnly"/>, each on the dispatcher's thread.
    /// </summary>
    internal static LinuxPlatform ForShell(IApplication application, Dispatcher dispatcher, string sessionBusAddress, string? systemBusAddress = null) =>
        new(application)
        {
            _dispatcher = dispatcher,
            _sessionBusAddress = sessionBusAddress,
            _systemBusAddress = systemBusAddress,
            _quitsWithLastView = false,
        };

    /// <summary>Connects the session bus and starts the shell on it, as a run does before the launch.</summary>
    internal async Task StartShellOnlyAsync()
    {
        KeepLaunchToken();
        var system = _systemBusAddress is null ? NoSystemBus() : StartSystemAsync();
        var bus = await ConnectSessionBusAsync().ConfigureAwait(true);
        _sessionBus = bus;
        await Task.WhenAll(StartShellAsync(bus), system).ConfigureAwait(true);
    }

    private Task NoSystemBus()
    {
        _systemBusStarted.TrySetResult(null);
        return Task.CompletedTask;
    }

    /// <summary>Launches the application, as the run does once the session started.</summary>
    internal void LaunchShellOnly() => OnLaunched();

    /// <summary>Ends as a run does: the application is told it exits, the shell stops and the bus closes.</summary>
    internal void StopShellOnly()
    {
        _stopping = true;
        TellExiting();
        StopSession();
    }
}
