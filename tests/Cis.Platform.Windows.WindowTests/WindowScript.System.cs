using System.Diagnostics;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The system's state, as Windows says it: the power as read now, the session unlocked (the tests run on an unlocked
/// desktop); the broadcasts to the hidden window told as they say (sleep, waking once, the screens off and on), but the
/// session's and the power's only where the state changed, so one that changed nothing (another process can send one)
/// tells nothing; and a power request keeping the computer, then its screens too, awake, listed by <c>powercfg</c> with
/// the reason given until disposed. Nothing is slept, locked or unplugged for real (checked by hand, see the roadmap).
/// </summary>
internal sealed partial class WindowScript
{
    private async Task SystemState()
    {
        Step("the system's state");
        var platform = (WinPlatform)_platform!;
        var hidden = platform.HiddenWindow;
        Check(platform.Power == WinPower.Read(), $"the power is Windows' now: {platform.Power}");
        Check(!platform.IsSessionLocked, "the session isn't locked");

        _systemEvents.Clear();
        _ = SendMessageW(hidden, WM_WTSSESSION_CHANGE, Interop.Windows.Wtsapi32.WTS_SESSION_LOCK, 0);
        _ = SendMessageW(hidden, WM_POWERBROADCAST, PBT_APMPOWERSTATUSCHANGE, 0);
        _ = SendMessageW(hidden, WM_POWERBROADCAST, PBT_APMRESUMEAUTOMATIC, 0);
        Check(_systemEvents.Count == 0 && !platform.IsSessionLocked,
            $"a lock that didn't happen, a change of power that changed nothing, waking that wasn't asleep: nothing told ({string.Join(", ", _systemEvents)})");

        _ = SendMessageW(hidden, WM_POWERBROADCAST, PBT_APMSUSPEND, 0);
        _ = SendMessageW(hidden, WM_POWERBROADCAST, PBT_APMRESUMEAUTOMATIC, 0);
        _ = SendMessageW(hidden, WM_POWERBROADCAST, PBT_APMRESUMESUSPEND, 0);
        Check(_systemEvents.SequenceEqual([SystemEvent.WillSleep, SystemEvent.Woke]),
            $"going to sleep is told, and waking once, though Windows says it twice when the user woke it: {string.Join(", ", _systemEvents)}");

        _systemEvents.Clear();
        DisplayState(hidden, 1);
        DisplayState(hidden, 0);
        DisplayState(hidden, 0);
        DisplayState(hidden, 1);
        DisplayState(hidden, 2);
        Check(_systemEvents.SequenceEqual([SystemEvent.ScreensSlept, SystemEvent.ScreensWoke]),
            $"the screens going off and coming on are told, once each (dimmed is still on): {string.Join(", ", _systemEvents)}");

        var refused = false;
        try
        {
            _ = platform.PreventSleep(SleepPrevention.System, " ");
        }
        catch (ArgumentException)
        {
            refused = true;
        }
        Check(refused, "keeping awake for no reason is refused");
        var reason = $"Cis window tests {Environment.ProcessId} export";
        using (var awake = platform.PreventSleep(SleepPrevention.System, reason))
        {
            Check(awake is not null, "the computer is kept awake");
            if (await PowerRequests() is not { } requests)
            {
                NotChecked("the power request in powercfg's list: powercfg /requests couldn't be read here (it takes an administrator)");
            }
            else
            {
                Check(Listed(requests, "SYSTEM", reason) && !Listed(requests, "DISPLAY", reason), $"powercfg lists it with its reason, keeping the computer awake, not the screens:\n{requests}");
                using (platform.PreventSleep(SleepPrevention.Display, reason + " and the screens"))
                {
                    var both = await PowerRequests() ?? "";
                    Check(Listed(both, "DISPLAY", reason + " and the screens") && Listed(both, "SYSTEM", reason + " and the screens"),
                        $"and the screens too, for the other:\n{both}");
                }
                awake?.Dispose();
                awake?.Dispose();
                var after = await PowerRequests() ?? "";
                Check(!after.Contains(reason, StringComparison.Ordinal), $"disposed (twice), neither is listed:\n{after}");
            }
        }
    }

    /// <summary>Sends the hidden window what Windows sends as the console's screens change: 0 off, 1 on, 2 dimmed.</summary>
    private static unsafe void DisplayState(nint hidden, uint state)
    {
        var setting = new POWERBROADCAST_SETTING { PowerSetting = GUID_CONSOLE_DISPLAY_STATE, DataLength = sizeof(uint), Data = state };
        _ = SendMessageW(hidden, WM_POWERBROADCAST, PBT_POWERSETTINGCHANGE, (nint)(&setting));
    }

    /// <summary><c>powercfg /requests</c>'s list, or null where it couldn't be read.</summary>
    private static async Task<string?> PowerRequests()
    {
        var info = new ProcessStartInfo("powercfg", "/requests") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var process = Process.Start(info);
        if (process is null) return null;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode == 0 ? output : null;
    }

    /// <summary>Whether <paramref name="requests"/> lists <paramref name="reason"/> under <paramref name="kind"/> (a heading, its requests up to the next).</summary>
    private static bool Listed(string requests, string kind, string reason)
    {
        var lines = requests.Split('\n', StringSplitOptions.TrimEntries);
        var under = false;
        foreach (var line in lines)
        {
            if (line.EndsWith(':') && line.Length > 1 && line.TrimEnd(':').All(char.IsUpper)) under = line == kind + ":";
            else if (under && line == reason) return true;
        }
        return false;
    }
}
