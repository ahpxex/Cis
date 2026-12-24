using System.Threading.Channels;

namespace Cis.Interop.Linux.Tests;

/// <summary>
/// A stand-in for xdg-desktop-portal on a private bus: it owns <c>org.freedesktop.portal.Desktop</c>, exports the
/// interfaces it is given at the portal's path with their <c>version</c> properties, records each call (its arguments,
/// and the options of those that make a request), and answers requests as the test says, as the portal does: the
/// request's path from the caller's name and its <c>handle_token</c>, a <c>Response</c> signal on that path, and
/// <c>org.freedesktop.portal.Request.Close</c> on it, which the portal answers by taking the request away.
/// </summary>
/// <remarks>
/// Shared with the Linux backend's tests, which link the file.
/// </remarks>
internal sealed class FakeDesktopPortal : IDisposable
{
    public const string PortalName = "org.freedesktop.portal.Desktop";
    public const string PortalPath = "/org/freedesktop/portal/desktop";

    private readonly Channel<PortalCall> _calls = Channel.CreateUnbounded<PortalCall>();
    private readonly List<PortalCall> _all = [];
    private readonly List<IDisposable> _registrations = [];
    private readonly Dictionary<string, FakePortalInterface> _interfaces = [];

    private FakeDesktopPortal(DBusConnection connection) => Connection = connection;

    public DBusConnection Connection { get; }

    /// <summary>The paths of the requests closed, in order.</summary>
    public List<string> Closed { get; } = [];

    /// <summary>Every call so far, in order.</summary>
    public IReadOnlyList<PortalCall> Calls
    {
        get
        {
            lock (_all) return [.. _all];
        }
    }

    /// <summary>
    /// When set, answers each request as it is made, instead of the test answering it: a response code and results,
    /// or null to leave it unanswered.
    /// </summary>
    public Func<PortalCall, (uint Code, KeyValuePair<string, DBusValue>[] Results)?>? AutoRespond { get; set; }

    /// <summary>Whether requests are answered (by <see cref="AutoRespond"/>) before the call's reply, as the documented race has it.</summary>
    public bool RespondBeforeReply { get; set; }

    /// <summary>When set, given what sends the reply of each call that makes a request, to send it later than at once.</summary>
    public Action<PortalCall, Action>? HoldReply { get; set; }

    /// <summary>When set, the request path the portal answers with, as portals older than 0.9 made one up.</summary>
    public Func<PortalCall, string>? OwnPath { get; set; }

    /// <summary>When set, the error a call is answered with instead.</summary>
    public Func<PortalCall, DBusException?>? Fail { get; set; }

    public static async Task<FakeDesktopPortal> StartAsync(PrivateBus bus, params FakePortalInterface[] interfaces)
    {
        var portal = new FakeDesktopPortal(await bus.ConnectAsync().Within());
        var exported = new List<DBusInterface>();
        foreach (var definition in interfaces)
        {
            portal._interfaces[definition.Name] = definition;
            var info = new DBusInterfaceInfo(definition.Name,
                [.. definition.Methods.Select(m => new DBusMethodInfo(m.Name, SplitArgs(m.InSignature), SplitArgs(m.OutSignature)))],
                [], [new DBusPropertyInfo("version", "u"), .. definition.Properties.Select(p => new DBusPropertyInfo(p.Key, p.Value.Signature))]);
            var implementation = new TestInterface(info, call => portal.Handle(definition, call));
            implementation.Properties["version"] = DBusValue.UInt32(definition.Version);
            foreach (var (name, value) in definition.Properties) implementation.Properties[name] = value;
            exported.Add(implementation);
        }
        portal._registrations.Add(portal.Connection.RegisterObject(PortalPath, DBusObject.Of([.. exported])));
        var requests = new TestInterface(new DBusInterfaceInfo("org.freedesktop.portal.Request", [new DBusMethodInfo("Close")]), call =>
        {
            lock (portal.Closed) portal.Closed.Add(call.Path);
            call.ReplyEmpty();
            return true;
        });
        portal._registrations.Add(portal.Connection.RegisterObjectTree("/org/freedesktop/portal/desktop/request", DBusObject.Of(requests)));
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await portal.Connection.RequestNameAsync(PortalName).Within());
        return portal;
    }

    /// <summary>The next call made of the portal (any of its methods).</summary>
    public Task<PortalCall> NextCallAsync() => _calls.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().Within();

    /// <summary>Answers <paramref name="call"/>'s request with <paramref name="code"/> and <paramref name="results"/>.</summary>
    public void Respond(PortalCall call, uint code, params KeyValuePair<string, DBusValue>[] results)
    {
        var signal = DBusMessageWriter.Signal(call.RequestPath, "org.freedesktop.portal.Request", "Response", "ua{sv}", call.Sender);
        signal.WriteUInt32(code);
        signal.BeginArray();
        foreach (var (name, value) in results)
        {
            signal.BeginDictEntry();
            signal.WriteString(name);
            signal.WriteVariant(value);
            signal.EndDictEntry();
        }
        signal.EndArray();
        Connection.Send(signal);
    }

    /// <summary>Whether the request of <paramref name="call"/> was closed.</summary>
    public bool WasClosed(PortalCall call)
    {
        lock (Closed) return Closed.Contains(call.RequestPath);
    }

    public void Dispose()
    {
        foreach (var registration in _registrations) registration.Dispose();
        Connection.Dispose();
    }

    private bool Handle(FakePortalInterface definition, DBusMethodCall call)
    {
        var method = definition.Methods.FirstOrDefault(m => m.Name == call.Member);
        if (method is null) return false;
        var reader = call.GetReader();
        var arguments = new List<DBusValue>();
        var options = new Dictionary<string, DBusValue>(StringComparer.Ordinal);
        var signature = method.InSignature;
        for (var start = 0; start < signature.Length;)
        {
            var end = DBusSignature.CompleteTypeEnd(signature, start);
            var single = signature[start..end];
            var value = single == "h" ? DBusValue.UnixFd(reader.ReadUnixFd()) : reader.ReadValue(single);
            arguments.Add(value);
            start = end;
        }
        // The last a{sv} of a method that makes a request holds its options.
        if (method.MakesRequest && arguments.Count > 0)
        {
            var dictionary = arguments[^1];
            for (var i = 0; i < dictionary.Count; i++) options[dictionary[i][0].AsString()] = dictionary[i][1].AsVariant();
        }
        var token = options.TryGetValue("handle_token", out var t) && t.Type == DBusType.String ? t.AsString() : "";
        var portalCall = new PortalCall(call.Sender!, definition.Name, call.Member, arguments, options, token);
        if (method.MakesRequest) portalCall.RequestPath = PortalRequest.RequestPath(call.Sender!, token.Length > 0 ? token : "t" + Guid.NewGuid().ToString("N"));
        if (OwnPath is { } own && method.MakesRequest) portalCall.RequestPath = own(portalCall);
        lock (_all) _all.Add(portalCall);
        _calls.Writer.TryWrite(portalCall);

        if (Fail?.Invoke(portalCall) is { } failure)
        {
            call.ReplyError(failure.ErrorName, failure.ErrorMessage);
            return true;
        }
        var answer = method.MakesRequest ? AutoRespond?.Invoke(portalCall) : null;
        if (answer is { } early && RespondBeforeReply) Respond(portalCall, early.Code, early.Results);
        if (method.MakesRequest)
        {
            var reply = call.CreateReply("o");
            reply.WriteObjectPath(portalCall.RequestPath);
            if (HoldReply is { } hold) hold(portalCall, () => call.Reply(reply));
            else call.Reply(reply);
        }
        else if (method.Answer is { } answerCall)
        {
            answerCall(portalCall, call);
        }
        else
        {
            call.ReplyEmpty();
        }
        if (answer is { } late && !RespondBeforeReply) Respond(portalCall, late.Code, late.Results);
        return true;
    }

    private static DBusArgInfo[] SplitArgs(string signature)
    {
        var args = new List<DBusArgInfo>();
        for (var start = 0; start < signature.Length;)
        {
            var end = DBusSignature.CompleteTypeEnd(signature, start);
            args.Add(new DBusArgInfo("arg" + args.Count, signature[start..end]));
            start = end;
        }
        return [.. args];
    }
}

/// <summary>An interface of the fake portal: its name, version and methods.</summary>
internal sealed record FakePortalInterface(string Name, uint Version, params FakePortalMethod[] Methods)
{
    /// <summary>Its properties besides <c>version</c>, by name.</summary>
    public IReadOnlyDictionary<string, DBusValue> Properties { get; init; } = new Dictionary<string, DBusValue>();
}

/// <summary>
/// A method of the fake portal: one that makes a request (its options last, answered with the request's path), or
/// one answered by <see cref="Answer"/> (or with nothing).
/// </summary>
internal sealed record FakePortalMethod(string Name, string InSignature, bool MakesRequest = true, string OutSignature = "o")
{
    /// <summary>Answers a call of a method that makes no request.</summary>
    public Action<PortalCall, DBusMethodCall>? Answer { get; init; }
}

/// <summary>A call made of the fake portal.</summary>
internal sealed class PortalCall(string sender, string @interface, string method, IReadOnlyList<DBusValue> arguments, IReadOnlyDictionary<string, DBusValue> options, string token)
{
    public string Sender { get; } = sender;

    public string Interface { get; } = @interface;

    public string Method { get; } = method;

    /// <summary>The arguments as read (a file descriptor as a <see cref="DBusValue.UnixFd"/>).</summary>
    public IReadOnlyList<DBusValue> Arguments { get; } = arguments;

    /// <summary>The options of a call that makes a request, each out of its variant.</summary>
    public IReadOnlyDictionary<string, DBusValue> Options { get; } = options;

    /// <summary>The <c>handle_token</c> the caller gave; empty if none.</summary>
    public string Token { get; } = token;

    /// <summary>The path of the request the call made.</summary>
    public string RequestPath { get; set; } = "";
}
