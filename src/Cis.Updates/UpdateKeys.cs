using System.Security.Cryptography;

namespace Cis.Updates;

/// <summary>
/// A publisher's public key, which the app carries (in its code, so an update can't change which key the app trusts
/// before it is checked): an ECDSA key on the NIST P-384 curve, written as its SubjectPublicKeyInfo in base64 or PEM
/// (<c>-----BEGIN PUBLIC KEY-----</c>), as <see cref="UpdateSigningKey.PublicKey"/> and <c>cis-update keygen</c> give it.
/// </summary>
/// <remarks>
/// Signatures are ECDSA with SHA-384 in the IEEE P1363 form (r and s, 48 bytes each), checked by the platform's own
/// cryptography (<see cref="ECDsa"/>). A key on any other curve is refused when read, so a feed can never be checked
/// against a weaker key by mistake. P-384 rather than P-256: it costs nothing here, and it is what current guidance asks
/// of signatures until post-quantum ones (ML-DSA) are in the platform's cryptography on every system Cis runs on (.NET 10
/// has none on macOS). A key names its algorithm in its SubjectPublicKeyInfo, so another kind can be added beside this
/// one without changing the feed.
/// </remarks>
public sealed class UpdatePublicKey : IEquatable<UpdatePublicKey>
{
    /// <summary>The length of a signature: r and s, 48 bytes each.</summary>
    public const int SignatureLength = 96;

    // The object identifier of NIST P-384 (secp384r1).
    private const string P384Oid = "1.3.132.0.34";

    private readonly byte[] _subjectPublicKeyInfo;

    private UpdatePublicKey(byte[] subjectPublicKeyInfo)
    {
        _subjectPublicKeyInfo = subjectPublicKeyInfo;
        Id = Convert.ToHexStringLower(SHA256.HashData(subjectPublicKeyInfo).AsSpan(0, 8));
    }

    /// <summary>A short name of the key (the first 8 bytes of the SHA-256 of its SubjectPublicKeyInfo, in hex), for people and logs.</summary>
    public string Id { get; }

    /// <summary>Reads a key written as base64 of its SubjectPublicKeyInfo, or as PEM.</summary>
    /// <exception cref="FormatException">It isn't a P-384 public key.</exception>
    public static UpdatePublicKey Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        byte[] der;
        if (trimmed.StartsWith("-----", StringComparison.Ordinal))
        {
            if (!PemEncoding.TryFind(trimmed, out var fields) || !trimmed.AsSpan()[fields.Label].SequenceEqual("PUBLIC KEY"))
            {
                throw new FormatException("The key isn't a PEM public key (-----BEGIN PUBLIC KEY-----).");
            }
            der = Convert.FromBase64String(trimmed[fields.Base64Data]);
        }
        else
        {
            try
            {
                der = Convert.FromBase64String(trimmed);
            }
            catch (FormatException)
            {
                throw new FormatException("The key is neither base64 nor PEM.");
            }
        }
        return FromSubjectPublicKeyInfo(der);
    }

    /// <summary>Reads a key from its SubjectPublicKeyInfo (DER).</summary>
    /// <exception cref="FormatException">It isn't a P-384 public key.</exception>
    public static UpdatePublicKey FromSubjectPublicKeyInfo(ReadOnlySpan<byte> der)
    {
        using var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportSubjectPublicKeyInfo(der, out var read);
            if (read != der.Length) throw new FormatException("The key has bytes after its SubjectPublicKeyInfo.");
        }
        catch (CryptographicException ex)
        {
            throw new FormatException($"The key isn't an elliptic curve public key: {ex.Message}", ex);
        }
        if (!IsP384(ecdsa)) throw new FormatException("The key isn't on the P-384 curve, the only one update signatures use.");
        // Kept as the platform exports it, so two writings of one key are one key.
        return new UpdatePublicKey(ecdsa.ExportSubjectPublicKeyInfo());
    }

    internal static bool IsP384(ECDsa ecdsa)
    {
        if (ecdsa.KeySize != 384) return false;
        var curve = ecdsa.ExportParameters(includePrivateParameters: false).Curve;
        if (!curve.IsNamed) return false;
        return curve.Oid.Value == P384Oid || curve.Oid.FriendlyName is "nistP384" or "ECDSA_P384" or "secp384r1";
    }

    /// <summary>The key as base64 of its SubjectPublicKeyInfo: the way an app writes it in its code.</summary>
    public string ToBase64() => Convert.ToBase64String(_subjectPublicKeyInfo);

    /// <summary>The key as PEM.</summary>
    public string ToPem() => PemEncoding.WriteString("PUBLIC KEY", _subjectPublicKeyInfo);

    /// <summary>Whether <paramref name="signature"/> is this key's ECDSA P-384 SHA-384 signature (P1363) of <paramref name="data"/>.</summary>
    public bool Verify(ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        if (signature.Length != SignatureLength) return false;
        // A key object for each check: they are rare, and an ECDsa object isn't meant to be shared between threads.
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(_subjectPublicKeyInfo, out _);
        return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    public bool Equals(UpdatePublicKey? other) => other is not null && _subjectPublicKeyInfo.AsSpan().SequenceEqual(other._subjectPublicKeyInfo);

    public override bool Equals(object? obj) => obj is UpdatePublicKey other && Equals(other);

    public override int GetHashCode() => Id.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => $"P-384 key {Id}";
}

/// <summary>
/// A publisher's private key, which signs update feeds (<see cref="SignedFeed.Create"/>): ECDSA on P-384, kept as
/// PKCS#8 PEM (<c>-----BEGIN PRIVATE KEY-----</c>). It belongs on the publisher's machine or in its build's secrets,
/// never in an app.
/// </summary>
public sealed class UpdateSigningKey : IDisposable
{
    private readonly ECDsa _ecdsa;

    private UpdateSigningKey(ECDsa ecdsa)
    {
        _ecdsa = ecdsa;
        PublicKey = UpdatePublicKey.FromSubjectPublicKeyInfo(ecdsa.ExportSubjectPublicKeyInfo());
    }

    /// <summary>The public half, for the app to carry.</summary>
    public UpdatePublicKey PublicKey { get; }

    /// <summary>A new key.</summary>
    public static UpdateSigningKey Create() => new(ECDsa.Create(ECCurve.NamedCurves.nistP384));

    /// <summary>Reads a key written as PKCS#8 PEM (or an EC private key PEM).</summary>
    /// <exception cref="FormatException">It isn't a P-384 private key.</exception>
    public static UpdateSigningKey FromPem(string pem)
    {
        ArgumentNullException.ThrowIfNull(pem);
        var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportFromPem(pem);
            if (!UpdatePublicKey.IsP384(ecdsa)) throw new FormatException("The key isn't on the P-384 curve, the only one update signatures use.");
            return new UpdateSigningKey(ecdsa);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            ecdsa.Dispose();
            throw new FormatException($"The text isn't a PEM elliptic curve private key: {ex.Message}", ex);
        }
        catch
        {
            ecdsa.Dispose();
            throw;
        }
    }

    /// <summary>The key as PKCS#8 PEM, to keep it.</summary>
    public string ToPem() => PemEncoding.WriteString("PRIVATE KEY", _ecdsa.ExportPkcs8PrivateKey());

    /// <summary>This key's ECDSA P-384 SHA-384 signature (P1363) of <paramref name="data"/>.</summary>
    public byte[] Sign(ReadOnlySpan<byte> data) =>
        _ecdsa.SignData(data, HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    public void Dispose() => _ecdsa.Dispose();
}
