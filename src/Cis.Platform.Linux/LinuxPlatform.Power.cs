using Cis.Interop.Linux;
using Microsoft.Win32.SafeHandles;

namespace Cis.Platform.Linux;

/// <summary>
/// The user's session and the computer's power, from systemd-logind (<c>org.freedesktop.login1</c>) and UPower
/// (<c>org.freedesktop.UPower</c>) on the system bus.
/// </summary>
/// <remarks>
/// <para>
/// The session is the one the app runs in (logind's <c>GetSessionByPID</c>), or, for an app started outside one (by a
/// systemd user unit), the user's graphical session. It counts as locked while the screen locker says it is
/// (<c>LockedHint</c>) and while it isn't the active session of its seat (the user switched to another user's, or to a
/// text console), as <see cref="IPlatform.IsSessionLocked"/> says; a change is told as
/// <see cref="SystemEvent.SessionLocked"/> or <see cref="SystemEvent.SessionUnlocked"/>.
/// </para>
/// <para>
/// logind signals <c>PrepareForSleep</c> before the computer sleeps and after it woke (<see cref="SystemEvent.WillSleep"/>,
/// <see cref="SystemEvent.Woke"/>). It waits for the apps that hold a delay lock, at most a few seconds
/// (<c>InhibitDelayMaxSec</c>, 5 by default), so the platform holds one while the computer is awake and lets it go once
/// the app was told and the work it posted on being told ran: the app has the time it needs to finish what can't wait,
/// up to that limit, as on other systems.
/// </para>
/// <para>
/// The power is UPower's: on the battery (<c>OnBattery</c>) or the mains, and the charge of the display device (the
/// batteries together) when it is a battery that is there. Without UPower (a desktop that has none running) the source
/// is <see cref="PowerSource.Unknown"/>. Changes are told as <see cref="SystemEvent.PowerChanged"/>.
/// </para>
/// <para>
/// The system bus is connected as the run starts, along with the session bus, and what logind and UPower say is read
/// before the launch where that is quick enough, so the app starts with it; nothing is told before the launch. What
/// polkit and fprintd say of authenticating the user is read on it too, without the launch waiting for it
/// (<see cref="LinuxUserAuthentication"/>). Without a system bus,
/// logind or UPower the session counts as unlocked and the power as unknown.
/// </para>
/// </remarks>
public sealed partial class LinuxPlatform
{
    private const string LoginSessionInterface = "org.freedesktop.login1.Session";
    private const string LoginUserInterface = "org.freedesktop.login1.User";
    private const string UPowerName = "org.freedesktop.UPower";
    private const string UPowerPath = "/org/freedesktop/UPower";
    private const string UPowerInterface = "org.freedesktop.UPower";
    private const string DisplayDevicePath = "/org/freedesktop/UPower/devices/DisplayDevice";
    private const string DeviceInterface = "org.freedesktop.UPower.Device";

    private readonly List<IDisposable> _systemMatches = [];
    private readonly Dictionary<string, DBusValue> _upower = [];
    private readonly Dictionary<string, DBusValue> _displayDevice = [];
    private DBusConnection? _systemBus;
    private readonly TaskCompletionSource<DBusConnection?> _systemBusStarted = new();
    private string? _loginSession;
    private bool _sessionLockedHint;
    private bool _sessionActive = true;
    private bool _isSessionLocked;
    private bool _hasUPower;
    private PowerState _power;
    private SafeFileHandle? _sleepDelay;
    private bool _takingSleepDelay;

    /// <inheritdoc/>
    /// <remarks>logind's word on the app's session (see the remarks of the class).</remarks>
    public bool IsSessionLocked
    {
        get
        {
            _dispatcher?.VerifyAccess();
            return _isSessionLocked;
        }
    }

    /// <inheritdoc/>
    /// <remarks>UPower's (see the remarks of the class).</remarks>
    public PowerState Power
    {
        get
        {
            _dispatcher?.VerifyAccess();
            return _power;
        }
    }

    /// <summary>The login session followed, for the tests; null when none was found.</summary>
    internal string? LoginSession => _loginSession;

    /// <summary>Whether a sleep delay lock is held now, for the tests.</summary>
    internal bool HoldsSleepDelay => _sleepDelay is not null;

    /// <summary>
    /// The system bus the run connected as it started (for what else is asked of logind, such as keeping awake), once
    /// it is connected; null without one, and once the run ends.
    /// </summary>
    private Task<DBusConnection?> SystemBusAsync() => _systemBusStarted.Task;

    /// <summary>Connects the system bus and follows the session and power on it.</summary>
    private async Task StartSystemAsync()
    {
        DBusConnection bus;
        try
        {
            bus = await ConnectSystemBusAsync().ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            // As in a sandbox that keeps it from the app: nothing failed that a stack trace would explain.
            if (!_stopping) Log($"There is no system bus, so the session counts as unlocked and the power as unknown ({e.Message})");
            _systemBusStarted.TrySetResult(null);
            return;
        }
        if (_stopping)
        {
            bus.Dispose();
            _systemBusStarted.TrySetResult(null);
            return;
        }
        _systemBus = bus;
        _systemBusStarted.TrySetResult(bus);
        // Authenticating the user is read on it too, but not waited for: what polkit and fprintd say is told as it comes.
        _ = StartUserAuthentication();
        await Task.WhenAll(WatchLoginAsync(bus), WatchPowerAsync(bus), WatchPowerProfileAsync(bus), FindGeoClueAsync(bus)).ConfigureAwait(true);
    }

    private void StopSystem()
    {
        _systemBusStarted.TrySetResult(null);
        // A check under way is cancelled, its dialog closed.
        _userAuthentication?.Dispose();
        _userAuthentication = null;
        foreach (var match in _systemMatches) match.Dispose();
        _systemMatches.Clear();
        _idleTime?.Dispose();
        _idleTime = null;
        _sleepDelay?.Dispose();
        _sleepDelay = null;
        _systemBus?.Dispose();
        _systemBus = null;
    }

    private bool KeepMatch(IDisposable match)
    {
        if (_stopping)
        {
            match.Dispose();
            return false;
        }
        _systemMatches.Add(match);
        return true;
    }

    // ---- logind ---------------------------------------------------------------------------------------------------

    private async Task WatchLoginAsync(DBusConnection bus)
    {
        try
        {
            var sleep = new DBusMatchRule { Sender = FreedesktopNames.Login, Path = FreedesktopNames.LoginPath, Interface = FreedesktopNames.LoginManagerInterface, Member = "PrepareForSleep" };
            if (!KeepMatch(await bus.AddMatchAsync(sleep, OnPrepareForSleep).ConfigureAwait(true))) return;
            var shutdown = new DBusMatchRule { Sender = FreedesktopNames.Login, Path = FreedesktopNames.LoginPath, Interface = FreedesktopNames.LoginManagerInterface, Member = "PrepareForShutdown" };
            if (!KeepMatch(await bus.AddMatchAsync(shutdown, OnPrepareForShutdown).ConfigureAwait(true))) return;
            await TakeSleepDelayAsync(bus).ConfigureAwait(true);
            if (_stopping || await FindLoginSessionAsync(bus).ConfigureAwait(true) is not { } session) return;
            var changes = new DBusMatchRule { Sender = FreedesktopNames.Login, Path = session, Interface = DBusConnection.PropertiesInterface, Member = "PropertiesChanged" };
            changes.Args[0] = LoginSessionInterface;
            if (!KeepMatch(await bus.AddMatchAsync(changes, OnLoginSessionChanged).ConfigureAwait(true))) return;
            _loginSession = session;
            var properties = await GetAllAsync(bus, FreedesktopNames.Login, session, LoginSessionInterface).ConfigureAwait(true);
            if (_stopping) return;
            ApplySessionProperties(properties);
        }
        catch (DBusException e)
        {
            if (!_stopping && !e.IsAbsence) Log("logind can't be followed, so the session counts as unlocked", e);
        }
    }

    /// <summary>The app's login session: its process's, else the user's graphical one; null when there is none.</summary>
    private static async Task<string?> FindLoginSessionAsync(DBusConnection bus)
    {
        var byPid = DBusMessageWriter.MethodCall(FreedesktopNames.Login, FreedesktopNames.LoginPath, FreedesktopNames.LoginManagerInterface, "GetSessionByPID", "u");
        byPid.WriteUInt32((uint)Environment.ProcessId);
        try
        {
            return await bus.CallAsync(byPid, static reply =>
            {
                reply.ExpectSignature("o");
                var reader = reply.GetReader();
                return reader.ReadObjectPath();
            }).ConfigureAwait(true);
        }
        catch (DBusException e) when (!e.IsAbsence && e.ErrorName != DBusErrors.Disconnected)
        {
            // Not in a session (a systemd user unit's): the user's graphical session.
        }
        var display = DBusMessageWriter.MethodCall(FreedesktopNames.Login, FreedesktopNames.LoginPath + "/user/self", DBusConnection.PropertiesInterface, "Get", "ss");
        display.WriteString(LoginUserInterface);
        display.WriteString("Display");
        var path = await bus.CallAsync(display, static reply =>
        {
            reply.ExpectSignature("v");
            var reader = reply.GetReader();
            var value = reader.ReadVariant().WithoutVariants();
            return value.Type == DBusType.Struct && value.Count == 2 ? value[1].AsString() : "/";
        }).ConfigureAwait(true);
        return path == "/" ? null : path;
    }

    private void OnLoginSessionChanged(DBusMessage signal)
    {
        if (_stopping || !signal.HasSignature("sa{sv}as")) return;
        var reader = signal.GetReader();
        if (reader.ReadString() != LoginSessionInterface) return;
        var changed = reader.ReadValue("a{sv}");
        var invalidated = reader.ReadValue("as");
        var properties = new Dictionary<string, DBusValue>();
        for (var i = 0; i < changed.Count; i++) properties[changed[i][0].AsString()] = changed[i][1].AsVariant();
        ApplySessionProperties(properties);
        for (var i = 0; i < invalidated.Count; i++)
        {
            if (invalidated[i].AsString() is "LockedHint" or "Active" && _systemBus is { } bus && _loginSession is { } session)
            {
                _dispatcher!.Observe(RereadSessionAsync(bus, session));
                return;
            }
        }
    }

    private async Task RereadSessionAsync(DBusConnection bus, string session)
    {
        try
        {
            var properties = await GetAllAsync(bus, FreedesktopNames.Login, session, LoginSessionInterface).ConfigureAwait(true);
            if (!_stopping) ApplySessionProperties(properties);
        }
        catch (DBusException e)
        {
            if (!_stopping) Log("logind's session can't be read", e);
        }
    }

    private void ApplySessionProperties(Dictionary<string, DBusValue> properties)
    {
        if (properties.TryGetValue("LockedHint", out var locked) && locked.WithoutVariants() is { Type: DBusType.Boolean } lockedHint) _sessionLockedHint = lockedHint.AsBoolean();
        if (properties.TryGetValue("Active", out var active) && active.WithoutVariants() is { Type: DBusType.Boolean } isActive) _sessionActive = isActive.AsBoolean();
        var isLocked = _sessionLockedHint || !_sessionActive;
        if (isLocked == _isSessionLocked) return;
        _isSessionLocked = isLocked;
        TellSystem(isLocked ? SystemEvent.SessionLocked : SystemEvent.SessionUnlocked);
    }

    private void OnPrepareForSleep(DBusMessage signal)
    {
        if (_stopping || !signal.HasSignature("b")) return;
        var reader = signal.GetReader();
        var sleeping = reader.ReadBoolean();
        if (sleeping)
        {
            TellSystem(SystemEvent.WillSleep);
            // Let go once what the app posted on being told ran.
            _dispatcher!.Post(ReleaseSleepDelay);
        }
        else
        {
            TellSystem(SystemEvent.Woke);
            if (_systemBus is { } bus) _dispatcher!.Observe(TakeSleepDelayAsync(bus));
        }
    }

    /// <summary>Holds a delay lock on sleep and shutting down (see the remarks of the class), unless one is held or being taken.</summary>
    private async Task TakeSleepDelayAsync(DBusConnection bus)
    {
        if (_sleepDelay is not null || _takingSleepDelay || !bus.UnixFdsSupported) return;
        _takingSleepDelay = true;
        try
        {
            var handle = await FreedesktopNames.InhibitLoginAsync(bus, "sleep:shutdown", LinuxApp.Name, "Finishing what can't wait before the computer sleeps or shuts down", "delay").ConfigureAwait(true);
            if (_stopping || _sleepDelay is not null) handle.Dispose();
            else _sleepDelay = handle;
        }
        catch (DBusException e)
        {
            // Not allowed (polkit says no) or no logind: the app is told all the same, with no time held for it.
            if (!_stopping && !e.IsAbsence) Log("No delay lock on sleep is held for the app", e);
        }
        finally
        {
            _takingSleepDelay = false;
        }
    }

    private void ReleaseSleepDelay()
    {
        _sleepDelay?.Dispose();
        _sleepDelay = null;
    }

    // ---- UPower ---------------------------------------------------------------------------------------------------

    private async Task WatchPowerAsync(DBusConnection bus)
    {
        try
        {
            var daemon = new DBusMatchRule { Sender = UPowerName, Path = UPowerPath, Interface = DBusConnection.PropertiesInterface, Member = "PropertiesChanged" };
            daemon.Args[0] = UPowerInterface;
            if (!KeepMatch(await bus.AddMatchAsync(daemon, signal => OnPowerChanged(signal, _upower)).ConfigureAwait(true))) return;
            var device = new DBusMatchRule { Sender = UPowerName, Path = DisplayDevicePath, Interface = DBusConnection.PropertiesInterface, Member = "PropertiesChanged" };
            device.Args[0] = DeviceInterface;
            if (!KeepMatch(await bus.AddMatchAsync(device, signal => OnPowerChanged(signal, _displayDevice)).ConfigureAwait(true))) return;
            var daemonProperties = await GetAllAsync(bus, UPowerName, UPowerPath, UPowerInterface).ConfigureAwait(true);
            Dictionary<string, DBusValue> deviceProperties;
            try
            {
                deviceProperties = await GetAllAsync(bus, UPowerName, DisplayDevicePath, DeviceInterface).ConfigureAwait(true);
            }
            catch (DBusException e) when (e.ErrorName is DBusErrors.UnknownObject or DBusErrors.UnknownMethod or DBusErrors.UnknownInterface)
            {
                // An old UPower without a display device: the source alone.
                deviceProperties = [];
            }
            if (_stopping) return;
            // Changes heard while reading are newer than what was read.
            foreach (var (name, value) in daemonProperties) _upower.TryAdd(name, value);
            foreach (var (name, value) in deviceProperties) _displayDevice.TryAdd(name, value);
            _hasUPower = true;
            UpdatePower();
        }
        catch (DBusException e)
        {
            if (!_stopping && !e.IsAbsence) Log("UPower can't be followed, so the power is unknown", e);
        }
    }

    private void OnPowerChanged(DBusMessage signal, Dictionary<string, DBusValue> properties)
    {
        if (_stopping || !signal.HasSignature("sa{sv}as")) return;
        var reader = signal.GetReader();
        _ = reader.ReadString();
        var changed = reader.ReadValue("a{sv}");
        for (var i = 0; i < changed.Count; i++) properties[changed[i][0].AsString()] = changed[i][1].AsVariant();
        if (_hasUPower) UpdatePower();
    }

    private void UpdatePower()
    {
        var power = PowerOf(_upower, _displayDevice);
        if (power == _power) return;
        _power = power;
        TellSystem(SystemEvent.PowerChanged);
    }

    /// <summary>
    /// The power from UPower's properties and its display device's: the battery's (or UPS's) when on it, else the mains;
    /// the charge and whether it charges of a battery that is there.
    /// </summary>
    internal static PowerState PowerOf(IReadOnlyDictionary<string, DBusValue> upower, IReadOnlyDictionary<string, DBusValue> displayDevice)
    {
        static T? Read<T>(IReadOnlyDictionary<string, DBusValue> properties, string name, DBusType type, Func<DBusValue, T> read)
            where T : struct =>
            properties.TryGetValue(name, out var value) && value.WithoutVariants() is var bare && bare.Type == type ? read(bare) : null;

        var onBattery = Read(upower, "OnBattery", DBusType.Boolean, v => v.AsBoolean());
        // UPower's device types: 2 a battery, 3 a UPS.
        var type = Read(displayDevice, "Type", DBusType.UInt32, v => v.AsUInt32());
        var present = Read(displayDevice, "IsPresent", DBusType.Boolean, v => v.AsBoolean()) ?? false;
        var percentage = Read(displayDevice, "Percentage", DBusType.Double, v => v.AsDouble());
        // UPower's states: 1 charging, 4 fully charged, 5 pending charge.
        var state = Read(displayDevice, "State", DBusType.UInt32, v => v.AsUInt32());
        var source = onBattery switch
        {
            null => PowerSource.Unknown,
            true => type == 3 ? PowerSource.Ups : PowerSource.Battery,
            false => PowerSource.External,
        };
        var hasBattery = present && type == 2;
        double? level = hasBattery && percentage is { } p && double.IsFinite(p) ? Math.Clamp(p / 100, 0, 1) : null;
        var charging = hasBattery && state == 1 && source != PowerSource.Battery;
        return new PowerState(source, level, charging);
    }

    // ---- both -----------------------------------------------------------------------------------------------------

    /// <summary>Tells the application <paramref name="e"/>, once it was launched and while it runs.</summary>
    private void TellSystem(SystemEvent e)
    {
        if (_launched && !_stopping && !Failed) _application.OnSystemEvent(e);
    }

    private static async Task<Dictionary<string, DBusValue>> GetAllAsync(DBusConnection bus, string service, string path, string @interface)
    {
        var call = DBusMessageWriter.MethodCall(service, path, DBusConnection.PropertiesInterface, "GetAll", "s");
        call.WriteString(@interface);
        return await bus.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("a{sv}");
            var reader = reply.GetReader();
            var all = reader.ReadValue("a{sv}");
            var properties = new Dictionary<string, DBusValue>();
            for (var i = 0; i < all.Count; i++) properties[all[i][0].AsString()] = all[i][1].AsVariant();
            return properties;
        }).ConfigureAwait(true);
    }
}
