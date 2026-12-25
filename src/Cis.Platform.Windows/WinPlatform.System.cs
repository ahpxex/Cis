using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// The system's state the app is told of through its hidden window: sleep and waking, the screens going off and on, the
/// power (<c>WM_POWERBROADCAST</c>), and the session's lock (<c>WM_WTSSESSION_CHANGE</c>); and keeping the computer awake.
/// </summary>
public sealed partial class WinPlatform
{
    private readonly List<WinPower.Request> _sleepRequests = [];
    private readonly List<nint> _powerNotifications = [];
    private bool _sessionNotified;
    private bool _sessionLocked;
    private PowerState _power;
    private bool _asleep;
    private bool? _screensOn;

    /// <inheritdoc/>
    /// <remarks>
    /// The session's lock screen is up, or the session is disconnected (switched away from, a remote session closed), as
    /// Windows says of it (<c>WTSQuerySessionInformationW</c>); read again as the session's notification comes.
    /// </remarks>
    public bool IsSessionLocked => _sessionLocked;

    /// <inheritdoc/>
    /// <remarks><c>GetSystemPowerStatus</c>, read again as Windows says the power changed (<see cref="WinPower"/>).</remarks>
    public PowerState Power => _power;

    /// <inheritdoc/>
    /// <remarks>
    /// A power request (<c>PowerSetRequest</c>): the computer kept from sleeping, and with
    /// <see cref="SleepPrevention.Display"/> the screens kept on, for the reason given, which <c>powercfg /requests</c>
    /// lists under the app. Released as the run ends too.
    /// </remarks>
    public IDisposable? PreventSleep(SleepPrevention what, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Dispatcher.VerifyAccess();
        if (_stopping) throw new InvalidOperationException("The application is shutting down.");
        if (WinPower.Prevent(what, reason) is not { } request) return null;
        lock (_sleepRequests) _sleepRequests.Add(request);
        request.Released = released =>
        {
            lock (_sleepRequests) _sleepRequests.Remove(released);
        };
        return request;
    }

    /// <summary>Reads the state as the run starts, and has the hidden window told of its changes.</summary>
    private unsafe void StartSystemState()
    {
        _power = WinPower.Read();
        _sessionLocked = ReadSessionLocked() ?? false;
        _asleep = false;
        _screensOn = null;
        _batterySaver = WinPower.IsBatterySaverOn();
        _energySaver = false;
        _sessionNotified = Wtsapi32.WTSRegisterSessionNotification(_sink.Handle, Wtsapi32.NOTIFY_FOR_THIS_SESSION) != 0;
        foreach (var setting in new[] { GUID_CONSOLE_DISPLAY_STATE, GUID_ACDC_POWER_SOURCE, GUID_BATTERY_PERCENTAGE_REMAINING, GUID_POWER_SAVING_STATUS, GUID_ENERGY_SAVER_STATUS })
        {
            var guid = setting;
            var handle = RegisterPowerSettingNotification(_sink.Handle, &guid, DEVICE_NOTIFY_WINDOW_HANDLE);
            if (handle != 0) _powerNotifications.Add(handle);
        }
    }

    private void StopSystemState()
    {
        if (_sessionNotified) _ = Wtsapi32.WTSUnRegisterSessionNotification(_sink.Handle);
        _sessionNotified = false;
        foreach (var handle in _powerNotifications) _ = UnregisterPowerSettingNotification(handle);
        _powerNotifications.Clear();
        WinPower.Request[] requests;
        lock (_sleepRequests) requests = [.. _sleepRequests];
        foreach (var request in requests) request.Dispose();
    }

    /// <summary>
    /// Whether the session is locked or disconnected, as Windows says now (<c>WTSSessionInfoEx</c>); null where it
    /// doesn't say.
    /// </summary>
    private static unsafe bool? ReadSessionLocked()
    {
        void* info = null;
        uint bytes;
        if (Wtsapi32.WTSQuerySessionInformationW(Wtsapi32.WTS_CURRENT_SERVER_HANDLE, Wtsapi32.WTS_CURRENT_SESSION, Wtsapi32.WTSSessionInfoEx, &info, &bytes) == 0
            || info is null)
        {
            return null;
        }
        try
        {
            if (bytes < Wtsapi32.WTSINFOEX_SESSION_FLAGS_OFFSET + sizeof(int)) return null;
            var state = *(int*)((byte*)info + Wtsapi32.WTSINFOEX_SESSION_STATE_OFFSET);
            var flags = *(int*)((byte*)info + Wtsapi32.WTSINFOEX_SESSION_FLAGS_OFFSET);
            return state != Wtsapi32.WTSActive || flags == Wtsapi32.WTS_SESSIONSTATE_LOCK;
        }
        finally
        {
            Wtsapi32.WTSFreeMemory(info);
        }
    }

    /// <summary>
    /// The session was locked, unlocked, disconnected or connected (<c>WM_WTSSESSION_CHANGE</c>): its state is read
    /// again, and told if it changed. Read, not taken from the message, so a message that changed nothing (another
    /// process can send one) tells nothing.
    /// </summary>
    private void OnSessionChange()
    {
        if (ReadSessionLocked() is not { } locked || locked == _sessionLocked) return;
        _sessionLocked = locked;
        // Back at the session, the user may have set a PIN (reset from the lock screen).
        if (!locked) _ = _userAuthentication?.Refresh();
        Tell(locked ? SystemEvent.SessionLocked : SystemEvent.SessionUnlocked);
    }

    /// <summary>
    /// Windows' power broadcast (<c>WM_POWERBROADCAST</c>): going to sleep, waking (told once, though Windows says it
    /// twice when the user woke it), the power changed (read again, told if it did), or a registered setting changed (the
    /// screens going off or coming on, told as they do; the power's source or charge).
    /// </summary>
    private unsafe void OnPowerBroadcast(nuint kind, nint data)
    {
        switch ((uint)kind)
        {
            case PBT_APMSUSPEND:
                _asleep = true;
                Tell(SystemEvent.WillSleep);
                break;
            case PBT_APMRESUMEAUTOMATIC:
            case PBT_APMRESUMESUSPEND:
                if (!_asleep) break;
                _asleep = false;
                Tell(SystemEvent.Woke);
                break;
            case PBT_APMPOWERSTATUSCHANGE:
                UpdatePower();
                break;
            case PBT_POWERSETTINGCHANGE when data != 0:
                var setting = (POWERBROADCAST_SETTING*)data;
                if (setting->PowerSetting == GUID_CONSOLE_DISPLAY_STATE && setting->DataLength >= sizeof(uint))
                {
                    // 0 off, 1 on, 2 dimmed (still seen). The first, as the notification is registered, is what it is now.
                    var on = setting->Data != 0;
                    var was = _screensOn;
                    _screensOn = on;
                    if (was is { } before && before != on) Tell(on ? SystemEvent.ScreensWoke : SystemEvent.ScreensSlept);
                }
                else if (setting->PowerSetting == GUID_ACDC_POWER_SOURCE || setting->PowerSetting == GUID_BATTERY_PERCENTAGE_REMAINING)
                {
                    UpdatePower();
                }
                else if (setting->PowerSetting == GUID_POWER_SAVING_STATUS && setting->DataLength >= sizeof(uint))
                {
                    // Each tells what it is now as it is registered, too.
                    UpdateLowPowerMode(*(uint*)&setting->Data != 0, _energySaver);
                }
                else if (setting->PowerSetting == GUID_ENERGY_SAVER_STATUS && setting->DataLength >= sizeof(uint))
                {
                    UpdateLowPowerMode(_batterySaver, *(uint*)&setting->Data != 0);
                }
                break;
        }
    }

    private void UpdatePower()
    {
        var power = WinPower.Read();
        if (power == _power) return;
        _power = power;
        Tell(SystemEvent.PowerChanged);
    }

    /// <summary>Tells the app of <paramref name="e"/>, once it is launched and while it hasn't failed.</summary>
    private void Tell(SystemEvent e)
    {
        if (!_launched || Failed) return;
        _application.OnSystemEvent(e);
    }
}
