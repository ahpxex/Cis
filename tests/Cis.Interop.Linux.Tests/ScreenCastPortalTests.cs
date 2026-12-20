namespace Cis.Interop.Linux.Tests;

/// <summary>
/// The portal's ScreenCast (<see cref="ScreenCastPortal"/>) against a fake portal on the private bus: the session's
/// three requests and their options, the streams read from <c>Start</c>'s results, the user cancelling, the portal
/// closing the session, the PipeWire connection's descriptor, and the permission store read beside it.
/// </summary>
public sealed class ScreenCastPortalTests(PrivateBus bus) : IClassFixture<PrivateBus>
{
    private static FakePortalInterface ScreenCast(Action<PortalCall, DBusMethodCall>? openRemote = null) =>
        new(PortalInterfaces.ScreenCast, 5,
            new FakePortalMethod("CreateSession", "a{sv}"),
            new FakePortalMethod("SelectSources", "oa{sv}"),
            new FakePortalMethod("Start", "osa{sv}"),
            new FakePortalMethod("OpenPipeWireRemote", "oa{sv}", MakesRequest: false, OutSignature: "h") { Answer = openRemote })
        {
            Properties = new Dictionary<string, DBusValue>
            {
                ["AvailableSourceTypes"] = DBusValue.UInt32(3),
                ["AvailableCursorModes"] = DBusValue.UInt32(7),
            },
        };

    /// <summary>The streams of a monitor at (1280, 0) and a window, as GNOME's portal describes them.</summary>
    private static DBusValue Streams => DBusValue.Array("(ua{sv})",
        DBusValue.Struct(DBusValue.UInt32(57), DBusValue.Dictionary(
            KeyValuePair.Create("source_type", DBusValue.UInt32(1)),
            KeyValuePair.Create("position", DBusValue.Struct(DBusValue.Int32(1280), DBusValue.Int32(0))),
            KeyValuePair.Create("size", DBusValue.Struct(DBusValue.Int32(1920), DBusValue.Int32(1080))),
            KeyValuePair.Create("id", DBusValue.String("0")),
            KeyValuePair.Create("mapping_id", DBusValue.String("DP-1")))),
        DBusValue.Struct(DBusValue.UInt32(58), DBusValue.Dictionary(
            KeyValuePair.Create("source_type", DBusValue.UInt32(2)),
            KeyValuePair.Create("size", DBusValue.Struct(DBusValue.Int32(800), DBusValue.Int32(600))))));

    /// <summary>Answers each request of a session as the user choosing <see cref="Streams"/> does, or cancels <paramref name="cancelled"/>.</summary>
    private static (uint Code, KeyValuePair<string, DBusValue>[] Results)? Answer(PortalCall call, string? cancelled = null)
    {
        if (call.Method == cancelled) return (1u, []);
        return call.Method switch
        {
            "CreateSession" => (0u, [KeyValuePair.Create("session_handle", DBusValue.String(PortalRequest.SessionPath(call.Sender, call.Options["session_handle_token"].AsString())))]),
            "Start" => (0u, [KeyValuePair.Create("streams", Streams)]),
            _ => (0u, []),
        };
    }

    [Fact]
    public async Task Without_the_interface_there_is_no_screen_cast()
    {
        bus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(bus, new FakePortalInterface(PortalInterfaces.Camera, 1));
        using var connection = await bus.ConnectAsync().Within();
        Assert.Null(await ScreenCastPortal.OpenAsync(connection, null, TestContext.Current.CancellationToken).Within());
    }

    [Fact]
    public async Task A_session_selects_what_may_be_chosen_and_gives_the_streams_of_what_was_chosen()
    {
        bus.Require();
        using var remote = File.OpenHandle("/dev/null");
        using var portal = await FakeDesktopPortal.StartAsync(bus, ScreenCast((_, call) =>
        {
            var reply = call.CreateReply("h");
            reply.WriteUnixFd(remote);
            call.Reply(reply);
        }));
        portal.AutoRespond = call => Answer(call);
        using var connection = await bus.ConnectAsync().Within();
        var screenCast = await ScreenCastPortal.OpenAsync(connection, null, TestContext.Current.CancellationToken).Within();
        Assert.NotNull(screenCast);
        Assert.Equal(5u, screenCast.Version);
        Assert.Equal(ScreenCastSources.Monitor | ScreenCastSources.Window, screenCast.AvailableSources);
        Assert.Equal(ScreenCastCursorModes.Hidden | ScreenCastCursorModes.Embedded | ScreenCastCursorModes.Metadata, screenCast.AvailableCursorModes);

        using var session = await screenCast.StartAsync(ScreenCastSources.Monitor | ScreenCastSources.Window, multiple: true, ScreenCastCursorModes.Embedded,
            "wayland:handle", TestContext.Current.CancellationToken).Within();
        Assert.NotNull(session);
        var create = portal.Calls[0];
        Assert.Equal("CreateSession", create.Method);
        Assert.Equal(PortalRequest.SessionPath(connection.UniqueName!, create.Options["session_handle_token"].AsString()), session.Handle);
        var select = portal.Calls[1];
        Assert.Equal("SelectSources", select.Method);
        Assert.Equal(session.Handle, select.Arguments[0].AsString());
        Assert.Equal(3u, select.Options["types"].AsUInt32());
        Assert.True(select.Options["multiple"].AsBoolean());
        Assert.Equal(2u, select.Options["cursor_mode"].AsUInt32());
        var start = portal.Calls[2];
        Assert.Equal("Start", start.Method);
        Assert.Equal("wayland:handle", start.Arguments[1].AsString());

        Assert.Equal(
            [
                new ScreenCastStream(57, ScreenCastSources.Monitor, "0", (1280, 0), (1920, 1080), "DP-1"),
                new ScreenCastStream(58, ScreenCastSources.Window, null, null, (800, 600), null),
            ],
            session.Streams);
        using var pipeWire = await session.OpenPipeWireRemoteAsync(TestContext.Current.CancellationToken).Within();
        Assert.False(pipeWire.IsInvalid);
        Assert.Equal("OpenPipeWireRemote", portal.Calls[3].Method);
        Assert.Equal(session.Handle, portal.Calls[3].Arguments[0].AsString());
    }

    [Theory]
    [InlineData("SelectSources")]
    [InlineData("Start")]
    public async Task A_chooser_the_user_cancels_gives_no_session_and_closes_the_one_made(string cancelled)
    {
        bus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(bus, ScreenCast());
        portal.AutoRespond = call => Answer(call, cancelled);
        using var closes = await SessionCloses.StartAsync(portal);
        using var connection = await bus.ConnectAsync().Within();
        var screenCast = (await ScreenCastPortal.OpenAsync(connection, null, TestContext.Current.CancellationToken).Within())!;
        Assert.Null(await screenCast.StartAsync(ScreenCastSources.Monitor, multiple: false, ScreenCastCursorModes.None, "", TestContext.Current.CancellationToken).Within());
        var created = PortalRequest.SessionPath(connection.UniqueName!, portal.Calls[0].Options["session_handle_token"].AsString());
        await Waits.UntilAsync(() => closes.Closed.Contains(created), "the session to be closed");
        // No cursor mode asked for: the backend's own.
        Assert.False(portal.Calls[1].Options.ContainsKey("cursor_mode"));
    }

    [Fact]
    public async Task A_request_the_portal_ends_without_an_answer_fails()
    {
        bus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(bus, ScreenCast());
        portal.AutoRespond = call => call.Method == "Start" ? (2u, []) : Answer(call);
        using var connection = await bus.ConnectAsync().Within();
        var screenCast = (await ScreenCastPortal.OpenAsync(connection, null, TestContext.Current.CancellationToken).Within())!;
        var failure = await Assert.ThrowsAsync<DBusException>(() => screenCast.StartAsync(ScreenCastSources.Monitor, false, ScreenCastCursorModes.None, "", TestContext.Current.CancellationToken).Within());
        Assert.Equal(DBusErrors.Failed, failure.ErrorName);
    }

    [Fact]
    public async Task Cancelling_while_the_chooser_shows_closes_it()
    {
        bus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(bus, ScreenCast());
        // Start is left unanswered: the chooser stays up.
        portal.AutoRespond = call => call.Method == "Start" ? null : Answer(call);
        using var connection = await bus.ConnectAsync().Within();
        var screenCast = (await ScreenCastPortal.OpenAsync(connection, null, TestContext.Current.CancellationToken).Within())!;
        using var cancel = new CancellationTokenSource();
        var starting = screenCast.StartAsync(ScreenCastSources.Monitor, false, ScreenCastCursorModes.None, "", cancel.Token);
        await Waits.UntilAsync(() => portal.Calls.Any(c => c.Method == "Start"), "the chooser to show");
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starting.Within());
        var start = portal.Calls.Single(c => c.Method == "Start");
        await Waits.UntilAsync(() => portal.WasClosed(start), "the chooser's request to be closed");
    }

    [Fact]
    public async Task The_portal_closing_the_session_is_told_once_and_ends_it()
    {
        bus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(bus, ScreenCast());
        portal.AutoRespond = call => Answer(call);
        using var closes = await SessionCloses.StartAsync(portal);
        using var connection = await bus.ConnectAsync().Within();
        var screenCast = (await ScreenCastPortal.OpenAsync(connection, null, TestContext.Current.CancellationToken).Within())!;
        using var session = (await screenCast.StartAsync(ScreenCastSources.Monitor, false, ScreenCastCursorModes.None, "", TestContext.Current.CancellationToken).Within())!;
        var told = 0;
        session.Closed += () => Interlocked.Increment(ref told);
        // Another session's end isn't this one's.
        portal.Connection.Send(DBusMessageWriter.Signal(PortalRequest.SessionPath(connection.UniqueName!, "other"), ScreenCastPortal.SessionInterface, "Closed"));
        portal.Connection.Send(DBusMessageWriter.Signal(session.Handle, ScreenCastPortal.SessionInterface, "Closed"));
        portal.Connection.Send(DBusMessageWriter.Signal(session.Handle, ScreenCastPortal.SessionInterface, "Closed"));
        await Waits.UntilAsync(() => session.IsClosed, "the session to end");
        await Waits.RoundTripAsync(portal.Connection, connection);
        Assert.Equal(1, Volatile.Read(ref told));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.OpenPipeWireRemoteAsync(TestContext.Current.CancellationToken));
        // Ended by the portal, it isn't closed again by the app.
        session.Dispose();
        await Waits.RoundTripAsync(connection, portal.Connection);
        Assert.DoesNotContain(session.Handle, closes.Closed);
    }

    [Fact]
    public void Streams_without_what_the_portal_may_leave_out_are_read_with_nothing_for_it()
    {
        var streams = DBusValue.Array("(ua{sv})",
            DBusValue.Struct(DBusValue.UInt32(9), DBusValue.Dictionary()),
            DBusValue.Struct(DBusValue.UInt32(10), DBusValue.Dictionary(
                KeyValuePair.Create("size", DBusValue.Struct(DBusValue.Int32(0), DBusValue.Int32(600))),
                KeyValuePair.Create("source_type", DBusValue.String("monitor")))));
        Assert.Equal(
            [new ScreenCastStream(9, ScreenCastSources.None, null, null, null, null), new ScreenCastStream(10, ScreenCastSources.None, null, null, null, null)],
            ScreenCastPortal.ReadStreams(streams));
        Assert.Empty(ScreenCastPortal.ReadStreams(DBusValue.StringArray("not streams")));
    }

    [Fact]
    public async Task The_permission_store_gives_an_apps_answer_and_nothing_for_an_entry_or_app_it_hasnt()
    {
        bus.Require();
        using var connection = await bus.ConnectAsync().Within();
        using var store = await bus.ConnectAsync().Within();
        var lookups = new List<(string Table, string Id)>();
        var implementation = new TestInterface(new DBusInterfaceInfo(PermissionStore.Interface,
            [new DBusMethodInfo("Lookup", [new("table", "s"), new("id", "s")], [new("permissions", "a{sas}"), new("data", "v")])]), call =>
            {
                var reader = call.GetReader();
                var (table, id) = (reader.ReadString(), reader.ReadString());
                lock (lookups) lookups.Add((table, id));
                if (id != PermissionStore.CameraEntry)
                {
                    call.ReplyError(PermissionStore.NotFoundError, "No entry camera2");
                    return true;
                }
                var reply = call.CreateReply("a{sas}v");
                reply.WriteValue(DBusValue.Array("{sas}",
                    DBusValue.DictEntry(DBusValue.String("org.example.Allowed"), DBusValue.StringArray("yes")),
                    DBusValue.DictEntry(DBusValue.String("org.example.Refused"), DBusValue.StringArray("no"))));
                reply.WriteVariant(DBusValue.Byte(0));
                call.Reply(reply);
                return true;
            });
        using var registration = store.RegisterObject(PermissionStore.Path, DBusObject.Of(implementation));
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await store.RequestNameAsync(PermissionStore.Name, cancellationToken: TestContext.Current.CancellationToken).Within());

        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(["yes"], await PermissionStore.LookupAsync(connection, PermissionStore.DevicesTable, PermissionStore.CameraEntry, "org.example.Allowed", ct).Within());
        Assert.Equal(["no"], await PermissionStore.LookupAsync(connection, PermissionStore.DevicesTable, PermissionStore.CameraEntry, "org.example.Refused", ct).Within());
        Assert.Null(await PermissionStore.LookupAsync(connection, PermissionStore.DevicesTable, PermissionStore.CameraEntry, "org.example.Unasked", ct).Within());
        Assert.Null(await PermissionStore.LookupAsync(connection, PermissionStore.DevicesTable, "camera2", "org.example.Allowed", ct).Within());
        Assert.Equal((PermissionStore.DevicesTable, PermissionStore.CameraEntry), lookups[0]);
    }

    /// <summary>The sessions the app closed (<c>org.freedesktop.portal.Session.Close</c>), as the portal hears them.</summary>
    private sealed class SessionCloses : IDisposable
    {
        private readonly IDisposable _registration;
        private readonly List<string> _closed = [];

        private SessionCloses(IDisposable registration) => _registration = registration;

        public IReadOnlyList<string> Closed
        {
            get
            {
                lock (_closed) return [.. _closed];
            }
        }

        public static Task<SessionCloses> StartAsync(FakeDesktopPortal portal)
        {
            SessionCloses? closes = null;
            var registration = portal.Connection.RegisterObjectTree(PortalRequest.SessionPathPrefix.TrimEnd('/'), DBusObject.Of(new TestInterface(
                new DBusInterfaceInfo(ScreenCastPortal.SessionInterface, [new DBusMethodInfo("Close")]), call =>
                {
                    lock (closes!._closed) closes._closed.Add(call.Path);
                    call.ReplyEmpty();
                    return true;
                })));
            closes = new SessionCloses(registration);
            return Task.FromResult(closes);
        }

        public void Dispose() => _registration.Dispose();
    }
}
