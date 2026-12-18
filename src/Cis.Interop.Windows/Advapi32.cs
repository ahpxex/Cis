using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>The few security and registry functions the Windows code needs: who owns a file, hearing that a setting changed, and the user's credentials.</summary>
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

    /// <summary>
    /// A credential of the user's, as Credential Manager keeps it (<c>CREDENTIALW</c>): here a generic one, found by its
    /// target name, its secret the blob.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CREDENTIALW
    {
        public uint Flags;
        public uint Type;
        public char* TargetName;
        public char* Comment;
        public uint LastWrittenLow;
        public uint LastWrittenHigh;
        public uint CredentialBlobSize;
        public byte* CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public void* Attributes;
        public char* TargetAlias;
        public char* UserName;
    }

    /// <summary>A credential no Windows component uses itself, an app's own (<c>CRED_TYPE_GENERIC</c>).</summary>
    public const uint CRED_TYPE_GENERIC = 1;

    /// <summary>Kept for the user on this computer, across logons, not roaming with the profile (<c>CRED_PERSIST_LOCAL_MACHINE</c>).</summary>
    public const uint CRED_PERSIST_LOCAL_MACHINE = 2;

    /// <summary>The most bytes a credential's blob holds (<c>CRED_MAX_CREDENTIAL_BLOB_SIZE</c>).</summary>
    public const int CRED_MAX_CREDENTIAL_BLOB_SIZE = 5 * 512;

    /// <summary>The longest a generic credential's target name is, in characters (<c>CRED_MAX_GENERIC_TARGET_NAME_LENGTH</c>).</summary>
    public const int CRED_MAX_GENERIC_TARGET_NAME_LENGTH = 32767;

    /// <summary>No credential has the name (<c>ERROR_NOT_FOUND</c>).</summary>
    public const int ERROR_NOT_FOUND = 1168;

    /// <summary>The logon session has no credential set: a network logon's, a service's (<c>ERROR_NO_SUCH_LOGON_SESSION</c>).</summary>
    public const int ERROR_NO_SUCH_LOGON_SESSION = 1312;

    /// <summary>The credential named <paramref name="target"/> of <paramref name="type"/>, which the caller frees with <see cref="CredFree"/>; false with the last error set if there is none.</summary>
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CredReadW(string target, uint type, uint flags, CREDENTIALW** credential);

    /// <summary>Keeps <paramref name="credential"/>, in place of any of its type and target name; false with the last error set if it couldn't.</summary>
    [LibraryImport("advapi32.dll", SetLastError = true)]
    public static partial int CredWriteW(CREDENTIALW* credential, uint flags);

    /// <summary>Deletes the credential named <paramref name="target"/> of <paramref name="type"/>; false with the last error set if it couldn't (<see cref="ERROR_NOT_FOUND"/>: there was none).</summary>
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CredDeleteW(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll")]
    public static partial void CredFree(void* buffer);
}
