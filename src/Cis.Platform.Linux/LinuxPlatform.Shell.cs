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
    // The buses to connect to, for the tests; null for the user's (see ForShell).
    private string? _sessionBusAddress;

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

    /// <summary>Connects the session bus and reads the settings, then starts what the app shows and hears on it.</summary>
    private async Task ConnectSessionAndShellAsync()
    {
        KeepLaunchToken();
        await ConnectSessionAsync().ConfigureAwait(true);
        if (_stopping || Failed || _sessionBus is not { IsConnected: true } bus) return;
        await StartShellAsync(bus).ConfigureAwait(true);
    }

    private async Task StartShellAsync(DBusConnection bus)
    {
        if (_portalSettings is { } settings) settings.Changed += OnShellSettingChanged;
        _appTile?.Start(bus);
        await WatchStatusWatcherAsync(bus).ConfigureAwait(true);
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
        StopActivation();
    }

    // ---- the shell without a compositor, for the tests --------------------------------------------------------------

    /// <summary>
    /// A platform whose UI thread is <paramref name="dispatcher"/>'s and whose session bus is at the address given, to
    /// run what it does over D-Bus without a compositor: <see cref="StartShellOnlyAsync"/>,
    /// <see cref="LaunchShellOnly"/>, <see cref="StopShellOnly"/>, each on the dispatcher's thread.
    /// </summary>
    internal static LinuxPlatform ForShell(IApplication application, Dispatcher dispatcher, string sessionBusAddress) =>
        new(application)
        {
            _dispatcher = dispatcher,
            _sessionBusAddress = sessionBusAddress,
            _quitsWithLastView = false,
        };

    /// <summary>Connects the session bus and starts the shell on it, as a run does before the launch.</summary>
    internal async Task StartShellOnlyAsync()
    {
        KeepLaunchToken();
        var bus = await ConnectSessionBusAsync().ConfigureAwait(true);
        _sessionBus = bus;
        await StartShellAsync(bus).ConfigureAwait(true);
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
