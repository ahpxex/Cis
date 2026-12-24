namespace Cis.Interop.Linux;

/// <summary>What a notification posted to <c>org.freedesktop.Notifications</c> says and does.</summary>
internal sealed record FreedesktopNotification
{
    /// <summary>The summary: the first line, in bold.</summary>
    public required string Summary { get; init; }

    /// <summary>The body, as plain text: written as the server's markup when it takes markup (<c>body-markup</c>).</summary>
    public string Body { get; init; } = "";

    /// <summary>The app's name, as the server shows it.</summary>
    public string AppName { get; init; } = "";

    /// <summary>The icon's name in the icon theme (or a <c>file://</c> URI); empty for none.</summary>
    public string Icon { get; init; } = "";

    /// <summary>The id of the notification this replaces (one the server gave earlier), or 0 for a new one.</summary>
    public uint ReplacesId { get; init; }

    /// <summary>The actions: each a key the server tells back and the label of its button; <c>default</c> is pressing the notification itself.</summary>
    public IReadOnlyList<(string Key, string Label)> Actions { get; init; } = [];

    /// <summary>The hints, by name (<c>desktop-entry</c>, <c>urgency</c>, <c>sound-name</c>, <c>suppress-sound</c>...).</summary>
    public IReadOnlyList<KeyValuePair<string, DBusValue>> Hints { get; init; } = [];

    /// <summary>How long it shows, in milliseconds: -1 for as long as the server likes, 0 until the user dismisses it.</summary>
    public int ExpireTimeout { get; init; } = -1;
}

/// <summary>Why the server closed a notification (<c>NotificationClosed</c>'s <c>reason</c>).</summary>
internal enum FreedesktopCloseReason : uint
{
    Expired = 1,
    Dismissed = 2,
    Closed = 3,
    Undefined = 4,
}

/// <summary>
/// A client of the desktop's notification server, <c>org.freedesktop.Notifications</c> (the Desktop Notifications
/// Specification, 1.2): posting, replacing and closing notifications, the server's capabilities, and its signals of a
/// notification's action invoked (<c>ActionInvoked</c>), the activation token it hands on with it
/// (<c>ActivationToken</c>), and a notification closed (<c>NotificationClosed</c>).
/// </summary>
/// <remarks>
/// The server's signals go to every client on the bus: the ids are the server's, one count for all clients, so a
/// client keeps the ids it was given and ignores the rest. Signals are delivered on the connection's context.
/// </remarks>
internal sealed class FreedesktopNotifications : IDisposable
{
    public const string ServerName = "org.freedesktop.Notifications";
    public const string ServerPath = "/org/freedesktop/Notifications";
    public const string ServerInterface = "org.freedesktop.Notifications";

    private readonly DBusConnection _connection;
    private readonly List<IDisposable> _subscriptions = [];

    private FreedesktopNotifications(DBusConnection connection) => _connection = connection;

    /// <summary>What the server can do (<c>actions</c>, <c>body</c>, <c>body-markup</c>, <c>sound</c>...), as it said when opened.</summary>
    public IReadOnlySet<string> Capabilities { get; private set; } = new HashSet<string>();

    /// <summary>An action of a notification was invoked: the notification's id and the action's key.</summary>
    public event Action<uint, string>? ActionInvoked;

    /// <summary>The server handed on an activation token (xdg-activation) for the action about to be invoked: the notification's id and the token.</summary>
    public event Action<uint, string>? ActivationToken;

    /// <summary>
    /// The user answered in a notification's field (KDE Plasma's <c>NotificationReplied</c>, of a server with
    /// <see cref="HasInlineReply"/>): the notification's id and what they typed.
    /// </summary>
    public event Action<uint, string>? Replied;

    /// <summary>A notification was closed: its id, and why.</summary>
    public event Action<uint, FreedesktopCloseReason>? Closed;

    /// <summary>
    /// Subscribes to the server's signals and reads its capabilities. Fails with <see cref="DBusException"/>: the
    /// server's absence (<see cref="DBusErrors.ServiceUnknown"/>) among them.
    /// </summary>
    public static async Task<FreedesktopNotifications> OpenAsync(DBusConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var client = new FreedesktopNotifications(connection);
        try
        {
            client._subscriptions.Add(await connection.AddMatchAsync(Rule("ActionInvoked"), client.OnActionInvoked, cancellationToken).ConfigureAwait(false));
            client._subscriptions.Add(await connection.AddMatchAsync(Rule("ActivationToken"), client.OnActivationToken, cancellationToken).ConfigureAwait(false));
            client._subscriptions.Add(await connection.AddMatchAsync(Rule("NotificationClosed"), client.OnClosed, cancellationToken).ConfigureAwait(false));
            client._subscriptions.Add(await connection.AddMatchAsync(Rule("NotificationReplied"), client.OnReplied, cancellationToken).ConfigureAwait(false));
            var call = DBusMessageWriter.MethodCall(ServerName, ServerPath, ServerInterface, "GetCapabilities");
            client.Capabilities = await connection.CallAsync(call, static reply =>
            {
                reply.ExpectSignature("as");
                var reader = reply.GetReader();
                var capabilities = new HashSet<string>(StringComparer.Ordinal);
                var end = reader.BeginArray(DBusType.String);
                while (reader.HasNext(end)) capabilities.Add(reader.ReadString());
                return (IReadOnlySet<string>)capabilities;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            client.Dispose();
            throw;
        }
        return client;
    }

    /// <summary>Whether the server shows buttons for a notification's actions.</summary>
    public bool HasActions => Capabilities.Contains("actions");

    /// <summary>The key of the action that is a field to answer in, where <see cref="HasInlineReply"/>.</summary>
    public const string InlineReplyKey = "inline-reply";

    /// <summary>Whether the server shows the action <see cref="InlineReplyKey"/> as a field to answer in and tells what was typed (<see cref="Replied"/>).</summary>
    public bool HasInlineReply => Capabilities.Contains("inline-reply");

    /// <summary>Whether the server reads a body as markup, so plain text must be escaped.</summary>
    public bool HasBodyMarkup => Capabilities.Contains("body-markup");

    /// <summary>Posts <paramref name="notification"/>; completes with the id the server gave it.</summary>
    public Task<uint> NotifyAsync(FreedesktopNotification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        var call = DBusMessageWriter.MethodCall(ServerName, ServerPath, ServerInterface, "Notify", "susssasa{sv}i");
        try
        {
            call.WriteString(notification.AppName);
            call.WriteUInt32(notification.ReplacesId);
            call.WriteString(notification.Icon);
            call.WriteString(notification.Summary);
            call.WriteString(HasBodyMarkup ? EscapeMarkup(notification.Body) : notification.Body);
            call.BeginArray();
            foreach (var (key, label) in notification.Actions)
            {
                call.WriteString(key);
                call.WriteString(label);
            }
            call.EndArray();
            call.BeginArray();
            foreach (var (name, value) in notification.Hints)
            {
                call.BeginDictEntry();
                call.WriteString(name);
                call.WriteVariant(value);
                call.EndDictEntry();
            }
            call.EndArray();
            call.WriteInt32(notification.ExpireTimeout);
        }
        catch
        {
            call.Dispose();
            throw;
        }
        return _connection.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("u");
            return reply.GetReader().ReadUInt32();
        }, cancellationToken);
    }

    /// <summary>Closes the notification <paramref name="id"/>, shown or not (the server ignores one it doesn't have, or says so).</summary>
    public Task CloseAsync(uint id, CancellationToken cancellationToken = default)
    {
        var call = DBusMessageWriter.MethodCall(ServerName, ServerPath, ServerInterface, "CloseNotification", "u");
        call.WriteUInt32(id);
        return _connection.CallAsync(call, cancellationToken);
    }

    /// <summary>
    /// <paramref name="text"/> as the specification's body markup (a subset of XML): <c>&amp;</c>, <c>&lt;</c> and
    /// <c>&gt;</c> written as entities, so that the text shows as written. Quotes stay as they are: the specification
    /// names only those three, and servers that parse markup more simply show other entities as written.
    /// </summary>
    public static string EscapeMarkup(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.AsSpan().IndexOfAny("&<>") < 0) return text;
        return text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);
    }

    public void Dispose()
    {
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _subscriptions.Clear();
    }

    private static DBusMatchRule Rule(string member) => new() { Sender = ServerName, Path = ServerPath, Interface = ServerInterface, Member = member };

    private void OnActionInvoked(DBusMessage signal)
    {
        if (!signal.HasSignature("us")) return;
        var reader = signal.GetReader();
        var id = reader.ReadUInt32();
        ActionInvoked?.Invoke(id, reader.ReadString());
    }

    private void OnActivationToken(DBusMessage signal)
    {
        if (!signal.HasSignature("us")) return;
        var reader = signal.GetReader();
        var id = reader.ReadUInt32();
        ActivationToken?.Invoke(id, reader.ReadString());
    }

    private void OnReplied(DBusMessage signal)
    {
        if (!signal.HasSignature("us")) return;
        var reader = signal.GetReader();
        var id = reader.ReadUInt32();
        Replied?.Invoke(id, reader.ReadString());
    }

    private void OnClosed(DBusMessage signal)
    {
        if (!signal.HasSignature("uu")) return;
        var reader = signal.GetReader();
        var id = reader.ReadUInt32();
        var reason = reader.ReadUInt32();
        Closed?.Invoke(id, reason is >= 1 and <= 4 ? (FreedesktopCloseReason)reason : FreedesktopCloseReason.Undefined);
    }
}
