using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// What powers the computer (IOKit's power sources), told as it changes, and the assertions that keep it from sleeping
/// (<c>IOPMAssertionCreateWithName</c>).
/// </summary>
internal static unsafe partial class MacPower
{
    private const string IOKit = "/System/Library/Frameworks/IOKit.framework/IOKit";

    /// <summary><c>kIOPMAssertionLevelOn</c>.</summary>
    private const uint AssertionLevelOn = 255;

    [LibraryImport(IOKit)]
    private static partial nint IOPSCopyPowerSourcesInfo();

    [LibraryImport(IOKit)]
    private static partial nint IOPSCopyPowerSourcesList(nint blob);

    [LibraryImport(IOKit)]
    private static partial nint IOPSGetPowerSourceDescription(nint blob, nint source);

    [LibraryImport(IOKit)]
    private static partial nint IOPSGetProvidingPowerSourceType(nint blob);

    [LibraryImport(IOKit)]
    private static partial nint IOPSNotificationCreateRunLoopSource(delegate* unmanaged<nint, void> callback, nint context);

    [LibraryImport(IOKit)]
    private static partial int IOPMAssertionCreateWithName(nint type, uint level, nint name, uint* id);

    [LibraryImport(IOKit)]
    private static partial int IOPMAssertionRelease(uint id);

    [LibraryImport(IOKit)]
    private static partial int IOPMCopyAssertionsByProcess(nint* assertionsByPid);

    /// <summary>What powers the computer now, read from IOKit's snapshot of its power sources.</summary>
    public static PowerState Read()
    {
        using var pool = AutoreleasePool.Push();
        var blob = IOPSCopyPowerSourcesInfo();
        if (blob == 0) return new PowerState(PowerSource.Unknown, null, false);
        try
        {
            var source = CoreFoundation.ToManagedString(IOPSGetProvidingPowerSourceType(blob)) switch
            {
                "AC Power" => PowerSource.External,
                "Battery Power" => PowerSource.Battery,
                "UPS Power" => PowerSource.Ups,
                _ => PowerSource.Unknown,
            };
            double? level = null;
            var charging = false;
            var list = IOPSCopyPowerSourcesList(blob);
            if (list != 0)
            {
                try
                {
                    var count = CoreFoundation.CFArrayGetCount(list);
                    for (nint i = 0; i < count && level is null; i++)
                    {
                        var description = IOPSGetPowerSourceDescription(blob, CoreFoundation.CFArrayGetValueAtIndex(list, i));
                        if (description == 0 || CoreFoundation.ToManagedString(Value(description, "Type")) != "InternalBattery") continue;
                        if (Number(Value(description, "Current Capacity")) is { } current && Number(Value(description, "Max Capacity")) is { } max && max > 0)
                            level = Math.Clamp(current / (double)max, 0, 1);
                        var isCharging = Value(description, "Is Charging");
                        charging = isCharging != 0 && Native.CFBooleanGetValue(isCharging) != 0;
                    }
                }
                finally
                {
                    CoreFoundation.CFRelease(list);
                }
            }
            // A computer without a battery is on the mains whatever IOKit names it.
            if (level is null && source == PowerSource.Unknown) source = PowerSource.External;
            return new PowerState(source, level, charging);
        }
        finally
        {
            CoreFoundation.CFRelease(blob);
        }
    }

    private static nint Value(nint dictionary, string key) => Native.CFDictionaryGetValue(dictionary, NSString.Create(key));

    private static long? Number(nint number) => CoreFoundation.TryGetInt64(number, out var value) ? value : null;

    /// <summary>
    /// Starts telling the running platform (<see cref="MacPlatform.OnPowerChanged"/>), on the main run loop, when the
    /// power sources change: returns the run loop source, to stop with <see cref="Stop"/>.
    /// </summary>
    public static nint Observe()
    {
        var source = IOPSNotificationCreateRunLoopSource(&Changed, 0);
        if (source != 0) CoreFoundation.CFRunLoopAddSource(CoreFoundation.CFRunLoopGetMain(), source, CoreFoundation.CommonModes);
        return source;
    }

    public static void Stop(nint source)
    {
        if (source == 0) return;
        CoreFoundation.CFRunLoopSourceInvalidate(source);
        CoreFoundation.CFRelease(source);
    }

    [UnmanagedCallersOnly]
    private static void Changed(nint context)
    {
        try
        {
            MacPlatform.Running?.OnPowerChanged();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    /// <summary>Asserts to the power manager that the computer (or its screens too) stays awake; 0 when refused.</summary>
    public static uint Assert(SleepPrevention what, string reason)
    {
        var type = CoreFoundation.CreateString(what == SleepPrevention.Display ? "PreventUserIdleDisplaySleep" : "PreventUserIdleSystemSleep");
        var name = CoreFoundation.CreateString(reason);
        try
        {
            uint id;
            return IOPMAssertionCreateWithName(type, AssertionLevelOn, name, &id) == 0 ? id : 0;
        }
        finally
        {
            CoreFoundation.CFRelease(type);
            CoreFoundation.CFRelease(name);
        }
    }

    public static void Release(uint id) => _ = IOPMAssertionRelease(id);

    /// <summary>The names of the assertions this process holds, as the power manager lists them, for the end-to-end tests.</summary>
    internal static List<string> AssertionsOfThisProcess()
    {
        using var pool = AutoreleasePool.Push();
        var names = new List<string>();
        nint byPid;
        if (IOPMCopyAssertionsByProcess(&byPid) != 0 || byPid == 0) return names;
        try
        {
            var count = CoreFoundation.CFDictionaryGetCount(byPid);
            var keys = new nint[count];
            var values = new nint[count];
            fixed (nint* k = keys, v = values)
            {
                CoreFoundation.CFDictionaryGetKeysAndValues(byPid, k, v);
            }
            for (var i = 0; i < keys.Length; i++)
            {
                if (!CoreFoundation.TryGetInt64(keys[i], out var pid) || pid != Environment.ProcessId) continue;
                var listCount = CoreFoundation.CFArrayGetCount(values[i]);
                for (nint j = 0; j < listCount; j++)
                {
                    var assertion = CoreFoundation.CFArrayGetValueAtIndex(values[i], j);
                    if (CoreFoundation.ToManagedString(Value(assertion, "AssertName")) is { } assertName) names.Add(assertName);
                }
            }
        }
        finally
        {
            CoreFoundation.CFRelease(byPid);
        }
        return names;
    }
}
