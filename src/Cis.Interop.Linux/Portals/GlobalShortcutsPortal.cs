namespace Cis.Interop.Linux;

/// <summary>
/// The XDG desktop portal's <c>org.freedesktop.portal.GlobalShortcuts</c>: shortcuts an app hears pressed whichever
/// app is in front, which the desktop binds to keys (asking the user, who may change them) in a session of the app's.
/// </summary>
/// <remarks>
/// <para>
/// Each session binds its shortcuts once (<see cref="Session.BindAsync"/>); the portal then signals
/// <c>Activated</c> on its own object, with the session and shortcut, for each press, which reaches
/// <see cref="Session.Activated"/> on the connection's delivery context. A session ends when disposed (the portal's
/// <c>Session.Close</c>), or when the portal closes it (<see cref="Session.Closed"/>).
/// </para>
/// <para>
/// The portal answers a method with a request object and the result later, in that object's <c>Response</c> signal,
/// which <see cref="PortalRequest"/> follows: a request the user dismissed, or one that ends as the portal leaves the
/// bus or the connection closes, fails with <see cref="DBusErrors.Failed"/>.
/// </para>
/// <para>
/// The portal knows an app that isn't sandboxed by the id it registers for its connection
/// (<c>org.freedesktop.host.portal.Registry.Register</c>, before any other call on it; portals that have no registry
/// tell apps apart by their desktop entry, systemd unit or nothing), which is why the portal is used on a connection of
/// its own.
/// </para>
/// </remarks>
internal sealed class GlobalShortcutsPortal : IDisposable
{
    public const string SessionInterface = "org.freedesktop.portal.Session";
    public const string RegistryInterface = "org.freedesktop.host.portal.Registry";

    private readonly DBusConnection _connection;
    private readonly Dictionary<string, Session> _sessions = [];
    private IDisposable? _activations;
    private bool _disposed;

    private GlobalShortcutsPortal(DBusConnection connection, uint version)
    {
        _connection = connection;
        Version = version;
    }

    /// <summary>The interface's version, as the portal says.</summary>
    public uint Version { get; }

    /// <summary>
    /// Registers <paramref name="appId"/> for <paramref name="connection"/> where the portal keeps a registry, and opens
    /// the interface; null when the portal has no GlobalShortcuts (its <c>version</c> can't be read). Fails with other
    /// <see cref="DBusException"/>s.
    /// </summary>
    public static async Task<GlobalShortcutsPortal?> OpenAsync(DBusConnection connection, string? appId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!string.IsNullOrEmpty(appId))
        {
            var register = DBusMessageWriter.MethodCall(PortalRequest.PortalName, PortalRequest.PortalPath, RegistryInterface, "Register", "sa{sv}");
            register.WriteString(appId);
            register.BeginArray();
            register.EndArray();
            try
            {
                await connection.CallAsync(register, cancellationToken).ConfigureAwait(false);
            }
            catch (DBusException exception) when (PortalRequest.IsAbsence(exception) || exception.ErrorName is DBusErrors.AccessDenied or DBusErrors.InvalidArgs or DBusErrors.Failed)
            {
                // A portal before the registry, or one that knows the app already: it tells the app by other means.
            }
        }
        if (await PortalRequest.ReadVersionAsync(connection, PortalInterfaces.GlobalShortcuts, cancellationToken).ConfigureAwait(false) is not { } version) return null;
        var portal = new GlobalShortcutsPortal(connection, version);
        try
        {
            var rule = new DBusMatchRule { Sender = PortalRequest.PortalName, Path = PortalRequest.PortalPath, Interface = PortalInterfaces.GlobalShortcuts, Member = "Activated" };
            portal._activations = await connection.AddMatchAsync(rule, portal.OnActivated, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            portal.Dispose();
            throw;
        }
        return portal;
    }

    /// <summary>Creates a session to bind shortcuts in.</summary>
    /// <exception cref="DBusException">The portal refused, or the user dismissed it (<see cref="DBusErrors.Failed"/>).</exception>
    public async Task<Session> CreateSessionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var sessionToken = PortalRequest.NewToken();
        var response = await RequestAsync("CreateSession", "a{sv}", null, [KeyValuePair.Create("session_handle_token", DBusValue.String(sessionToken))], cancellationToken).ConfigureAwait(false);
        // The portal names the session's object; one that doesn't makes it as it makes a request's.
        var handle = response.Results.TryGetValue("session_handle", out var value) && value.WithoutVariants() is { Type: DBusType.String or DBusType.ObjectPath } named
            ? named.AsString()
            : PortalRequest.SessionPath(_connection.UniqueName!, sessionToken);
        var session = new Session(this, handle);
        try
        {
            var rule = new DBusMatchRule { Sender = PortalRequest.PortalName, Path = handle, Interface = SessionInterface, Member = "Closed" };
            session.ClosedSubscription = await _connection.AddMatchAsync(rule, _ => session.OnClosed(), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            session.Dispose();
            throw;
        }
        lock (_sessions) _sessions[handle] = session;
        return session;
    }

    private void OnActivated(DBusMessage signal)
    {
        if (!signal.HasSignature("osta{sv}")) return;
        var reader = signal.GetReader();
        var handle = reader.ReadObjectPath();
        var id = reader.ReadString();
        _ = reader.ReadUInt64();
        var options = reader.ReadValue("a{sv}");
        string? token = null;
        if (options.TryGetValue("activation_token", out var value) && value.AsVariant().WithoutVariants() is { Type: DBusType.String } text) token = text.AsString();
        Session? session;
        lock (_sessions) _sessions.TryGetValue(handle, out session);
        session?.OnActivated(id, token);
    }

    /// <summary>
    /// Calls <paramref name="method"/> of the interface (<see cref="PortalRequest.StartAsync"/>), whose arguments
    /// before the options <paramref name="writeArguments"/> writes, and waits for the request's response, which it
    /// returns when it is success.
    /// </summary>
    /// <exception cref="DBusException">The portal refused the call, or the request didn't succeed (<see cref="DBusErrors.Failed"/>).</exception>
    private async Task<PortalResponse> RequestAsync(string method, string signature, Action<DBusMessageWriter>? writeArguments,
        IEnumerable<KeyValuePair<string, DBusValue>> options, CancellationToken cancellationToken)
    {
        using var request = await PortalRequest.StartAsync(_connection, PortalInterfaces.GlobalShortcuts, method, signature, writeArguments, options, cancellationToken).ConfigureAwait(false);
        var response = await request.Response.WaitAsync(cancellationToken).ConfigureAwait(false);
        return response.Code switch
        {
            PortalResponseCode.Success => response,
            PortalResponseCode.Cancelled => throw new DBusException(DBusErrors.Failed, $"The user dismissed the portal's {method}."),
            _ => throw new DBusException(DBusErrors.Failed, $"The portal's {method} ended without succeeding."),
        };
    }

    private static void WriteOption(DBusMessageWriter writer, string name, DBusValue value)
    {
        writer.BeginDictEntry();
        writer.WriteString(name);
        writer.WriteVariant(value);
        writer.EndDictEntry();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _activations?.Dispose();
        Session[] sessions;
        lock (_sessions) sessions = [.. _sessions.Values];
        foreach (var session in sessions) session.Dispose();
    }

    /// <summary>A session of the app's, in which it binds shortcuts once and hears them pressed.</summary>
    internal sealed class Session : IDisposable
    {
        private readonly GlobalShortcutsPortal _portal;
        private bool _closed;

        internal Session(GlobalShortcutsPortal portal, string handle)
        {
            _portal = portal;
            Handle = handle;
        }

        /// <summary>The session's object path.</summary>
        public string Handle { get; }

        /// <summary>Raised, on the delivery context, when a shortcut of the session is pressed: its id, and the activation token the portal gave with it, if any.</summary>
        public event Action<string, string?>? Activated;

        /// <summary>Raised, on the delivery context, when the portal closed the session.</summary>
        public event Action? Closed;

        internal IDisposable? ClosedSubscription { get; set; }

        /// <summary>
        /// Binds the shortcut <paramref name="id"/>, described as <paramref name="description"/>, preferably to
        /// <paramref name="trigger"/> (in the XDG shortcuts format: <c>CTRL+ALT+a</c>); returns the trigger as the
        /// desktop describes the one it bound (empty when it says none).
        /// </summary>
        /// <exception cref="DBusException">The portal refused, or the user dismissed it.</exception>
        public async Task<string> BindAsync(string id, string description, string trigger, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            var response = await _portal.RequestAsync("BindShortcuts", "oa(sa{sv})sa{sv}", call =>
            {
                call.WriteObjectPath(Handle);
                call.BeginArray();
                call.BeginStruct();
                call.WriteString(id);
                call.BeginArray();
                WriteOption(call, "description", DBusValue.String(description));
                WriteOption(call, "preferred_trigger", DBusValue.String(trigger));
                call.EndArray();
                call.EndStruct();
                call.EndArray();
                call.WriteString("");
            }, [], cancellationToken).ConfigureAwait(false);
            if (!response.Results.TryGetValue("shortcuts", out var shortcuts)) return "";
            var bound = shortcuts.WithoutVariants();
            for (var i = 0; i < bound.Count; i++)
            {
                if (bound[i][0].AsString() != id) continue;
                var properties = bound[i][1];
                return properties.TryGetValue("trigger_description", out var text) && text.AsVariant().WithoutVariants() is { Type: DBusType.String } described
                    ? described.AsString()
                    : "";
            }
            return "";
        }

        internal void OnActivated(string id, string? token)
        {
            if (!_closed) Activated?.Invoke(id, token);
        }

        internal void OnClosed()
        {
            if (_closed) return;
            Forget();
            Closed?.Invoke();
        }

        /// <summary>Closes the session: its shortcuts are no longer the app's.</summary>
        public void Dispose()
        {
            if (_closed) return;
            Forget();
            var close = DBusMessageWriter.MethodCall(PortalRequest.PortalName, Handle, SessionInterface, "Close");
            _portal._connection.TrySend(close);
        }

        private void Forget()
        {
            _closed = true;
            ClosedSubscription?.Dispose();
            lock (_portal._sessions) _portal._sessions.Remove(Handle);
        }
    }
}
