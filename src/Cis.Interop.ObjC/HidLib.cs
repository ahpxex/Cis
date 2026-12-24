using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>IOKit's human interface devices (IOKit/hid/IOHIDManager.h, IOHIDDevice.h): what is connected, and the reports it sends and takes.</summary>
internal static unsafe partial class HidLib
{
    private const string Library = "/System/Library/Frameworks/IOKit.framework/IOKit";

    public const int Success = 0;

    /// <summary>kIOReturnNotPrivileged, kIOReturnExclusiveAccess and kIOReturnNotPermitted: iokit_common_err's 0x2c1, 0x2c5 and 0x2e2.</summary>
    public const int NotPrivileged = unchecked((int)0xE00002C1), ExclusiveAccess = unchecked((int)0xE00002C5), NotPermitted = unchecked((int)0xE00002E2);

    /// <summary>IOHIDReportType.</summary>
    public const int Output = 1, Feature = 2;

    /// <summary>A manager of the devices there are; released with CFRelease. Not opened, it opens no device either.</summary>
    [LibraryImport(Library)]
    public static partial nint IOHIDManagerCreate(nint allocator, uint options);

    /// <summary>Which devices it manages; every one for a null dictionary.</summary>
    [LibraryImport(Library)]
    public static partial void IOHIDManagerSetDeviceMatching(nint manager, nint matching);

    /// <summary>The devices there are now, a CFSet to release; 0 for none.</summary>
    [LibraryImport(Library)]
    public static partial nint IOHIDManagerCopyDevices(nint manager);

    [LibraryImport(Library)]
    public static partial void IOHIDManagerRegisterDeviceMatchingCallback(nint manager, delegate* unmanaged<nint, int, nint, nint, void> callback, nint context);

    [LibraryImport(Library)]
    public static partial void IOHIDManagerRegisterDeviceRemovalCallback(nint manager, delegate* unmanaged<nint, int, nint, nint, void> callback, nint context);

    [LibraryImport(Library)]
    public static partial void IOHIDManagerScheduleWithRunLoop(nint manager, nint runLoop, nint mode);

    [LibraryImport(Library)]
    public static partial void IOHIDManagerUnscheduleFromRunLoop(nint manager, nint runLoop, nint mode);

    [LibraryImport(Library)]
    public static partial uint IOHIDDeviceGetService(nint device);

    /// <summary>A property of the device, by its CFString key: not to be released, 0 when it has none.</summary>
    [LibraryImport(Library)]
    public static partial nint IOHIDDeviceGetProperty(nint device, nint key);

    [LibraryImport(Library)]
    public static partial int IOHIDDeviceOpen(nint device, uint options);

    [LibraryImport(Library)]
    public static partial int IOHIDDeviceClose(nint device, uint options);

    /// <summary>
    /// Has <paramref name="callback"/> called with each input report, written into <paramref name="buffer"/> (its number
    /// first, when the device's reports have one): context, result, sender, type, number, bytes, length.
    /// </summary>
    [LibraryImport(Library)]
    public static partial void IOHIDDeviceRegisterInputReportCallback(nint device, byte* buffer, nint length,
        delegate* unmanaged<nint, int, nint, int, uint, byte*, nint, void> callback, nint context);

    [LibraryImport(Library)]
    public static partial void IOHIDDeviceRegisterRemovalCallback(nint device, delegate* unmanaged<nint, int, nint, void> callback, nint context);

    [LibraryImport(Library)]
    public static partial void IOHIDDeviceScheduleWithRunLoop(nint device, nint runLoop, nint mode);

    [LibraryImport(Library)]
    public static partial void IOHIDDeviceUnscheduleFromRunLoop(nint device, nint runLoop, nint mode);

    /// <summary>Sends a report, waiting until the device has it; its number is also its first byte when the device's reports have one.</summary>
    [LibraryImport(Library)]
    public static partial int IOHIDDeviceSetReport(nint device, int type, nint reportId, byte* report, nint length);

    /// <summary>Asks for a report, <paramref name="length"/> the buffer's room and then what came.</summary>
    [LibraryImport(Library)]
    public static partial int IOHIDDeviceGetReport(nint device, int type, nint reportId, byte* report, nint* length);

    /// <summary>The number the system knows a registry entry by, until the computer restarts.</summary>
    [LibraryImport(Library)]
    public static partial int IORegistryEntryGetRegistryEntryID(uint entry, ulong* id);

    /// <summary>How many members a CFSet has, and the members.</summary>
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFSetGetCount(nint set);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial void CFSetGetValues(nint set, nint* values);
}
