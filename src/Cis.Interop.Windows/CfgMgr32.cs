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
