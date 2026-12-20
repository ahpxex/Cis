using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;

namespace Cis.Interop.Linux;

/// <summary>
/// The key of an encrypted Secret Service session, as the specification's <c>dh-ietf1024-sha256-aes128-cbc-pkcs7</c>
/// algorithm makes it: a Diffie-Hellman exchange in the 1024-bit MODP group of RFC 2409 (the Second Oakley Group,
/// generator 2), the shared secret (as many bytes as the prime, big-endian) turned into a 128-bit AES key by HKDF with
/// SHA-256 (no salt, no info), and each secret encrypted with AES-128 in CBC mode with PKCS #7 padding under an IV of
/// its own.
/// </summary>
/// <remarks>
/// <para>
/// Both ends of the session make one: each sends <see cref="PublicKey"/>, and takes the other's with
/// <see cref="Agree"/>. The shared secret is padded at the front to the prime's length, as libsecret and gnome-keyring
/// write it (an unpadded one, which some clients once sent, gives another key whenever its first byte is zero).
/// </para>
/// <para>
/// The session keeps secrets off the bus in the clear: anything that can read the bus's messages (a monitor the bus
/// allows) sees only the encrypted secret, and the exchange it can't complete without either end's private key.
/// </para>
/// </remarks>
internal sealed class SecretSessionKey : IDisposable
{
    public const string Algorithm = "dh-ietf1024-sha256-aes128-cbc-pkcs7";

    /// <summary>The prime's length in bytes, which public keys and the shared secret are written in.</summary>
    public const int Length = 128;

    /// <summary>The 1024-bit MODP group's prime (RFC 2409, section 6.2): 2^1024 - 2^960 - 1 + 2^64 * (floor(2^894 pi) + 129093).</summary>
    internal static readonly BigInteger Prime = BigInteger.Parse(
        "00FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD1" +
        "29024E088A67CC74020BBEA63B139B22514A08798E3404DD" +
        "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245" +
        "E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
        "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE65381" +
        "FFFFFFFFFFFFFFFF", NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static readonly BigInteger s_generator = 2;

    private readonly BigInteger _private;
    private byte[]? _aesKey;

    private SecretSessionKey(BigInteger privateKey)
    {
        _private = privateKey;
        PublicKey = ToBytes(BigInteger.ModPow(s_generator, privateKey, Prime));
    }

    /// <summary>This end's public key, big-endian, <see cref="Length"/> bytes: what it sends the other.</summary>
    public byte[] PublicKey { get; }

    /// <summary>Whether the key has been agreed with the other end's (<see cref="Agree"/>).</summary>
    public bool IsAgreed => _aesKey is not null;

    /// <summary>A key pair of its own: a private key chosen at random, from 2 to the prime less 2.</summary>
    public static SecretSessionKey Create()
    {
        Span<byte> random = stackalloc byte[Length + 8];
        RandomNumberGenerator.Fill(random);
        var value = new BigInteger(random, isUnsigned: true, isBigEndian: true);
        random.Clear();
        return new SecretSessionKey((value % (Prime - 3)) + 2);
    }

    /// <summary>
    /// Agrees the session's key with the other end's <paramref name="peerPublicKey"/> (big-endian, of any length up
    /// to the prime's).
    /// </summary>
    /// <exception cref="CryptographicException">The other end's key isn't one of the group's: 1, the prime less 1, or out of range.</exception>
    public void Agree(ReadOnlySpan<byte> peerPublicKey)
    {
        if (peerPublicKey.IsEmpty || peerPublicKey.Length > Length) throw new CryptographicException("The secret service's public key isn't one of the group's.");
        var peer = new BigInteger(peerPublicKey, isUnsigned: true, isBigEndian: true);
        // 0, 1 and p - 1 (and anything past p) would make the shared secret one any eavesdropper knows.
        if (peer <= 1 || peer >= Prime - 1) throw new CryptographicException("The secret service's public key isn't one of the group's.");
        var shared = ToBytes(BigInteger.ModPow(peer, _private, Prime));
        try
        {
            _aesKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 16, salt: [], info: []);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
        }
    }

    /// <summary>Encrypts <paramref name="plaintext"/> under a new random IV: the IV and the ciphertext, as a secret's parameters and value.</summary>
    public (byte[] Iv, byte[] Ciphertext) Encrypt(ReadOnlySpan<byte> plaintext)
    {
        var key = _aesKey ?? throw new InvalidOperationException("The session's key isn't agreed yet.");
        var iv = RandomNumberGenerator.GetBytes(16);
        using var aes = Aes.Create();
        aes.Key = key;
        return (iv, aes.EncryptCbc(plaintext, iv, PaddingMode.PKCS7));
    }

    /// <summary>Decrypts a secret's <paramref name="ciphertext"/> under its <paramref name="iv"/>.</summary>
    /// <exception cref="CryptographicException">It doesn't decrypt: another key, a wrong IV, or bad padding.</exception>
    public byte[] Decrypt(ReadOnlySpan<byte> iv, ReadOnlySpan<byte> ciphertext)
    {
        var key = _aesKey ?? throw new InvalidOperationException("The session's key isn't agreed yet.");
        if (iv.Length != 16) throw new CryptographicException("A secret's IV is 16 bytes.");
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(ciphertext, iv, PaddingMode.PKCS7);
    }

    public void Dispose()
    {
        if (_aesKey is { } key) CryptographicOperations.ZeroMemory(key);
        _aesKey = null;
    }

    /// <summary><paramref name="value"/> big-endian, padded at the front to <see cref="Length"/> bytes.</summary>
    internal static byte[] ToBytes(BigInteger value)
    {
        var bytes = new byte[Length];
        if (!value.TryWriteBytes(bytes.AsSpan(Length - value.GetByteCount(isUnsigned: true)), out _, isUnsigned: true, isBigEndian: true))
            throw new CryptographicException("The value is larger than the group's.");
        return bytes;
    }
}
