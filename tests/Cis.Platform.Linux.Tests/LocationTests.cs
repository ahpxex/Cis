using System.Collections.Concurrent;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Where the computer is (<see cref="LinuxLocation"/>), from a GeoClue of the test's own outside a sandbox and a portal
/// of the test's own in one, whose agent and dialog the test plays: no one is asked, and nothing learns where the
/// computer running the tests is.
/// </summary>
public sealed class LocationTests
{
    private const string App = "org.example.Mapper";

    private static readonly DateTimeOffset s_time = new(2026, 12, 25, 1, 2, 3, 456, TimeSpan.Zero);
    private static readonly Location s_museum = new(48.8606, 2.3376, 25, 35.5, s_time);

    [Fact]
    public async Task GeoClue_is_asked_for_the_app_by_its_desktop_file_and_a_denied_app_is_told_nothing()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var clue = await FakeGeoClue.StartAsync(desktop.Bus);
        using var location = new LinuxLocation(await desktop.HostAsync(), () => Task.FromResult<DBusConnection?>(desktop.App), null, App);
        using var permissions = new LinuxPermissions(await desktop.HostAsync(), null, () => location);

        Assert.Equal(PermissionStatus.NotDetermined, await desktop.Ui.Run(() => permissions.Status(PermissionKind.Location)));
        var exception = await Assert.ThrowsAsync<PermissionRequiredException>(() => desktop.Ui.Run(() => location.Start(LocationAccuracy.City, _ => { }, _ => { })));
        Assert.Equal(PermissionKind.Location, exception.Permission);
        Assert.Empty(clue.Clients);

        clue.Refuses = true;
        Assert.Equal(PermissionStatus.Denied, await desktop.Ui.Run(() => permissions.RequestAsync(PermissionKind.Location)));
        Assert.Equal(PermissionStatus.Denied, await desktop.Ui.Run(() => permissions.Status(PermissionKind.Location)));
        var client = Assert.Single(clue.Clients).Value;
        Assert.Equal(App, client.Properties["DesktopId"].AsString());
        Assert.Equal(GeoClue.ExactLevel, client.Properties["RequestedAccuracyLevel"].AsUInt32());

        clue.Refuses = false;
        Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(() => permissions.RequestAsync(PermissionKind.Location)));
        // Known now: no client is made to ask again, and those made are gone.
        Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(() => permissions.RequestAsync(PermissionKind.Location)));
        Assert.Equal(2, clue.Clients.Count);
        await BusChecks.Until(() => clue.Deleted.Count == 2, "the clients that asked to be deleted");
        Assert.Equal(0, await desktop.Ui.Run(() => location.SourceCount));
        Assert.Empty(desktop.Logged);
    }

    [Fact]
    public async Task GeoClues_locations_are_told_until_the_app_ends_it()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var clue = await FakeGeoClue.StartAsync(desktop.Bus);
        using var location = await AllowedAsync(desktop);
        var moved = new ConcurrentQueue<Location>();
        var failed = new ConcurrentQueue<string>();
        var updates = await desktop.Ui.Run(() => location.Start(LocationAccuracy.Street, moved.Enqueue, failed.Enqueue));
        await BusChecks.Until(() => clue.Clients.Count == 2 && clue.Started.Count == 2, "the client to start");
        var client = clue.Started.Last();
        Assert.Equal(GeoClue.StreetLevel, clue.Clients[client].Properties["RequestedAccuracyLevel"].AsUInt32());
        Assert.Equal(50u, clue.Clients[client].Properties["DistanceThreshold"].AsUInt32());

        clue.Tell(client, s_museum);
        await BusChecks.Until(() => moved.Count == 1, "the location");
        // An altitude it doesn't know, and a place that is none on earth, which isn't told.
        clue.Tell(client, s_museum with { Latitude = 200 });
        clue.Tell(client, s_museum with { Latitude = 48.87, Altitude = null });
        await BusChecks.Until(() => moved.Count == 2, "the next location");
        Assert.Equal([s_museum, s_museum with { Latitude = 48.87, Altitude = null }], moved);

        await desktop.Ui.Run(updates.Dispose);
        await BusChecks.Until(() => clue.Deleted.Contains(client), "the client to be deleted");
        clue.Tell(client, s_museum);
        await Waits.RoundTripAsync(clue.Connection, desktop.App);
        await desktop.Ui.Run(() => { });
        Assert.Equal(2, moved.Count);
        Assert.Empty(failed);
        Assert.Empty(desktop.Logged);
    }

    [Fact]
    public async Task The_app_hears_once_that_the_user_took_it_back_or_the_service_stopped()
    {
        using var desktop = await DesktopFixture.StartAsync();
        var clue = await FakeGeoClue.StartAsync(desktop.Bus);
        using var location = await AllowedAsync(desktop);
        var failed = new ConcurrentQueue<string>();
        var first = await desktop.Ui.Run(() => location.Start(LocationAccuracy.City, _ => { }, reason => failed.Enqueue("first: " + reason)));
        await BusChecks.Until(() => clue.Started.Count == 2, "the first client to start");
        _ = await desktop.Ui.Run(() => location.Start(LocationAccuracy.City, _ => { }, reason => failed.Enqueue("second: " + reason)));
        await BusChecks.Until(() => clue.Started.Count == 3, "the second client to start");
        // The answers to starting them are read before what comes after.
        await Waits.RoundTripAsync(clue.Connection, desktop.App);
        await BusChecks.Until(async () =>
        {
            clue.Deactivate(clue.Started.ElementAt(1));
            await Task.Delay(20, TestContext.Current.CancellationToken);
            return !failed.IsEmpty;
        }, "the first to fail");
        Assert.StartsWith("first: The user doesn't let the app know", Assert.Single(failed), StringComparison.Ordinal);
        await desktop.Ui.Run(first.Dispose);

        clue.Dispose();
        await BusChecks.Until(() => failed.Count == 2, "the second to fail");
        Assert.Equal("second: The computer's location service stopped.", failed.Last());
        Assert.Equal(0, await desktop.Ui.Run(() => location.SourceCount));
    }

    [Fact]
    public async Task Without_a_system_bus_or_GeoClue_asking_leaves_the_answer_open_and_says_why_in_the_log()
    {
        using var desktop = await DesktopFixture.StartAsync();
        foreach (var bus in new DBusConnection?[] { null, desktop.App })
        {
            using var location = new LinuxLocation(await desktop.HostAsync(), () => Task.FromResult(bus), null, App);
            Assert.Equal(PermissionStatus.NotDetermined, await desktop.Ui.Run(location.RequestAsync));
        }
        Assert.Equal(2, desktop.Logged.Count);
    }

    [Fact]
    public async Task A_sandboxed_apps_permission_is_what_the_portals_store_keeps()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await PortalAsync(desktop.Bus, []);
        using var store = await FakePermissionStore.StartAsync(desktop.Bus);
        store.Location["org.example.Allowed"] = ["EXACT", "12"];
        store.Location["org.example.Refused"] = ["NONE", "0"];
        store.Location["org.example.Odd"] = ["EXACT"];
        foreach (var (app, expected) in new[]
        {
            ("org.example.Allowed", PermissionStatus.Granted), ("org.example.Refused", PermissionStatus.Denied),
            ("org.example.Odd", PermissionStatus.NotDetermined), (App, PermissionStatus.NotDetermined),
        })
        {
            var host = await desktop.HostAsync(sandboxed: true, sandboxAppId: app);
            Assert.Equal(expected, (await host.ServicesAsync()).LocationPermission);
            using var location = new LinuxLocation(host, NoSystemBus, app, app);
            Assert.Equal(expected, await desktop.Ui.Run(() => location.Status));
        }

        using var followed = new LinuxLocation(await desktop.HostAsync(sandboxed: true, sandboxAppId: "org.example.Allowed"), NoSystemBus, "org.example.Allowed", "x");
        await BusChecks.Until(async () =>
        {
            store.Changed(PermissionStore.LocationTable, PermissionStore.LocationEntry, false, ("org.example.Allowed", ["NONE", "0"]));
            return await desktop.Ui.Run(() => followed.Status) == PermissionStatus.Denied;
        }, "the user's change in the desktop's settings");
        Assert.Empty(portal.Calls);
    }

    [Fact]
    public async Task In_a_sandbox_the_portals_session_asks_and_tells()
    {
        using var desktop = await DesktopFixture.StartAsync();
        var closed = new ConcurrentQueue<string>();
        using var portal = await PortalAsync(desktop.Bus, closed);
        using var location = new LinuxLocation(await desktop.HostAsync(sandboxed: true, sandboxAppId: App), NoSystemBus, App, App);

        var refused = desktop.Ui.Run(location.RequestAsync);
        Assert.Equal("CreateSession", (await portal.NextCallAsync()).Method);
        var start = await portal.NextCallAsync();
        Assert.Equal(("Start", "wayland:test-window"), (start.Method, start.Arguments[1].AsString()));
        portal.Respond(start, 1);
        // As the portal does once it refused, which mustn't be taken for the answer.
        Close(portal, start.Arguments[0].AsString());
        Assert.Equal(PermissionStatus.Denied, await refused);

        portal.AutoRespond = call => (0, []);
        Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(location.RequestAsync));
        await BusChecks.Until(() => closed.Count == 2, "both sessions to be closed");

        var moved = new ConcurrentQueue<Location>();
        var failed = new ConcurrentQueue<string>();
        _ = await desktop.Ui.Run(() => location.Start(LocationAccuracy.City, moved.Enqueue, failed.Enqueue));
        await BusChecks.Until(() => portal.Calls.Count(c => c.Method == "Start") == 3, "the session to start");
        var create = portal.Calls.Last(c => c.Method == "CreateSession");
        Assert.True(create.Arguments[0].TryGetValue("accuracy", out var level) && level.WithoutVariants().AsUInt32() == LocationPortal.CityLevel);
        Assert.True(create.Arguments[0].TryGetValue("distance-threshold", out var distance) && distance.WithoutVariants().AsUInt32() == 1000);
        var session = portal.Calls.Last(c => c.Method == "Start").Arguments[0].AsString();
        Tell(portal, "/org/freedesktop/portal/desktop/session/1_2/another", s_museum with { Latitude = 1 });
        Tell(portal, session, s_museum);
        await BusChecks.Until(() => !moved.IsEmpty, "the location");
        Assert.Equal(s_museum, Assert.Single(moved));

        await BusChecks.Until(async () =>
        {
            Close(portal, session);
            await Task.Delay(20, TestContext.Current.CancellationToken);
            return !failed.IsEmpty;
        }, "the app to hear the session ended");
        Assert.Equal("The desktop stopped telling the app where the computer is.", Assert.Single(failed));
        Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(() => location.Status));
        Assert.Empty(desktop.Logged);
    }

    [Fact]
    public async Task A_portal_whose_location_is_turned_off_denies_and_an_app_that_exits_takes_the_dialog_away()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await PortalAsync(desktop.Bus, []);
        var location = new LinuxLocation(await desktop.HostAsync(sandboxed: true, sandboxAppId: App), NoSystemBus, App, App);
        portal.Fail = call => call.Method == "Start" ? new DBusException(LocationPortal.NotAllowedError, "Location services disabled") : null;
        Assert.Equal(PermissionStatus.Denied, await desktop.Ui.Run(location.RequestAsync));

        portal.Fail = null;
        var asking = desktop.Ui.Run(location.RequestAsync);
        await BusChecks.Until(() => portal.Calls.Count(c => c.Method == "Start") == 2, "the user to be asked");
        var start = portal.Calls.Last(c => c.Method == "Start");
        await Waits.RoundTripAsync(portal.Connection, desktop.App);
        await desktop.Ui.Run(location.Dispose);
        Assert.Equal(PermissionStatus.Denied, await asking);
        await BusChecks.Until(() => portal.WasClosed(start), "the request to be closed");
        Assert.Empty(desktop.Logged);
    }

    [Fact]
    public async Task The_platform_tells_the_location_where_the_system_bus_has_GeoClue()
    {
        using var bus = new PrivateBus();
        bus.Require();
        using var system = new PrivateBus();
        await using (var without = await ShellSession.StartAsync(bus, system))
        {
            Assert.Null(await without.Ui.Run(() => without.Platform.Location));
            Assert.Equal(PermissionStatus.Denied, await without.Ui.Run(() => without.Platform.Permissions!.Status(PermissionKind.Location)));
        }
        using var clue = await FakeGeoClue.StartAsync(system);
        await using var session = await ShellSession.StartAsync(bus, system);
        Assert.NotNull(await session.Ui.Run(() => session.Platform.Location));
        Assert.Equal(PermissionStatus.Granted, await session.Ui.Run(() => session.Platform.Permissions!.RequestAsync(PermissionKind.Location)));
        Assert.Equal(LinuxApp.Id, Assert.Single(clue.Clients).Value.Properties["DesktopId"].AsString());
        await session.StopAsync();
        Assert.Null(await session.Ui.Run(() => session.Platform.Location));
    }

    [Fact]
    public void A_place_is_read_as_GeoClue_and_the_portal_write_it()
    {
        Assert.Equal(new GeoPosition(48.8606, 2.3376, 25, 35.5, s_time), GeoPosition.Read(Properties(s_museum)));
        Assert.Null(GeoPosition.Read(DBusValue.Dictionary(KeyValuePair.Create("Latitude", DBusValue.Double(1)))));
        Assert.Null(GeoPosition.Read(DBusValue.Dictionary(KeyValuePair.Create("Latitude", DBusValue.Double(double.NaN)), KeyValuePair.Create("Longitude", DBusValue.Double(1)))));
        var odd = GeoPosition.Read(DBusValue.Dictionary(
            KeyValuePair.Create("Latitude", DBusValue.Double(1)), KeyValuePair.Create("Longitude", DBusValue.Double(2)),
            KeyValuePair.Create("Altitude", DBusValue.String("high")),
            KeyValuePair.Create("Timestamp", DBusValue.Struct(DBusValue.UInt64(ulong.MaxValue), DBusValue.UInt64(0)))));
        Assert.Equal(new GeoPosition(1, 2, double.MaxValue, null, null), odd);
        // Found out now, as far as is known.
        Assert.Equal(s_time, LinuxLocation.Read(odd!.Value, s_time)!.Value.Time);
    }

    private static Task<DBusConnection?> NoSystemBus() => Task.FromResult<DBusConnection?>(null);

    /// <summary>The location of an app the user allowed it, asked for in this run.</summary>
    private static async Task<LinuxLocation> AllowedAsync(DesktopFixture desktop)
    {
        var location = new LinuxLocation(await desktop.HostAsync(), () => Task.FromResult<DBusConnection?>(desktop.App), null, App);
        Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(location.RequestAsync));
        return location;
    }

    /// <summary>A portal with Location, whose sessions tell <paramref name="closed"/> when the app closes them.</summary>
    private static async Task<FakeDesktopPortal> PortalAsync(PrivateBus bus, ConcurrentQueue<string> closed)
    {
        FakeDesktopPortal? portal = null;
        var session = new DBusInterfaceInfo(GlobalShortcutsPortal.SessionInterface, [new DBusMethodInfo("Close")]);
        portal = await FakeDesktopPortal.StartAsync(bus, new FakePortalInterface(PortalInterfaces.Location, 1,
            new FakePortalMethod("CreateSession", "a{sv}", MakesRequest: false)
            {
                Answer = (call, answer) =>
                {
                    Assert.True(call.Arguments[0].TryGetValue("session_handle_token", out var token));
                    var path = PortalRequest.SessionPath(call.Sender, token.WithoutVariants().AsString());
                    portal!.Connection.RegisterObject(path, DBusObject.Of(new TestInterface(session, close =>
                    {
                        closed.Enqueue(path);
                        close.ReplyEmpty();
                        return true;
                    })));
                    var reply = answer.CreateReply("o");
                    reply.WriteObjectPath(path);
                    answer.Reply(reply);
                },
            },
            new FakePortalMethod("Start", "osa{sv}")));
        return portal;
    }

    private static void Tell(FakeDesktopPortal portal, string session, Location location)
    {
        var signal = DBusMessageWriter.Signal(PortalRequest.PortalPath, PortalInterfaces.Location, "LocationUpdated", "oa{sv}");
        signal.WriteObjectPath(session);
        signal.WriteValue(Properties(location));
        portal.Connection.Send(signal);
    }

    private static void Close(FakeDesktopPortal portal, string session) =>
        portal.Connection.Send(DBusMessageWriter.Signal(session, GlobalShortcutsPortal.SessionInterface, "Closed", ""));

    private static DBusValue Properties(Location location) => DBusValue.Dictionary(
        KeyValuePair.Create("Latitude", DBusValue.Double(location.Latitude)),
        KeyValuePair.Create("Longitude", DBusValue.Double(location.Longitude)),
        KeyValuePair.Create("Accuracy", DBusValue.Double(location.Accuracy)),
        KeyValuePair.Create("Altitude", DBusValue.Double(location.Altitude ?? double.MinValue)),
        KeyValuePair.Create("Timestamp", DBusValue.Struct(
            DBusValue.UInt64((ulong)location.Time.ToUnixTimeSeconds()), DBusValue.UInt64((ulong)(location.Time.Millisecond * 1000) + (ulong)location.Time.Microsecond))));

    /// <summary>GeoClue as far as the backend uses it: its manager, each client it makes with what is set on it, and the locations told.</summary>
    private sealed class FakeGeoClue : IDisposable
    {
        private static readonly DBusInterfaceInfo s_manager = new(GeoClue.ManagerInterface,
            [new DBusMethodInfo("CreateClient", [], [new("client", "o")]), new DBusMethodInfo("DeleteClient", [new("client", "o")], [])]);

        private static readonly DBusInterfaceInfo s_client = new(GeoClue.ClientInterface,
            [new DBusMethodInfo("Start"), new DBusMethodInfo("Stop")],
            [new DBusSignalInfo("LocationUpdated", [new("old", "o"), new("new", "o")])],
            [
                new DBusPropertyInfo("DesktopId", "s", DBusPropertyAccess.ReadWrite),
                new DBusPropertyInfo("RequestedAccuracyLevel", "u", DBusPropertyAccess.ReadWrite),
                new DBusPropertyInfo("DistanceThreshold", "u", DBusPropertyAccess.ReadWrite),
            ]);

        private static readonly DBusInterfaceInfo s_location = new(GeoClue.LocationInterface, properties:
        [
            new DBusPropertyInfo("Latitude", "d"), new DBusPropertyInfo("Longitude", "d"), new DBusPropertyInfo("Accuracy", "d"),
            new DBusPropertyInfo("Altitude", "d"), new DBusPropertyInfo("Timestamp", "(tt)"),
        ]);

        private int _locations;

        private FakeGeoClue(DBusConnection connection) => Connection = connection;

        public DBusConnection Connection { get; }

        /// <summary>The clients made, by path.</summary>
        public ConcurrentDictionary<string, TestInterface> Clients { get; } = [];

        /// <summary>The clients started, in order.</summary>
        public ConcurrentQueue<string> Started { get; } = [];

        public ConcurrentQueue<string> Deleted { get; } = [];

        /// <summary>Whether the user, asked by the agent, doesn't allow it.</summary>
        public bool Refuses { get; set; }

        public static async Task<FakeGeoClue> StartAsync(PrivateBus bus)
        {
            var clue = new FakeGeoClue(await bus.ConnectAsync().Within());
            clue.Connection.RegisterObject(GeoClue.ManagerPath, DBusObject.Of(new TestInterface(s_manager, clue.OnManagerCall)));
            Assert.Equal(DBusRequestNameReply.PrimaryOwner, await clue.Connection.RequestNameAsync(GeoClue.Name).Within());
            return clue;
        }

        private bool OnManagerCall(DBusMethodCall call)
        {
            if (call.Member == "DeleteClient")
            {
                Deleted.Enqueue(call.GetReader().ReadObjectPath());
                call.ReplyEmpty();
                return true;
            }
            var path = $"/org/freedesktop/GeoClue2/Client/{Clients.Count + 1}";
            var client = new TestInterface(s_client, start =>
            {
                Assert.Equal("Start", start.Member);
                if (Refuses)
                {
                    start.ReplyError(DBusErrors.AccessDenied, "Access denied");
                    return true;
                }
                Started.Enqueue(path);
                start.ReplyEmpty();
                return true;
            });
            Clients[path] = client;
            Connection.RegisterObject(path, DBusObject.Of(client));
            var reply = call.CreateReply("o");
            reply.WriteObjectPath(path);
            call.Reply(reply);
            return true;
        }

        public void Tell(string client, Location location)
        {
            var path = $"{client}/Location/{++_locations}";
            var place = new TestInterface(s_location);
            foreach (var property in s_location.Properties)
            {
                Assert.True(Properties(location).TryGetValue(property.Name, out var value));
                place.Properties[property.Name] = value.WithoutVariants();
            }
            Connection.RegisterObject(path, DBusObject.Of(place));
            var signal = DBusMessageWriter.Signal(client, GeoClue.ClientInterface, "LocationUpdated", "oo");
            signal.WriteObjectPath("/");
            signal.WriteObjectPath(path);
            Connection.Send(signal);
        }

        /// <summary>GeoClue stops the client, as when the user turns the location off.</summary>
        public void Deactivate(string client) =>
            Connection.EmitPropertiesChanged(client, GeoClue.ClientInterface, [KeyValuePair.Create("Active", DBusValue.Boolean(false))]);

        public void Dispose() => Connection.Dispose();
    }
}
