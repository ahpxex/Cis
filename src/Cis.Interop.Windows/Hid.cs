using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>Human interface devices (hidsdi.h, hidpi.h): what a device says it is, and its feature reports.</summary>
internal static unsafe partial class Hid
{
    private const string Library = "hid.dll";

    /// <summary>HIDP_STATUS_SUCCESS.</summary>
    public const int Success = 0x00110000;

    /// <summary>The class of the interfaces HID devices have (GUID_DEVINTERFACE_HID).</summary>
    [LibraryImport(Library)]
    public static partial void HidD_GetHidGuid(Guid* guid);

    [LibraryImport(Library, SetLastError = true)]
    public static partial byte HidD_GetAttributes(nint device, HiddAttributes* attributes);

    /// <summary>What the device describes its reports with, as Windows keeps it; freed with <see cref="HidD_FreePreparsedData"/>.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial byte HidD_GetPreparsedData(nint device, nint* preparsedData);

    [LibraryImport(Library)]
    public static partial byte HidD_FreePreparsedData(nint preparsedData);

    [LibraryImport(Library)]
    public static partial int HidP_GetCaps(nint preparsedData, HidpCaps* caps);

    /// <summary>The device's name for itself, UTF-16 ended by a zero, in a buffer of <paramref name="bytes"/> bytes.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial byte HidD_GetProductString(nint device, char* buffer, uint bytes);

    [LibraryImport(Library, SetLastError = true)]
    public static partial byte HidD_GetManufacturerString(nint device, char* buffer, uint bytes);

    [LibraryImport(Library, SetLastError = true)]
    public static partial byte HidD_GetSerialNumberString(nint device, char* buffer, uint bytes);

    /// <summary>Sends a feature report, as long as the longest the device has, its number first.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial byte HidD_SetFeature(nint device, byte* report, uint length);

    /// <summary>Reads the feature report whose number the buffer's first byte holds.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial byte HidD_GetFeature(nint device, byte* report, uint length);

    /// <summary>How many input reports the driver keeps for a handle that isn't reading: 32 unless set, 512 at most.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial byte HidD_SetNumInputBuffers(nint device, uint count);
}

/// <summary>HIDD_ATTRIBUTES.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct HiddAttributes
{
    /// <summary>The structure's size, set before asking.</summary>
    public uint Size;
    public ushort VendorId;
    public ushort ProductId;
    public ushort VersionNumber;
}

/// <summary>HIDP_CAPS, as far as it is read. The lengths count the report's number, which Windows always has first.</summary>
[StructLayout(LayoutKind.Sequential, Size = 64)]
internal struct HidpCaps
{
    public ushort Usage;
    public ushort UsagePage;
    public ushort InputReportByteLength;
    public ushort OutputReportByteLength;
    public ushort FeatureReportByteLength;
}
