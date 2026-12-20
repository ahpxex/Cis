using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>A reference to an accessible object, as AT-SPI passes them: the bus name of its application and its path.</summary>
internal readonly record struct AtRef(string Name, string Path)
{
    public bool IsNull => Path == Atspi.NullPath;

    public static AtRef Read(DBusValue value) => new(value[0].AsString(), value[1].AsString());

    public override string ToString() => Name + Path;
}

/// <summary>An event an application sent: the object it is about, what it is, its detail, numbers and value.</summary>
internal sealed record AtEvent(string Path, string Interface, string Member, string Detail, int Detail1, int Detail2, DBusValue Value)
{
    public bool Is(AtRef source, string member, string detail = "") => Path == source.Path && Member == member && Detail == detail;

    public override string ToString() => $"{Member}:{Detail}({Detail1}, {Detail2}, {Value}) from {Path}";
}

/// <summary>
/// Assistive technology as the tests play it: a connection that reads the application's objects with AT-SPI's calls,
/// as libatspi makes them, and receives the events the application sends.
/// </summary>
internal sealed class AtClient : IDisposable
{
    private static readonly string[] s_eventInterfaces = [Atspi.ObjectEventInterface, Atspi.WindowEventInterface, "org.a11y.atspi.Event.Focus"];

    private readonly List<IDisposable> _matches = [];

    private AtClient(DBusConnection connection) => Connection = connection;

    public DBusConnection Connection { get; }

    public string Name => Connection.UniqueName!;

    /// <summary>The events received, in order.</summary>
    public Recorder<AtEvent> Events { get; } = new();

    public static async Task<AtClient> ConnectAsync(PrivateBus bus)
    {
        var client = new AtClient(await bus.ConnectAsync().Within());
        foreach (var @interface in s_eventInterfaces)
        {
            client._matches.Add(await client.Connection.AddMatchAsync(new DBusMatchRule { Interface = @interface }, client.OnEvent).Within());
        }
        return client;
    }

    private void OnEvent(DBusMessage signal)
    {
        if (signal.Signature != Atspi.EventSignature) throw new InvalidOperationException($"An event came as \"{signal.Signature}\".");
        var reader = signal.GetReader();
        var detail = reader.ReadString();
        var detail1 = reader.ReadInt32();
        var detail2 = reader.ReadInt32();
        var value = reader.ReadVariant();
        Events.Add(new AtEvent(signal.Path!, signal.Interface!, signal.Member!, detail, detail1, detail2, value));
    }

    /// <summary>
    /// Waits until <paramref name="application"/> answered a ping: everything it did before (on its UI thread) is
    /// done, and the events it sent then have arrived, since the bus keeps one connection's messages in order.
    /// </summary>
    public Task SyncAsync(string application) =>
        Connection.CallAsync(DBusMessageWriter.MethodCall(application, "/", DBusConnection.PeerInterface, "Ping")).Within();

    // ---- calls ------------------------------------------------------------------------------------------------

    public Task<T> CallAsync<T>(AtRef target, string @interface, string member, string signature, Action<DBusMessageWriter>? write, DBusReplyReader<T> read)
    {
        var call = DBusMessageWriter.MethodCall(target.Name, target.Path, @interface, member, signature);
        write?.Invoke(call);
        return Connection.CallAsync(call, read).Within();
    }

    /// <summary>
    /// Calls a method, reading its reply's arguments as one value (a struct of them, when there are several; nothing
    /// when there are none).
    /// </summary>
    public Task<DBusValue> CallAsync(AtRef target, string @interface, string member, string signature = "", Action<DBusMessageWriter>? write = null) =>
        CallAsync(target, @interface, member, signature, write, static reply =>
        {
            var reader = reply.GetReader();
            var signature = reply.Signature;
            if (signature.Length == 0) return default;
            return SingleType(signature) ? reader.ReadValue(signature) : reader.ReadValue("(" + signature + ")");
        });

    /// <summary>Calls a method expecting an error, and returns it.</summary>
    public async Task<DBusException> FailAsync(AtRef target, string @interface, string member, string signature = "", Action<DBusMessageWriter>? write = null) =>
        await Assert.ThrowsAsync<DBusException>(() => CallAsync(target, @interface, member, signature, write));

    public Task<DBusValue> GetAsync(AtRef target, string @interface, string property) =>
        CallAsync(target, DBusConnection.PropertiesInterface, "Get", "ss", call =>
        {
            call.WriteString(@interface);
            call.WriteString(property);
        }, static reply => reply.GetReader().ReadVariant());

    public Task SetAsync(AtRef target, string @interface, string property, DBusValue value)
    {
        var call = DBusMessageWriter.MethodCall(target.Name, target.Path, DBusConnection.PropertiesInterface, "Set", "ssv");
        call.WriteString(@interface);
        call.WriteString(property);
        call.WriteVariant(value);
        return Connection.CallAsync(call).Within();
    }

    private static bool SingleType(string signature)
    {
        if (signature.Length == 0) return false;
        var depth = 0;
        for (var i = 0; i < signature.Length; i++)
        {
            switch (signature[i])
            {
                case '(' or '{':
                    depth++;
                    break;
                case ')' or '}':
                    depth--;
                    break;
                case 'a':
                    continue;
            }
            if (depth == 0) return i == signature.Length - 1;
        }
        return false;
    }

    // ---- Accessible -------------------------------------------------------------------------------------------

    public async Task<AtRef[]> ChildrenAsync(AtRef target)
    {
        var children = await CallAsync(target, Atspi.AccessibleInterface, "GetChildren");
        return [.. Enumerable.Range(0, children.Count).Select(i => AtRef.Read(children[i]))];
    }

    public async Task<AtRef> ChildAtIndexAsync(AtRef target, int index) =>
        AtRef.Read(await CallAsync(target, Atspi.AccessibleInterface, "GetChildAtIndex", "i", call => call.WriteInt32(index)));

    public async Task<AtspiRole> RoleAsync(AtRef target) => (AtspiRole)(await CallAsync(target, Atspi.AccessibleInterface, "GetRole")).AsUInt32();

    public async Task<string> NameAsync(AtRef target) => (await GetAsync(target, Atspi.AccessibleInterface, "Name")).AsString();

    public async Task<AtRef> ParentAsync(AtRef target) => AtRef.Read(await GetAsync(target, Atspi.AccessibleInterface, "Parent"));

    /// <summary>The object's states, as AT-SPI's two words make one set.</summary>
    public async Task<HashSet<AtspiState>> StatesAsync(AtRef target)
    {
        var words = await CallAsync(target, Atspi.AccessibleInterface, "GetState");
        Assert.Equal(2, words.Count);
        var bits = words[0].AsUInt32() | ((ulong)words[1].AsUInt32() << 32);
        return [.. Enumerable.Range(0, 64).Where(bit => (bits & (1UL << bit)) != 0).Select(bit => (AtspiState)bit)];
    }

    public async Task<string[]> InterfacesAsync(AtRef target)
    {
        var names = await CallAsync(target, Atspi.AccessibleInterface, "GetInterfaces");
        return [.. Enumerable.Range(0, names.Count).Select(i => names[i].AsString())];
    }

    /// <summary>The first object under <paramref name="from"/>, in reading order, with <paramref name="role"/> and <paramref name="name"/>.</summary>
    public async Task<AtRef> FindAsync(AtRef from, AtspiRole role, string name)
    {
        var found = await TryFindAsync(from, role, name, depth: 0);
        Assert.True(found is not null, $"Nothing under {from} is a {role} named \"{name}\".");
        return found.Value;
    }

    private async Task<AtRef?> TryFindAsync(AtRef from, AtspiRole role, string name, int depth)
    {
        foreach (var child in await ChildrenAsync(from))
        {
            if (await RoleAsync(child) == role && await NameAsync(child) == name) return child;
            if (depth < 32 && await TryFindAsync(child, role, name, depth + 1) is { } below) return below;
        }
        return null;
    }

    public void Dispose()
    {
        foreach (var match in _matches) match.Dispose();
        Connection.Dispose();
    }
}
