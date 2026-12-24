using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>The few kernel32 functions the Windows code needs that .NET doesn't offer.</summary>
internal static unsafe partial class Kernel32
{
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetModuleFileNameW(nint module, char* fileName, uint size);

    /// <summary>The full path of the file a loaded module (a DLL's handle) was loaded from.</summary>
    public static string ModulePath(nint module)
    {
        var buffer = new char[260];
        while (true)
        {
            uint length;
            fixed (char* chars = buffer) length = GetModuleFileNameW(module, chars, (uint)buffer.Length);
            if (length == 0) throw new WindowsException($"GetModuleFileNameW failed: {Marshal.GetLastPInvokeError()}.", Marshal.GetLastPInvokeError());
            // A path that filled the buffer may have been cut short.
            if (length < buffer.Length) return new string(buffer, 0, (int)length);
            buffer = new char[buffer.Length * 2];
        }
    }

    /// <summary>The handle of a loaded module, the process's executable for null; not counted, never freed.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint GetModuleHandleW(char* moduleName);

    [LibraryImport("kernel32.dll")]
    public static partial uint GetCurrentThreadId();

    /// <summary>The process's command line as it was started with, unsplit: the program's name, then its arguments as the starter wrote them.</summary>
    [LibraryImport("kernel32.dll")]
    public static partial char* GetCommandLineW();

    /// <summary>Look for a library in the system's folder alone (<c>LOAD_LIBRARY_SEARCH_SYSTEM32</c>).</summary>
    private const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x800;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint LoadLibraryExW(char* fileName, nint reserved, uint flags);

    /// <summary>
    /// Loads one of Windows' own libraries (or counts another use of it, loaded) from the system's folder, or, where the
    /// calling thread's activation context names a version of it, from the side-by-side store; 0 if it couldn't.
    /// </summary>
    public static nint LoadSystemLibrary(string fileName)
    {
        fixed (char* name = fileName) return LoadLibraryExW(name, 0, LOAD_LIBRARY_SEARCH_SYSTEM32);
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int SetDefaultDllDirectories(uint directoryFlags);

    /// <summary>
    /// Has every library the process loads by name from now on, by whatever loads it, come from the system's folder
    /// alone: not from beside the executable, nor from the current folder or the <c>PATH</c>. For the rest of the
    /// process, so only for a run that loads none of the app's own.
    /// </summary>
    public static bool UseSystemLibrariesOnly() => SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32) != 0;

    [LibraryImport("kernel32.dll")]
    private static partial nint GetProcAddress(nint module, byte* name);

    /// <summary>The address of the function <paramref name="name"/> (ASCII, ending in a zero byte) exports from <paramref name="module"/>; 0 if none.</summary>
    public static nint GetProcAddress(nint module, ReadOnlySpan<byte> name)
    {
        fixed (byte* chars = name) return GetProcAddress(module, chars);
    }

    /// <summary>The system's ANSI code page, for MultiByteToWideChar.</summary>
    public const uint CP_ACP = 0;

    /// <summary>Converts <paramref name="count"/> bytes in <paramref name="codePage"/> to UTF-16; with no output, says how many characters it takes.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int MultiByteToWideChar(uint codePage, uint flags, byte* bytes, int count, char* chars, int capacity);

    public const uint GMEM_MOVEABLE = 0x0002;

    /// <summary>The memory starts as zeros (<c>GMEM_ZEROINIT</c>).</summary>
    public const uint GMEM_ZEROINIT = 0x0040;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint GlobalAlloc(uint flags, nuint bytes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint GlobalFree(nint memory);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial void* GlobalLock(nint memory);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int GlobalUnlock(nint memory);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nuint GlobalSize(nint memory);

    /// <summary>Frees memory the system allocated for the caller with LocalAlloc (security descriptors, SID strings).</summary>
    [LibraryImport("kernel32.dll")]
    public static partial nint LocalFree(void* memory);

    /// <summary>WaitForSingleObjectEx's answer: the object was signaled.</summary>
    public const uint WAIT_OBJECT_0 = 0;

    /// <summary>WaitForSingleObjectEx's answer: the time ran out first.</summary>
    public const uint WAIT_TIMEOUT = 0x102;

    /// <summary>Waits for <paramref name="handle"/> to be signaled, at most <paramref name="milliseconds"/>.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint WaitForSingleObjectEx(nint handle, uint milliseconds, int alertable);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int CloseHandle(nint handle);

    /// <summary>No time limit, for a wait.</summary>
    public const uint INFINITE = 0xFFFFFFFF;

    /// <summary>For <see cref="UnregisterWaitEx"/>: wait until a callback being run returned.</summary>
    public static readonly nint INVALID_HANDLE_VALUE = -1;

    /// <summary>An event, unnamed, reset as a wait on it ends (<paramref name="manualReset"/> 0); the caller closes it.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint CreateEventW(void* attributes, int manualReset, int initialState, char* name);

    /// <summary>Signals an event.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int SetEvent(nint handle);

    /// <summary>CREATE_WAITABLE_TIMER_HIGH_RESOLUTION (Windows 10 1803 on): due when it says, not at the clock's next tick 16 ms away.</summary>
    public const uint TimerHighResolution = 0x2;

    /// <summary>What a timer waited on needs (SYNCHRONIZE and TIMER_MODIFY_STATE).</summary>
    public const uint TimerAccess = 0x0010_0002;

    /// <summary>A timer, unnamed, reset as a wait on it ends; the caller closes it. 0 where the system hasn't the flags asked.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint CreateWaitableTimerExW(void* attributes, char* name, uint flags, uint access);

    /// <summary>Has the timer signaled at <paramref name="dueTime"/>: in 100-nanosecond units from now when negative.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int SetWaitableTimer(nint timer, long* dueTime, int period, void* completion, void* argument, int resume);

    /// <summary>
    /// Has the system's thread pool call <paramref name="callback"/> (with <paramref name="context"/>, and whether the
    /// time ran out) each time <paramref name="handle"/> is signaled, until <see cref="UnregisterWaitEx"/>.
    /// </summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int RegisterWaitForSingleObject(nint* wait, nint handle, delegate* unmanaged[Stdcall]<nint, byte, void> callback, nint context, uint milliseconds, uint flags);

    /// <summary>Ends a wait <see cref="RegisterWaitForSingleObject"/> made; with <see cref="INVALID_HANDLE_VALUE"/>, once a callback being run returned.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int UnregisterWaitEx(nint wait, nint completionEvent);

    /// <summary>What powers the computer and how charged its battery is (<c>SYSTEM_POWER_STATUS</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS
    {
        /// <summary>0 offline (on the battery), 1 online (the mains), 255 unknown.</summary>
        public byte ACLineStatus;

        /// <summary>Flags: 8 charging, 128 no system battery; 255 unknown.</summary>
        public byte BatteryFlag;

        /// <summary>0 to 100, or 255 unknown.</summary>
        public byte BatteryLifePercent;

        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    public const byte AC_LINE_OFFLINE = 0;
    public const byte AC_LINE_ONLINE = 1;
    public const byte BATTERY_FLAG_CHARGING = 8;
    public const byte BATTERY_FLAG_NO_BATTERY = 128;
    public const byte BATTERY_FLAG_UNKNOWN = 255;
    public const byte BATTERY_PERCENTAGE_UNKNOWN = 255;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int GetSystemPowerStatus(SYSTEM_POWER_STATUS* status);

    /// <summary>Languages by their names (<c>zh-Hans-CN</c>) rather than numbers.</summary>
    public const uint MUI_LANGUAGE_NAME = 0x8;

    /// <summary>
    /// The user's display languages in order, null-terminated one after another; with a null buffer, only
    /// <paramref name="length"/> (in characters).
    /// </summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int GetUserPreferredUILanguages(uint flags, uint* count, char* buffer, uint* length);

    /// <summary>Why a power request is made, in words the system shows (<c>powercfg /requests</c>): <c>REASON_CONTEXT</c> with a simple string.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct REASON_CONTEXT
    {
        public uint Version;
        public uint Flags;
        public char* SimpleReasonString;

        // The rest of the union's other member (a localized reason), which the simple string leaves unused.
        public nint Reserved1;
        public nint Reserved2;
    }

    public const uint POWER_REQUEST_CONTEXT_VERSION = 0;
    public const uint POWER_REQUEST_CONTEXT_SIMPLE_STRING = 0x1;

    // What a power request keeps on (POWER_REQUEST_TYPE).
    public const int PowerRequestDisplayRequired = 0;
    public const int PowerRequestSystemRequired = 1;

    /// <summary>A power request, which the caller closes (<see cref="CloseHandle"/>); <see cref="INVALID_HANDLE_VALUE"/> if it couldn't be made. The reason is copied.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint PowerCreateRequest(REASON_CONTEXT* context);

    /// <summary>Keeps what <paramref name="type"/> names on while the request is set.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int PowerSetRequest(nint request, int type);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int PowerClearRequest(nint request, int type);
}
