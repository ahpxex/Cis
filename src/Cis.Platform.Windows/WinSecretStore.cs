using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using static Cis.Interop.Windows.Advapi32;

namespace Cis.Platform.Windows;

/// <summary>
/// The user's Credential Manager as the platform's secret store: each secret a generic credential
/// (<c>CRED_TYPE_GENERIC</c>), kept for the user on this computer, its target name made of its service and account, the
/// secret its blob in UTF-8.
/// </summary>
/// <remarks>
/// <para>
/// The target name is the service, a slash, and the account, the service's own slashes and percent signs written as
/// <c>%2F</c> and <c>%25</c>: every service and account has a name of its own (service <c>a/b</c> with account <c>c</c>
/// isn't service <c>a</c> with account <c>b/c</c>), and Credential Manager's list shows it as the app named it. The
/// account is the credential's user name too, as the list shows it beside the name.
/// </para>
/// <para>
/// Windows encrypts the credentials for the user (with the user's logon secret), but keeps no list of the apps that may
/// read each: any program the user runs may read any of the user's generic credentials, as any may read the user's
/// files. So unlike the keychain there is no question to ask and no other app's item to be wary of writing into; a
/// credential of the name is replaced.
/// </para>
/// <para>
/// A logon with no credential set (a network logon, as over SSH; a service's) can't keep any: the calls fail with
/// <see cref="SecretStoreException"/> there, the status <see cref="ERROR_NO_SUCH_LOGON_SESSION"/>.
/// </para>
/// </remarks>
internal sealed unsafe class WinSecretStore : ISecretStore
{
    public Task<string?> GetAsync(string service, string account)
    {
        var target = TargetName(service, account);
        return Task.Run(() => Get(target, service));
    }

    public Task SetAsync(string service, string account, string secret)
    {
        var target = TargetName(service, account);
        ArgumentNullException.ThrowIfNull(secret);
        return Task.Run(() => Set(target, service, account, secret));
    }

    public Task<bool> RemoveAsync(string service, string account)
    {
        var target = TargetName(service, account);
        return Task.Run(() => Remove(target, service));
    }

    /// <summary>The credential's target name for <paramref name="service"/> and <paramref name="account"/> (see the remarks).</summary>
    internal static string TargetName(string service, string account)
    {
        ArgumentException.ThrowIfNullOrEmpty(service);
        ArgumentException.ThrowIfNullOrEmpty(account);
        var name = service.Replace("%", "%25", StringComparison.Ordinal).Replace("/", "%2F", StringComparison.Ordinal) + "/" + account;
        if (name.Length > CRED_MAX_GENERIC_TARGET_NAME_LENGTH)
        {
            throw new ArgumentException($"The service and account make a name of {name.Length} characters; Credential Manager names one {CRED_MAX_GENERIC_TARGET_NAME_LENGTH} at most.", nameof(account));
        }
        return name;
    }

    internal static string? Get(string target, string service)
    {
        CREDENTIALW* credential;
        if (CredReadW(target, CRED_TYPE_GENERIC, 0, &credential) == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == ERROR_NOT_FOUND) return null;
            throw Failure(error, "read", service);
        }
        try
        {
            return credential->CredentialBlobSize == 0 ? "" : Encoding.UTF8.GetString(credential->CredentialBlob, (int)credential->CredentialBlobSize);
        }
        finally
        {
            // The blob is the secret: zeroed before the memory goes back to the system.
            CryptographicOperations.ZeroMemory(new Span<byte>(credential->CredentialBlob, (int)credential->CredentialBlobSize));
            CredFree(credential);
        }
    }

    internal static void Set(string target, string service, string account, string secret)
    {
        var length = Encoding.UTF8.GetByteCount(secret);
        if (length > CRED_MAX_CREDENTIAL_BLOB_SIZE)
        {
            throw new SecretStoreException($"Credential Manager couldn't keep the secret for “{service}”: it is {length} bytes in UTF-8, and a credential holds {CRED_MAX_CREDENTIAL_BLOB_SIZE} at most.");
        }
        var blob = new byte[length];
        try
        {
            _ = Encoding.UTF8.GetBytes(secret, blob);
            fixed (byte* bytes = blob)
            fixed (char* name = target)
            fixed (char* user = account)
            {
                var credential = new CREDENTIALW
                {
                    Type = CRED_TYPE_GENERIC,
                    TargetName = name,
                    CredentialBlobSize = (uint)length,
                    CredentialBlob = bytes,
                    Persist = CRED_PERSIST_LOCAL_MACHINE,
                    UserName = user,
                };
                if (CredWriteW(&credential, 0) == 0) throw Failure(Marshal.GetLastPInvokeError(), "keep", service);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(blob);
        }
    }

    internal static bool Remove(string target, string service)
    {
        if (CredDeleteW(target, CRED_TYPE_GENERIC, 0) != 0) return true;
        var error = Marshal.GetLastPInvokeError();
        if (error == ERROR_NOT_FOUND) return false;
        throw Failure(error, "forget", service);
    }

    private static SecretStoreException Failure(int error, string doing, string service) =>
        new($"Credential Manager couldn't {doing} the secret for “{service}”: {new Win32Exception(error).Message}", error);
}
