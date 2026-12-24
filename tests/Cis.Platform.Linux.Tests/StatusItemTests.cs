using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Status items as StatusNotifierItems with their menus over com.canonical.dbusmenu (<see cref="LinuxStatusItem"/>),
/// against a tray of the test's own (<see cref="Tray"/>) on a private bus.
/// </summary>
public sealed class StatusItemTests : IDisposable
{
    private readonly PrivateBus _bus = new();

    public void Dispose() => _bus.Dispose();

    [Fact]
    public async Task Without_a_tray_there_are_no_status_items_until_one_appears()
    {
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        Assert.False(await session.Ui.Run(() => session.Platform.SupportsStatusItems));
        // Made anyway, it waits for a tray.
        var item = (LinuxStatusItem)await session.Ui.Run(() => session.Platform.CreateStatusItem(null));
        await using var tray = await Tray.StartAsync(_bus);
        await BusChecks.Until(() => tray.Registered.Contains(item.ServiceName), "the item to register with the tray that appeared");
        Assert.True(await session.Ui.Run(() => session.Platform.SupportsStatusItems));
        // The tray has the registration as the call comes; the item knows once the tray's answer is back on the UI thread.
        await BusChecks.Until(() => session.Ui.Run(() => item.IsRegistered), "the item to hear the tray took it");
    }

    [Fact]
    public async Task A_tray_there_before_the_launch_is_known_at_the_launch_and_an_item_registers_with_it()
    {
        _bus.Require();
        await using var tray = await Tray.StartAsync(_bus);
        await using var session = await ShellSession.StartAsync(_bus);
        Assert.True(await session.Ui.Run(() => session.Platform.SupportsStatusItems));
        var item = (LinuxStatusItem)await session.Ui.Run(() => session.Platform.CreateStatusItem(null));
        await BusChecks.Until(() => tray.Registered.Contains(item.ServiceName), "the item to register");
        Assert.Matches(@"^org\.kde\.StatusNotifierItem-\d+-1$", item.ServiceName);
    }

    [Fact]
    public async Task In_a_sandbox_an_item_registers_by_its_connection_having_no_name_of_its_own()
    {
        _bus.Require();
        await using var tray = await Tray.StartAsync(_bus);
        await using var session = await ShellSession.StartAsync(_bus);
        var item = (LinuxStatusItem)await session.Ui.Run(() =>
        {
            session.Platform.NamesStatusItems = false;
            return session.Platform.CreateStatusItem(null);
        });
        await BusChecks.Until(() => session.Ui.Run(() => item.IsRegistered), "the item to register");
        Assert.StartsWith(":", Assert.Single(tray.Registered), StringComparison.Ordinal);
        Assert.Equal(LinuxApp.Id, (await tray.ItemPropertyAsync(item.ServiceName, "Id")).AsString());
    }

    /// <summary>
    /// GNOME's tray reads an item before it can show a label, and then takes only one that differs: told again a moment
    /// after registering, with an empty one between, an item's label shows whenever the tray read it.
    /// </summary>
    [Fact]
    public async Task The_label_is_told_again_once_the_tray_has_settled()
    {
        _bus.Require();
        await using var tray = await Tray.StartAsync(_bus);
        await using var session = await ShellSession.StartAsync(_bus);
        var item = (LinuxStatusItem)await session.Ui.Run(() =>
        {
            var made = session.Platform.CreateStatusItem(null);
            made.Text = "3 due";
            return made;
        });
        await BusChecks.Until(() => tray.Registered.Contains(item.ServiceName), "the item to register");
        await BusChecks.Until(() => tray.Signals.Contains("XAyatanaNewLabel 3 due"), "the label to be told again");
        Assert.Equal(["XAyatanaNewLabel", "XAyatanaNewLabel 3 due"], tray.Signals.Where(signal => signal.StartsWith("XAyatanaNewLabel", StringComparison.Ordinal)).TakeLast(2));
    }

    [Fact]
    public async Task The_tray_reads_the_items_title_label_tooltip_and_icon()
    {
        _bus.Require();
        await using var tray = await Tray.StartAsync(_bus);
        await using var session = await ShellSession.StartAsync(_bus);
        var item = (LinuxStatusItem)await session.Ui.Run(() => session.Platform.CreateStatusItem(null));
        await BusChecks.Until(() => tray.Registered.Contains(item.ServiceName), "the item to register");
        var service = item.ServiceName;

        Assert.Equal(LinuxApp.Id, (await tray.ItemPropertyAsync(service, "Id")).AsString());
        Assert.Equal(LinuxApp.Name, (await tray.ItemPropertyAsync(service, "Title")).AsString());
        Assert.Equal("ApplicationStatus", (await tray.ItemPropertyAsync(service, "Category")).AsString());
        Assert.Equal("Active", (await tray.ItemPropertyAsync(service, "Status")).AsString());
        // Without an icon of its own, the app's by its desktop entry's name.
        Assert.Equal(LinuxApp.Id, (await tray.ItemPropertyAsync(service, "IconName")).AsString());
        Assert.Equal(0, (await tray.ItemPropertyAsync(service, "IconPixmap")).Count);
        Assert.Equal("/MenuBar", (await tray.ItemPropertyAsync(service, "Menu")).AsString());

        await session.Ui.Run(() =>
        {
            item.Text = "3 due";
            item.ToolTip = "Reminders";
            item.Icon = BusChecks.SquareTemplate(32);
        });
        // Told in the order they changed: the label first, the icon last.
        await BusChecks.Until(() => tray.Signals is var told && told.Contains("XAyatanaNewLabel 3 due") && told.Contains("NewToolTip") && told.Contains("NewIcon"),
            "the new label, tooltip and icon to be told");
        Assert.Equal("3 due", (await tray.ItemPropertyAsync(service, "XAyatanaLabel")).AsString());
        var toolTip = await tray.ItemPropertyAsync(service, "ToolTip");
        Assert.Equal("Reminders", toolTip[2].AsString());
        Assert.Equal("3 due", toolTip[3].AsString());
        Assert.Equal("", (await tray.ItemPropertyAsync(service, "IconName")).AsString());

        var pixmaps = await tray.ItemPropertyAsync(service, "IconPixmap");
        Assert.Equal(LinuxStatusItem.IconSizes.Length, pixmaps.Count);
        for (var i = 0; i < pixmaps.Count; i++)
        {
            var size = LinuxStatusItem.IconSizes[i];
            Assert.Equal(size, pixmaps[i][0].AsInt32());
            Assert.Equal(size, pixmaps[i][1].AsInt32());
            var argb = pixmaps[i][2].AsBytes();
            Assert.Equal(size * size * 4, argb.Length);
            // Clear in the corner, the template's color in the middle: opaque, white or black for the panel.
            Assert.Equal(0, argb[0]);
            var middle = (((size / 2) * size) + (size / 2)) * 4;
            Assert.Equal(255, argb[middle]);
            var expected = LinuxStatusItem.IconIsLight(session.Platform.ColorScheme) ? 255 : 0;
            Assert.Equal(expected, argb[middle + 1]);
            Assert.Equal(expected, argb[middle + 3]);
        }
    }

    [Fact]
    public async Task Pressing_an_item_without_a_menu_tells_the_app_and_with_one_leaves_it_to_the_tray()
    {
        _bus.Require();
        await using var tray = await Tray.StartAsync(_bus);
        await using var session = await ShellSession.StartAsync(_bus);
        var presses = 0;
        var item = (LinuxStatusItem)await session.Ui.Run(() => session.Platform.CreateStatusItem(_ => presses++));
        await BusChecks.Until(() => tray.Registered.Contains(item.ServiceName), "the item to register");
        Assert.False((await tray.ItemPropertyAsync(item.ServiceName, "ItemIsMenu")).AsBoolean());

        await tray.CallItemAsync(item.ServiceName, "Activate");
        await BusChecks.Until(() => session.Ui.Run(() => presses).Result == 1, "the press to reach the app");

        var chosen = 0;
        await session.Ui.Run(() =>
        {
            var entry = item.Menu.Insert(0, NativeMenuItemKind.Command, () => chosen++);
            entry.Text = "Open_Window";
            entry.Icon = BusChecks.SquareTemplate(32);
        });
        await BusChecks.Until(() => tray.Signals.Contains("NewStatus Active"), "the item to say it is a menu now");
        Assert.True((await tray.ItemPropertyAsync(item.ServiceName, "ItemIsMenu")).AsBoolean());
        await tray.CallItemAsync(item.ServiceName, "Activate");
        await tray.CallItemAsync(item.ServiceName, "SecondaryActivate");
        Assert.Equal(1, await session.Ui.Run(() => presses));

        // The menu as the tray reads it, and a command chosen in it.
        var layout = await tray.MenuLayoutAsync(item.ServiceName, LinuxStatusItem.MenuPath);
        Assert.Single(layout.Children);
        Assert.Equal("Open__Window", layout.Children[0].Label);
        // Its icon is a PNG, as the protocol has it.
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], layout.Children[0].IconData.Take(4));
        await tray.ClickAsync(item.ServiceName, LinuxStatusItem.MenuPath, layout.Children[0].Id);
        await BusChecks.Until(() => session.Ui.Run(() => chosen).Result == 1, "the command to run");
    }

    [Fact]
    public async Task Each_press_the_tray_tells_apart_reaches_the_app_and_a_secondary_menu_is_the_trays()
    {
        _bus.Require();
        await using var tray = await Tray.StartAsync(_bus);
        await using var session = await ShellSession.StartAsync(_bus);
        var presses = new List<StatusItemPress>();
        var item = (LinuxStatusItem)await session.Ui.Run(() => session.Platform.CreateStatusItem(presses.Add));
        await BusChecks.Until(() => tray.Registered.Contains(item.ServiceName), "the item to register");
        await tray.CallItemAsync(item.ServiceName, "Activate");
        await tray.CallItemAsync(item.ServiceName, "SecondaryActivate");
        await tray.CallItemAsync(item.ServiceName, "ContextMenu");
        await BusChecks.Until(() => session.Ui.Run(() => presses.Count).Result == 3, "the presses to reach the app");
        Assert.Equal([new(PointerButtons.Primary), new(PointerButtons.Middle), new(PointerButtons.Secondary)], await session.Ui.Run(() => presses.ToArray()));
        // Where it is, the tray doesn't say, and takes nothing dropped.
        Assert.Null(await session.Ui.Run(() => item.Bounds));
        Assert.False(item.TakesDrops);

        // A menu for the secondary button: the item isn't one, so the tray tells of the others and opens it for that one.
        await session.Ui.Run(() =>
        {
            item.MenuOpensOn = StatusItemMenuPress.Secondary;
            item.Menu.Insert(0, NativeMenuItemKind.Command).Text = "Quit";
        });
        Assert.False((await tray.ItemPropertyAsync(item.ServiceName, "ItemIsMenu")).AsBoolean());
        await tray.CallItemAsync(item.ServiceName, "ContextMenu");
        await tray.CallItemAsync(item.ServiceName, "Activate");
        await BusChecks.Until(() => session.Ui.Run(() => presses.Count).Result == 4, "the press to reach the app");
        Assert.Equal(new StatusItemPress(PointerButtons.Primary), await session.Ui.Run(() => presses[^1]));
        await session.Ui.Run(() => item.MenuOpensOn = StatusItemMenuPress.Any);
        Assert.True((await tray.ItemPropertyAsync(item.ServiceName, "ItemIsMenu")).AsBoolean());
    }

    [Fact]
    public async Task A_token_the_tray_hands_over_is_kept_for_the_window_shown_for_the_press()
    {
        _bus.Require();
        await using var tray = await Tray.StartAsync(_bus);
        await using var session = await ShellSession.StartAsync(_bus);
        var item = (LinuxStatusItem)await session.Ui.Run(() => session.Platform.CreateStatusItem(null));
        await BusChecks.Until(() => tray.Registered.Contains(item.ServiceName), "the item to register");
        var call = DBusMessageWriter.MethodCall(item.ServiceName, LinuxStatusItem.ItemPath, LinuxStatusItem.ItemInterface, "ProvideXdgActivationToken", "s");
        call.WriteString("token-from-the-tray");
        await tray.Connection.CallAsync(call, TestContext.Current.CancellationToken).Within();
        Assert.Equal("token-from-the-tray", await session.Ui.Run(() => session.Platform.KeptActivationToken));
    }

    [Fact]
    public async Task An_item_registers_again_with_a_tray_that_started_again_and_goes_when_disposed()
    {
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        LinuxStatusItem item;
        await using (var tray = await Tray.StartAsync(_bus))
        {
            item = (LinuxStatusItem)await session.Ui.Run(() => session.Platform.CreateStatusItem(null));
            await BusChecks.Until(() => tray.Registered.Contains(item.ServiceName), "the item to register");
        }
        await BusChecks.Until(() => !session.Ui.Run(() => session.Platform.SupportsStatusItems).Result, "the platform to hear the tray went");
        Assert.False(item.IsRegistered);

        await using var again = await Tray.StartAsync(_bus);
        await BusChecks.Until(() => again.Registered.Contains(item.ServiceName), "the item to register with the new tray");

        await session.Ui.Run(item.Dispose);
        Assert.Empty(await session.Ui.Run(() => session.Platform.StatusItems.ToArray()));
        await BusChecks.Until(() => !again.Connection.NameHasOwnerAsync(item.ServiceName).Result, "the item's name to go");
    }

    [Fact]
    public async Task Stopping_takes_every_item_away()
    {
        _bus.Require();
        await using var tray = await Tray.StartAsync(_bus);
        await using var session = await ShellSession.StartAsync(_bus);
        var first = (LinuxStatusItem)await session.Ui.Run(() => session.Platform.CreateStatusItem(null));
        var second = (LinuxStatusItem)await session.Ui.Run(() => session.Platform.CreateStatusItem(null));
        await BusChecks.Until(() => tray.Registered.Contains(first.ServiceName) && tray.Registered.Contains(second.ServiceName), "both items to register");
        Assert.NotEqual(first.Id, second.Id);
        await session.StopAsync();
        await BusChecks.Until(() => !tray.Connection.NameHasOwnerAsync(first.ServiceName).Result && !tray.Connection.NameHasOwnerAsync(second.ServiceName).Result,
            "the items' names to go");
    }

    [Fact]
    public void The_tooltip_says_the_text_after_the_tooltip_or_as_it()
    {
        Assert.Equal(("Tip", "Text"), LinuxStatusItem.ToolTipOf("Tip", "Text", "App"));
        Assert.Equal(("Tip", ""), LinuxStatusItem.ToolTipOf("Tip", "Tip", "App"));
        Assert.Equal(("Text", ""), LinuxStatusItem.ToolTipOf("", "Text", "App"));
        Assert.Equal(("App", ""), LinuxStatusItem.ToolTipOf("", "", "App"));
    }
}

/// <summary>
/// A tray of the test's own: owns <c>org.kde.StatusNotifierWatcher</c>, keeps the names items register by, hears what
/// they signal, and reads and drives them as a panel does.
/// </summary>
internal sealed class Tray : IAsyncDisposable
{
    private readonly List<IDisposable> _subscriptions = [];
    private readonly List<string> _registered = [];
    private readonly List<string> _signals = [];

    private Tray(DBusConnection connection) => Connection = connection;

    public DBusConnection Connection { get; }

    /// <summary>The names items registered by.</summary>
    public IReadOnlyList<string> Registered
    {
        get
        {
            lock (_registered) return [.. _registered];
        }
    }

    /// <summary>The items' signals, as the member and its string arguments.</summary>
    public IReadOnlyList<string> Signals
    {
        get
        {
            lock (_signals) return [.. _signals];
        }
    }

    public static async Task<Tray> StartAsync(PrivateBus bus)
    {
        var connection = await bus.ConnectAsync().Within();
        var tray = new Tray(connection);
        var info = new DBusInterfaceInfo(LinuxStatusItem.WatcherInterface,
            methods: [new("RegisterStatusNotifierItem", [new("service", "s")]), new("RegisterStatusNotifierHost", [new("service", "s")])],
            properties: [new("IsStatusNotifierHostRegistered", "b"), new("ProtocolVersion", "i"), new("RegisteredStatusNotifierItems", "as")]);
        var watcher = new TestInterface(info, call =>
        {
            if (call.Member != "RegisterStatusNotifierItem") return false;
            var reader = call.GetReader();
            var service = reader.ReadString();
            lock (tray._registered) tray._registered.Add(service);
            call.ReplyEmpty();
            return true;
        });
        watcher.Properties["IsStatusNotifierHostRegistered"] = DBusValue.Boolean(true);
        watcher.Properties["ProtocolVersion"] = DBusValue.Int32(0);
        tray._subscriptions.Add(connection.RegisterObject(LinuxStatusItem.WatcherPath, DBusObject.Of(watcher)));
        tray._subscriptions.Add(await connection.AddMatchAsync(new DBusMatchRule { Interface = LinuxStatusItem.ItemInterface }, signal =>
        {
            var text = signal.Member!;
            if (signal.Signature.Length > 0 && signal.Signature.All(c => c == 's'))
            {
                var reader = signal.GetReader();
                for (var i = 0; i < signal.Signature.Length; i++)
                {
                    var argument = reader.ReadString();
                    if (argument.Length > 0) text += " " + argument;
                }
            }
            lock (tray._signals) tray._signals.Add(text);
        }).Within());
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await connection.RequestNameAsync(LinuxStatusItem.WatcherName).Within());
        return tray;
    }

    public Task<DBusValue> ItemPropertyAsync(string service, string name) =>
        Connection.GetPropertyAsync(service, LinuxStatusItem.ItemPath, LinuxStatusItem.ItemInterface, name);

    public Task CallItemAsync(string service, string member)
    {
        var call = DBusMessageWriter.MethodCall(service, LinuxStatusItem.ItemPath, LinuxStatusItem.ItemInterface, member, "ii");
        call.WriteInt32(10);
        call.WriteInt32(10);
        return Connection.CallAsync(call).Within();
    }

    /// <summary>The menu's layout from its root, as a tray reads it.</summary>
    public Task<MenuNode> MenuLayoutAsync(string service, string path)
    {
        var call = DBusMessageWriter.MethodCall(service, path, DBusMenuExport.InterfaceName, "GetLayout", "iias");
        call.WriteInt32(0);
        call.WriteInt32(-1);
        call.WriteStringArray([]);
        return Connection.CallAsync(call, static reply =>
        {
            var reader = reply.GetReader();
            _ = reader.ReadUInt32();
            return MenuNode.Of(reader.ReadValue("(ia{sv}av)"));
        }).Within();
    }

    /// <summary>Chooses the menu's entry <paramref name="id"/>, as a tray does when the user clicks it.</summary>
    public Task ClickAsync(string service, string path, int id)
    {
        var call = DBusMessageWriter.MethodCall(service, path, DBusMenuExport.InterfaceName, "Event", "isvu");
        call.WriteInt32(id);
        call.WriteString("clicked");
        call.WriteVariant(DBusValue.Int32(0));
        call.WriteUInt32(0);
        return Connection.CallAsync(call).Within();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var subscription in _subscriptions) subscription.Dispose();
        Connection.Dispose();
        await Task.CompletedTask;
    }
}

/// <summary>An entry of a dbusmenu layout: its id, label (null for none) and the entries in its submenu.</summary>
internal sealed record MenuNode(int Id, string? Label, string? Type, bool Enabled, bool Visible, int ToggleState, IReadOnlyList<MenuNode> Children, byte[] IconData)
{
    public static MenuNode Of(DBusValue node)
    {
        var properties = node[1];
        string? Text(string key) => properties.TryGetValue(key, out var value) ? value.AsVariant().AsString() : null;
        bool Flag(string key) => !properties.TryGetValue(key, out var value) || value.AsVariant().AsBoolean();
        var toggle = properties.TryGetValue("toggle-state", out var state) ? state.AsVariant().AsInt32() : -1;
        var children = new List<MenuNode>();
        for (var i = 0; i < node[2].Count; i++) children.Add(Of(node[2][i].AsVariant()));
        return new MenuNode(node[0].AsInt32(), Text("label"), Text("type"), Flag("enabled"), Flag("visible"), toggle, children,
            properties.TryGetValue("icon-data", out var icon) ? icon.AsVariant().AsBytes().ToArray() : []);
    }
}
