using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux;

/// <summary>What a screen cast may show (the portal's <c>types</c>, <c>AvailableSourceTypes</c>, a stream's <c>source_type</c>).</summary>
[Flags]
internal enum ScreenCastSources : uint
{
    None = 0,

    /// <summary>A monitor: everything it shows.</summary>
    Monitor = 1,

    /// <summary>One window.</summary>
    Window = 2,

    /// <summary>A virtual monitor the compositor makes for the cast (an extended desktop).</summary>
    Virtual = 4,
}

/// <summary>How a screen cast shows the pointer (the portal's <c>cursor_mode</c>, <c>AvailableCursorModes</c>).</summary>
[Flags]
internal enum ScreenCastCursorModes : uint
{
    None = 0,

    /// <summary>The pointer isn't in the pictures.</summary>
    Hidden = 1,

    /// <summary>The pointer is drawn into the pictures.</summary>
    Embedded = 2,

    /// <summary>The pointer comes beside the pictures, as PipeWire metadata.</summary>
    Metadata = 4,
}

/// <summary>
/// A stream of a screen cast (one of <c>Start</c>'s <c>streams</c>): the PipeWire node that gives its pictures, and
/// what the portal says of it.
/// </summary>
/// <param name="NodeId">The PipeWire node (its id) on the remote <see cref="ScreenCastSession.OpenPipeWireRemoteAsync"/> opens.</param>
/// <param name="SourceType">What it shows; <see cref="ScreenCastSources.None"/> where the portal doesn't say (before version 3).</param>
/// <param name="Id">An id of the stream that holds across sessions the portal restores (version 4); null where it gives none.</param>
/// <param name="Position">Where it is on the desktop, in logical units (a monitor's); null where the portal doesn't say.</param>
/// <param name="Size">Its size in logical units; null where the portal doesn't say.</param>
/// <param name="MappingId">The id input devices map it by (version 5, a monitor's); null where it gives none.</param>
internal sealed record ScreenCastStream(uint NodeId, ScreenCastSources SourceType, string? Id, (int X, int Y)? Position, (int Width, int Height)? Size, string? MappingId);

/// <summary>
/// The XDG desktop portal's <c>org.freedesktop.portal.ScreenCast</c>: the way an app reaches what the screens show on
/// Wayland, where no client may read another's pictures. The app asks for a session; the portal's chooser (the
/// desktop's own dialog, or a setting in place of one) lets the user pick the monitors and windows to share, and the
/// session gives a stream of each as a PipeWire node, on a PipeWire connection of the session's own
/// (<c>OpenPipeWireRemote</c>) that shows only those nodes.
/// </summary>
/// <remarks>
/// <para>
/// A session is made in three requests: <c>CreateSession</c>, <c>SelectSources</c> (what may be chosen, whether more
/// than one, how the pointer shows) and <c>Start</c>, which shows the chooser and answers with the streams the user
/// chose. Each request's response comes as its object's <c>Response</c> signal (<see cref="PortalRequest"/>). The
/// session lives until the app closes it (<see cref="ScreenCastSession.Dispose"/>) or the portal does
/// (<see cref="ScreenCastSession.Closed"/>): the user stopped sharing from the desktop's own controls, or what was
/// shared went away. While it lives the desktop shows that the screen is being shared.
/// </para>
/// <para>
/// The portal knows an app that isn't sandboxed by the id it registers for its connection (<see cref="HostRegistry"/>),
/// which names it in the chooser: the portal is used on a connection of its own, registered first.
/// </para>
/// </remarks>
internal sealed class ScreenCastPortal
{
    public const string SessionInterface = "org.freedesktop.portal.Session";

    private readonly DBusConnection _connection;

    private ScreenCastPortal(DBusConnection connection, uint version, ScreenCastSources sources, ScreenCastCursorModes cursorModes)
    {
        _connection = connection;
        Version = version;
        AvailableSources = sources;
        AvailableCursorModes = cursorModes;
    }

    /// <summary>The interface's version, as the portal says.</summary>
    public uint Version { get; }

    /// <summary>What the portal's backend can cast (<c>AvailableSourceTypes</c>).</summary>
    public ScreenCastSources AvailableSources { get; }

    /// <summary>How the backend can show the pointer (<c>AvailableCursorModes</c>, version 2); none before.</summary>
    public ScreenCastCursorModes AvailableCursorModes { get; }

    /// <summary>
    /// Registers <paramref name="appId"/> for <paramref name="connection"/> where the portal keeps a registry, and reads
    /// the interface's properties; null when the portal has no ScreenCast. Fails with other <see cref="DBusException"/>s.
    /// </summary>
    public static async Task<ScreenCastPortal?> OpenAsync(DBusConnection connection, string? appId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await HostRegistry.RegisterAsync(connection, appId, cancellationToken).ConfigureAwait(false);
        var call = DBusMessageWriter.MethodCall(PortalRequest.PortalName, PortalRequest.PortalPath, DBusConnection.PropertiesInterface, "GetAll", "s");
        call.WriteString(PortalInterfaces.ScreenCast);
        DBusValue properties;
        try
        {
            properties = await connection.CallAsync(call, static reply =>
            {
                reply.ExpectSignature("a{sv}");
                return reply.GetReader().ReadValue("a{sv}");
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DBusException exception) when (exception.IsAbsence || exception.ErrorName is DBusErrors.InvalidArgs)
        {
            // xdg-desktop-portal answers InvalidArgs for an interface it doesn't have.
            return null;
        }
        // A portal that answers without the interface's version hasn't it.
        if (UInt32(properties, "version") is not { } version) return null;
        return new ScreenCastPortal(connection, version,
            (ScreenCastSources)(UInt32(properties, "AvailableSourceTypes") ?? (uint)ScreenCastSources.Monitor),
            (ScreenCastCursorModes)(UInt32(properties, "AvailableCursorModes") ?? 0));
    }

    /// <summary>
    /// Makes a session that casts what the user chooses of <paramref name="sources"/> (more than one if
    /// <paramref name="multiple"/>), the pointer shown as <paramref name="cursorMode"/> (one of
    /// <see cref="AvailableCursorModes"/>, or none to leave it to the backend), and starts it, which shows the chooser
    /// over <paramref name="parentWindow"/> (the portal's handle of the app's window, or empty); completes with the
    /// session and its streams once the user chose, or null when the user cancelled the chooser. Cancelling
    /// <paramref name="cancellationToken"/> closes the chooser and the session.
    /// </summary>
    /// <exception cref="DBusException">The portal refused a call, or a request ended without the user's answer (the portal failed).</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<ScreenCastSession?> StartAsync(ScreenCastSources sources, bool multiple, ScreenCastCursorModes cursorMode, string parentWindow,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parentWindow);
        var sessionToken = PortalRequest.NewToken();
        var created = await RequestAsync("CreateSession", "a{sv}", null,
            [KeyValuePair.Create("session_handle_token", DBusValue.String(sessionToken))], cancellationToken).ConfigureAwait(false);
        if (created is null) return null;
        // The portal names the session's object; one that doesn't makes it as it makes a request's.
        var handle = created.Results.TryGetValue("session_handle", out var value) && value.WithoutVariants() is { Type: DBusType.String or DBusType.ObjectPath } named
            ? named.AsString()
            : PortalRequest.SessionPath(_connection.UniqueName!, sessionToken);
        var session = new ScreenCastSession(_connection, handle);
        try
        {
            // Followed before the user is asked anything: the portal may close it while the chooser shows.
            var rule = new DBusMatchRule { Sender = PortalRequest.PortalName, Path = handle, Interface = SessionInterface, Member = "Closed" };
            session.ClosedSubscription = await _connection.AddMatchAsync(rule, _ => session.OnClosed(), cancellationToken).ConfigureAwait(false);

            var options = new List<KeyValuePair<string, DBusValue>>
            {
                KeyValuePair.Create("types", DBusValue.UInt32((uint)sources)),
                KeyValuePair.Create("multiple", DBusValue.Boolean(multiple)),
            };
            if (cursorMode != ScreenCastCursorModes.None && Version >= 2) options.Add(KeyValuePair.Create("cursor_mode", DBusValue.UInt32((uint)cursorMode)));
            if (await RequestAsync("SelectSources", "oa{sv}", call => call.WriteObjectPath(handle), options, cancellationToken).ConfigureAwait(false) is null)
            {
                session.Dispose();
                return null;
            }
            var started = await RequestAsync("Start", "osa{sv}", call =>
            {
                call.WriteObjectPath(handle);
                call.WriteString(parentWindow);
            }, [], cancellationToken).ConfigureAwait(false);
            if (started is null)
            {
                session.Dispose();
                return null;
            }
            session.Streams = started.Results.TryGetValue("streams", out var streams) ? ReadStreams(streams.WithoutVariants()) : [];
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The streams of <c>Start</c>'s results (<c>a(ua{sv})</c>); those not of that type, or without a node, are left
    /// out.
    /// </summary>
    internal static IReadOnlyList<ScreenCastStream> ReadStreams(DBusValue streams)
    {
        if (streams.IsDefault || streams.Signature != "a(ua{sv})") return [];
        var read = new List<ScreenCastStream>(streams.Count);
        for (var i = 0; i < streams.Count; i++)
        {
            var stream = streams[i];
            var properties = stream[1];
            read.Add(new ScreenCastStream(
                stream[0].AsUInt32(),
                (ScreenCastSources)(UInt32(properties, "source_type") ?? 0),
                Text(properties, "id"),
                Pair(properties, "position"),
                Pair(properties, "size") is { } size && size.First > 0 && size.Second > 0 ? size : null,
                Text(properties, "mapping_id")));
        }
        return read;
    }

    /// <summary>
    /// Calls <paramref name="method"/> (<see cref="PortalRequest.StartAsync"/>) and waits for its response: the
    /// response when the user went through with it, null when they cancelled.
    /// </summary>
    /// <exception cref="DBusException">The portal refused the call, or the request ended otherwise (<see cref="DBusErrors.Failed"/>).</exception>
    private async Task<PortalResponse?> RequestAsync(string method, string signature, Action<DBusMessageWriter>? writeArguments,
        IEnumerable<KeyValuePair<string, DBusValue>> options, CancellationToken cancellationToken)
    {
        using var request = await PortalRequest.StartAsync(_connection, PortalInterfaces.ScreenCast, method, signature, writeArguments, options, cancellationToken).ConfigureAwait(false);
        PortalResponse response;
        try
        {
            response = await request.Response.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The chooser goes away with the request.
            request.Close();
            throw;
        }
        return response.Code switch
        {
            PortalResponseCode.Success => response,
            PortalResponseCode.Cancelled => null,
            _ => throw new DBusException(DBusErrors.Failed, $"The portal's ScreenCast.{method} ended without the user's answer."),
        };
    }

    private static uint? UInt32(DBusValue dictionary, string name) =>
        dictionary.TryGetValue(name, out var value) && value.WithoutVariants() is { Type: DBusType.UInt32 } number ? number.AsUInt32() : null;

    private static string? Text(DBusValue dictionary, string name) =>
        dictionary.TryGetValue(name, out var value) && value.WithoutVariants() is { Type: DBusType.String } text ? text.AsString() : null;

    private static (int First, int Second)? Pair(DBusValue dictionary, string name) =>
        dictionary.TryGetValue(name, out var value) && value.WithoutVariants() is { Signature: "(ii)" } pair ? (pair[0].AsInt32(), pair[1].AsInt32()) : null;
}

/// <summary>
/// A screen cast session of the app's (<see cref="ScreenCastPortal.StartAsync"/>): its streams, a PipeWire connection
/// that shows them, and its end.
/// </summary>
internal sealed class ScreenCastSession : IDisposable
{
    private readonly DBusConnection _connection;
    private int _closed;

    internal ScreenCastSession(DBusConnection connection, string handle)
    {
        _connection = connection;
        Handle = handle;
    }

    /// <summary>The session's object path.</summary>
    public string Handle { get; }

    /// <summary>The streams of what the user chose, in the portal's order.</summary>
    public IReadOnlyList<ScreenCastStream> Streams { get; internal set; } = [];

    /// <summary>Whether the session ended: the app closed it, or the portal did.</summary>
    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>
    /// Raised, on the connection's delivery context, when the portal closed the session: the user stopped sharing, or
    /// what was shared went away. Not when the app closes it.
    /// </summary>
    public event Action? Closed;

    internal IDisposable? ClosedSubscription { get; set; }

    /// <summary>
    /// A connection to PipeWire (a socket's descriptor, the caller's) on which the session's streams, and nothing else,
    /// can be read: a node of <see cref="Streams"/> is connected to by its id.
    /// </summary>
    /// <exception cref="DBusException">The portal refused: the session isn't started, or ended.</exception>
    public Task<SafeFileHandle> OpenPipeWireRemoteAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        var call = DBusMessageWriter.MethodCall(PortalRequest.PortalName, PortalRequest.PortalPath, PortalInterfaces.ScreenCast, "OpenPipeWireRemote", "oa{sv}");
        call.WriteObjectPath(Handle);
        call.BeginArray();
        call.EndArray();
        return _connection.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("h");
            return reply.GetReader().ReadUnixFd();
        }, cancellationToken);
    }

    internal void OnClosed()
    {
        if (!Forget()) return;
        Closed?.Invoke();
    }

    /// <summary>Closes the session (<c>org.freedesktop.portal.Session.Close</c>): its streams end. Any thread; again does nothing.</summary>
    public void Dispose()
    {
        if (!Forget()) return;
        // The reply says nothing the app needs; a portal gone by now needs no closing.
        _connection.TrySend(DBusMessageWriter.MethodCall(PortalRequest.PortalName, Handle, ScreenCastPortal.SessionInterface, "Close"));
    }

    private bool Forget()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return false;
        ClosedSubscription?.Dispose();
        return true;
    }
}
