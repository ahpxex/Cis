using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

internal static partial class Libc
{
    /// <summary><c>M_TRIM_THRESHOLD</c>.</summary>
    private const int TrimThresholdParameter = -1;

    /// <summary><c>M_MMAP_THRESHOLD</c>.</summary>
    private const int MmapThresholdParameter = -3;

    /// <summary>How much may lie free at an arena's end before it is given back; see <see cref="KeepLittleFreedMemory"/>.</summary>
    private const int TrimThreshold = 1 << 20;

    /// <summary>The largest glibc takes, half of an arena's largest heap, which its own adjusting stops at too.</summary>
    private const int MmapThreshold = 32 << 20;

    /// <summary>glibc's: gives the pages of every arena that hold only freed memory back to the system, but for those at an arena's end (the main one's too, but for <paramref name="pad"/> bytes); 1 if it gave any back.</summary>
    [LibraryImport(Library)]
    private static partial int malloc_trim(nuint pad);

    /// <summary>glibc's: sets one of the allocator's parameters for the whole process; 1 if it took it.</summary>
    [LibraryImport(Library)]
    private static partial int mallopt(int parameter, int value);

    /// <summary>
    /// Has the C library's allocator give memory freed at an arena's end back once it is more than a megabyte: whether
    /// it does. To be called once, before the threads whose memory it is about start.
    /// </summary>
    /// <remarks>
    /// glibc does so from 128 KB, but raises that as it goes: a freed block it had mapped on its own (of 128 KB at
    /// first) makes it take blocks of that size from the arenas from then on, up to 32 MB, and keep twice that at each
    /// arena's end. <see cref="ReturnFreedMemory"/> leaves the ends alone, but for the main arena's. Setting one of the
    /// two stops it adjusting both, so the other is set to where its adjusting ends: large blocks aren't mapped and
    /// unmapped each time they are taken. What the user set in the environment stays as it is.
    /// </remarks>
    public static bool KeepLittleFreedMemory()
    {
        if (Environment.GetEnvironmentVariable("MALLOC_TRIM_THRESHOLD_") is not null
            || Environment.GetEnvironmentVariable("MALLOC_MMAP_THRESHOLD_") is not null
            || Environment.GetEnvironmentVariable("GLIBC_TUNABLES")?.Contains("glibc.malloc.", StringComparison.Ordinal) == true)
        {
            return false;
        }
        try
        {
            return mallopt(MmapThresholdParameter, MmapThreshold) != 0 && mallopt(TrimThresholdParameter, TrimThreshold) != 0;
        }
        catch (EntryPointNotFoundException)
        {
            // musl: its allocator has neither.
            return false;
        }
    }

    /// <summary>
    /// Gives the memory native code freed, which the C library's allocator keeps to hand out again, back to the system:
    /// whether any was. A C library without <see cref="malloc_trim"/> (musl, whose allocator gives it back itself) does
    /// nothing. On any thread; each arena is locked while it is gone through, so a thread allocating from it meanwhile
    /// waits.
    /// </summary>
    public static bool ReturnFreedMemory()
    {
        try
        {
            return malloc_trim(0) != 0;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }
}
