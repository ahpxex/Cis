using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>The few security and registry functions the Windows code needs: who owns a file, and hearing that a setting changed.</summary>
internal static unsafe partial class Advapi32
{
    /// <summary>A file or folder, as the object <see cref="GetNamedSecurityInfoW"/> names (SE_FILE_OBJECT).</summary>
    public const int SE_FILE_OBJECT = 1;

    public const uint OWNER_SECURITY_INFORMATION = 0x00000001;

    /// <summary>
    /// Parts of an object's security descriptor; each pointer given points into <paramref name="securityDescriptor"/>,
    /// which the caller frees with <see cref="Kernel32.LocalFree"/>. Returns a Win32 error code, 0 on success.
    /// </summary>
    [LibraryImport("advapi32.dll")]
    public static partial uint GetNamedSecurityInfoW(
        char* objectName, int objectType, uint securityInfo, void** owner, void** group, void** dacl, void** sacl, void** securityDescriptor);

    /// <summary>The SID written out ("S-1-5-…"), which the caller frees with <see cref="Kernel32.LocalFree"/>.</summary>
    [LibraryImport("advapi32.dll", SetLastError = true)]
    public static partial int ConvertSidToStringSidW(void* sid, char** stringSid);

    /// <summary>The current user's part of the registry (HKEY_CURRENT_USER).</summary>
    public static readonly nint HKEY_CURRENT_USER = unchecked((nint)(int)0x80000001);

    public const uint KEY_NOTIFY = 0x0010;

    /// <summary>A value of the key was set or deleted.</summary>
    public const uint REG_NOTIFY_CHANGE_LAST_SET = 0x00000004;

    /// <summary>The notification stays registered when the thread that asked for it exits (Windows 8 and later).</summary>
    public const uint REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;

    /// <summary>Opens a key, which the caller closes (<see cref="RegCloseKey"/>). Returns a Win32 error code, 0 on success.</summary>
    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int RegOpenKeyExW(nint key, string subKey, uint options, uint access, nint* result);

    /// <summary>
    /// Signals <paramref name="eventHandle"/> once, the next time the key changes as <paramref name="filter"/> says
    /// (<paramref name="asynchronous"/>: returning at once): asked again to hear the change after. Returns a Win32 error
    /// code, 0 on success.
    /// </summary>
    [LibraryImport("advapi32.dll")]
    public static partial int RegNotifyChangeKeyValue(nint key, int watchSubtree, uint filter, nint eventHandle, int asynchronous);

    [LibraryImport("advapi32.dll")]
    public static partial int RegCloseKey(nint key);
}
