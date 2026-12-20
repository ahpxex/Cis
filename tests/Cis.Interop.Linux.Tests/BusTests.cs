using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux.Tests;

/// <summary>
/// Connections to a private <c>dbus-daemon</c>: the bus's own methods, names, objects exported by one connection and
/// called by another, signals, file descriptors, delivery contexts, cancellation and closing.
/// </summary>
public sealed class BusTests(PrivateBus bus) : IClassFixture<PrivateBus>
{
    private static readonly DBusInterfaceInfo s_calculator = new("org.example.Calculator",
        methods:
        [
            new DBusMethodInfo("Add", [new("a", "i"), new("b", "i")], [new("sum", "i")]),
            new DBusMethodInfo("Fail"),
            new DBusMethodInfo("Later", [new("value", "s")], [new("value", "s")]),
            new DBusMethodInfo("Misread", [new("value", "s")]),
            new DBusMethodInfo("Echo", [new("value", "v")], [new("value", "v")]),
            new DBusMethodInfo("Ignore"),
        ],
        signals: [new DBusSignalInfo("Changed", [new("what", "s")])],
        properties:
        [
            new DBusPropertyInfo("Name", "s"),
            new DBusPropertyInfo("Level", "u", DBusPropertyAccess.ReadWrite),
        ]);

    private static TestInterface Calculator(Action<string>? ignored = null) => new(s_calculator, call =>
    {
        switch (call.Member)
        {
            case "Add":
                var reader = call.GetReader();
                var sum = reader.ReadInt32() + reader.ReadInt32();
                var reply = call.CreateReply("i");
                reply.WriteInt32(sum);
                call.Reply(reply);
                return true;
            case "Fail":
                throw new DBusException("org.example.Error.Broken", "It broke.");
            case "Later":
                // Replies from another thread, after the handler has returned.
                var value = call.GetReader().ReadString();
                _ = Task.Run(async () =>
                {
                    await Task.Delay(20);
                    var later = call.CreateReply("s");
                    later.WriteString(value + " later");
                    call.Reply(later);
                });
                return true;
            case "Misread":
                // Reads an argument of another type than the call has.
                _ = call.GetReader().ReadUInt64();
                call.ReplyEmpty();
                return true;
            case "Echo":
                var echo = call.CreateReply("v");
                echo.WriteVariant(call.GetReader().ReadVariant());
                call.Reply(echo);
                return true;
            case "Ignore":
                ignored?.Invoke(call.Sender ?? "");
                // Keeps the call without answering (a caller that wants no reply gets none anyway).
                return true;
            default:
                return false;
        }
    });

    private static DBusMessageWriter CallAdd(string destination, int a, int b, string path = "/org/example/Calculator")
    {
        var call = DBusMessageWriter.MethodCall(destination, path, "org.example.Calculator", "Add", "ii");
        call.WriteInt32(a);
        call.WriteInt32(b);
        return call;
    }

    private static int ReadInt32(DBusMessage reply)
    {
        reply.ExpectSignature("i");
        return reply.GetReader().ReadInt32();
    }

    [Fact]
    public async Task Hello_names_the_connection_and_the_bus_answers_its_methods()
    {
        bus.Require();
        using var connection = await bus.ConnectAsync().Within();
        Assert.True(connection.IsBus);
        Assert.True(connection.IsConnected);
        Assert.True(connection.UnixFdsSupported);
        Assert.Matches("^:1\\.[0-9]+$", connection.UniqueName);
        Assert.Equal(32, connection.ServerGuid.Length);
        var names = await connection.ListNamesAsync(cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.Contains(DBusConnection.BusName, names);
        Assert.Contains(connection.UniqueName, names);
        Assert.Equal(DBusConnection.BusName, await connection.GetNameOwnerAsync(DBusConnection.BusName, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(connection.UniqueName, await connection.GetNameOwnerAsync(connection.UniqueName!, cancellationToken: TestContext.Current.CancellationToken).Within());
        var id = await connection.CallAsync(DBusMessageWriter.MethodCall(DBusConnection.BusName, DBusConnection.BusPath, DBusConnection.BusInterface, "GetId"), reply =>
        {
            reply.ExpectSignature("s");
            return reply.GetReader().ReadString();
        }, cancellationToken: TestContext.Current.CancellationToken).Within();
        // The bus's ID, a GUID like the one the server authenticated with (dbus-daemon makes the two separately).
        Assert.Matches("^[0-9a-f]{32}$", id);
    }

    [Fact]
    public async Task Names_are_requested_owned_and_released()
    {
        bus.Require();
        using var first = await bus.ConnectAsync().Within();
        using var second = await bus.ConnectAsync().Within();
        const string Name = "org.example.Names";
        Assert.False(await first.NameHasOwnerAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await first.RequestNameAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusRequestNameReply.AlreadyOwner, await first.RequestNameAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusRequestNameReply.Exists, await second.RequestNameAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(first.UniqueName, await second.GetNameOwnerAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusReleaseNameReply.NotOwner, await second.ReleaseNameAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusReleaseNameReply.Released, await first.ReleaseNameAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusReleaseNameReply.NonExistent, await first.ReleaseNameAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.False(await second.NameHasOwnerAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within());
        await Assert.ThrowsAsync<ArgumentException>(() => first.RequestNameAsync("not a name", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Calls_to_names_nobody_owns_fail_with_the_bus_error()
    {
        bus.Require();
        using var connection = await bus.ConnectAsync().Within();
        var error = await Assert.ThrowsAsync<DBusException>(() => connection.CallAsync(CallAdd("org.example.Nobody", 1, 2), ReadInt32, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusErrors.ServiceUnknown, error.ErrorName);
        error = await Assert.ThrowsAsync<DBusException>(() => connection.GetNameOwnerAsync("org.example.Nobody", cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusErrors.NameHasNoOwner, error.ErrorName);
        error = await Assert.ThrowsAsync<DBusException>(() => connection.CallAsync(
            DBusMessageWriter.MethodCall(DBusConnection.BusName, DBusConnection.BusPath, DBusConnection.BusInterface, "NoSuchMethod"), cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusErrors.UnknownMethod, error.ErrorName);
    }

    [Fact]
    public async Task Exported_methods_answer_calls_from_another_connection()
    {
        bus.Require();
        using var server = await bus.ConnectAsync().Within();
        using var client = await bus.ConnectAsync().Within();
        using var registration = server.RegisterObject("/org/example/Calculator", DBusObject.Of(Calculator()));
        Assert.Equal(5, await client.CallAsync(CallAdd(server.UniqueName!, 2, 3), ReadInt32, cancellationToken: TestContext.Current.CancellationToken).Within());

        await server.RequestNameAsync("org.example.Calculator", cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.Equal(-1, await client.CallAsync(CallAdd("org.example.Calculator", 2, -3), ReadInt32, cancellationToken: TestContext.Current.CancellationToken).Within());

        var later = DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Calculator", "org.example.Calculator", "Later", "s");
        later.WriteString("answered");
        Assert.Equal("answered later", await client.CallAsync(later, reply => reply.GetReader().ReadString(), cancellationToken: TestContext.Current.CancellationToken).Within());

        var echo = DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Calculator", "org.example.Calculator", "Echo", "v");
        var value = DBusValue.Dictionary(new("a", DBusValue.Bytes([1, 2])), new("b", DBusValue.Array("(sd)", DBusValue.Struct(DBusValue.String("x"), DBusValue.Double(1.5)))));
        echo.WriteVariant(value);
        Assert.Equal(value, await client.CallAsync(echo, reply => reply.GetReader().ReadVariant(), cancellationToken: TestContext.Current.CancellationToken).Within());

        // Without an interface the member is looked for in every interface the object has.
        var bare = DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Calculator", null, "Add", "ii");
        bare.WriteInt32(20);
        bare.WriteInt32(22);
        Assert.Equal(42, await client.CallAsync(bare, ReadInt32, cancellationToken: TestContext.Current.CancellationToken).Within());

        // Calls that don't want a reply get none, and the next call is answered as usual.
        var noReply = CallAdd(server.UniqueName!, 1, 1);
        client.Send(noReply);
        Assert.Equal(3, await client.CallAsync(CallAdd(server.UniqueName!, 1, 2), ReadInt32, cancellationToken: TestContext.Current.CancellationToken).Within());

        // Once unregistered, the object is gone.
        registration.Dispose();
        var error = await Assert.ThrowsAsync<DBusException>(() => client.CallAsync(CallAdd(server.UniqueName!, 1, 2), ReadInt32, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusErrors.UnknownObject, error.ErrorName);
    }

    [Fact]
    public async Task Calls_the_object_cannot_take_are_answered_with_standard_errors()
    {
        bus.Require();
        using var server = await bus.ConnectAsync().Within();
        using var client = await bus.ConnectAsync().Within();
        using var registration = server.RegisterObject("/org/example/Calculator", DBusObject.Of(Calculator()));

        async Task<DBusException> Fails(string path, string? iface, string member, string signature = "", Action<DBusMessageWriter>? write = null)
        {
            var call = DBusMessageWriter.MethodCall(server.UniqueName, path, iface, member, signature);
            write?.Invoke(call);
            return await Assert.ThrowsAsync<DBusException>(() => client.CallAsync(call).Within());
        }

        Assert.Equal(DBusErrors.UnknownObject, (await Fails("/org/example/Nothing", "org.example.Calculator", "Add")).ErrorName);
        Assert.Equal(DBusErrors.UnknownInterface, (await Fails("/org/example/Calculator", "org.example.Other", "Add")).ErrorName);
        Assert.Equal(DBusErrors.UnknownMethod, (await Fails("/org/example/Calculator", "org.example.Calculator", "Subtract")).ErrorName);
        Assert.Equal(DBusErrors.InvalidArgs, (await Fails("/org/example/Calculator", "org.example.Calculator", "Add", "s", c => c.WriteString("two"))).ErrorName);
        Assert.Equal(DBusErrors.InvalidArgs, (await Fails("/org/example/Calculator", "org.example.Calculator", "Misread", "s", c => c.WriteString("x"))).ErrorName);
        var broken = await Fails("/org/example/Calculator", "org.example.Calculator", "Fail");
        Assert.Equal("org.example.Error.Broken", broken.ErrorName);
        Assert.Equal("It broke.", broken.ErrorMessage);

        // A reply that isn't what the caller reads fails the call as InvalidArgs, not with the reader's exception.
        var misread = await Assert.ThrowsAsync<DBusException>(() => client.CallAsync(CallAdd(server.UniqueName!, 1, 2), reply => reply.GetReader().ReadString(), cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusErrors.InvalidArgs, misread.ErrorName);
        Assert.IsType<InvalidDBusMessageException>(misread.InnerException);
    }

    [Fact]
    public async Task Objects_are_introspected_with_their_interfaces_and_children()
    {
        bus.Require();
        using var server = await bus.ConnectAsync().Within();
        using var client = await bus.ConnectAsync().Within();
        using var single = server.RegisterObject("/org/example/Calculator", DBusObject.Of(Calculator()));
        using var tree = server.RegisterObjectTree("/org/example/Tree", new NumberTree());

        async Task<string> Introspect(string path) => await client.CallAsync(
            DBusMessageWriter.MethodCall(server.UniqueName, path, DBusConnection.IntrospectableInterface, "Introspect"),
            reply =>
            {
                reply.ExpectSignature("s");
                return reply.GetReader().ReadString();
            }).Within();

        var calculator = await Introspect("/org/example/Calculator");
        Assert.StartsWith("<!DOCTYPE node PUBLIC", calculator, StringComparison.Ordinal);
        Assert.Contains("<interface name=\"org.example.Calculator\">", calculator, StringComparison.Ordinal);
        Assert.Contains("<method name=\"Add\">", calculator, StringComparison.Ordinal);
        Assert.Contains("<arg name=\"sum\" type=\"i\" direction=\"out\"/>", calculator, StringComparison.Ordinal);
        Assert.Contains("<signal name=\"Changed\">", calculator, StringComparison.Ordinal);
        Assert.Contains("<property name=\"Level\" type=\"u\" access=\"readwrite\"/>", calculator, StringComparison.Ordinal);
        Assert.Contains("<interface name=\"org.freedesktop.DBus.Properties\">", calculator, StringComparison.Ordinal);
        Assert.Contains("<interface name=\"org.freedesktop.DBus.Peer\">", calculator, StringComparison.Ordinal);

        // The paths above registered objects are nodes too, listing the way down.
        var root = await Introspect("/");
        Assert.Contains("<node name=\"org\"/>", root, StringComparison.Ordinal);
        var example = await Introspect("/org/example");
        Assert.Contains("<node name=\"Calculator\"/>", example, StringComparison.Ordinal);
        Assert.Contains("<node name=\"Tree\"/>", example, StringComparison.Ordinal);
        Assert.DoesNotContain("<interface name=\"org.example", example, StringComparison.Ordinal);

        // A tree answers for the paths under it.
        var treeRoot = await Introspect("/org/example/Tree");
        Assert.Contains("<node name=\"n1\"/>", treeRoot, StringComparison.Ordinal);
        Assert.Contains("<node name=\"n2\"/>", treeRoot, StringComparison.Ordinal);
        Assert.Contains("<interface name=\"org.example.Number\">", await Introspect("/org/example/Tree/n2"), StringComparison.Ordinal);
        var value = DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Tree/n2", "org.example.Number", "Value");
        Assert.Equal(2, await client.CallAsync(value, ReadInt32, cancellationToken: TestContext.Current.CancellationToken).Within());
        var missing = DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Tree/n9", "org.example.Number", "Value");
        Assert.Equal(DBusErrors.UnknownObject, (await Assert.ThrowsAsync<DBusException>(() => client.CallAsync(missing, cancellationToken: TestContext.Current.CancellationToken).Within())).ErrorName);
    }

    [Fact]
    public async Task Properties_are_read_and_written_through_the_standard_interface()
    {
        bus.Require();
        using var server = await bus.ConnectAsync().Within();
        using var client = await bus.ConnectAsync().Within();
        var calculator = Calculator();
        calculator.Properties["Name"] = DBusValue.String("calc");
        calculator.Properties["Level"] = DBusValue.UInt32(3);
        using var registration = server.RegisterObject("/org/example/Calculator", DBusObject.Of(calculator));

        DBusMessageWriter Properties(string member, string signature, params string[] strings)
        {
            var call = DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Calculator", DBusConnection.PropertiesInterface, member, signature);
            foreach (var text in strings) call.WriteString(text);
            return call;
        }

        Assert.Equal(DBusValue.String("calc"), await client.CallAsync(Properties("Get", "ss", "org.example.Calculator", "Name"), reply => reply.GetReader().ReadVariant(), cancellationToken: TestContext.Current.CancellationToken).Within());
        var all = await client.CallAsync(Properties("GetAll", "s", "org.example.Calculator"), reply => reply.GetReader().ReadValue("a{sv}"), cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.True(all.TryGetValue("Level", out var level));
        Assert.Equal(DBusValue.UInt32(3), level.AsVariant());
        Assert.Equal(2, all.Count);

        var changes = new TaskCompletionSource<DBusValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = await client.AddMatchAsync(
            new DBusMatchRule { Sender = server.UniqueName, Interface = DBusConnection.PropertiesInterface, Member = "PropertiesChanged" },
            signal => changes.TrySetResult(signal.GetReader().ReadValue("(sa{sv}as)")), cancellationToken: TestContext.Current.CancellationToken).Within();

        var set = Properties("Set", "ssv", "org.example.Calculator", "Level");
        set.WriteVariant(DBusValue.UInt32(7));
        await client.CallAsync(set, cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.Equal(DBusValue.UInt32(7), calculator.Properties["Level"]);
        server.EmitPropertiesChanged("/org/example/Calculator", "org.example.Calculator", [new("Level", DBusValue.UInt32(7))], ["Name"]);
        var changed = await changes.Task.Within();
        Assert.Equal(DBusValue.String("org.example.Calculator"), changed[0]);
        Assert.Equal(DBusValue.Dictionary(new KeyValuePair<string, DBusValue>("Level", DBusValue.UInt32(7))), changed[1]);
        Assert.Equal(DBusValue.StringArray("Name"), changed[2]);

        async Task<string> Fails(DBusMessageWriter call) => (await Assert.ThrowsAsync<DBusException>(() => client.CallAsync(call).Within())).ErrorName;
        var readOnly = Properties("Set", "ssv", "org.example.Calculator", "Name");
        readOnly.WriteVariant(DBusValue.String("other"));
        Assert.Equal(DBusErrors.PropertyReadOnly, await Fails(readOnly));
        var wrongType = Properties("Set", "ssv", "org.example.Calculator", "Level");
        wrongType.WriteVariant(DBusValue.String("seven"));
        Assert.Equal(DBusErrors.InvalidArgs, await Fails(wrongType));
        Assert.Equal(DBusErrors.UnknownProperty, await Fails(Properties("Get", "ss", "org.example.Calculator", "Missing")));
        Assert.Equal(DBusErrors.UnknownInterface, await Fails(Properties("Get", "ss", "org.example.Other", "Name")));
    }

    [Fact]
    public async Task Peer_methods_answer_on_any_path()
    {
        bus.Require();
        using var server = await bus.ConnectAsync().Within();
        using var client = await bus.ConnectAsync().Within();
        await client.CallAsync(DBusMessageWriter.MethodCall(server.UniqueName, "/any/path", DBusConnection.PeerInterface, "Ping"), cancellationToken: TestContext.Current.CancellationToken).Within();
        var machineId = await client.CallAsync(DBusMessageWriter.MethodCall(server.UniqueName, "/", DBusConnection.PeerInterface, "GetMachineId"), reply =>
        {
            reply.ExpectSignature("s");
            return reply.GetReader().ReadString();
        }, cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.Matches("^[0-9a-f]{32}$", machineId);
        Assert.Equal(File.ReadAllText("/etc/machine-id").Trim(), machineId);
    }

    [Fact]
    public async Task Signals_reach_matching_subscriptions_until_they_are_disposed()
    {
        bus.Require();
        using var emitter = await bus.ConnectAsync().Within();
        using var listener = await bus.ConnectAsync().Within();
        var all = new List<string>();
        var onlyB = new List<string>();
        void Emit(string what, string path = "/org/example/Emitter")
        {
            var signal = DBusMessageWriter.Signal(path, "org.example.Calculator", "Changed", "s");
            signal.WriteString(what);
            emitter.Send(signal);
        }

        using var everything = await listener.AddMatchAsync(new DBusMatchRule { Sender = emitter.UniqueName, Interface = "org.example.Calculator", Member = "Changed" },
            signal =>
            {
                lock (all) all.Add(signal.GetReader().ReadString());
            }, cancellationToken: TestContext.Current.CancellationToken).Within();
        var argument = await listener.AddMatchAsync(new DBusMatchRule { Sender = emitter.UniqueName, Args = { [0] = "b" }, PathNamespace = "/org/example" },
            signal =>
            {
                lock (onlyB) onlyB.Add(signal.GetReader().ReadString());
            }, cancellationToken: TestContext.Current.CancellationToken).Within();
        Emit("a");
        Emit("b");
        Emit("b", "/org/other");
        await Waits.RoundTripAsync(emitter, listener);
        lock (all) Assert.Equal(["a", "b", "b"], all);
        lock (onlyB) Assert.Equal(["b"], onlyB);

        argument.Dispose();
        Emit("b");
        await Waits.RoundTripAsync(emitter, listener);
        lock (onlyB) Assert.Equal(["b"], onlyB);
        lock (all) Assert.Equal(["a", "b", "b", "b"], all);

        // Signals sent straight to the listener reach it too, and a rule can ask for only those.
        var direct = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var directed = await listener.AddMatchAsync(new DBusMatchRule { Destination = listener.UniqueName, Member = "Directed" },
            signal => direct.TrySetResult(signal.Destination!), cancellationToken: TestContext.Current.CancellationToken).Within();
        emitter.Send(DBusMessageWriter.Signal("/a", "org.example.Calculator", "Directed", destination: listener.UniqueName));
        Assert.Equal(listener.UniqueName, await direct.Task.Within());
    }

    [Fact]
    public async Task A_well_known_sender_is_followed_as_its_owner_changes()
    {
        bus.Require();
        using var first = await bus.ConnectAsync().Within();
        using var second = await bus.ConnectAsync().Within();
        using var listener = await bus.ConnectAsync().Within();
        const string Name = "org.example.Owned";
        var heard = new List<string>();
        void Emit(DBusConnection from, string what)
        {
            var signal = DBusMessageWriter.Signal("/org/example/Owned", "org.example.Owned", "Changed", "s");
            signal.WriteString(what);
            from.Send(signal);
        }

        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await first.RequestNameAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within());
        using var subscription = await listener.AddMatchAsync(new DBusMatchRule { Sender = Name, Member = "Changed" }, signal =>
        {
            lock (heard) heard.Add(signal.GetReader().ReadString());
        }, cancellationToken: TestContext.Current.CancellationToken).Within();
        Emit(first, "first owns it");
        Emit(second, "second doesn't");
        await Waits.RoundTripAsync(first, listener);
        await Waits.RoundTripAsync(second, listener);

        await first.ReleaseNameAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await second.RequestNameAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within());
        // The listener hears of the change through the bus, before anything the new owner sends after taking the name.
        Emit(first, "first no longer");
        Emit(second, "second owns it");
        await Waits.RoundTripAsync(first, listener);
        await Waits.RoundTripAsync(second, listener);
        lock (heard) Assert.Equal(["first owns it", "second owns it"], heard);

        // A subscription made while nobody owns the name hears its first owner.
        await second.ReleaseNameAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within();
        var later = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var unowned = await listener.AddMatchAsync(new DBusMatchRule { Sender = "org.example.Later" }, signal => later.TrySetResult(signal.Sender!), cancellationToken: TestContext.Current.CancellationToken).Within();
        await first.RequestNameAsync("org.example.Later", cancellationToken: TestContext.Current.CancellationToken).Within();
        Emit(first, "now");
        Assert.Equal(first.UniqueName, await later.Task.Within());
    }

    [Fact]
    public async Task File_descriptors_pass_both_ways()
    {
        bus.Require();
        using var server = await bus.ConnectAsync().Within();
        using var client = await bus.ConnectAsync().Within();
        var info = new DBusInterfaceInfo("org.example.Files", [
            new DBusMethodInfo("Read", [new("file", "h")], [new("text", "s")]),
            new DBusMethodInfo("Open", outArgs: [new("file", "h")]),
        ]);
        using var registration = server.RegisterObject("/org/example/Files", DBusObject.Of(new TestInterface(info, call =>
        {
            if (call.Member == "Read")
            {
                using var file = call.GetReader().ReadUnixFd();
                using var stream = new FileStream(file, FileAccess.Read);
                using var text = new StreamReader(stream);
                var reply = call.CreateReply("s");
                reply.WriteString(text.ReadToEnd());
                call.Reply(reply);
                return true;
            }
            var (read, write) = Pipe();
            using (write)
            using (var writer = new FileStream(write, FileAccess.Write))
            {
                writer.Write("from the server"u8);
            }
            using (read)
            {
                var open = call.CreateReply("h");
                open.WriteUnixFd(read);
                call.Reply(open);
            }
            return true;
        })));

        var (readEnd, writeEnd) = Pipe();
        using (var writer = new FileStream(writeEnd, FileAccess.Write))
        {
            writer.Write("from the client"u8);
        }
        var call = DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Files", "org.example.Files", "Read", "h");
        call.WriteUnixFd(readEnd);
        // The message holds the descriptor until sent; the caller's handle stays open and its own.
        var text = client.CallAsync(call, reply => reply.GetReader().ReadString(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("from the client", await text.Within());
        Assert.False(readEnd.IsClosed);
        readEnd.Dispose();

        var opened = await client.CallAsync(DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Files", "org.example.Files", "Open"),
            reply => reply.GetReader().ReadUnixFd(), cancellationToken: TestContext.Current.CancellationToken).Within();
        using (opened)
        using (var stream = new FileStream(opened, FileAccess.Read))
        using (var reader = new StreamReader(stream))
        {
            Assert.Equal("from the server", reader.ReadToEnd());
        }
    }

    [Fact]
    public async Task Deliveries_run_on_the_chosen_context_in_order()
    {
        bus.Require();
        using var context = new QueueContext();
        using var server = await bus.ConnectAsync(context).Within();
        using var client = await bus.ConnectAsync().Within();
        Assert.Same(context, server.Context);
        var handledOnContext = true;
        using var registration = server.RegisterObject("/org/example/Calculator", DBusObject.Of(new TestInterface(s_calculator, call =>
        {
            handledOnContext &= context.IsCurrent;
            call.ReplyEmpty();
            return true;
        })));
        var order = new List<int>();
        var signalsOnContext = true;
        using var subscription = await server.AddMatchAsync(new DBusMatchRule { Sender = client.UniqueName, Member = "Numbered" }, signal =>
        {
            signalsOnContext &= context.IsCurrent;
            order.Add(signal.GetReader().ReadInt32());
        }, cancellationToken: TestContext.Current.CancellationToken).Within();
        for (var i = 0; i < 50; i++)
        {
            var signal = DBusMessageWriter.Signal("/a", "org.example.Calculator", "Numbered", "i");
            signal.WriteInt32(i);
            client.Send(signal);
        }
        await client.CallAsync(DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Calculator", "org.example.Calculator", "Ignore"), cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.True(handledOnContext);
        Assert.True(signalsOnContext);
        Assert.Equal(Enumerable.Range(0, 50), order);

        var readOnContext = await server.CallAsync(DBusMessageWriter.MethodCall(client.UniqueName, "/", DBusConnection.PeerInterface, "Ping"), _ => context.IsCurrent, cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.True(readOnContext);
        Assert.True(context.Posted >= 52);
    }

    [Fact]
    public async Task A_canceled_call_completes_as_canceled_and_its_late_reply_is_dropped()
    {
        bus.Require();
        using var server = await bus.ConnectAsync().Within();
        using var client = await bus.ConnectAsync().Within();
        var kept = new TaskCompletionSource<DBusMethodCall>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = server.RegisterObject("/org/example/Slow", DBusObject.Of(new TestInterface(s_calculator, call =>
        {
            kept.TrySetResult(call);
            return true;
        })));
        using var cancellation = new CancellationTokenSource();
        var readReply = false;
        var waiting = client.CallAsync(DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Slow", "org.example.Calculator", "Ignore"), _ => readReply = true, cancellation.Token);
        var call = await kept.Task.Within();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.Within());
        call.ReplyEmpty();
        await Waits.RoundTripAsync(server, client);
        Assert.False(readReply);

        // Canceled before it is sent, a call isn't sent.
        var before = client.CallAsync(CallAdd(server.UniqueName!, 1, 2), ReadInt32, new CancellationToken(canceled: true));
        Assert.True(before.IsCanceled);
    }

    [Fact]
    public async Task Disposing_fails_waiting_calls_and_later_sends()
    {
        bus.Require();
        using var server = await bus.ConnectAsync().Within();
        var client = await bus.ConnectAsync().Within();
        using var registration = server.RegisterObject("/org/example/Slow", DBusObject.Of(new TestInterface(s_calculator, _ => true)));
        var disconnected = new TaskCompletionSource<DBusException>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnected += reason => disconnected.TrySetResult(reason);
        var waiting = client.CallAsync(DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Slow", "org.example.Calculator", "Ignore"), cancellationToken: TestContext.Current.CancellationToken);
        await Waits.RoundTripAsync(client, server);
        client.Dispose();
        Assert.Equal(DBusErrors.Disconnected, (await Assert.ThrowsAsync<DBusException>(() => waiting.Within())).ErrorName);
        Assert.Equal(DBusErrors.Disconnected, (await disconnected.Task.Within()).ErrorName);
        Assert.False(client.IsConnected);
        Assert.Equal(DBusErrors.Disconnected, Assert.Throws<DBusException>(() => client.Send(DBusMessageWriter.Signal("/a", "a.b", "C"))).ErrorName);
        Assert.Equal(DBusErrors.Disconnected, (await Assert.ThrowsAsync<DBusException>(() => client.CallAsync(CallAdd(server.UniqueName!, 1, 2), cancellationToken: TestContext.Current.CancellationToken)).Within()).ErrorName);
        client.Dispose();
    }

    [Fact]
    public async Task Losing_the_bus_fails_waiting_calls_and_raises_Disconnected()
    {
        bus.Require();
        using var own = new PrivateBus();
        using var server = await own.ConnectAsync().Within();
        using var client = await own.ConnectAsync().Within();
        using var registration = server.RegisterObject("/org/example/Slow", DBusObject.Of(new TestInterface(s_calculator, _ => true)));
        var disconnected = new TaskCompletionSource<DBusException>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnected += reason => disconnected.TrySetResult(reason);
        var waiting = client.CallAsync(DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Slow", "org.example.Calculator", "Ignore"), cancellationToken: TestContext.Current.CancellationToken);
        await Waits.RoundTripAsync(client, server);
        own.Stop();
        Assert.Equal(DBusErrors.Disconnected, (await Assert.ThrowsAsync<DBusException>(() => waiting.Within())).ErrorName);
        Assert.Equal(DBusErrors.Disconnected, (await disconnected.Task.Within()).ErrorName);
        Assert.False(client.IsConnected);
        await Assert.ThrowsAsync<DBusException>(() => client.CallAsync(CallAdd(server.UniqueName!, 1, 2), cancellationToken: TestContext.Current.CancellationToken).Within());
    }

    [Fact]
    public async Task Calls_from_many_threads_each_get_their_own_reply()
    {
        bus.Require();
        using var server = await bus.ConnectAsync().Within();
        using var client = await bus.ConnectAsync().Within();
        using var registration = server.RegisterObject("/org/example/Calculator", DBusObject.Of(Calculator()));
        var calls = Enumerable.Range(0, 400).Select(i => Task.Run(() => client.CallAsync(CallAdd(server.UniqueName!, i, 1000), ReadInt32))).ToArray();
        var sums = await Task.WhenAll(calls).Within();
        Assert.Equal(Enumerable.Range(1000, 400), sums);
    }

    [Fact]
    public async Task Large_messages_round_trip()
    {
        bus.Require();
        using var server = await bus.ConnectAsync().Within();
        using var client = await bus.ConnectAsync().Within();
        using var registration = server.RegisterObject("/org/example/Calculator", DBusObject.Of(Calculator()));
        var bytes = new byte[24 << 20];
        new Random(5).NextBytes(bytes);
        var call = DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Calculator", "org.example.Calculator", "Echo", "v");
        call.WriteVariant(DBusValue.Bytes(bytes));
        var echoed = await client.CallAsync(call, reply => reply.GetReader().ReadVariant(), cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.True(echoed.AsBytes().SequenceEqual(bytes));

        var many = Enumerable.Range(0, 20000).Select(i => "string " + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        call = DBusMessageWriter.MethodCall(server.UniqueName, "/org/example/Calculator", "org.example.Calculator", "Echo", "v");
        call.WriteVariant(DBusValue.StringArray(many));
        var strings = await client.CallAsync(call, reply => reply.GetReader().ReadVariant(), cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.Equal(many.Length, strings.Count);
        Assert.Equal("string 19999", strings[19999].AsString());
    }

    [Fact]
    public async Task Connecting_where_no_bus_listens_fails_as_no_server_and_entries_are_tried_in_turn()
    {
        bus.Require();
        var error = await Assert.ThrowsAsync<DBusException>(() => DBusConnection.ConnectAsync("unix:path=/nonexistent/cis/bus", cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusErrors.NoServer, error.ErrorName);
        error = await Assert.ThrowsAsync<DBusException>(() => DBusConnection.ConnectAsync("unix:abstract=/cis/no/such/bus", cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusErrors.NoServer, error.ErrorName);
        // Only Unix sockets are spoken: a desktop's buses are always on them.
        error = await Assert.ThrowsAsync<DBusException>(() => DBusConnection.ConnectAsync("tcp:host=localhost,port=1", cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusErrors.NotSupported, error.ErrorName);
        // The entries are tried in turn.
        using var second = await DBusConnection.ConnectAsync("unix:path=/nonexistent/cis/bus;" + bus.Address, cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.NotNull(second.UniqueName);
    }

    [Fact]
    public async Task A_bus_on_a_socket_file_is_connected_to_by_its_path()
    {
        bus.Require();
        using var onFile = new PrivateBus(pathSocket: true);
        Assert.StartsWith("unix:path=", onFile.Address, StringComparison.Ordinal);
        using var connection = await onFile.ConnectAsync().Within();
        Assert.Contains(connection.UniqueName, await connection.ListNamesAsync(cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.StartsWith("unix:abstract=", bus.Address, StringComparison.Ordinal);
    }

    private static (SafeFileHandle Read, SafeFileHandle Write) Pipe()
    {
        Span<int> fds = stackalloc int[2];
        unsafe
        {
            fixed (int* pointer = fds)
                if (Libc.pipe2(pointer, Libc.O_CLOEXEC) != 0) throw new InvalidOperationException("pipe2 failed: " + Libc.Describe(Libc.Errno));
        }
        return (new SafeFileHandle(fds[0], ownsHandle: true), new SafeFileHandle(fds[1], ownsHandle: true));
    }

    /// <summary>A tree of objects /n1, /n2, /n3 under where it is registered, each answering Value with its number.</summary>
    private sealed class NumberTree : DBusObject
    {
        private static readonly DBusInterfaceInfo s_info = new("org.example.Number", [new DBusMethodInfo("Value", outArgs: [new("value", "i")])]);

        private readonly DBusInterface[] _number = [new TestInterface(s_info, call =>
        {
            var reply = call.CreateReply("i");
            reply.WriteInt32(int.Parse(call.Path[(call.Path.LastIndexOf('/') + 2)..], System.Globalization.CultureInfo.InvariantCulture));
            call.Reply(reply);
            return true;
        })];

        public override IReadOnlyList<DBusInterface>? GetInterfaces(string path)
        {
            if (path.EndsWith("/Tree", StringComparison.Ordinal)) return [];
            var name = path[(path.LastIndexOf('/') + 1)..];
            return name is "n1" or "n2" or "n3" ? _number : null;
        }

        public override void GetChildNodes(string path, ICollection<string> names)
        {
            if (!path.EndsWith("/Tree", StringComparison.Ordinal)) return;
            names.Add("n1");
            names.Add("n2");
            names.Add("n3");
        }
    }
}
