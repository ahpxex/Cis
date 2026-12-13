namespace Cis.Platform.Headless;

/// <summary>
/// The user's secrets, kept in memory (<see cref="IPlatform.Secrets"/>): a test reads what the app kept, gives it some to
/// find, has the user refuse it, or holds its calls as the system does while it asks the user (<see cref="Waits"/>).
/// </summary>
/// <remarks>Usable from any thread, as the system's store is.</remarks>
public sealed class HeadlessSecretStore : ISecretStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(string Service, string Account), string> _items = [];
    private readonly Queue<Action> _waiting = new();
    private bool _waits;

    /// <summary>The secrets kept, by service and account.</summary>
    public IReadOnlyDictionary<(string Service, string Account), string> Items
    {
        get
        {
            lock (_lock) return new Dictionary<(string, string), string>(_items);
        }
    }

    /// <summary>Keeps <paramref name="secret"/> as if the app (or another) had, before a test starts.</summary>
    public void Put(string service, string account, string secret)
    {
        CheckName(service, account);
        ArgumentNullException.ThrowIfNull(secret);
        lock (_lock) _items[(service, account)] = secret;
    }

    /// <summary>
    /// Whether the user refuses the app its secrets, as when the system asks and the user says no: each call fails with
    /// <see cref="SecretStoreException"/>, leaving what is kept.
    /// </summary>
    public bool Refuses { get; set; }

    /// <summary>
    /// Whether calls wait, as while the system asks the user whether the app may have the secret: they are carried out
    /// (and their tasks complete) in order at <see cref="Answer"/>, as <see cref="Refuses"/> says then.
    /// </summary>
    public bool Waits
    {
        get
        {
            lock (_lock) return _waits;
        }
        set
        {
            lock (_lock) _waits = value;
        }
    }

    /// <summary>How many calls are waiting for <see cref="Answer"/>.</summary>
    public int Waiting
    {
        get
        {
            lock (_lock) return _waiting.Count;
        }
    }

    /// <summary>Carries out the calls waiting, in order, as the user's answer lets them; and those after it at once.</summary>
    public void Answer()
    {
        while (true)
        {
            Action next;
            lock (_lock)
            {
                _waits = false;
                if (!_waiting.TryDequeue(out next!)) return;
            }
            next();
        }
    }

    public Task<string?> GetAsync(string service, string account)
    {
        CheckName(service, account);
        return Call(() =>
        {
            lock (_lock) return _items.TryGetValue((service, account), out var secret) ? secret : null;
        });
    }

    public Task SetAsync(string service, string account, string secret)
    {
        CheckName(service, account);
        ArgumentNullException.ThrowIfNull(secret);
        return Call(() =>
        {
            lock (_lock) _items[(service, account)] = secret;
            return true;
        });
    }

    public Task<bool> RemoveAsync(string service, string account)
    {
        CheckName(service, account);
        return Call(() =>
        {
            lock (_lock) return _items.Remove((service, account));
        });
    }

    /// <summary><paramref name="work"/> now, or once answered while calls wait; failing as the user refuses.</summary>
    private Task<T> Call<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Run()
        {
            // errSecAuthFailed, as macOS answers when the user denies the app the item.
            if (Refuses) done.SetException(new SecretStoreException("The user didn't let the app use the secret.", -25293));
            else done.SetResult(work());
        }
        lock (_lock)
        {
            if (_waits)
            {
                _waiting.Enqueue(Run);
                return done.Task;
            }
        }
        Run();
        return done.Task;
    }

    private static void CheckName(string service, string account)
    {
        ArgumentException.ThrowIfNullOrEmpty(service);
        ArgumentException.ThrowIfNullOrEmpty(account);
    }
}
