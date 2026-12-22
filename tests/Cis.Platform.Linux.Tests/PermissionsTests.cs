using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The permissions as Linux's desktops keep them (<see cref="LinuxPermissions"/>): an app outside a sandbox is asked
/// nothing; a sandboxed one's camera is the desktop portal's, read from a permission store and a Camera portal of the
/// test's own.
/// </summary>
public sealed class PermissionsTests
{
    private const string Allowed = "org.example.Allowed";
    private const string Refused = "org.example.Refused";
    private const string Unasked = "org.example.Unasked";

    private static readonly PermissionKind[] s_kinds = [PermissionKind.Camera, PermissionKind.Microphone, PermissionKind.ScreenRecording, PermissionKind.Accessibility];

    [Fact]
    public async Task Outside_a_sandbox_everything_is_granted_and_nothing_is_asked()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await CameraPortalAsync(desktop.Bus);
        using var permissions = new LinuxPermissions(await desktop.HostAsync(), sandboxAppId: null);
        foreach (var kind in s_kinds)
        {
            Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(() => permissions.Status(kind)));
            Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(() => permissions.RequestAsync(kind)));
        }
        Assert.DoesNotContain(portal.Calls, call => call.Method == "AccessCamera");
        Assert.False(await desktop.Ui.Run(() => permissions.HasPortalCameras));
    }

    [Fact]
    public async Task A_sandbox_without_the_portals_camera_has_only_its_own_devices_and_asks_nothing()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var permissions = new LinuxPermissions(await desktop.HostAsync(sandboxed: true, sandboxAppId: Allowed), Allowed);
        foreach (var kind in s_kinds)
        {
            Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(() => permissions.Status(kind)));
            Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(() => permissions.RequestAsync(kind)));
        }
    }

    [Fact]
    public async Task A_sandboxed_apps_camera_is_what_the_store_keeps_of_its_answer()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await CameraPortalAsync(desktop.Bus);
        using var store = await FakePermissionStore.StartAsync(desktop.Bus);
        store.Answers[Allowed] = "yes";
        store.Answers[Refused] = "no";
        foreach (var (app, expected) in new[] { (Allowed, PermissionStatus.Granted), (Refused, PermissionStatus.Denied), (Unasked, PermissionStatus.NotDetermined) })
        {
            var host = await desktop.HostAsync(sandboxed: true, sandboxAppId: app);
            Assert.Equal(expected, (await host.ServicesAsync()).CameraPermission);
            using var permissions = new LinuxPermissions(host, app);
            Assert.Equal(expected, await desktop.Ui.Run(() => permissions.Status(PermissionKind.Camera)));
            // Only then are the cameras the portal's to show.
            Assert.Equal(expected == PermissionStatus.Granted, await desktop.Ui.Run(() => permissions.HasPortalCameras));
            // What the portal doesn't keep stays granted.
            Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(() => permissions.Status(PermissionKind.Microphone)));
            Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(() => permissions.Status(PermissionKind.ScreenRecording)));
        }
        Assert.Equal((PermissionStore.DevicesTable, PermissionStore.CameraEntry), store.Lookups[0]);
        Assert.DoesNotContain(portal.Calls, call => call.Method == "AccessCamera");
        Assert.Empty(desktop.Logged);
    }

    [Fact]
    public async Task Where_the_sandbox_keeps_the_store_away_the_camera_is_not_determined_until_the_portal_is_asked()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await CameraPortalAsync(desktop.Bus);
        var host = await desktop.HostAsync(sandboxed: true, sandboxAppId: Allowed);
        Assert.Null((await host.ServicesAsync()).CameraPermission);
        using var permissions = new LinuxPermissions(host, Allowed);
        Assert.Equal(PermissionStatus.NotDetermined, await desktop.Ui.Run(() => permissions.Status(PermissionKind.Camera)));

        var asked = desktop.Ui.Run(() => permissions.RequestAsync(PermissionKind.Camera));
        var call = await portal.NextCallAsync();
        Assert.Equal((PortalInterfaces.Camera, "AccessCamera"), (call.Interface, call.Method));
        portal.Respond(call, 0);
        Assert.Equal(PermissionStatus.Granted, await asked);
        Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(() => permissions.Status(PermissionKind.Camera)));
        Assert.Empty(desktop.Logged);
    }

    [Fact]
    public async Task Asking_for_the_camera_reads_the_users_answer_and_a_request_the_portal_ended_changes_nothing()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await CameraPortalAsync(desktop.Bus);
        using var permissions = new LinuxPermissions(await desktop.HostAsync(sandboxed: true, sandboxAppId: Allowed), Allowed);

        var ended = desktop.Ui.Run(() => permissions.RequestAsync(PermissionKind.Camera));
        portal.Respond(await portal.NextCallAsync(), 2);
        Assert.Equal(PermissionStatus.NotDetermined, await ended);

        var refused = desktop.Ui.Run(() => permissions.RequestAsync(PermissionKind.Camera));
        portal.Respond(await portal.NextCallAsync(), 1);
        Assert.Equal(PermissionStatus.Denied, await refused);

        var ignored = desktop.Ui.Run(() => permissions.RequestAsync(PermissionKind.Camera));
        portal.Respond(await portal.NextCallAsync(), 2);
        Assert.Equal(PermissionStatus.Denied, await ignored);
    }

    [Fact]
    public async Task The_users_change_of_the_answer_in_the_desktops_settings_is_seen()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await CameraPortalAsync(desktop.Bus);
        using var store = await FakePermissionStore.StartAsync(desktop.Bus);
        store.Answers[Allowed] = "yes";
        using var permissions = new LinuxPermissions(await desktop.HostAsync(sandboxed: true, sandboxAppId: Allowed), Allowed);
        Assert.Equal(PermissionStatus.Granted, await desktop.Ui.Run(() => permissions.Status(PermissionKind.Camera)));

        // The store tells each change to everyone following it; the first reading started following, which takes a moment.
        await ChangedUntilAsync(desktop, permissions, store, PermissionStatus.Denied, deleted: false, (Allowed, "no"));
        // Another app's entry changing says nothing of this one's, but the entry as it is now is what counts.
        await ChangedUntilAsync(desktop, permissions, store, PermissionStatus.NotDetermined, deleted: false, (Refused, "no"));
        await ChangedUntilAsync(desktop, permissions, store, PermissionStatus.Granted, deleted: false, (Allowed, "yes"), (Refused, "no"));
        await ChangedUntilAsync(desktop, permissions, store, PermissionStatus.NotDetermined, deleted: true);
        Assert.Empty(desktop.Logged);
    }

    [Fact]
    public async Task The_platforms_permissions_are_the_model_the_media_read()
    {
        using var bus = new PrivateBus();
        bus.Require();
        await using var session = await ShellSession.StartAsync(bus);
        var permissions = await session.Ui.Run(() => session.Platform.Permissions);
        Assert.Same(session.Platform.PermissionModel, permissions);
        foreach (var kind in s_kinds) Assert.Equal(PermissionStatus.Granted, await session.Ui.Run(() => permissions!.Status(kind)));
    }

    [Fact]
    public void A_sandboxed_apps_devices_open_the_desktops_page_of_the_app_and_nothing_else_opens()
    {
        Assert.Equal<string[]?>(["gnome-control-center", "applications", Allowed], LinuxPermissions.SettingsCommand(PermissionKind.Camera, true, Allowed, gnome: true, kde: false, flatpak: true));
        Assert.Equal<string[]?>(["gnome-control-center", "applications", "snap.example"], LinuxPermissions.SettingsCommand(PermissionKind.Microphone, true, "snap.example", gnome: true, kde: false, flatpak: false));
        Assert.Equal<string[]?>(["systemsettings", "kcm_flatpak"], LinuxPermissions.SettingsCommand(PermissionKind.Camera, true, Allowed, gnome: false, kde: true, flatpak: true));
        // KDE's page is of Flatpaks only; other desktops have none; nothing governs what no one asks.
        Assert.Null(LinuxPermissions.SettingsCommand(PermissionKind.Camera, true, "snap.example", gnome: false, kde: true, flatpak: false));
        Assert.Null(LinuxPermissions.SettingsCommand(PermissionKind.Camera, true, Allowed, gnome: false, kde: false, flatpak: true));
        Assert.Null(LinuxPermissions.SettingsCommand(PermissionKind.Camera, true, null, gnome: true, kde: false, flatpak: true));
        Assert.Null(LinuxPermissions.SettingsCommand(PermissionKind.ScreenRecording, true, Allowed, gnome: true, kde: false, flatpak: true));
        Assert.Null(LinuxPermissions.SettingsCommand(PermissionKind.Accessibility, true, Allowed, gnome: true, kde: true, flatpak: true));
        Assert.Null(LinuxPermissions.SettingsCommand(PermissionKind.Camera, false, null, gnome: true, kde: true, flatpak: false));
    }

    [Fact]
    public void The_stores_first_word_makes_the_cameras_status()
    {
        Assert.Equal(PermissionStatus.Granted, DesktopServices.CameraStatusOf(["yes"]));
        Assert.Equal(PermissionStatus.Denied, DesktopServices.CameraStatusOf(["no", "yes"]));
        Assert.Equal(PermissionStatus.NotDetermined, DesktopServices.CameraStatusOf(["ask"]));
        Assert.Equal(PermissionStatus.NotDetermined, DesktopServices.CameraStatusOf([]));
        Assert.Equal(PermissionStatus.NotDetermined, DesktopServices.CameraStatusOf(null));
    }

    [Fact]
    public void The_portal_knows_a_sandboxed_app_by_its_flatpak_or_snap_id()
    {
        const string Info = "[Application]\nname=org.example.FromInfo\nruntime=runtime/org.freedesktop.Platform/x86_64/24.08\n\n[Instance]\nname=not-this\n";
        Assert.Equal("org.example.Env", LinuxSandbox.ReadAppId(Env(("FLATPAK_ID", "org.example.Env")), () => Info));
        Assert.Equal("org.example.FromInfo", LinuxSandbox.ReadAppId(Env(), () => Info));
        Assert.Equal("snap.example_two", LinuxSandbox.ReadAppId(Env(("SNAP_INSTANCE_NAME", "example_two"), ("SNAP_NAME", "example")), () => null));
        Assert.Equal("snap.example", LinuxSandbox.ReadAppId(Env(("SNAP_INSTANCE_NAME", ""), ("SNAP_NAME", "example")), () => null));
        Assert.Null(LinuxSandbox.ReadAppId(Env(), () => null));
        Assert.Null(LinuxSandbox.ReadAppId(Env(), () => "[Instance]\nname=not-this\n"));

        Assert.Equal("org.example.Spaced", LinuxSandbox.ApplicationName("# a comment\n[Application]\n  name = org.example.Spaced  \n"));
        Assert.Null(LinuxSandbox.ApplicationName("[Application]\nname=\n"));
        Assert.Null(LinuxSandbox.ApplicationName("[Application]\nruntime=x\n[Context]\nname=other\n"));

        static Func<string, string?> Env(params (string Name, string Value)[] variables) =>
            name => variables.FirstOrDefault(v => v.Name == name).Value;
    }

    private static Task<FakeDesktopPortal> CameraPortalAsync(PrivateBus bus) => FakeDesktopPortal.StartAsync(bus,
        new FakePortalInterface(PortalInterfaces.Camera, 1, new FakePortalMethod("AccessCamera", "a{sv}")));

    /// <summary>Tells the store's change of the camera's entry until the app's status reads <paramref name="expected"/>.</summary>
    private static async Task ChangedUntilAsync(DesktopFixture desktop, LinuxPermissions permissions, FakePermissionStore store, PermissionStatus expected,
        bool deleted, params (string App, string Answer)[] entry)
    {
        var deadline = DateTime.UtcNow + Waits.Timeout;
        while (true)
        {
            store.Changed(deleted, entry);
            await Task.Delay(20, TestContext.Current.CancellationToken);
            if (await desktop.Ui.Run(() => permissions.Status(PermissionKind.Camera)) == expected) return;
            if (DateTime.UtcNow > deadline) Assert.Fail($"The camera never read {expected} after the store's change.");
        }
    }

    /// <summary>
    /// A permission store of the test's own (<c>xdg-permission-store</c>): the camera's entry of the devices table, its
    /// answers by app, and its <c>Changed</c> signal.
    /// </summary>
    private sealed class FakePermissionStore : IDisposable
    {
        private readonly FakeService _service;
        private readonly List<(string Table, string Id)> _lookups = [];

        private FakePermissionStore(FakeService service) => _service = service;

        /// <summary>The camera's answers by app id; an app missing wasn't asked.</summary>
        public Dictionary<string, string> Answers { get; } = [];

        public IReadOnlyList<(string Table, string Id)> Lookups
        {
            get
            {
                lock (_lookups) return [.. _lookups];
            }
        }

        public static async Task<FakePermissionStore> StartAsync(PrivateBus bus)
        {
            FakePermissionStore? store = null;
            var info = new DBusInterfaceInfo(PermissionStore.Interface,
                [new DBusMethodInfo("Lookup", [new("table", "s"), new("id", "s")], [new("permissions", "a{sas}"), new("data", "v")])],
                [new DBusSignalInfo("Changed", [new("table", "s"), new("id", "s"), new("deleted", "b"), new("data", "v"), new("permissions", "a{sas}")])]);
            var service = await FakeService.StartAsync(bus, PermissionStore.Name, PermissionStore.Path, info, call =>
            {
                var reader = call.GetReader();
                var (table, id) = (reader.ReadString(), reader.ReadString());
                lock (store!._lookups) store._lookups.Add((table, id));
                if (table != PermissionStore.DevicesTable || id != PermissionStore.CameraEntry)
                {
                    call.ReplyError(PermissionStore.NotFoundError, $"No entry {id}");
                    return;
                }
                var reply = call.CreateReply("a{sas}v");
                reply.WriteValue(Entry([.. store.Answers.Select(a => (a.Key, a.Value))]));
                reply.WriteVariant(DBusValue.Byte(0));
                call.Reply(reply);
            });
            store = new FakePermissionStore(service);
            return store;
        }

        /// <summary>Tells everyone the camera's entry changed to <paramref name="entry"/> (or was deleted).</summary>
        public void Changed(bool deleted, params (string App, string Answer)[] entry) =>
            _service.Signal(PermissionStore.Path, PermissionStore.Interface, "Changed", "ssbva{sas}", signal =>
            {
                signal.WriteString(PermissionStore.DevicesTable);
                signal.WriteString(PermissionStore.CameraEntry);
                signal.WriteBoolean(deleted);
                signal.WriteVariant(DBusValue.Byte(0));
                signal.WriteValue(Entry(entry));
            });

        public void Dispose() => _service.Dispose();

        private static DBusValue Entry((string App, string Answer)[] answers) =>
            DBusValue.Array("{sas}", [.. answers.Select(a => DBusValue.DictEntry(DBusValue.String(a.App), DBusValue.StringArray(a.Answer)))]);
    }
}
