using static Cis.Interop.Windows.Kernel32;

namespace Cis.Platform.Windows;

/// <summary>What powers the computer, as Windows says (<c>GetSystemPowerStatus</c>), and keeping it awake (power requests).</summary>
internal static unsafe class WinPower
{
    /// <summary>The power now; <see cref="PowerSource.Unknown"/> where Windows doesn't say.</summary>
    public static PowerState Read()
    {
        SYSTEM_POWER_STATUS status;
        return GetSystemPowerStatus(&status) == 0 ? new PowerState(PowerSource.Unknown, null, false) : StateOf(status);
    }

    /// <summary>Whether the battery saver is on now (<c>SystemStatusFlag</c>).</summary>
    public static bool IsBatterySaverOn()
    {
        SYSTEM_POWER_STATUS status;
        return GetSystemPowerStatus(&status) != 0 && status.SystemStatusFlag == 1;
    }

    /// <summary>
    /// The power as <paramref name="status"/> has it: a computer without a battery runs on the mains, whatever the line
    /// says; with one, the line says which (the battery's charge in 0 to 1, where known).
    /// </summary>
    internal static PowerState StateOf(SYSTEM_POWER_STATUS status)
    {
        if (status.BatteryFlag != BATTERY_FLAG_UNKNOWN && (status.BatteryFlag & BATTERY_FLAG_NO_BATTERY) != 0) return new PowerState(PowerSource.External, null, false);
        var source = status.ACLineStatus switch
        {
            AC_LINE_ONLINE => PowerSource.External,
            AC_LINE_OFFLINE => PowerSource.Battery,
            _ => PowerSource.Unknown,
        };
        double? level = status.BatteryLifePercent <= 100 ? status.BatteryLifePercent / 100.0 : null;
        var charging = status.BatteryFlag != BATTERY_FLAG_UNKNOWN && (status.BatteryFlag & BATTERY_FLAG_CHARGING) != 0;
        return new PowerState(source, level, charging);
    }

    /// <summary>
    /// A power request (<c>PowerCreateRequest</c>) set to keep the computer awake, and with
    /// <see cref="SleepPrevention.Display"/> its screens on, for <paramref name="reason"/>, which <c>powercfg /requests</c>
    /// shows; null if Windows refused it.
    /// </summary>
    public static Request? Prevent(SleepPrevention what, string reason)
    {
        nint handle;
        fixed (char* chars = reason)
        {
            var context = new REASON_CONTEXT { Version = POWER_REQUEST_CONTEXT_VERSION, Flags = POWER_REQUEST_CONTEXT_SIMPLE_STRING, SimpleReasonString = chars };
            handle = PowerCreateRequest(&context);
        }
        if (handle == 0 || handle == INVALID_HANDLE_VALUE) return null;
        var display = what == SleepPrevention.Display;
        if (PowerSetRequest(handle, PowerRequestSystemRequired) == 0 || (display && PowerSetRequest(handle, PowerRequestDisplayRequired) == 0))
        {
            _ = CloseHandle(handle);
            return null;
        }
        return new Request(handle, display);
    }

    /// <summary>A power request set, cleared and closed once disposed, from any thread, once.</summary>
    internal sealed class Request(nint handle, bool display) : IDisposable
    {
        private nint _handle = handle;

        /// <summary>Called as it is disposed, after the request is closed.</summary>
        public Action<Request>? Released { get; set; }

        public void Dispose()
        {
            var held = Interlocked.Exchange(ref _handle, 0);
            if (held == 0) return;
            if (display) _ = PowerClearRequest(held, PowerRequestDisplayRequired);
            _ = PowerClearRequest(held, PowerRequestSystemRequired);
            _ = CloseHandle(held);
            Released?.Invoke(this);
        }
    }
}
