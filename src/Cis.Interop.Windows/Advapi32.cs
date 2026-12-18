using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>The few security functions the Windows code needs: who owns a file.</summary>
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
}
