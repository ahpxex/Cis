using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The user's answer the desktop portal keeps for a sandboxed app in an entry of its permission store: read with the
/// desktop's services before the launch, then followed as the user changes it in the desktop's settings; or, where the
/// sandbox keeps the store from the app, what the portal answered in this run. On the UI thread.
/// </summary>
internal sealed class StoredPermission : IDisposable
{
    private readonly DesktopHost _host;
    private readonly string? _appId;
    private readonly string _table;
    private readonly string _entry;
    private readonly Func<DesktopServices, PermissionStatus?> _known;
    private readonly Func<IReadOnlyList<string>?, PermissionStatus> _read;
    private PermissionStatus? _status;
    private IDisposable? _following;
    private bool _followed;
    private bool _disposed;

    /// <param name="host">The desktop's services as the platform has them.</param>
    /// <param name="appId">The id the portal knows the app by; null outside a sandbox.</param>
    /// <param name="table">The store's table.</param>
    /// <param name="entry">The entry of it.</param>
    /// <param name="known">What the services read of it before the launch; null where the store couldn't be read.</param>
    /// <param name="read">The status the entry's permissions of the app make (null: it has none).</param>
    public StoredPermission(DesktopHost host, string? appId, string table, string entry, Func<DesktopServices, PermissionStatus?> known,
        Func<IReadOnlyList<string>?, PermissionStatus> read)
    {
        _host = host;
        _appId = appId;
        _table = table;
        _entry = entry;
        _known = known;
        _read = read;
    }

    private PermissionStatus? Known => _host.ServicesAsync() is { IsCompletedSuccessfully: true } services ? _known(services.Result) : null;

    /// <summary>The answer as known now; not determined until the user gave one.</summary>
    public PermissionStatus Read()
    {
        Follow();
        return _status ?? Known ?? PermissionStatus.NotDetermined;
    }

    /// <summary>What the portal answered the app: it stands until the store says otherwise.</summary>
    public void Answered(PermissionStatus status) => _status = status;

    // Once, and only where the store could be read before the launch.
    private void Follow()
    {
        if (_followed || _disposed || _appId is null || Known is null || _host.Bus is not { } bus) return;
        _followed = true;
        _host.Dispatcher.Observe(FollowAsync(bus, _appId));
    }

    private async Task FollowAsync(DBusConnection bus, string appId)
    {
        var rule = new DBusMatchRule { Sender = PermissionStore.Name, Path = PermissionStore.Path, Interface = PermissionStore.Interface, Member = "Changed" };
        rule.Args[0] = _table;
        rule.Args[1] = _entry;
        IDisposable following;
        try
        {
            following = await bus.AddMatchAsync(rule, signal => OnStoreChanged(signal, appId)).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            _host.Log("The portal's permission store can't be followed", e);
            return;
        }
        if (_disposed) following.Dispose();
        else _following = following;
    }

    // Changed (s table, s id, b deleted, v data, a{sas} permissions): the entry as it is now.
    private void OnStoreChanged(DBusMessage signal, string appId)
    {
        if (_disposed || !signal.HasSignature("ssbva{sas}")) return;
        var reader = signal.GetReader();
        if (reader.ReadString() != _table || reader.ReadString() != _entry) return;
        var deleted = reader.ReadBoolean();
        _ = reader.ReadVariant();
        var permissions = reader.ReadValue("a{sas}");
        IReadOnlyList<string>? answer = null;
        if (!deleted && permissions.TryGetValue(appId, out var words))
        {
            var list = new string[words.Count];
            for (var i = 0; i < list.Length; i++) list[i] = words[i].AsString();
            answer = list;
        }
        _status = _read(answer);
    }

    /// <summary>Stops following the store, as the run ends.</summary>
    public void Dispose()
    {
        _disposed = true;
        _following?.Dispose();
        _following = null;
    }
}
