using System.Runtime.InteropServices;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The secret store against Credential Manager itself. Windows has one store per user, so the tests keep credentials
/// of their own there, under a service named for the test run, and forget them after; the user's own are never read.
/// A logon with no credential set (over SSH) can't keep any, where the tests are skipped.
/// </summary>
public sealed class SecretStoreTests : IAsyncLifetime
{
    private readonly string _service = $"Cis tests {Guid.NewGuid():N}/Standard Ebooks";
    private readonly WinSecretStore _store = new();

    public async ValueTask InitializeAsync()
    {
        try
        {
            _ = await _store.GetAsync(_service, "probe");
        }
        catch (SecretStoreException ex) when (ex.Status == Advapi32.ERROR_NO_SUCH_LOGON_SESSION)
        {
            Assert.Skip($"This logon has no credential set to keep secrets in: {ex.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var account in new[] { "/Books/Library", "/Elsewhere", "large" })
        {
            try
            {
                _ = await _store.RemoveAsync(_service, account);
            }
            catch (SecretStoreException)
            {
            }
        }
    }

    [Fact]
    public async Task A_secret_kept_is_read_back_changed_in_place_and_forgotten()
    {
        Assert.Null(await _store.GetAsync(_service, "/Books/Library"));

        await _store.SetAsync(_service, "/Books/Library", "reader@example.org");
        Assert.Equal("reader@example.org", await _store.GetAsync(_service, "/Books/Library"));
        // Another account of the same service is another secret.
        Assert.Null(await _store.GetAsync(_service, "/Elsewhere"));

        // Kept again: the one credential replaced.
        await _store.SetAsync(_service, "/Books/Library", "读者 ✓ @example.org");
        Assert.Equal("读者 ✓ @example.org", await _store.GetAsync(_service, "/Books/Library"));

        Assert.True(await _store.RemoveAsync(_service, "/Books/Library"));
        Assert.Null(await _store.GetAsync(_service, "/Books/Library"));
        Assert.False(await _store.RemoveAsync(_service, "/Books/Library"));

        // An empty secret is a secret.
        await _store.SetAsync(_service, "/Books/Library", "");
        Assert.Equal("", await _store.GetAsync(_service, "/Books/Library"));
    }

    [Fact]
    public async Task The_credential_is_named_by_the_service_and_account_with_the_account_as_its_user()
    {
        await _store.SetAsync(_service, "/Books/Library", "reader@example.org");
        var (user, persist) = Read(WinSecretStore.TargetName(_service, "/Books/Library"));
        Assert.Equal("/Books/Library", user);
        Assert.Equal(Advapi32.CRED_PERSIST_LOCAL_MACHINE, persist);
    }

    [Fact]
    public async Task A_secret_larger_than_a_credential_holds_is_refused_and_nothing_is_kept()
    {
        var failure = await Assert.ThrowsAsync<SecretStoreException>(() => _store.SetAsync(_service, "large", new string('é', 1281)));
        Assert.Contains("2560", failure.Message);
        Assert.Null(await _store.GetAsync(_service, "large"));
        await _store.SetAsync(_service, "large", new string('é', 1280));
        Assert.Equal(new string('é', 1280), await _store.GetAsync(_service, "large"));
    }

    private static unsafe (string? User, uint Persist) Read(string target)
    {
        Advapi32.CREDENTIALW* credential;
        Assert.True(Advapi32.CredReadW(target, Advapi32.CRED_TYPE_GENERIC, 0, &credential) != 0, $"the credential is there: error {Marshal.GetLastPInvokeError()}");
        try
        {
            return (credential->UserName is null ? null : new string(credential->UserName), credential->Persist);
        }
        finally
        {
            Advapi32.CredFree(credential);
        }
    }
}

/// <summary>The credentials' names, which need no store: every service and account has its own.</summary>
public sealed class SecretNameTests
{
    [Fact]
    public void Every_service_and_account_has_a_name_of_its_own()
    {
        Assert.Equal("Books/reader", WinSecretStore.TargetName("Books", "reader"));
        Assert.NotEqual(WinSecretStore.TargetName("a/b", "c"), WinSecretStore.TargetName("a", "b/c"));
        Assert.Equal("a%2Fb/c", WinSecretStore.TargetName("a/b", "c"));
        // A percent sign of the service's own is written out too, so no service reads as another's slash.
        Assert.NotEqual(WinSecretStore.TargetName("a%2Fb", "c"), WinSecretStore.TargetName("a/b", "c"));
        Assert.Throws<ArgumentException>(() => WinSecretStore.TargetName("", "reader"));
        Assert.Throws<ArgumentException>(() => WinSecretStore.TargetName("Books", ""));
    }
}
