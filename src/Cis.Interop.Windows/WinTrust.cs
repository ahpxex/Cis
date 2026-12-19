using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// Authenticode: whether a file's embedded signature is valid and trusted (<see cref="WinVerifyTrust"/>, the check
/// Explorer and SmartScreen make), and the certificate it was signed with.
/// </summary>
internal static unsafe partial class WinTrust
{
    /// <summary>WINTRUST_ACTION_GENERIC_VERIFY_V2: Authenticode's policy.</summary>
    public static readonly Guid GenericVerifyV2 = new(0x00AAC56B, 0xCD44, 0x11D0, 0x8C, 0xC2, 0x00, 0xC0, 0x4F, 0xC2, 0x95, 0xEE);

    public const uint WTD_UI_NONE = 2;
    public const uint WTD_REVOKE_NONE = 0;
    public const uint WTD_REVOKE_WHOLECHAIN = 1;
    public const uint WTD_CHOICE_FILE = 1;
    public const uint WTD_STATEACTION_VERIFY = 1;
    public const uint WTD_STATEACTION_CLOSE = 2;
    public const uint WTD_REVOCATION_CHECK_NONE = 0x10;
    public const uint WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT = 0x80;
    public const uint WTD_CACHE_ONLY_URL_RETRIEVAL = 0x1000;
    public const uint WTD_DISABLE_MD2_MD4 = 0x2000;

    /// <summary>The file has no signature.</summary>
    public const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100);

    /// <summary>The file's form is one no signature is known for (not a PE file, say).</summary>
    public const int TRUST_E_SUBJECT_FORM_UNKNOWN = unchecked((int)0x800B0003);

    /// <summary>No provider knows the file's form.</summary>
    public const int TRUST_E_PROVIDER_UNKNOWN = unchecked((int)0x800B0001);

    /// <summary>The file changed after it was signed.</summary>
    public const int TRUST_E_BAD_DIGEST = unchecked((int)0x80096010);

    /// <summary>The certificate chains to a root the machine doesn't trust.</summary>
    public const int CERT_E_UNTRUSTEDROOT = unchecked((int)0x800B0109);

    /// <summary>The certificate expired, and the signature has no timestamp from when it was valid.</summary>
    public const int CERT_E_EXPIRED = unchecked((int)0x800B0101);

    /// <summary>The certificate, or one it chains to, is explicitly distrusted.</summary>
    public const int TRUST_E_EXPLICIT_DISTRUST = unchecked((int)0x800B0111);

    /// <summary>The certificate, or one it chains to, was revoked by its issuer.</summary>
    public const int CERT_E_REVOKED = unchecked((int)0x800B010C);

    /// <summary>The revocation check couldn't be made (the issuer's server didn't answer).</summary>
    public const int CERT_E_REVOCATION_FAILURE = unchecked((int)0x800B010E);

    /// <summary>The certificate was revoked (as the revocation provider says it).</summary>
    public const int CRYPT_E_REVOKED = unchecked((int)0x80092010);

    /// <summary>No revocation provider could check the certificate.</summary>
    public const int CRYPT_E_NO_REVOCATION_CHECK = unchecked((int)0x80092012);

    /// <summary>The revocation server was offline.</summary>
    public const int CRYPT_E_REVOCATION_OFFLINE = unchecked((int)0x80092013);

    [StructLayout(LayoutKind.Sequential)]
    public struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public char* pcwszFilePath;
        public nint hFile;
        public Guid* pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINTRUST_DATA
    {
        public uint cbStruct;
        public void* pPolicyCallbackData;
        public void* pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public void* pUnion;
        public uint dwStateAction;
        public nint hWVTStateData;
        public char* pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public void* pSignatureSettings;
    }

    /// <summary>The leading part of CRYPT_PROVIDER_CERT: the certificate's context.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CRYPT_PROVIDER_CERT
    {
        public uint cbStruct;
        public nint pCert;
    }

    /// <summary>
    /// Checks the trust of what <paramref name="data"/> names under <paramref name="action"/>'s policy: 0 when it is
    /// trusted, else why not (an HRESULT). With <see cref="WTD_STATEACTION_VERIFY"/> it keeps its state in
    /// <see cref="WINTRUST_DATA.hWVTStateData"/>, which a second call with <see cref="WTD_STATEACTION_CLOSE"/> releases.
    /// </summary>
    [LibraryImport("wintrust.dll")]
    public static partial int WinVerifyTrust(nint window, Guid* action, WINTRUST_DATA* data);

    /// <summary>The provider's data (CRYPT_PROVIDER_DATA) of a verification's state, valid until the state is closed.</summary>
    [LibraryImport("wintrust.dll")]
    public static partial nint WTHelperProvDataFromStateData(nint state);

    /// <summary>A signer (CRYPT_PROVIDER_SGNR) of the provider's data: the first is the primary signer.</summary>
    [LibraryImport("wintrust.dll")]
    public static partial nint WTHelperGetProvSignerFromChain(nint providerData, uint signerIndex, int counterSigner, uint counterSignerIndex);

    /// <summary>A certificate of a signer's chain (CRYPT_PROVIDER_CERT): the first is the one it signed with.</summary>
    [LibraryImport("wintrust.dll")]
    public static partial CRYPT_PROVIDER_CERT* WTHelperGetProvCertFromChain(nint signer, uint index);
}
