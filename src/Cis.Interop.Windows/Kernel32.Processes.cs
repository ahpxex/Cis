using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

// Starting a process with exactly the handles it is given, and the user's own environment.
internal static unsafe partial class Kernel32
{
    public const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    public const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    public const uint CREATE_NO_WINDOW = 0x08000000;
    public const uint CREATE_NEW_PROCESS_GROUP = 0x00000200;
    public const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000;
    public const uint STARTF_USESTDHANDLES = 0x00000100;

    /// <summary>The attribute that lists the only handles a new process inherits.</summary>
    public static readonly nint PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x20002;

    [StructLayout(LayoutKind.Sequential)]
    public struct STARTUPINFOW
    {
        public uint cb;
        public char* lpReserved;
        public char* lpDesktop;
        public char* lpTitle;
        public uint dwX;
        public uint dwY;
        public uint dwXSize;
        public uint dwYSize;
        public uint dwXCountChars;
        public uint dwYCountChars;
        public uint dwFillAttribute;
        public uint dwFlags;
        public ushort wShowWindow;
        public ushort cbReserved2;
        public byte* lpReserved2;
        public nint hStdInput;
        public nint hStdOutput;
        public nint hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct STARTUPINFOEXW
    {
        public STARTUPINFOW StartupInfo;
        public void* lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_INFORMATION
    {
        public nint hProcess;
        public nint hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    /// <summary>Starts a process; the caller closes the handles in <paramref name="information"/>. Nonzero on success.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int CreateProcessW(
        char* applicationName, char* commandLine, void* processAttributes, void* threadAttributes, int inheritHandles,
        uint creationFlags, void* environment, char* currentDirectory, STARTUPINFOEXW* startupInfo, PROCESS_INFORMATION* information);

    /// <summary>Sizes (with a null list) or initializes an attribute list for <see cref="CreateProcessW"/>. Nonzero on success.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int InitializeProcThreadAttributeList(void* attributeList, uint attributeCount, uint flags, nuint* size);

    /// <summary>Sets an attribute in a list; <paramref name="value"/> must stay valid until the list is deleted. Nonzero on success.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int UpdateProcThreadAttribute(void* attributeList, uint flags, nint attribute, void* value, nuint size, void* previousValue, nuint* returnSize);

    [LibraryImport("kernel32.dll")]
    public static partial void DeleteProcThreadAttributeList(void* attributeList);

    /// <summary>Waits for an object to be signaled: <see cref="WAIT_OBJECT_0"/>, 0x102 when the time ran out.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    /// <summary>A process's exit code (259, STILL_ACTIVE, while it runs). Nonzero on success.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int GetExitCodeProcess(nint process, uint* exitCode);

    /// <summary>The pseudo-handle of this process, never closed.</summary>
    [LibraryImport("kernel32.dll")]
    public static partial nint GetCurrentProcess();
}

/// <summary>The user's environment as Windows makes it for a new logon (userenv.dll), and the token it is read from.</summary>
internal static unsafe partial class UserEnv
{
    public const uint TOKEN_QUERY = 0x0008;
    public const uint TOKEN_DUPLICATE = 0x0002;

    /// <summary>A process's access token, which the caller closes (<see cref="Kernel32.CloseHandle"/>). Nonzero on success.</summary>
    [LibraryImport("advapi32.dll", SetLastError = true)]
    public static partial int OpenProcessToken(nint process, uint access, nint* token);

    /// <summary>
    /// The environment of the token's user, made as for a new logon (the system's and the user's variables), not this
    /// process's (with <paramref name="inherit"/> 0); freed with <see cref="DestroyEnvironmentBlock"/>. Nonzero on success.
    /// </summary>
    [LibraryImport("userenv.dll", SetLastError = true)]
    public static partial int CreateEnvironmentBlock(char** environment, nint token, int inherit);

    [LibraryImport("userenv.dll", SetLastError = true)]
    public static partial int DestroyEnvironmentBlock(char* environment);
}

// Asking whether a file or folder may be changed, by opening it for that.
internal static unsafe partial class Kernel32
{
    public const uint DELETE = 0x00010000;

    /// <summary>For a folder: the right to make a folder in it (FILE_ADD_SUBDIRECTORY).</summary>
    public const uint FILE_ADD_SUBDIRECTORY = 0x0004;

    /// <summary>For a folder: the right to make a file in it (FILE_ADD_FILE).</summary>
    public const uint FILE_ADD_FILE = 0x0002;

    public const uint FILE_SHARE_READ = 0x1;
    public const uint FILE_SHARE_WRITE = 0x2;
    public const uint FILE_SHARE_DELETE = 0x4;
    public const uint OPEN_EXISTING = 3;

    /// <summary>Opens a folder (needed to open one at all).</summary>
    public const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    /// <summary>Opens a link or junction itself, not what it points to.</summary>
    public const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;

    /// <summary>Opens a file or folder; the caller closes the handle (<see cref="CloseHandle"/>). <see cref="INVALID_HANDLE_VALUE"/> on failure.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateFileW(string fileName, uint desiredAccess, uint shareMode, void* securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);
}
