using System.Text.Json;

namespace Cis.Updates;

/// <summary>
/// An update feed as it is served: the feed's JSON bytes, and the publisher's signatures of exactly those bytes.
/// </summary>
/// <remarks>
/// <code>
/// {
///   "feed": "eyJmb3JtYXQiOjEs…",     // base64 of the feed's JSON (UpdateFeed)
///   "signatures": ["MGUCMQ…"]         // base64 of each signature (UpdatePublicKey: ECDSA P-384, SHA-384, P1363)
/// }
/// </code>
/// <para>
/// Each signature is of <see cref="Context"/> followed by the feed's bytes, so a signature made for anything else with the
/// same key can't pass for one of a feed. The feed is carried as bytes rather than as JSON inside JSON, so what is
/// checked is exactly what was signed, with no question of how JSON is written; and nothing of the feed is read before
/// its signature is checked (the envelope's own two fields are all that is read of untrusted JSON).
/// </para>
/// <para>
/// A feed is believed when any of its signatures is by any of the keys the app trusts. More than one signature lets a
/// publisher move to a new key: the feed is signed with both while apps that trust only the old key update to a version
/// that trusts the new one.
/// </para>
/// </remarks>
public static class SignedFeed
{
    /// <summary>The longest signed feed read, in bytes.</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    /// <summary>The most signatures a feed carries.</summary>
    public const int MaxSignatures = 8;

    /// <summary>What each signature signs before the feed's bytes.</summary>
    public static ReadOnlySpan<byte> Context => "Cis update feed 1\n"u8;

    /// <summary>Signs <paramref name="feed"/> (a feed's JSON, as <see cref="UpdateFeed.ToJson"/> writes it) with each of <paramref name="keys"/>.</summary>
    /// <returns>The signed feed, to serve.</returns>
    public static byte[] Create(ReadOnlySpan<byte> feed, IReadOnlyList<UpdateSigningKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count is 0 or > MaxSignatures) throw new ArgumentException($"A feed is signed with 1 to {MaxSignatures} keys.", nameof(keys));
        var message = Message(feed);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteBase64String("feed", feed);
            json.WriteStartArray("signatures");
            foreach (var key in keys) json.WriteBase64StringValue(key.Sign(message));
            json.WriteEndArray();
            json.WriteEndObject();
        }
        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    /// <summary>
    /// Checks a signed feed against the keys the app trusts and returns the feed's JSON, the bytes that were signed.
    /// </summary>
    /// <exception cref="UpdateException">
    /// It isn't a signed feed (<see cref="UpdateProblem.InvalidFeed"/>), or no signature is by a trusted key
    /// (<see cref="UpdateProblem.UntrustedFeed"/>).
    /// </exception>
    public static byte[] Open(ReadOnlySpan<byte> signedFeed, IReadOnlyCollection<UpdatePublicKey> trustedKeys)
    {
        ArgumentNullException.ThrowIfNull(trustedKeys);
        if (trustedKeys.Count == 0) throw new ArgumentException("The app trusts no key to sign its updates.", nameof(trustedKeys));
        if (signedFeed.Length > MaxBytes) throw Invalid($"it is longer than {MaxBytes} bytes");
        byte[]? feed = null;
        List<byte[]>? signatures = null;
        try
        {
            var reader = new Utf8JsonReader(signedFeed, new JsonReaderOptions { MaxDepth = 2 });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw Invalid("it isn't a JSON object");
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("feed"u8))
                {
                    if (feed is not null) throw Invalid("it has 'feed' twice");
                    if (!reader.Read() || reader.TokenType != JsonTokenType.String || !reader.TryGetBytesFromBase64(out feed)) throw Invalid("its 'feed' isn't base64");
                }
                else if (reader.ValueTextEquals("signatures"u8))
                {
                    if (signatures is not null) throw Invalid("it has 'signatures' twice");
                    if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) throw Invalid("its 'signatures' isn't a list");
                    signatures = [];
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        if (reader.TokenType != JsonTokenType.String || !reader.TryGetBytesFromBase64(out var signature)) throw Invalid("a signature isn't base64");
                        if (signatures.Count == MaxSignatures) throw Invalid($"it has more than {MaxSignatures} signatures");
                        signatures.Add(signature);
                    }
                }
                else
                {
                    // Another field, of a later format: skipped whole.
                    reader.Read();
                    reader.Skip();
                }
            }
            if (reader.TokenType != JsonTokenType.EndObject || reader.Read()) throw Invalid("it has something after its object");
        }
        catch (JsonException ex)
        {
            throw Invalid($"it isn't JSON ({ex.Message})");
        }
        if (feed is null) throw Invalid("it has no 'feed'");
        if (signatures is null || signatures.Count == 0) throw new UpdateException(UpdateProblem.UntrustedFeed, "The update feed isn't signed.");
        var message = Message(feed);
        foreach (var signature in signatures)
        {
            foreach (var key in trustedKeys)
            {
                if (key.Verify(message, signature)) return feed;
            }
        }
        throw new UpdateException(UpdateProblem.UntrustedFeed,
            "The update feed isn't signed by the app's publisher: it may have been changed on its way, so it isn't believed.");
    }

    /// <summary>Checks a signed feed (<see cref="Open"/>) and reads it (<see cref="UpdateFeed.Parse"/>).</summary>
    /// <exception cref="UpdateException">It isn't a signed feed, a trusted key's, or a feed.</exception>
    public static UpdateFeed Read(ReadOnlySpan<byte> signedFeed, IReadOnlyCollection<UpdatePublicKey> trustedKeys, Uri address) =>
        UpdateFeed.Parse(Open(signedFeed, trustedKeys), address);

    private static byte[] Message(ReadOnlySpan<byte> feed)
    {
        var message = new byte[Context.Length + feed.Length];
        Context.CopyTo(message);
        feed.CopyTo(message.AsSpan(Context.Length));
        return message;
    }

    private static UpdateException Invalid(string why) => new(UpdateProblem.InvalidFeed, $"The update feed can't be read: {why}.");
}
