using System.Security.Cryptography;
using System.Text;

namespace Cis.Interop.Linux;

/// <summary>How a portal request ended (the <c>response</c> of <c>org.freedesktop.portal.Request.Response</c>).</summary>
internal enum PortalResponseCode : uint
{
    /// <summary>The user went through with it; the results say what came of it.</summary>
    Success = 0,

    /// <summary>The user cancelled it, or the app closed the request (<see cref="PortalRequest.Close"/>).</summary>
    Cancelled = 1,

    /// <summary>It ended some other way: the portal or its backend failed, or went away before it answered.</summary>
    Ended = 2,
}

/// <summary>What a portal request ended with: how, and its results (empty unless it succeeded).</summary>
internal sealed class PortalResponse(PortalResponseCode code, IReadOnlyDictionary<string, DBusValue> results)
{
    private static readonly Dictionary<string, DBusValue> s_none = [];

    public PortalResponseCode Code { get; } = code;

    /// <summary>The results by name, each value taken out of its variant.</summary>
    public IReadOnlyDictionary<string, DBusValue> Results { get; } = results;

    /// <summary>A response with no results: as the portal ends a request it can't go on with, or as the app closes one.</summary>
    public static PortalResponse Of(PortalResponseCode code) => new(code, s_none);

    /// <summary>The result <paramref name="name"/>, if there is one of the type <paramref name="signature"/>.</summary>
    public bool TryGet(string name, string signature, out DBusValue value)
    {
        if (Results.TryGetValue(name, out value) && !value.IsDefault && value.Signature == signature) return true;
        value = default;
        return false;
    }
}

/// <summary>
/// A request made of the XDG desktop portal (<c>org.freedesktop.portal.Desktop</c>): a method that may ask the user
/// (choose a file, allow something) answers at once with a request object, and the answer comes later as that
/// object's <c>Response</c> signal. This makes the call, follows the request and gives its response.
/// </summary>
/// <remarks>
/// <para>
/// The portal's documentation names a race: the response may come before the reply that tells the request's path, so a
/// client that subscribes to it only then may miss it. The path is known before the call, though, made of the
/// caller's unique name and a token the caller chooses (<c>handle_token</c> among the call's options):
/// <c>/org/freedesktop/portal/desktop/request/SENDER/TOKEN</c>, the sender's name without its colon and with its dots
/// as underscores. So the subscription is made first, on that path, and the call after. Portals older than 0.9 made
/// up a path of their own; when the reply names another, the request is followed there too.
/// </para>
/// <para>
/// The request ends with its response, or as the app closes it (<see cref="Close"/>: the portal's dialog goes away
/// and the response is <see cref="PortalResponseCode.Cancelled"/>), or as the portal goes away from the bus or the
/// connection closes (<see cref="PortalResponseCode.Ended"/>), so that a response that will never come isn't waited
/// for. Responses are read on the connection's delivery context, as its signals are.
/// </para>
/// </remarks>
internal sealed class PortalRequest : IDisposable
{
    public const string PortalName = PortalSettings.PortalName;
    public const string PortalPath = PortalSettings.PortalPath;
    public const string RequestInterface = "org.freedesktop.portal.Request";

    /// <summary>What the names of the errors the portals define for themselves start with.</summary>
    public const string ErrorPrefix = "org.freedesktop.portal.Error.";

    /// <summary>Where the portal puts its requests' objects: under it, the sender's name, then the token.</summary>
    public const string RequestPathPrefix = "/org/freedesktop/portal/desktop/request/";

    /// <summary>Where the portal puts the sessions' objects that some interfaces make (GlobalShortcuts), as it puts requests'.</summary>
    public const string SessionPathPrefix = "/org/freedesktop/portal/desktop/session/";

    private static int s_tokens;

    private readonly DBusConnection _connection;
    private readonly TaskCompletionSource<PortalResponse> _response = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _lock = new();
    private readonly List<IDisposable> _subscriptions = [];
    private string? _handle;
    private bool _closed;

    private PortalRequest(DBusConnection connection, string token, string expectedPath)
    {
        _connection = connection;
        Token = token;
        ExpectedPath = expectedPath;
    }

    /// <summary>The token the request was made with (<c>handle_token</c>).</summary>
    public string Token { get; }

    /// <summary>The request's path as the sender and token make it.</summary>
    public string ExpectedPath { get; }

    /// <summary>The request object's path as the portal answered with it; null until the call is answered.</summary>
    public string? Handle
    {
        get
        {
            lock (_lock) return _handle;
        }
    }

    /// <summary>Completes with how the request ended (see the remarks); never faults.</summary>
    public Task<PortalResponse> Response => _response.Task;

    /// <summary>
    /// Calls <paramref name="method"/> of the portal's <paramref name="interface"/>: <paramref name="writeArguments"/>
    /// writes the arguments before the options (the last argument, <c>a{sv}</c>, as every portal method that makes a
    /// request has it), which are <paramref name="options"/> and the request's <c>handle_token</c>. Completes once the
    /// portal took the call, with the request to wait for the response of. Canceled, the request is closed as soon as
    /// the portal says which it is: what it shows the user goes away.
    /// </summary>
    /// <param name="signature">The method's arguments' signature, ending with <c>a{sv}</c>.</param>
    /// <exception cref="DBusException">The portal refused the call, or isn't there (<see cref="DBusException.IsAbsence"/>).</exception>
    /// <exception cref="InvalidOperationException">The connection isn't to a bus (it has no unique name to make the path of).</exception>
    public static async Task<PortalRequest> StartAsync(DBusConnection connection, string @interface, string method, string signature,
        Action<DBusMessageWriter>? writeArguments, IEnumerable<KeyValuePair<string, DBusValue>>? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!signature.EndsWith("a{sv}", StringComparison.Ordinal)) throw new ArgumentException("A portal request's options are its last argument.", nameof(signature));
        var sender = connection.UniqueName ?? throw new InvalidOperationException("A portal request goes over a bus connection, which has a unique name.");
        var token = NewToken();
        var request = new PortalRequest(connection, token, RequestPath(sender, token));
        try
        {
            connection.Disconnected += request.OnDisconnected;
            if (!connection.IsConnected) request.End(PortalResponseCode.Ended);
            // The portal leaving the bus ends what it would have answered.
            var owner = new DBusMatchRule { Sender = DBusConnection.BusName, Path = DBusConnection.BusPath, Interface = DBusConnection.BusInterface, Member = "NameOwnerChanged" };
            owner.Args[0] = PortalName;
            request.Keep(await connection.AddMatchAsync(owner, request.OnPortalOwnerChanged, cancellationToken).ConfigureAwait(false));
            await request.FollowAsync(request.ExpectedPath, cancellationToken).ConfigureAwait(false);

            var call = DBusMessageWriter.MethodCall(PortalName, PortalPath, @interface, method, signature);
            try
            {
                writeArguments?.Invoke(call);
                call.BeginArray();
                call.BeginDictEntry();
                call.WriteString("handle_token");
                call.WriteVariant(DBusValue.String(token));
                call.EndDictEntry();
                if (options is not null)
                {
                    foreach (var (name, value) in options)
                    {
                        call.BeginDictEntry();
                        call.WriteString(name);
                        call.WriteVariant(value);
                        call.EndDictEntry();
                    }
                }
                call.EndArray();
            }
            catch
            {
                call.Dispose();
                throw;
            }
            // Not canceled itself: once sent, the portal has the request, and the reply says how to close it.
            var answered = request.ReadHandleAsync(connection.CallAsync(call, static reply =>
            {
                reply.ExpectSignature("o");
                return reply.GetReader().ReadObjectPath();
            }, CancellationToken.None));
            // Nobody hears of a call that fails after the app gave the request up.
            _ = answered.ContinueWith(static failed => _ = failed.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            var handle = await answered.WaitAsync(cancellationToken).ConfigureAwait(false);
            // An older portal's own path: followed too. Its response may have come already, which nothing can tell.
            if (handle != request.ExpectedPath && !request.Response.IsCompleted) await request.FollowAsync(handle, cancellationToken).ConfigureAwait(false);
            return request;
        }
        catch (OperationCanceledException)
        {
            request.Close();
            request.Dispose();
            throw;
        }
        catch
        {
            request.Dispose();
            throw;
        }
    }

    // The request's path as the portal answers with it. Closed while the call was on its way, the portal hears that now.
    private async Task<string> ReadHandleAsync(Task<string> call)
    {
        var handle = await call.ConfigureAwait(false);
        bool closed;
        lock (_lock)
        {
            _handle = handle;
            closed = _closed;
        }
        if (closed) SendClose();
        return handle;
    }

    /// <summary>Waits for <see cref="Response"/>. Canceled, the request is closed: the portal takes its dialog away.</summary>
    public async Task<PortalResponse> WaitAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await Response.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Close();
            throw;
        }
    }

    /// <summary>
    /// Closes the request (<c>org.freedesktop.portal.Request.Close</c>): the portal takes its dialog away, and the
    /// response is <see cref="PortalResponseCode.Cancelled"/> unless it came first. Callable from any thread, more than
    /// once. A request that keeps something in effect (an inhibition) ends it this way.
    /// </summary>
    public void Close()
    {
        string? handle;
        lock (_lock)
        {
            if (_closed) return;
            _closed = true;
            handle = _handle;
        }
        if (handle is not null) SendClose();
        End(PortalResponseCode.Cancelled);
    }

    /// <summary>Stops following the request; its response, if it hasn't come, is <see cref="PortalResponseCode.Ended"/>. Doesn't close it.</summary>
    public void Dispose()
    {
        End(PortalResponseCode.Ended);
        Unsubscribe();
    }

    /// <summary>The path of the request <paramref name="sender"/> (a unique name, <c>:1.42</c>) makes with <paramref name="token"/>.</summary>
    public static string RequestPath(string sender, string token) => PathOf(RequestPathPrefix, sender, token);

    /// <summary>The path of the session <paramref name="sender"/> makes with <paramref name="token"/> (its <c>session_handle_token</c>).</summary>
    public static string SessionPath(string sender, string token) => PathOf(SessionPathPrefix, sender, token);

    private static string PathOf(string prefix, string sender, string token)
    {
        ArgumentException.ThrowIfNullOrEmpty(sender);
        ArgumentException.ThrowIfNullOrEmpty(token);
        var name = sender.StartsWith(':') ? sender[1..] : sender;
        return prefix + name.Replace('.', '_') + "/" + token;
    }

    /// <summary>
    /// A token no other request of this process uses: <c>cis</c>, a count, and random letters, so that two runs of the
    /// app sharing a connection's name (they never do, but a portal might reuse paths) can't meet. Only the characters
    /// an object path's element may have.
    /// </summary>
    public static string NewToken()
    {
        Span<byte> random = stackalloc byte[6];
        RandomNumberGenerator.Fill(random);
        var text = new StringBuilder("cis", 24);
        text.Append(Interlocked.Increment(ref s_tokens));
        text.Append('_');
        foreach (var b in random) text.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        return text.ToString();
    }

    /// <summary>
    /// The version of the portal's <paramref name="interface"/> (its <c>version</c> property); null when the portal, or
    /// that interface of it, isn't there. Fails with other <see cref="DBusException"/>s.
    /// </summary>
    public static async Task<uint?> ReadVersionAsync(DBusConnection connection, string @interface, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var call = DBusMessageWriter.MethodCall(PortalName, PortalPath, DBusConnection.PropertiesInterface, "Get", "ss");
        call.WriteString(@interface);
        call.WriteString("version");
        try
        {
            return await connection.CallAsync(call, static reply =>
            {
                reply.ExpectSignature("v");
                var value = reply.GetReader().ReadVariant();
                return value.Type == DBusType.UInt32 ? value.AsUInt32() : (uint?)0;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DBusException exception) when (exception.IsAbsence || exception.ErrorName is DBusErrors.InvalidArgs or DBusErrors.UnknownProperty)
        {
            // xdg-desktop-portal answers InvalidArgs for an interface it doesn't have.
            return null;
        }
    }

    /// <summary>Reads a response's <c>(u a{sv})</c>.</summary>
    internal static PortalResponse ReadResponse(DBusMessage signal)
    {
        var reader = signal.GetReader();
        var code = reader.ReadUInt32();
        var results = new Dictionary<string, DBusValue>(StringComparer.Ordinal);
        var end = reader.BeginArray(DBusType.DictEntry);
        while (reader.HasNext(end))
        {
            reader.BeginDictEntry();
            var name = reader.ReadString();
            results[name] = reader.ReadVariant();
        }
        // Codes the specification doesn't name are some other ending.
        return new PortalResponse(code <= 2 ? (PortalResponseCode)code : PortalResponseCode.Ended, results);
    }

    private async Task FollowAsync(string path, CancellationToken cancellationToken)
    {
        var rule = new DBusMatchRule { Sender = PortalName, Path = path, Interface = RequestInterface, Member = "Response" };
        Keep(await _connection.AddMatchAsync(rule, OnResponse, cancellationToken).ConfigureAwait(false));
    }

    private void Keep(IDisposable subscription)
    {
        bool done;
        lock (_lock)
        {
            done = _response.Task.IsCompleted;
            if (!done) _subscriptions.Add(subscription);
        }
        if (done) subscription.Dispose();
    }

    private void OnResponse(DBusMessage signal)
    {
        // A response that isn't of the type the specification gives ended the request all the same.
        var response = signal.HasSignature("ua{sv}") ? ReadResponse(signal) : PortalResponse.Of(PortalResponseCode.Ended);
        if (_response.TrySetResult(response)) Unsubscribe();
    }

    private void OnPortalOwnerChanged(DBusMessage signal)
    {
        if (!signal.HasSignature("sss")) return;
        var reader = signal.GetReader();
        _ = reader.ReadString();
        var oldOwner = reader.ReadString();
        // The portal that had the request left the bus. One the call itself started (the name had no owner before) is
        // the one that answers.
        if (oldOwner.Length > 0) End(PortalResponseCode.Ended);
    }

    private void OnDisconnected(DBusException exception) => End(PortalResponseCode.Ended);

    private void End(PortalResponseCode code)
    {
        if (_response.TrySetResult(PortalResponse.Of(code))) Unsubscribe();
    }

    private void Unsubscribe()
    {
        IDisposable[] subscriptions;
        lock (_lock)
        {
            subscriptions = [.. _subscriptions];
            _subscriptions.Clear();
        }
        _connection.Disconnected -= OnDisconnected;
        foreach (var subscription in subscriptions) subscription.Dispose();
    }

    private void SendClose()
    {
        string? handle;
        lock (_lock) handle = _handle;
        if (handle is null) return;
        // The reply says nothing the app needs; a portal gone by now needs no closing.
        _connection.TrySend(DBusMessageWriter.MethodCall(PortalName, handle, RequestInterface, "Close"));
    }
}
