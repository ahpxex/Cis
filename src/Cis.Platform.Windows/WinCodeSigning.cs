using System.Security.Cryptography.X509Certificates;
using static Cis.Interop.Windows.WinTrust;

namespace Cis.Platform.Windows;

/// <summary>What a file's Authenticode signature says (<see cref="WinCodeSigning.SignatureOf"/>).</summary>
internal enum SignatureState : byte
{
    /// <summary>No signature in the file.</summary>
    Unsigned,

    /// <summary>A valid signature, by a certificate the machine trusts for code: <see cref="CodeSignature.Publisher"/> made it.</summary>
    Signed,

    /// <summary>A signature that doesn't hold: the file changed after it was signed, or its certificate isn't trusted.</summary>
    Invalid,
}

/// <summary>A file's Authenticode signature: whether it has one that holds, and who made it.</summary>
/// <param name="State">Whether the file is signed, and validly.</param>
/// <param name="Publisher">The subject of the certificate it was signed with (its distinguished name), for a signature that holds: never empty then.</param>
/// <param name="Problem">Why it doesn't hold, in words, for an invalid one.</param>
internal readonly record struct CodeSignature(SignatureState State, string? Publisher = null, string? Problem = null)
{
    public static CodeSignature Unsigned => new(SignatureState.Unsigned);
}

/// <summary>
/// Reads the Authenticode signature of a program or library as Windows checks it (<c>WinVerifyTrust</c> under
/// Authenticode's policy, the check Explorer's properties and SmartScreen make): the signature must cover the file as it
/// is and come from a certificate that chains to a root the machine trusts, valid when it signed (a timestamp keeps an
/// expired certificate's signature valid). Revocation is checked for the whole chain but its root, online: a certificate
/// its issuer revoked (a publisher's stolen key) makes the signature invalid. When the check can't be made (offline, the
/// issuer's server not answering) the signature is read again without it, as browsers do, so an update isn't held up
/// by a server it can't reach.
/// </summary>
/// <remarks>
/// <para>
/// Only the signature embedded in the file counts; a file whose signature is in a catalog (Windows' own) reads as
/// unsigned.
/// </para>
/// <para>
/// The publisher is the signing certificate's subject, its whole distinguished name (organization, locality, country,
/// and for an extended-validation certificate the registration number), which the certificate authority checked before
/// issuing it. It is the name a renewed certificate keeps, as macOS's designated requirement names the team rather than
/// a certificate: pinning the certificate's thumbprint or key would leave an app that can't update past its publisher's
/// next renewal, or a move to another authority. The update's archive is also bound to the feed its publisher signs
/// with a key of their own (its SHA-256 is in the feed), so a certificate with the same subject is not by itself enough
/// to put a program in an app's folder.
/// </para>
/// </remarks>
internal static unsafe class WinCodeSigning
{
    public static CodeSignature SignatureOf(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var signature = Verify(path, checkRevocation: true, out var result);
        return result is CERT_E_REVOCATION_FAILURE or CRYPT_E_NO_REVOCATION_CHECK or CRYPT_E_REVOCATION_OFFLINE
            ? Verify(path, checkRevocation: false, out _)
            : signature;
    }

    private static CodeSignature Verify(string path, bool checkRevocation, out int result)
    {
        var action = GenericVerifyV2;
        fixed (char* file = path)
        {
            var info = new WINTRUST_FILE_INFO { cbStruct = (uint)sizeof(WINTRUST_FILE_INFO), pcwszFilePath = file };
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)sizeof(WINTRUST_DATA),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = checkRevocation ? WTD_REVOKE_WHOLECHAIN : WTD_REVOKE_NONE,
                dwUnionChoice = WTD_CHOICE_FILE,
                pUnion = &info,
                dwStateAction = WTD_STATEACTION_VERIFY,
                dwProvFlags = WTD_DISABLE_MD2_MD4 | (checkRevocation
                    ? WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
                    : WTD_REVOCATION_CHECK_NONE | WTD_CACHE_ONLY_URL_RETRIEVAL),
            };
            result = WinVerifyTrust(-1, &action, &data);
            try
            {
                return result switch
                {
                    // A signature that holds names its publisher; one whose signer can't be read is no proof of who made it.
                    0 => Publisher(data.hWVTStateData) is { Length: > 0 } publisher
                        ? new CodeSignature(SignatureState.Signed, publisher)
                        : new CodeSignature(SignatureState.Invalid, Problem: "its signer's certificate can't be read"),
                    TRUST_E_NOSIGNATURE or TRUST_E_SUBJECT_FORM_UNKNOWN or TRUST_E_PROVIDER_UNKNOWN => CodeSignature.Unsigned,
                    _ => new CodeSignature(SignatureState.Invalid, Problem: Describe(result)),
                };
            }
            finally
            {
                data.dwStateAction = WTD_STATEACTION_CLOSE;
                _ = WinVerifyTrust(-1, &action, &data);
            }
        }
    }

    /// <summary>The subject of the certificate the primary signer signed with.</summary>
    private static string? Publisher(nint state)
    {
        var provider = WTHelperProvDataFromStateData(state);
        if (provider == 0) return null;
        var signer = WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
        if (signer == 0) return null;
        var certificate = WTHelperGetProvCertFromChain(signer, 0);
        if (certificate is null || certificate->pCert == 0) return null;
        // The constructor copies the context, which the verification's state owns.
        using var copy = new X509Certificate2(certificate->pCert);
        return copy.SubjectName.Name;
    }

    internal static string Describe(int result) => result switch
    {
        TRUST_E_BAD_DIGEST => "it changed after it was signed",
        CERT_E_UNTRUSTEDROOT => "it is signed with a certificate this machine doesn't trust",
        CERT_E_EXPIRED => "its certificate expired and it has no timestamp from when the certificate was valid",
        TRUST_E_EXPLICIT_DISTRUST => "its certificate is distrusted",
        CERT_E_REVOKED or CRYPT_E_REVOKED => "its certificate was revoked",
        _ => $"its signature doesn't hold (0x{result:X8})",
    };
}
