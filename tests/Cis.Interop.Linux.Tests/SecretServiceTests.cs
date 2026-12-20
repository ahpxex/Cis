using System.Security.Cryptography;

namespace Cis.Interop.Linux.Tests;

/// <summary>
/// The Secret Service client (<see cref="SecretService"/>) against a fake service on the private bus, and its session's
/// key exchange and encryption (<see cref="SecretSessionKey"/>) on any system.
/// </summary>
public sealed class SecretServiceTests(PrivateBus bus) : IClassFixture<PrivateBus>
{
    private static readonly Dictionary<string, string> s_attributes = new() { ["service"] = "org.example.App", ["account"] = "ada@example.org" };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public void Both_ends_agree_on_a_key_that_round_trips_secrets()
    {
        using var client = SecretSessionKey.Create();
        using var server = SecretSessionKey.Create();
        Assert.Equal(SecretSessionKey.Length, client.PublicKey.Length);
        client.Agree(server.PublicKey);
        server.Agree(client.PublicKey);
        var (iv, encrypted) = client.Encrypt("correct horse battery staple"u8);
        Assert.Equal(16, iv.Length);
        // PKCS #7 pads to a whole block, always adding at least a byte.
        Assert.Equal(32, encrypted.Length);
        Assert.Equal("correct horse battery staple"u8.ToArray(), server.Decrypt(iv, encrypted));
        // Each secret has an IV of its own.
        Assert.NotEqual(iv, client.Encrypt("x"u8).Iv);

        using var stranger = SecretSessionKey.Create();
        stranger.Agree(server.PublicKey);
        // Another key reads nothing: almost always the padding is wrong, else the text is garbage.
        byte[]? read = null;
        try
        {
            read = stranger.Decrypt(iv, encrypted);
        }
        catch (CryptographicException)
        {
        }
        Assert.NotEqual("correct horse battery staple"u8.ToArray(), read);
    }

    [Fact]
    public void The_prime_is_the_second_oakley_group_and_bad_public_keys_are_refused()
    {
        // 2^1024 - 2^960 - 1 + 2^64 * (floor(2^894 pi) + 129093): its top and bottom 64 bits are all ones.
        var prime = SecretSessionKey.ToBytes(SecretSessionKey.Prime);
        Assert.All(prime[..8], b => Assert.Equal(0xFF, b));
        Assert.All(prime[^8..], b => Assert.Equal(0xFF, b));
        Assert.Equal(1024, (int)SecretSessionKey.Prime.GetBitLength());

        using var key = SecretSessionKey.Create();
        Assert.Throws<CryptographicException>(() => key.Agree([1]));
        Assert.Throws<CryptographicException>(() => key.Agree([0]));
        Assert.Throws<CryptographicException>(() => key.Agree(SecretSessionKey.ToBytes(SecretSessionKey.Prime - 1)));
        Assert.Throws<CryptographicException>(() => key.Agree(prime));
        Assert.Throws<CryptographicException>(() => key.Agree(new byte[SecretSessionKey.Length + 1]));
        Assert.False(key.IsAgreed);
        // A key shorter than the prime (its first bytes zero, left off) is still the same number.
        key.Agree([2]);
        Assert.True(key.IsAgreed);
    }

    [Fact]
    public async Task Secrets_are_stored_read_replaced_and_removed_over_an_encrypted_session()
    {
        bus.Require();
        using var fake = await FakeSecretService.StartAsync(bus);
        using var connection = await bus.ConnectAsync().Within();
        using var service = await SecretService.OpenAsync(connection, Cancel).Within();
        Assert.Equal([SecretSessionKey.Algorithm], fake.Algorithms);

        Assert.Null(await service.GetAsync(s_attributes, "", Cancel).Within());
        await service.StoreAsync(s_attributes, "Example (ada)", "first"u8.ToArray(), "text/plain", "", Cancel).Within();
        var stored = Assert.Single(fake.Items);
        Assert.Equal("first", stored.Secret);
        Assert.Equal("Example (ada)", stored.Label);
        Assert.Equal("text/plain", stored.ContentType);
        Assert.Equal(s_attributes, stored.Attributes);
        Assert.Equal("first"u8.ToArray(), await service.GetAsync(s_attributes, "", Cancel).Within());

        await service.StoreAsync(s_attributes, "Example (ada)", "second"u8.ToArray(), "text/plain", "", Cancel).Within();
        Assert.Equal("second", Assert.Single(fake.Items).Secret);
        Assert.Equal("second"u8.ToArray(), await service.GetAsync(s_attributes, "", Cancel).Within());

        // Another account's secret is another item.
        var other = new Dictionary<string, string>(s_attributes) { ["account"] = "bob@example.org" };
        await service.StoreAsync(other, "Example (bob)", "bob's"u8.ToArray(), "text/plain", "", Cancel).Within();
        Assert.Equal(2, fake.Items.Count);

        Assert.True(await service.RemoveAsync(s_attributes, "", Cancel).Within());
        Assert.False(await service.RemoveAsync(s_attributes, "", Cancel).Within());
        Assert.Null(await service.GetAsync(s_attributes, "", Cancel).Within());
        Assert.Equal("bob's", Assert.Single(fake.Items).Secret);

        service.Dispose();
        await Waits.RoundTripAsync(connection, fake.Connection);
        Assert.Equal(0, fake.OpenSessions);
    }

    [Fact]
    public async Task A_locked_keyring_is_unlocked_through_its_prompt_and_a_dismissed_prompt_fails()
    {
        bus.Require();
        using var fake = await FakeSecretService.StartAsync(bus);
        using var connection = await bus.ConnectAsync().Within();
        using var service = await SecretService.OpenAsync(connection, Cancel).Within();
        var login = $"{FakeSecretService.Root}/collection/login";
        fake.AddItem(login, s_attributes, "kept");
        fake.SetLocked(login, true);

        fake.PromptAnswer = false;
        await Assert.ThrowsAsync<SecretPromptDismissedException>(() => service.GetAsync(s_attributes, "wayland:abc", Cancel).Within());
        await Assert.ThrowsAsync<SecretPromptDismissedException>(() => service.StoreAsync(s_attributes, "x", "y"u8.ToArray(), "text/plain", "", Cancel).Within());
        Assert.Equal("kept", Assert.Single(fake.Items).Secret);

        fake.PromptAnswer = true;
        Assert.Equal("kept"u8.ToArray(), await service.GetAsync(s_attributes, "wayland:abc", Cancel).Within());
        Assert.Equal("wayland:abc", fake.PromptWindows[0]);

        // The prompt waits for the user.
        fake.SetLocked(login, true);
        fake.PromptAnswer = null;
        var reading = service.GetAsync(s_attributes, "", Cancel);
        await WaitUntil(() => fake.PendingPrompts.Count == 1);
        Assert.False(reading.IsCompleted);
        fake.AnswerPrompt(fake.PendingPrompts[0], accept: true);
        Assert.Equal("kept"u8.ToArray(), await reading.Within());
    }

    [Fact]
    public async Task Without_a_default_keyring_one_is_made_through_its_prompt()
    {
        bus.Require();
        using var fake = await FakeSecretService.StartAsync(bus, withDefaultCollection: false);
        using var connection = await bus.ConnectAsync().Within();
        using var service = await SecretService.OpenAsync(connection, Cancel).Within();

        fake.PromptAnswer = false;
        await Assert.ThrowsAsync<SecretPromptDismissedException>(() => service.StoreAsync(s_attributes, "x", "y"u8.ToArray(), "text/plain", "", Cancel).Within());
        Assert.Empty(fake.Items);

        fake.PromptAnswer = true;
        await service.StoreAsync(s_attributes, "x", "made"u8.ToArray(), "text/plain", "", Cancel).Within();
        var item = Assert.Single(fake.Items);
        Assert.Equal($"{FakeSecretService.Root}/collection/login", item.Collection);
        Assert.Equal("made"u8.ToArray(), await service.GetAsync(s_attributes, "", Cancel).Within());
    }

    [Fact]
    public async Task Storing_takes_the_same_secret_out_of_other_keyrings()
    {
        bus.Require();
        using var fake = await FakeSecretService.StartAsync(bus);
        var work = fake.AddCollection("work", locked: false);
        fake.AddItem(work, s_attributes, "old");
        using var connection = await bus.ConnectAsync().Within();
        using var service = await SecretService.OpenAsync(connection, Cancel).Within();
        await service.StoreAsync(s_attributes, "x", "new"u8.ToArray(), "text/plain", "", Cancel).Within();
        var item = Assert.Single(fake.Items);
        Assert.Equal("new", item.Secret);
        Assert.Equal($"{FakeSecretService.Root}/collection/login", item.Collection);
    }

    [Fact]
    public async Task Without_a_service_opening_fails_as_absent()
    {
        bus.Require();
        using var connection = await bus.ConnectAsync().Within();
        var failure = await Assert.ThrowsAsync<DBusException>(() => SecretService.OpenAsync(connection, Cancel).Within());
        Assert.Equal(DBusErrors.ServiceUnknown, failure.ErrorName);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Waits.Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Waited too long.");
            await Task.Delay(10, Cancel);
        }
    }
}
