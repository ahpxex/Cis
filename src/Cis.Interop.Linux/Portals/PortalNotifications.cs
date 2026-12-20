namespace Cis.Interop.Linux;

/// <summary>
/// A client of the desktop portal's <c>org.freedesktop.portal.Notification</c>: notifications named by the app's own
/// ids, with buttons, removed by id, and the action the user invoked told back (<c>ActionInvoked</c>), for the app the
/// portal takes the caller for.
/// </summary>
internal sealed class PortalNotifications : IDisposable
{
    public const string Interface = "org.freedesktop.portal.Notification";

    private readonly DBusConnection _connection;
    private IDisposable? _subscription;

    private PortalNotifications(DBusConnection connection) => _connection = connection;

    /// <summary>The interface's version.</summary>
    public uint Version { get; private set; }

    /// <summary>The user invoked an action of one of the app's notifications: its id, the action's name, and the action's parameter (if any).</summary>
    public event Action<string, string, DBusValue>? ActionInvoked;

    /// <summary>
    /// Subscribes to the portal's actions and reads the interface's version. Fails with <see cref="DBusException"/>; the
    /// portal's absence (<see cref="PortalRequest.IsAbsence"/>) is null instead.
    /// </summary>
    public static async Task<PortalNotifications?> OpenAsync(DBusConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (await PortalRequest.ReadVersionAsync(connection, Interface, cancellationToken).ConfigureAwait(false) is not { } version) return null;
        var client = new PortalNotifications(connection) { Version = version };
        var rule = new DBusMatchRule { Sender = PortalRequest.PortalName, Path = PortalRequest.PortalPath, Interface = Interface, Member = "ActionInvoked" };
        client._subscription = await connection.AddMatchAsync(rule, client.OnActionInvoked, cancellationToken).ConfigureAwait(false);
        return client;
    }

    /// <summary>
    /// Shows the notification <paramref name="id"/> (replacing one shown with it) made of <paramref name="notification"/>'s
    /// entries: <c>title</c>, <c>body</c>, <c>priority</c>, <c>default-action</c>, <c>buttons</c> (each with a
    /// <c>label</c> and an <c>action</c>)...
    /// </summary>
    public Task AddAsync(string id, IEnumerable<KeyValuePair<string, DBusValue>> notification, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(notification);
        var call = DBusMessageWriter.MethodCall(PortalRequest.PortalName, PortalRequest.PortalPath, Interface, "AddNotification", "sa{sv}");
        try
        {
            call.WriteString(id);
            call.BeginArray();
            foreach (var (name, value) in notification)
            {
                call.BeginDictEntry();
                call.WriteString(name);
                call.WriteVariant(value);
                call.EndDictEntry();
            }
            call.EndArray();
        }
        catch
        {
            call.Dispose();
            throw;
        }
        return _connection.CallAsync(call, cancellationToken);
    }

    /// <summary>Takes the notification <paramref name="id"/> away.</summary>
    public Task RemoveAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        var call = DBusMessageWriter.MethodCall(PortalRequest.PortalName, PortalRequest.PortalPath, Interface, "RemoveNotification", "s");
        call.WriteString(id);
        return _connection.CallAsync(call, cancellationToken);
    }

    /// <summary>A button of a notification: what it says and the action it invokes.</summary>
    public static DBusValue Button(string label, string action) => DBusValue.Dictionary(
        KeyValuePair.Create("label", DBusValue.String(label)),
        KeyValuePair.Create("action", DBusValue.String(action)));

    public void Dispose()
    {
        _subscription?.Dispose();
        _subscription = null;
    }

    private void OnActionInvoked(DBusMessage signal)
    {
        if (!signal.HasSignature("sssav")) return;
        var reader = signal.GetReader();
        _ = reader.ReadString();
        var id = reader.ReadString();
        var action = reader.ReadString();
        var parameters = reader.ReadValue("av");
        ActionInvoked?.Invoke(id, action, parameters.Count > 0 ? parameters[0].AsVariant() : default);
    }
}
