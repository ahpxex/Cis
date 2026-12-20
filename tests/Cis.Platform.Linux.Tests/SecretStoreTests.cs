using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>The app's secrets (<see cref="LinuxSecretStore"/>) in a secret service of the tests' own on a private bus.</summary>
public class SecretStoreTests
{
    private static LinuxSecretStore StoreOn(PrivateBus bus) => new(_ => bus.ConnectAsync());

    [Fact]
    public async Task A_secret_is_kept_as_an_item_of_the_apps_schema_read_back_replaced_and_removed()
    {
        using var bus = new PrivateBus();
        bus.Require();
        using var service = await FakeSecretService.StartAsync(bus);
        using var store = StoreOn(bus);

        Assert.Null(await store.GetAsync("Cis Books", "reader@example.com").Within());
        await store.SetAsync("Cis Books", "reader@example.com", "pässwörd ✓").Within();
        var item = Assert.Single(service.Items);
        Assert.Equal(FakeSecretService.Root + "/collection/login", item.Collection);
        Assert.Equal("Cis Books", item.Label);
        Assert.Equal("text/plain", item.ContentType);
        Assert.Equal("pässwörd ✓", item.Secret);
        Assert.Equal("Cis Books", item.Attributes["service"]);
        Assert.Equal("reader@example.com", item.Attributes["account"]);
        Assert.Equal(LinuxSecretStore.Schema, item.Attributes["xdg:schema"]);
        // Only over an encrypted session.
        Assert.All(service.Algorithms, a => Assert.Equal(SecretSessionKey.Algorithm, a));

        Assert.Equal("pässwörd ✓", await store.GetAsync("Cis Books", "reader@example.com").Within());
        Assert.Null(await store.GetAsync("Cis Books", "other@example.com").Within());
        Assert.Null(await store.GetAsync("Other", "reader@example.com").Within());

        await store.SetAsync("Cis Books", "reader@example.com", "new").Within();
        Assert.Equal("new", Assert.Single(service.Items).Secret);
        // An empty secret is a secret, not its absence.
        await store.SetAsync("Cis Books", "reader@example.com", "").Within();
        Assert.Equal("", await store.GetAsync("Cis Books", "reader@example.com").Within());

        Assert.True(await store.RemoveAsync("Cis Books", "reader@example.com").Within());
        Assert.Empty(service.Items);
        Assert.False(await store.RemoveAsync("Cis Books", "reader@example.com").Within());
        Assert.Null(await store.GetAsync("Cis Books", "reader@example.com").Within());
        // One session for all of it, on one connection.
        Assert.Equal(1, service.OpenSessions);
    }

    [Fact]
    public async Task An_item_another_client_kept_with_the_same_attributes_is_read()
    {
        using var bus = new PrivateBus();
        bus.Require();
        using var service = await FakeSecretService.StartAsync(bus);
        var other = service.AddCollection("other", locked: false);
        service.AddItem(other, new Dictionary<string, string> { ["service"] = "S", ["account"] = "a", ["xdg:schema"] = LinuxSecretStore.Schema }, "kept elsewhere");
        using var store = StoreOn(bus);
        Assert.Equal("kept elsewhere", await store.GetAsync("S", "a").Within());
    }

    [Fact]
    public async Task A_locked_keyring_asks_the_user_and_one_dismissed_fails_saying_so()
    {
        using var bus = new PrivateBus();
        bus.Require();
        using var service = await FakeSecretService.StartAsync(bus);
        using var store = StoreOn(bus);
        await store.SetAsync("S", "a", "secret").Within();
        service.SetLocked(FakeSecretService.Root + "/collection/login", locked: true);

        Assert.Equal("secret", await store.GetAsync("S", "a").Within());
        // Asked with no window of the app's to put the prompt over (see the store's remarks).
        Assert.Equal([""], service.PromptWindows);

        service.SetLocked(FakeSecretService.Root + "/collection/login", locked: true);
        service.PromptAnswer = false;
        var failure = await Assert.ThrowsAsync<SecretStoreException>(() => store.GetAsync("S", "a").Within());
        Assert.Contains("didn't let", failure.Message, StringComparison.Ordinal);
        Assert.Equal(0, failure.Status);
        failure = await Assert.ThrowsAsync<SecretStoreException>(() => store.SetAsync("S", "a", "other").Within());
        Assert.Contains("didn't let", failure.Message, StringComparison.Ordinal);
        Assert.Equal("secret", Assert.Single(service.Items).Secret);
    }

    [Fact]
    public async Task A_service_that_went_away_and_came_back_is_reached_again()
    {
        using var bus = new PrivateBus();
        bus.Require();
        using var store = StoreOn(bus);
        using (var first = await FakeSecretService.StartAsync(bus))
        {
            await store.SetAsync("S", "a", "one").Within();
        }
        // Gone: said in words, as no service.
        var failure = await Assert.ThrowsAsync<SecretStoreException>(() => store.GetAsync("S", "a").Within());
        Assert.Contains("no secret service", failure.Message, StringComparison.Ordinal);

        using var second = await FakeSecretService.StartAsync(bus);
        await store.SetAsync("S", "a", "two").Within();
        Assert.Equal("two", await store.GetAsync("S", "a").Within());
        Assert.Equal("two", Assert.Single(second.Items).Secret);
    }

    [Fact]
    public async Task Without_a_service_each_call_fails_saying_there_is_none()
    {
        using var bus = new PrivateBus();
        bus.Require();
        using var store = StoreOn(bus);
        var failure = await Assert.ThrowsAsync<SecretStoreException>(() => store.SetAsync("S", "a", "x").Within());
        Assert.Contains("no secret service", failure.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<SecretStoreException>(() => store.RemoveAsync("S", "a").Within());
    }

    [Fact]
    public async Task Calls_after_it_is_disposed_fail()
    {
        using var bus = new PrivateBus();
        bus.Require();
        using var service = await FakeSecretService.StartAsync(bus);
        var store = StoreOn(bus);
        await store.SetAsync("S", "a", "x").Within();
        store.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.GetAsync("S", "a").Within());
    }

    [Theory]
    [InlineData("", "a")]
    [InlineData("s", "")]
    public async Task An_empty_service_or_account_is_refused(string serviceName, string account)
    {
        using var store = new LinuxSecretStore(_ => throw new InvalidOperationException("Never connects."));
        await Assert.ThrowsAsync<ArgumentException>(() => store.GetAsync(serviceName, account));
    }
}
