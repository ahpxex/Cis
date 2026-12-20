using System.Text;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The user's secrets on Linux: the freedesktop Secret Service (<c>org.freedesktop.secrets</c>), which GNOME Keyring,
/// KWallet (5.97 and later) and KeePassXC serve, and which libsecret and every desktop's apps use.
/// </summary>
/// <remarks>
/// <para>
/// Each secret is an item with the attributes <c>service</c> and <c>account</c> (and <c>xdg:schema</c>
/// <see cref="Schema"/>, as libsecret marks the schema its items follow), labelled with the service, which the
/// desktop's password manager (Seahorse, KWalletManager) lists. It is kept in the collection the <c>default</c> alias
/// names (the login keyring), as libsecret keeps them, and found in any. Its text is UTF-8, of content type
/// <c>text/plain</c>.
/// </para>
/// <para>
/// The secret crosses the bus encrypted (<see cref="SecretSessionKey"/>), never in the clear: a service that offers only
/// <c>plain</c> is refused. The service may ask the user (to unlock the keyring, to make a default one), which takes as
/// long as the user does; the calls go over a connection of their own, delivered off the UI thread, one at a time.
/// What the user dismissed, and what the service refused, fail with <see cref="SecretStoreException"/>, whose status is
/// 0 (the service gives errors as names, said in the message).
/// </para>
/// </remarks>
internal sealed class LinuxSecretStore : ISecretStore, IDisposable
{
    /// <summary>The schema of the items (their <c>xdg:schema</c> attribute).</summary>
    public const string Schema = "io.github.ahpxex.Cis.Secret";

    private const string ContentType = "text/plain";

    private readonly Func<CancellationToken, Task<DBusConnection>> _connect;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DBusConnection? _connection;
    private SecretService? _service;
    private bool _disposed;

    /// <param name="connect">Connects to the bus the service is on, delivering off the UI thread (no context).</param>
    public LinuxSecretStore(Func<CancellationToken, Task<DBusConnection>> connect) => _connect = connect;

    /// <summary>The store on the session bus.</summary>
    public static LinuxSecretStore OnSessionBus() =>
        new(cancellationToken => DBusConnection.ConnectSessionBusAsync(new DBusConnectionOptions { Context = null }, cancellationToken));

    public Task<string?> GetAsync(string service, string account)
    {
        var attributes = Attributes(service, account);
        return Run(async secrets =>
        {
            var bytes = await secrets.GetAsync(attributes, "").ConfigureAwait(false);
            if (bytes is null) return null;
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException e)
            {
                throw new SecretStoreException($"The secret kept for \"{service}\" isn't text.", e);
            }
            finally
            {
                Array.Clear(bytes);
            }
        });
    }

    public Task SetAsync(string service, string account, string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var attributes = Attributes(service, account);
        return Run<bool>(async secrets =>
        {
            var bytes = Encoding.UTF8.GetBytes(secret);
            try
            {
                await secrets.StoreAsync(attributes, service, bytes, ContentType, "").ConfigureAwait(false);
            }
            finally
            {
                Array.Clear(bytes);
            }
            return true;
        });
    }

    public Task<bool> RemoveAsync(string service, string account)
    {
        var attributes = Attributes(service, account);
        return Run(secrets => secrets.RemoveAsync(attributes, ""));
    }

    /// <summary>Closes the session and the connection; calls after fail.</summary>
    public void Dispose()
    {
        _gate.Wait();
        try
        {
            _disposed = true;
            Close();
        }
        finally
        {
            _gate.Release();
        }
    }

    private static Dictionary<string, string> Attributes(string service, string account)
    {
        ArgumentException.ThrowIfNullOrEmpty(service);
        ArgumentException.ThrowIfNullOrEmpty(account);
        return new(StringComparer.Ordinal) { ["service"] = service, ["account"] = account, ["xdg:schema"] = Schema };
    }

    /// <summary>Runs <paramref name="work"/> off the UI thread, alone, with the session open; the service's failures as <see cref="SecretStoreException"/>.</summary>
    private Task<T> Run<T>(Func<SecretService, Task<T>> work) => Task.Run(async () =>
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            for (var attempt = 0; ; attempt++)
            {
                var service = await OpenAsync().ConfigureAwait(false);
                try
                {
                    return await work(service).ConfigureAwait(false);
                }
                catch (DBusException e) when (attempt == 0 && (e.ErrorName is SecretService.NoSessionError or DBusErrors.Disconnected || !_connection!.IsConnected))
                {
                    // The service restarted, or the connection went: once more with a new session.
                    Close();
                }
            }
        }
        catch (SecretPromptDismissedException e)
        {
            throw new SecretStoreException($"The user didn't let the app use the keyring: {e.Message}", e);
        }
        catch (DBusException e)
        {
            throw new SecretStoreException(Describe(e), e);
        }
        finally
        {
            _gate.Release();
        }
    });

    private async Task<SecretService> OpenAsync()
    {
        if (_service is { } open && _connection is { IsConnected: true }) return open;
        Close();
        _connection = await _connect(CancellationToken.None).ConfigureAwait(false);
        _service = await SecretService.OpenAsync(_connection).ConfigureAwait(false);
        return _service;
    }

    private void Close()
    {
        _service?.Dispose();
        _service = null;
        _connection?.Dispose();
        _connection = null;
    }

    private static string Describe(DBusException e) => e.ErrorName switch
    {
        DBusErrors.ServiceUnknown or DBusErrors.NameHasNoOwner => "There is no secret service (a keyring such as GNOME Keyring or KWallet) on the session bus.",
        DBusErrors.NotSupported => "The secret service doesn't encrypt what it sends, so the app doesn't use it: " + (e.ErrorMessage ?? e.ErrorName),
        SecretService.IsLockedError => "The keyring is locked: " + (e.ErrorMessage ?? e.ErrorName),
        _ => $"The secret service refused: {e.ErrorMessage ?? e.ErrorName} ({e.ErrorName})",
    };
}
