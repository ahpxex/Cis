using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The desktop's side of AT-SPI, played on a private bus that is both the session bus and the accessibility bus, as
/// at-spi2-core answers: the launcher (<c>org.a11y.Bus</c>: the accessibility bus's address, and <c>org.a11y.Status</c>,
/// whether assistive technology wants it) and the registry (<c>org.a11y.atspi.Registry</c>: the events listened for, and
/// the desktop applications embed their roots in, numbering each as it does).
/// </summary>
internal sealed class AtspiDesktop : IDisposable
{
    /// <summary>The number the registry gives the application it embeds (<c>Application.Id</c>).</summary>
    public const int ApplicationId = 7;

    private readonly List<IDisposable> _registrations = [];
    private readonly List<(string Bus, string Event)> _listeners = [];
    private readonly StatusInterface _status;
    private readonly bool _saysEvents;

    private AtspiDesktop(DBusConnection connection, string address, bool enabled, bool screenReader, bool saysEvents)
    {
        Connection = connection;
        _status = new StatusInterface(enabled, screenReader, Calls);
        _saysEvents = saysEvents;
        var launcher = new LauncherInterface(address, Calls);
        _registrations.Add(connection.RegisterObject(Atspi.BusPath, DBusObject.Of(launcher, _status)));
        _registrations.Add(connection.RegisterObject(Atspi.RegistryPath, DBusObject.Of(new TestInterface(s_registry, HandleRegistry))));
        _registrations.Add(connection.RegisterObject(Atspi.RootPath, DBusObject.Of(new TestInterface(s_socket, HandleSocket))));
    }

    public DBusConnection Connection { get; }

    /// <summary>
    /// What the desktop was asked: <c>Embed</c> and <c>Unembed</c>, each with the application's bus name, and with no
    /// name <c>GetAddress</c> and <c>Status</c> (the status read).
    /// </summary>
    public Recorder<(string Member, string Name)> Calls { get; } = new();

    /// <summary>
    /// Starts the launcher and the registry on <paramref name="bus"/>; <paramref name="saysEvents"/> false plays a
    /// registry without <c>GetRegisteredEvents</c> (before at-spi2-core 2.36), which can't say what is listened for.
    /// </summary>
    public static async Task<AtspiDesktop> StartAsync(PrivateBus bus, bool enabled = true, bool screenReader = false, bool saysEvents = true)
    {
        var desktop = new AtspiDesktop(await bus.ConnectAsync().Within(), bus.Address, enabled, screenReader, saysEvents);
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await desktop.Connection.RequestNameAsync(Atspi.BusName).Within());
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await desktop.Connection.RequestNameAsync(Atspi.RegistryName).Within());
        return desktop;
    }

    /// <summary>Changes the status, signalling the change as the launcher does.</summary>
    public void SetStatus(bool enabled, bool screenReader)
    {
        _status.Set(enabled, screenReader);
        Connection.EmitPropertiesChanged(Atspi.BusPath, Atspi.StatusInterface,
        [
            new("IsEnabled", DBusValue.Boolean(enabled)),
            new("ScreenReaderEnabled", DBusValue.Boolean(screenReader)),
        ]);
    }

    /// <summary>Registers a listener of <paramref name="event"/> for <paramref name="bus"/>, telling the applications as the registry does.</summary>
    public void Listen(string bus, string @event)
    {
        lock (_listeners) _listeners.Add((bus, @event));
        var signal = DBusMessageWriter.Signal(Atspi.RegistryPath, Atspi.RegistryInterface, "EventListenerRegistered", "ss");
        signal.WriteString(bus);
        signal.WriteString(@event);
        Connection.Send(signal);
    }

    /// <summary>Deregisters a listener as the registry does.</summary>
    public void StopListening(string bus, string @event)
    {
        lock (_listeners) _listeners.Remove((bus, @event));
        var signal = DBusMessageWriter.Signal(Atspi.RegistryPath, Atspi.RegistryInterface, "EventListenerDeregistered", "ss");
        signal.WriteString(bus);
        signal.WriteString(@event);
        Connection.Send(signal);
    }

    public void Dispose()
    {
        foreach (var registration in _registrations) registration.Dispose();
        Connection.Dispose();
    }

    private static readonly DBusInterfaceInfo s_registry = new(Atspi.RegistryInterface,
        [new DBusMethodInfo("GetRegisteredEvents", [], [new("events", "a(ss)")])],
        [
            new DBusSignalInfo("EventListenerRegistered", [new("bus", "s"), new("path", "s")]),
            new DBusSignalInfo("EventListenerDeregistered", [new("bus", "s"), new("path", "s")]),
        ]);

    private static readonly DBusInterfaceInfo s_socket = new(Atspi.SocketInterface,
        [
            new DBusMethodInfo("Embed", [new("plug", "(so)")], [new("socket", "(so)")]),
            new DBusMethodInfo("Unembed", [new("plug", "(so)")], []),
        ]);

    private bool HandleRegistry(DBusMethodCall call)
    {
        if (call.Member != "GetRegisteredEvents" || !_saysEvents) return false;
        var reply = call.CreateReply("a(ss)");
        reply.BeginArray();
        lock (_listeners)
        {
            foreach (var (bus, @event) in _listeners)
            {
                reply.BeginStruct();
                reply.WriteString(bus);
                reply.WriteString(@event);
                reply.EndStruct();
            }
        }
        reply.EndArray();
        call.Reply(reply);
        return true;
    }

    private bool HandleSocket(DBusMethodCall call)
    {
        if (call.Member is not ("Embed" or "Unembed")) return false;
        var reader = call.GetReader();
        reader.BeginStruct();
        var name = reader.ReadString();
        var path = reader.ReadObjectPath();
        Assert.Equal(Atspi.RootPath, path);
        if (call.Member == "Unembed")
        {
            call.ReplyEmpty();
            Calls.Add(("Unembed", name));
            return true;
        }
        var reply = call.CreateReply("(so)");
        reply.BeginStruct();
        reply.WriteString(Connection.UniqueName!);
        reply.WriteObjectPath(Atspi.RootPath);
        reply.EndStruct();
        call.Reply(reply);
        // The registry numbers the application, setting its Id.
        var set = DBusMessageWriter.MethodCall(name, Atspi.RootPath, DBusConnection.PropertiesInterface, "Set", "ssv");
        set.WriteString(Atspi.ApplicationInterface);
        set.WriteString("Id");
        set.WriteVariant(DBusValue.Int32(ApplicationId));
        Connection.Send(set);
        Calls.Add(("Embed", name));
        return true;
    }

    /// <summary>The launcher's <c>org.a11y.Bus</c>: where the accessibility bus is (here, the same bus).</summary>
    private sealed class LauncherInterface(string address, Recorder<(string Member, string Name)> calls) : DBusInterface(s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.BusInterface, [new DBusMethodInfo("GetAddress", [], [new("address", "s")])]);

        public override bool HandleCall(DBusMethodCall call)
        {
            if (call.Member != "GetAddress") return false;
            calls.Add(("GetAddress", ""));
            var reply = call.CreateReply("s");
            reply.WriteString(address);
            call.Reply(reply);
            return true;
        }
    }

    /// <summary>The launcher's <c>org.a11y.Status</c>.</summary>
    private sealed class StatusInterface(bool enabled, bool screenReader, Recorder<(string Member, string Name)> calls) : DBusInterface(s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.StatusInterface, [], [],
            [new DBusPropertyInfo("IsEnabled", "b", DBusPropertyAccess.ReadWrite), new DBusPropertyInfo("ScreenReaderEnabled", "b", DBusPropertyAccess.ReadWrite)]);

        private readonly Lock _lock = new();
        private bool _enabled = enabled;
        private bool _screenReader = screenReader;

        public void Set(bool enabled, bool screenReader)
        {
            lock (_lock) (_enabled, _screenReader) = (enabled, screenReader);
        }

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
        {
            if (property.Name == "IsEnabled") calls.Add(("Status", ""));
            lock (_lock) writer.WriteBoolean(property.Name == "IsEnabled" ? _enabled : _screenReader);
        }
    }
}

/// <summary>Things that happen on other threads, kept in order, with waits for what is expected of them.</summary>
internal sealed class Recorder<T>
{
    private readonly Lock _lock = new();
    private readonly List<T> _items = [];
    private readonly List<(Func<T, bool> Match, TaskCompletionSource<T> Found)> _waits = [];

    public void Add(T item)
    {
        List<TaskCompletionSource<T>>? found = null;
        lock (_lock)
        {
            _items.Add(item);
            for (var i = _waits.Count - 1; i >= 0; i--)
            {
                if (!_waits[i].Match(item)) continue;
                (found ??= []).Add(_waits[i].Found);
                _waits.RemoveAt(i);
            }
        }
        if (found is null) return;
        foreach (var each in found) each.TrySetResult(item);
    }

    /// <summary>What happened, in order.</summary>
    public List<T> Items
    {
        get
        {
            lock (_lock) return [.. _items];
        }
    }

    public void Clear()
    {
        lock (_lock) _items.Clear();
    }

    /// <summary>The first item that matches, already recorded or the next to be (failing the test after the usual wait).</summary>
    public Task<T> WaitAsync(Func<T, bool> match)
    {
        lock (_lock)
        {
            foreach (var item in _items)
            {
                if (match(item)) return Task.FromResult(item);
            }
            var found = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waits.Add((match, found));
            return found.Task.Within();
        }
    }
}
