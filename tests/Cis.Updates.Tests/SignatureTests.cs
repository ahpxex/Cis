using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cis.Updates.Tests;

public sealed class SignatureTests
{
    private static readonly UpdateFeed s_feed = Feeds.Feed(Feeds.Release("1.4.0", Feeds.Asset("macos-arm64")));

    [Fact]
    public void A_feed_signed_by_the_publisher_is_believed()
    {
        var signed = Feeds.Sign(s_feed);
        var feed = SignedFeed.Read(signed, [Feeds.Publisher.PublicKey], Feeds.Address);
        Assert.Equal("1.4.0", Assert.Single(feed.Releases).Version.Text);
        // What is checked is exactly what was signed.
        Assert.Equal(s_feed.ToJson(Feeds.Address), SignedFeed.Open(signed, [Feeds.Publisher.PublicKey]));
    }

    [Fact]
    public void A_feed_signed_by_another_key_is_not()
    {
        var refusal = Assert.Throws<UpdateException>(() => SignedFeed.Read(Feeds.Sign(s_feed, Feeds.Stranger), [Feeds.Publisher.PublicKey], Feeds.Address));
        Assert.Equal(UpdateProblem.UntrustedFeed, refusal.Problem);
    }

    [Fact]
    public void Any_trusted_key_and_any_signature_will_do_so_a_publisher_can_move_to_a_new_key()
    {
        using var next = UpdateSigningKey.Create();
        var both = Feeds.Sign(s_feed, Feeds.Publisher, next);
        // An app of before the move, of after it, and of between.
        _ = SignedFeed.Open(both, [Feeds.Publisher.PublicKey]);
        _ = SignedFeed.Open(both, [next.PublicKey]);
        _ = SignedFeed.Open(both, [Feeds.Stranger.PublicKey, next.PublicKey]);
        Assert.Throws<UpdateException>(() => SignedFeed.Open(both, [Feeds.Stranger.PublicKey]));
    }

    [Fact]
    public void A_feed_changed_after_signing_is_not_believed()
    {
        var signed = Feeds.Sign(s_feed);
        var (feed, signatures) = Envelope(signed);
        // A later version, a byte at a time: every change is caught.
        var text = Encoding.UTF8.GetString(feed).Replace("1.4.0", "9.4.0", StringComparison.Ordinal);
        var changed = Rewrap(Encoding.UTF8.GetBytes(text), signatures);
        Assert.Equal(UpdateProblem.UntrustedFeed, Assert.Throws<UpdateException>(() => SignedFeed.Open(changed, [Feeds.Publisher.PublicKey])).Problem);
        for (var i = 0; i < feed.Length; i += 7)
        {
            var damaged = (byte[])feed.Clone();
            damaged[i] ^= 0x20;
            Assert.Throws<UpdateException>(() => SignedFeed.Open(Rewrap(damaged, signatures), [Feeds.Publisher.PublicKey]));
        }
        // Whitespace too: the signature is of the bytes, not of what they mean.
        Assert.Throws<UpdateException>(() => SignedFeed.Open(Rewrap([.. feed, (byte)' '], signatures), [Feeds.Publisher.PublicKey]));
    }

    [Fact]
    public void A_signature_of_the_feed_without_the_context_is_not_a_feeds()
    {
        var feed = s_feed.ToJson(Feeds.Address);
        // Signed bare, as a key used for something else might sign these very bytes.
        var bare = Feeds.Publisher.Sign(feed);
        Assert.Throws<UpdateException>(() => SignedFeed.Open(Rewrap(feed, [bare]), [Feeds.Publisher.PublicKey]));
    }

    [Fact]
    public void A_damaged_signature_or_one_of_the_wrong_length_is_not_believed()
    {
        var (feed, signatures) = Envelope(Feeds.Sign(s_feed));
        var signature = signatures[0];
        Assert.Equal(UpdatePublicKey.SignatureLength, signature.Length);
        var damaged = (byte[])signature.Clone();
        damaged[10] ^= 1;
        Assert.Throws<UpdateException>(() => SignedFeed.Open(Rewrap(feed, [damaged]), [Feeds.Publisher.PublicKey]));
        Assert.Throws<UpdateException>(() => SignedFeed.Open(Rewrap(feed, [signature[..^1]]), [Feeds.Publisher.PublicKey]));
        Assert.Throws<UpdateException>(() => SignedFeed.Open(Rewrap(feed, [[.. signature, 0]]), [Feeds.Publisher.PublicKey]));
        Assert.Throws<UpdateException>(() => SignedFeed.Open(Rewrap(feed, [new byte[UpdatePublicKey.SignatureLength]]), [Feeds.Publisher.PublicKey]));
    }

    [Theory]
    [InlineData("", UpdateProblem.InvalidFeed)]
    [InlineData("[]", UpdateProblem.InvalidFeed)]
    [InlineData("{}", UpdateProblem.InvalidFeed)]
    [InlineData("""{ "feed": "e30=" }""", UpdateProblem.UntrustedFeed)]
    [InlineData("""{ "feed": "e30=", "signatures": [] }""", UpdateProblem.UntrustedFeed)]
    [InlineData("""{ "feed": "not base64!", "signatures": [] }""", UpdateProblem.InvalidFeed)]
    [InlineData("""{ "feed": 5, "signatures": [] }""", UpdateProblem.InvalidFeed)]
    [InlineData("""{ "feed": "e30=", "signatures": "AAAA" }""", UpdateProblem.InvalidFeed)]
    [InlineData("""{ "feed": "e30=", "signatures": [5] }""", UpdateProblem.InvalidFeed)]
    [InlineData("""{ "feed": "e30=", "feed": "e30=", "signatures": ["AAAA"] }""", UpdateProblem.InvalidFeed)]
    [InlineData("""{ "feed": "e30=", "signatures": ["AAAA"] } {}""", UpdateProblem.InvalidFeed)]
    [InlineData("""{ "feed": "e30=", "signatures": ["AAAA"], "later": { "deep": [[[1]]] } }""", UpdateProblem.InvalidFeed)]
    [InlineData("""{ "feed": "e30=", "signatures": ["AAAA"], "later": [1, 2] }""", UpdateProblem.UntrustedFeed)]
    public void What_isnt_a_signed_feed_is_refused(string text, UpdateProblem problem)
    {
        var refusal = Assert.Throws<UpdateException>(() => SignedFeed.Open(Encoding.UTF8.GetBytes(text), [Feeds.Publisher.PublicKey]));
        Assert.Equal(problem, refusal.Problem);
    }

    [Fact]
    public void Too_many_signatures_or_too_many_bytes_are_refused_before_any_check()
    {
        var feed = s_feed.ToJson(Feeds.Address);
        var many = Enumerable.Repeat(new byte[UpdatePublicKey.SignatureLength], SignedFeed.MaxSignatures + 1).ToArray();
        Assert.Equal(UpdateProblem.InvalidFeed, Assert.Throws<UpdateException>(() => SignedFeed.Open(Rewrap(feed, many), [Feeds.Publisher.PublicKey])).Problem);
        var huge = new byte[SignedFeed.MaxBytes + 1];
        Assert.Contains("longer than", Assert.Throws<UpdateException>(() => SignedFeed.Open(huge, [Feeds.Publisher.PublicKey])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_public_key_reads_from_base64_and_pem_and_is_one_key_either_way()
    {
        var key = Feeds.Publisher.PublicKey;
        var fromBase64 = UpdatePublicKey.Parse(key.ToBase64());
        var fromPem = UpdatePublicKey.Parse(key.ToPem());
        Assert.Equal(key, fromBase64);
        Assert.Equal(key, fromPem);
        Assert.Equal(key.Id, fromPem.Id);
        Assert.Equal(16, key.Id.Length);
        Assert.NotEqual(key, Feeds.Stranger.PublicKey);
        Assert.True(fromPem.Verify("data"u8, Feeds.Publisher.Sign("data"u8)));
        Assert.False(fromPem.Verify("data"u8, Feeds.Stranger.Sign("data"u8)));
    }

    [Fact]
    public void A_key_on_another_curve_or_of_another_kind_is_refused()
    {
        using var p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Contains("P-384", Assert.Throws<FormatException>(() => UpdatePublicKey.FromSubjectPublicKeyInfo(p256.ExportSubjectPublicKeyInfo())).Message, StringComparison.Ordinal);
        using var p521 = ECDsa.Create(ECCurve.NamedCurves.nistP521);
        Assert.Throws<FormatException>(() => UpdatePublicKey.FromSubjectPublicKeyInfo(p521.ExportSubjectPublicKeyInfo()));
        using var rsa = RSA.Create(2048);
        Assert.Throws<FormatException>(() => UpdatePublicKey.FromSubjectPublicKeyInfo(rsa.ExportSubjectPublicKeyInfo()));
        Assert.Throws<FormatException>(() => UpdatePublicKey.Parse("not a key"));
        Assert.Throws<FormatException>(() => UpdatePublicKey.Parse(PemEncoding.WriteString("CERTIFICATE", p256.ExportSubjectPublicKeyInfo())));
        Assert.Throws<FormatException>(() => UpdateSigningKey.FromPem(PemEncoding.WriteString("PRIVATE KEY", p256.ExportPkcs8PrivateKey())));
        Assert.Throws<FormatException>(() => UpdateSigningKey.FromPem("nothing"));
        // Bytes after the key aren't skipped over.
        Assert.Throws<FormatException>(() => UpdatePublicKey.FromSubjectPublicKeyInfo([.. Convert.FromBase64String(Feeds.Publisher.PublicKey.ToBase64()), 0]));
    }

    [Fact]
    public void A_private_key_kept_as_pem_signs_as_it_did()
    {
        using var key = UpdateSigningKey.FromPem(Feeds.Publisher.ToPem());
        Assert.Equal(Feeds.Publisher.PublicKey, key.PublicKey);
        Assert.True(Feeds.Publisher.PublicKey.Verify("x"u8, key.Sign("x"u8)));
    }

    private static (byte[] Feed, byte[][] Signatures) Envelope(byte[] signed)
    {
        using var json = JsonDocument.Parse(signed);
        return (json.RootElement.GetProperty("feed").GetBytesFromBase64(),
            [.. json.RootElement.GetProperty("signatures").EnumerateArray().Select(s => s.GetBytesFromBase64())]);
    }

    private static byte[] Rewrap(byte[] feed, byte[][] signatures)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteBase64String("feed", feed);
            json.WriteStartArray("signatures");
            foreach (var signature in signatures) json.WriteBase64StringValue(signature);
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }
}
