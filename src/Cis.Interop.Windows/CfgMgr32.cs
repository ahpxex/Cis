using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The configuration manager's device properties (cfgmgr32.h, devpkey.h): what Windows knows of a device behind one of
/// its interfaces, such as where on the PC it sits.
/// </summary>
internal static unsafe partial class CfgMgr32
{
    private const string Library = "cfgmgr32.dll";

    /// <summary>CR_SUCCESS.</summary>
    public const uint Success = 0;

    /// <summary>CR_BUFFER_SMALL: the property is bigger than the buffer, whose size is set to what it needs.</summary>
    public const uint BufferSmall = 0x1A;

    /// <summary>DEVPKEY_Device_InstanceId: the device's instance id (a string).</summary>
    public static readonly DevPropKey InstanceId = new(new Guid(0x78c34fc8, 0x104a, 0x4aca, 0x9e, 0xa4, 0x52, 0x4d, 0x52, 0x99, 0x6e, 0x57), 256);

    /// <summary>
    /// DEVPKEY_Device_PhysicalDeviceLocation: the device's physical location (the firmware's ACPI <c>_PLD</c> buffer),
    /// which a device built into the PC has and a plugged-in one doesn't.
    /// </summary>
    public static readonly DevPropKey PhysicalDeviceLocation = new(new Guid(0x540b947e, 0x8b40, 0x45bc, 0xa8, 0xa2, 0x6a, 0x0b, 0x89, 0x4c, 0xbd, 0xa2), 9);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint CM_Get_Device_Interface_PropertyW(string deviceInterface, DevPropKey* key, uint* type, byte* buffer, uint* size, uint flags);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint CM_Locate_DevNodeW(uint* devInst, string deviceId, uint flags);

    /// <summary>How many characters <see cref="CM_Get_Device_Interface_ListW"/> needs for the interfaces of a class that devices have now.</summary>
    [LibraryImport(Library)]
    public static partial uint CM_Get_Device_Interface_List_SizeW(uint* length, Guid* interfaceClass, char* deviceId, uint flags);

    /// <summary>The interfaces of a class that devices have now: paths, each ended by a zero, and another at the end.</summary>
    [LibraryImport(Library)]
    public static partial uint CM_Get_Device_Interface_ListW(Guid* interfaceClass, char* deviceId, char* buffer, uint length, uint flags);

    /// <summary>
    /// Has <paramref name="callback"/> called, on a thread of the system's, as an interface the filter names comes or goes:
    /// the notification, the context, what happened, its data and its size; it answers 0.
    /// </summary>
    [LibraryImport(Library)]
    public static partial uint CM_Register_Notification(NotifyFilter* filter, nint context, delegate* unmanaged<nint, nint, uint, nint, uint, uint> callback, nint* notification);

    /// <summary>Ends a notification, waiting for a callback that runs; not to be called from one.</summary>
    [LibraryImport(Library)]
    public static partial uint CM_Unregister_Notification(nint notification);

    /// <summary>CM_NOTIFY_FILTER for the interfaces of a class (CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE, 0). Its union is as long as an instance id, 200 characters.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 416)]
    public struct NotifyFilter
    {
        /// <summary>The structure's size, 416.</summary>
        public uint Size;
        public uint Flags;
        public uint FilterType;
        public uint Reserved;
        public Guid InterfaceClass;
    }

    [LibraryImport(Library)]
    public static partial uint CM_Get_DevNode_PropertyW(uint devInst, DevPropKey* key, uint* type, byte* buffer, uint* size, uint flags);
}

/// <summary>A device property's key (<c>DEVPROPKEY</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct DevPropKey(Guid category, uint id)
{
    public readonly Guid Category = category;
    public readonly uint Id = id;
}
