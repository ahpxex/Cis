using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

// Reading and writing a device without waiting in the call (minwinbase.h, ioapiset.h).
internal static unsafe partial class Kernel32
{
    public const uint GENERIC_READ_WRITE = 0xC0000000;

    /// <summary>FILE_SHARE_READ and FILE_SHARE_WRITE.</summary>
    public const uint FILE_SHARE_READ_WRITE = 3;

    /// <summary>Reads and writes take an <see cref="Overlapped"/> and go on after the call returned.</summary>
    public const uint FILE_FLAG_OVERLAPPED = 0x40000000;

    public const int ERROR_FILE_NOT_FOUND = 2, ERROR_PATH_NOT_FOUND = 3, ERROR_ACCESS_DENIED = 5, ERROR_SHARING_VIOLATION = 32, ERROR_IO_PENDING = 997;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int ReadFile(nint file, byte* buffer, uint length, uint* read, Overlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int WriteFile(nint file, byte* buffer, uint length, uint* written, Overlapped* overlapped);

    /// <summary>How a read or write went, and how many bytes it moved, waiting for its end if told to.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int GetOverlappedResult(nint file, Overlapped* overlapped, uint* bytes, int wait);

    /// <summary>Gives up a read or write (all of the handle's for null), which then ends as cancelled.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int CancelIoEx(nint file, Overlapped* overlapped);

    /// <summary>Waits for one of the handles (or all of them): <see cref="WAIT_OBJECT_0"/> plus which.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint WaitForMultipleObjects(uint count, nint* handles, int waitAll, uint milliseconds);

    /// <summary>OVERLAPPED: a read or write under way, which must stay where it is until it ended.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Overlapped
    {
        public nuint Internal;
        public nuint InternalHigh;
        public ulong Offset;

        /// <summary>Signaled as it ends.</summary>
        public nint Event;
    }
}
