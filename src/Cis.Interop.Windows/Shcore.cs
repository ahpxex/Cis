using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>The shell's scaling functions, and its bridge from COM streams to the Windows Runtime's.</summary>
internal static unsafe partial class Shcore
{
    public const int MDT_EFFECTIVE_DPI = 0;

    /// <summary>A monitor's DPI as the user's scale setting makes it (the same horizontally and vertically).</summary>
    [LibraryImport("shcore.dll")]
    public static partial int GetDpiForMonitor(nint monitor, int type, uint* dpiX, uint* dpiY);

    /// <summary>A Windows Runtime stream (<c>IRandomAccessStream</c>) can't be written: it reads <c>BSOS_DEFAULT</c>'s stream.</summary>
    public const int BSOS_DEFAULT = 0;

    /// <summary><c>Windows.Storage.Streams.IRandomAccessStream</c>.</summary>
    public static readonly Guid IRandomAccessStreamIID = new(0x905A0FE1, 0xBC53, 0x11DF, 0x8C, 0x49, 0x00, 0x1E, 0x4F, 0xC6, 0x86, 0xDA);

    /// <summary>
    /// <paramref name="stream"/> as a Windows Runtime stream, queried for <paramref name="iid"/>, which the caller owns;
    /// it holds the COM stream, reading and seeking through it.
    /// </summary>
    [LibraryImport("shcore.dll")]
    public static partial int CreateRandomAccessStreamOverStream(IStream* stream, int options, Guid* iid, void** result);

    /// <summary><paramref name="stream"/>, a Windows Runtime stream, as a COM stream queried for <paramref name="iid"/>, which the caller owns.</summary>
    [LibraryImport("shcore.dll")]
    public static partial int CreateStreamOverRandomAccessStream(void* stream, Guid* iid, void** result);

    /// <summary>A copy of <paramref name="bytes"/> as a Windows Runtime stream (<c>IRandomAccessStream</c>), which the caller owns.</summary>
    /// <exception cref="WindowsException">The system can't make it.</exception>
    public static IUnknown* RandomAccessStreamOf(ReadOnlySpan<byte> bytes)
    {
        var memory = Kernel32.GlobalAlloc(Kernel32.GMEM_MOVEABLE, (nuint)bytes.Length);
        if (memory == 0) throw new WindowsException($"GlobalAlloc failed for {bytes.Length} bytes.");
        bytes.CopyTo(new Span<byte>(Kernel32.GlobalLock(memory), bytes.Length));
        _ = Kernel32.GlobalUnlock(memory);
        IStream* stream = null;
        var hr = Ole32.CreateStreamOnHGlobal(memory, 1, &stream);
        if (hr < 0)
        {
            _ = Kernel32.GlobalFree(memory);
            throw Com.Failure(hr, "CreateStreamOnHGlobal");
        }
        try
        {
            var iid = IRandomAccessStreamIID;
            IUnknown* random = null;
            Com.ThrowIfFailed(CreateRandomAccessStreamOverStream(stream, BSOS_DEFAULT, &iid, (void**)&random), "CreateRandomAccessStreamOverStream");
            return random;
        }
        finally
        {
            Com.Release(ref stream);
        }
    }
}
