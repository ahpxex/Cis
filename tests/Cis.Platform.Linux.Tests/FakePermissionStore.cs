using Cis.Interop.Linux;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// A permission store of the test's own (<c>xdg-permission-store</c>): the entries the portal keeps the camera's and the
/// location's answers in, by app, and its <c>Changed</c> signal.
/// </summary>
internal sealed class FakePermissionStore : IDisposable
{
    private readonly FakeService _service;
    private readonly List<(string Table, string Id)> _lookups = [];

    private FakePermissionStore(FakeService service) => _service = service;

    /// <summary>The camera's permissions by app id; an app missing wasn't asked.</summary>
    public Dictionary<string, string[]> Camera { get; } = [];

    /// <summary>The location's; without any, the store has no such entry.</summary>
    public Dictionary<string, string[]> Location { get; } = [];

    public IReadOnlyList<(string Table, string Id)> Lookups
    {
        get
        {
            lock (_lookups) return [.. _lookups];
        }
    }

    public static async Task<FakePermissionStore> StartAsync(Interop.Linux.Tests.PrivateBus bus)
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
            var entry = (table, id) switch
            {
                (PermissionStore.DevicesTable, PermissionStore.CameraEntry) => store.Camera,
                (PermissionStore.LocationTable, PermissionStore.LocationEntry) when store.Location.Count > 0 => store.Location,
                _ => null,
            };
            if (entry is null)
            {
                call.ReplyError(PermissionStore.NotFoundError, $"No entry {id}");
                return;
            }
            var reply = call.CreateReply("a{sas}v");
            reply.WriteValue(Entry([.. entry.Select(a => (a.Key, a.Value))]));
            reply.WriteVariant(DBusValue.Byte(0));
            call.Reply(reply);
        });
        store = new FakePermissionStore(service);
        return store;
    }

    /// <summary>Tells everyone the entry <paramref name="id"/> of <paramref name="table"/> changed to <paramref name="entry"/> (or was deleted).</summary>
    public void Changed(string table, string id, bool deleted, params (string App, string[] Permissions)[] entry) =>
        _service.Signal(PermissionStore.Path, PermissionStore.Interface, "Changed", "ssbva{sas}", signal =>
        {
            signal.WriteString(table);
            signal.WriteString(id);
            signal.WriteBoolean(deleted);
            signal.WriteVariant(DBusValue.Byte(0));
            signal.WriteValue(Entry(entry));
        });

    public void Dispose() => _service.Dispose();

    private static DBusValue Entry((string App, string[] Permissions)[] apps) =>
        DBusValue.Array("{sas}", [.. apps.Select(a => DBusValue.DictEntry(DBusValue.String(a.App), DBusValue.StringArray(a.Permissions)))]);
}
