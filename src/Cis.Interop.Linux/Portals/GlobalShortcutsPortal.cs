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
/// The portal answers a method with a request object and the result later, in that object's <c>Response</c> signal;
/// the signal is subscribed before the call (at the request path the portal will use, from the handle token given), so
/// a quick answer isn't missed.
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
    public const string InterfaceName = "org.freedesktop.portal.GlobalShortcuts";
    public const string RequestInterface = "org.freedesktop.portal.Request";
    public const string SessionInterface = "org.freedesktop.portal.Session";
    public const string RegistryInterface = "org.freedesktop.host.portal.Registry";

    /// <summary>The portal's answer for a request the user dismissed.</summary>
    public const uint ResponseCancelled = 1;

    private readonly DBusConnection _connection;
    private readonly Dictionary<string, Session> _sessions = [];
    private IDisposable? _activations;
    private int _tokens;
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
            var register = DBusMessageWriter.MethodCall(PortalSettings.PortalName, PortalSettings.PortalPath, RegistryInterface, "Register", "sa{sv}");
            register.WriteString(appId);
            register.BeginArray();
            register.EndArray();
            try
            {
                await connection.CallAsync(register, cancellationToken).ConfigureAwait(false);
            }
            catch (DBusException exception) when (IsAbsence(exception) || exception.ErrorName is DBusErrors.AccessDenied or DBusErrors.InvalidArgs or DBusErrors.Failed)
            {
                // A portal before the registry, or one that knows the app already: it tells the app by other means.
            }
        }
        uint version;
        try
        {
            var get = DBusMessageWriter.MethodCall(PortalSettings.PortalName, PortalSettings.PortalPath, "org.freedesktop.DBus.Properties", "Get", "ss");
            get.WriteString(InterfaceName);
            get.WriteString("version");
            version = await connection.CallAsync(get, static reply =>
            {
                reply.ExpectSignature("v");
                var reader = reply.GetReader();
                return reader.ReadVariant().WithoutVariants().AsUInt32();
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DBusException exception) when (IsAbsence(exception) || exception.ErrorName is DBusErrors.InvalidArgs or DBusErrors.UnknownProperty)
        {
            return null;
        }
        catch (InvalidCastException)
        {
            // The version isn't a number: not the interface this speaks.
            return null;
        }
        var portal = new GlobalShortcutsPortal(connection, version);
        try
        {
            var rule = new DBusMatchRule { Sender = PortalSettings.PortalName, Path = PortalSettings.PortalPath, Interface = InterfaceName, Member = "Activated" };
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
        var sessionToken = NextToken();
        var results = await RequestAsync("CreateSession", "a{sv}", (call, handleToken) =>
        {
            call.BeginArray();
            WriteOption(call, "handle_token", DBusValue.String(handleToken));
            WriteOption(call, "session_handle_token", DBusValue.String(sessionToken));
            call.EndArray();
        }, cancellationToken).ConfigureAwait(false);
        var handle = results.TryGetValue("session_handle", out var value) ? value.AsVariant().WithoutVariants().AsString() : PathOf("session", sessionToken);
        var session = new Session(this, handle);
        try
        {
            var rule = new DBusMatchRule { Sender = PortalSettings.PortalName, Path = handle, Interface = SessionInterface, Member = "Closed" };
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
    /// Calls <paramref name="method"/> of the interface, whose arguments <paramref name="write"/> writes (given the
    /// handle token to put in its options), and waits for the request's response; its results when the response is
    /// success.
    /// </summary>
    private async Task<DBusValue> RequestAsync(string method, string signature, Action<DBusMessageWriter, string> write, CancellationToken cancellationToken)
    {
        var handleToken = NextToken();
        var expected = PathOf("request", handleToken);
        var response = new TaskCompletionSource<(uint Code, DBusValue Results)>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnResponse(DBusMessage signal)
        {
            if (!signal.HasSignature("ua{sv}")) return;
            var reader = signal.GetReader();
            var code = reader.ReadUInt32();
            response.TrySetResult((code, reader.ReadValue("a{sv}")));
        }
        using var subscription = await _connection.AddMatchAsync(ResponseRule(expected), OnResponse, cancellationToken).ConfigureAwait(false);
        var call = DBusMessageWriter.MethodCall(PortalSettings.PortalName, PortalSettings.PortalPath, InterfaceName, method, signature);
        write(call, handleToken);
        var handle = await _connection.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("o");
            var reader = reply.GetReader();
            return reader.ReadObjectPath();
        }, cancellationToken).ConfigureAwait(false);
        // A portal older than handle tokens answers at a path of its own choosing.
        using var other = handle == expected ? null
            : await _connection.AddMatchAsync(ResponseRule(handle), OnResponse, cancellationToken).ConfigureAwait(false);
        using var cancel = cancellationToken.Register(() => response.TrySetCanceled(cancellationToken));
        var (code, results) = await response.Task.ConfigureAwait(false);
        if (code == 0) return results;
        throw new DBusException(DBusErrors.Failed, code == ResponseCancelled ? $"The user dismissed the portal's {method}." : $"The portal's {method} ended with response {code}.");
    }

    private static DBusMatchRule ResponseRule(string path) =>
        new() { Sender = PortalSettings.PortalName, Path = path, Interface = RequestInterface, Member = "Response" };

    private string NextToken() => "cis" + Interlocked.Increment(ref _tokens).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The path the portal gives a request or session of this connection's with <paramref name="token"/>.</summary>
    private string PathOf(string kind, string token)
    {
        var sender = (_connection.UniqueName ?? "").TrimStart(':').Replace('.', '_');
        return $"{PortalSettings.PortalPath}/{kind}/{sender}/{token}";
    }

    private static void WriteOption(DBusMessageWriter writer, string name, DBusValue value)
    {
        writer.BeginDictEntry();
        writer.WriteString(name);
        writer.WriteVariant(value);
        writer.EndDictEntry();
    }

    private static bool IsAbsence(DBusException exception) => exception.ErrorName is DBusErrors.ServiceUnknown or DBusErrors.NameHasNoOwner
        or DBusErrors.UnknownObject or DBusErrors.UnknownInterface or DBusErrors.UnknownMethod;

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
            var results = await _portal.RequestAsync("BindShortcuts", "oa(sa{sv})sa{sv}", (call, handleToken) =>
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
                call.BeginArray();
                WriteOption(call, "handle_token", DBusValue.String(handleToken));
                call.EndArray();
            }, cancellationToken).ConfigureAwait(false);
            if (!results.TryGetValue("shortcuts", out var shortcuts)) return "";
            var bound = shortcuts.AsVariant().WithoutVariants();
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
            var close = DBusMessageWriter.MethodCall(PortalSettings.PortalName, Handle, SessionInterface, "Close");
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
