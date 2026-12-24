using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

// Feature reports of a hidraw device (linux/hidraw.h), which it takes and gives through ioctl.
internal static unsafe partial class Libc
{
    /// <summary>Permission denied (<c>EACCES</c>).</summary>
    public const int EACCES = 13;

    /// <summary>Opens for reading and writing (<c>O_RDWR</c>).</summary>
    public const int O_RDWR = 2;

    /// <summary>The longest buffer an ioctl's number can tell of (<c>_IOC_SIZEBITS</c> is 14).</summary>
    public const int MaxIoctlBytes = (1 << 14) - 1;

    /// <summary>
    /// HIDIOCSFEATURE: sends the feature report in a buffer of <paramref name="length"/> bytes, whose first is the
    /// report's number (0 for a device whose reports have none).
    /// </summary>
    public static nuint HidSetFeature(int length) => HidRequest(0x06, length);

    /// <summary>HIDIOCGFEATURE: reads the feature report whose number the buffer's first byte holds, writing it after the number.</summary>
    public static nuint HidGetFeature(int length) => HidRequest(0x07, length);

    /// <summary>What the request answers (for the two above, how many bytes it moved), or -1 with <c>errno</c> set.</summary>
    [LibraryImport(Library, SetLastError = true)]
    public static partial int ioctl(int fd, nuint request, byte* buffer);

    // _IOC(_IOC_WRITE | _IOC_READ, 'H', number, length), the same on x86-64 and arm64. A variadic function of one more
    // argument, which both pass as they pass a named one.
    private static nuint HidRequest(uint number, int length) => 3u << 30 | (uint)length << 16 | (uint)'H' << 8 | number;
}
