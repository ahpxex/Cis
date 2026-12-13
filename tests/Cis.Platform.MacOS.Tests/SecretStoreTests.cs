using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The secret store against the Security framework itself, in a keychain file of its own (never the user's): one made
/// for each test, out of the user's search list, with the system's questions turned to errors, and deleted after.
/// </summary>
public sealed partial class SecretStoreTests : IDisposable
{
    private const string Service = "Cis test: Standard Ebooks";
    private readonly string _path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-secrets-{Guid.NewGuid():N}.keychain-db");
    private readonly nint _keychain;
    private readonly MacSecretStore _store;

    public SecretStoreTests()
    {
        // A question the system would put to the user (to unlock, to allow) fails instead of waiting for an answer.
        Assert.Equal(0, SecKeychainSetUserInteractionAllowed(0));
        _keychain = CreateKeychain(_path);
        _store = new MacSecretStore(_keychain);
    }

    [Fact]
    public async Task A_secret_kept_is_read_back_changed_in_place_and_forgotten()
    {
        Assert.Null(await _store.GetAsync(Service, "/Books/Library"));

        await _store.SetAsync(Service, "/Books/Library", "reader@example.org");
        Assert.Equal("reader@example.org", await _store.GetAsync(Service, "/Books/Library"));
        // Another account of the same service is another secret.
        Assert.Null(await _store.GetAsync(Service, "/Elsewhere"));

        // Kept again: the one item changed, not a second added.
        await _store.SetAsync(Service, "/Books/Library", "读者 ✓ @example.org");
        Assert.Equal("读者 ✓ @example.org", await _store.GetAsync(Service, "/Books/Library"));
        Assert.Equal(1, CountItems());

        Assert.True(await _store.RemoveAsync(Service, "/Books/Library"));
        Assert.Null(await _store.GetAsync(Service, "/Books/Library"));
        Assert.False(await _store.RemoveAsync(Service, "/Books/Library"));
        Assert.Equal(0, CountItems());

        // An empty secret is a secret.
        await _store.SetAsync(Service, "/Books/Library", "");
        Assert.Equal("", await _store.GetAsync(Service, "/Books/Library"));
    }

    [Fact]
    public async Task A_secret_another_app_kept_is_read_as_its_text()
    {
        // As the security tool keeps one (in this keychain alone), letting any app read it: the test can't answer the
        // system's question for an item only the tool may read.
        using (var add = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("security",
            ["add-generic-password", "-A", "-s", Service, "-a", "/Books/Library", "-w", "kept@example.org", _path])
        { RedirectStandardError = true })!)
        {
            await add.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(add.ExitCode == 0, add.StandardError.ReadToEnd());
        }
        Assert.Equal("kept@example.org", await _store.GetAsync(Service, "/Books/Library"));
    }

    [Fact]
    public async Task A_keychain_that_cant_be_used_fails_each_call_with_the_systems_reason()
    {
        await _store.SetAsync(Service, "/Books/Library", "reader@example.org");
        // Locked, it would ask the user for its password: not allowed here, so the call fails rather than waits.
        Assert.Equal(0, SecKeychainLock(_keychain));
        var failure = await Assert.ThrowsAsync<SecretStoreException>(() => _store.GetAsync(Service, "/Books/Library"));
        Assert.NotEqual(0, failure.Status);
        Assert.Contains(Service, failure.Message);
        await Assert.ThrowsAsync<SecretStoreException>(() => _store.SetAsync(Service, "/Books/Library", "other@example.org"));
    }

    [Fact]
    public void A_secret_is_named_by_a_service_and_an_account()
    {
        // Refused at once, on the caller's thread.
        Assert.Throws<ArgumentException>(() => { _ = _store.GetAsync("", "/Books/Library"); });
        Assert.Throws<ArgumentException>(() => { _ = _store.SetAsync(Service, "", "x"); });
        Assert.Throws<ArgumentNullException>(() => { _ = _store.RemoveAsync(null!, "/Books/Library"); });
    }

    /// <summary>A keychain file at <paramref name="path"/>, unlocked, with a password of its own.</summary>
    private static unsafe nint CreateKeychain(string path)
    {
        var password = "cis-test"u8;
        nint keychain;
        fixed (byte* name = Encoding.UTF8.GetBytes(path + "\0"), secret = password)
        {
            Assert.Equal(0, SecKeychainCreate(name, (uint)password.Length, secret, 0, 0, &keychain));
        }
        return keychain;
    }

    /// <summary>How many generic password items the test's keychain holds.</summary>
    private int CountItems()
    {
        using var dump = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("security", ["dump-keychain", _path]) { RedirectStandardOutput = true })!;
        var text = dump.StandardOutput.ReadToEnd();
        dump.WaitForExit();
        return text.Split('\n').Count(line => line.Contains("class: \"genp\"", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        // Deletes the file, and the keychain from any list it was on (it was put on none).
        _ = SecKeychainDelete(_keychain);
        CoreFoundation.CFRelease(_keychain);
    }

    // The keychain file API, which only tests use: deprecated for apps, but what makes a keychain apart from the user's.
    [LibraryImport(Frameworks.Security)]
    private static unsafe partial int SecKeychainCreate(byte* pathName, uint passwordLength, byte* password, byte promptUser, nint initialAccess, nint* keychain);

    [LibraryImport(Frameworks.Security)]
    private static partial int SecKeychainDelete(nint keychain);

    [LibraryImport(Frameworks.Security)]
    private static partial int SecKeychainLock(nint keychain);

    [LibraryImport(Frameworks.Security)]
    private static partial int SecKeychainSetUserInteractionAllowed(byte state);
}
