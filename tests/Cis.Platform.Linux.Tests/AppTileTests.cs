using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>The dock's icon through the Unity launcher API (<see cref="LinuxAppTile"/>), as a dock of the test's own hears it.</summary>
public sealed class AppTileTests : IDisposable
{
    private readonly PrivateBus _bus = new();

    public void Dispose() => _bus.Dispose();

    [Fact]
    public async Task A_dock_hears_the_count_progress_and_attention_for_the_apps_desktop_entry()
    {
        _bus.Require();
        await using var dock = await Dock.StartAsync(_bus);
        await using var session = await ShellSession.StartAsync(_bus);
        var tile = await session.Ui.Run(() => session.Platform.AppTile!);

        await session.Ui.Run(() => tile.Badge = "12");
        var update = await dock.NextAsync();
        Assert.Equal("application://" + LinuxApp.Id + ".desktop", update.AppUri);
        Assert.Equal(12, update.Properties["count"].AsInt64());
        Assert.True(update.Properties["count-visible"].AsBoolean());
        Assert.False(update.Properties["progress-visible"].AsBoolean());
        Assert.False(update.Properties["urgent"].AsBoolean());

        // Text that isn't a count is kept, and the dock shows no count.
        await session.Ui.Run(() => tile.Badge = "New");
        update = await dock.NextAsync();
        Assert.False(update.Properties["count-visible"].AsBoolean());
        Assert.Equal("New", await session.Ui.Run(() => tile.Badge));

        await session.Ui.Run(() => tile.Progress = 1.5);
        update = await dock.NextAsync();
        Assert.True(update.Properties["progress-visible"].AsBoolean());
        Assert.Equal(1, update.Properties["progress"].AsDouble());
        Assert.Equal(1, await session.Ui.Run(() => tile.Progress));
        await Assert.ThrowsAsync<ArgumentException>(() => session.Ui.Run(() => tile.Progress = double.NaN));

        // The same value again says nothing.
        var sent = ((LinuxAppTile)tile).UpdatesSent;
        await session.Ui.Run(() => tile.Progress = 1);
        Assert.Equal(sent, ((LinuxAppTile)tile).UpdatesSent);

        var attention = await session.Ui.Run(() => tile.RequestAttention(AttentionRequest.Critical));
        update = await dock.NextAsync();
        Assert.True(update.Properties["urgent"].AsBoolean());
        await session.Ui.Run(attention.Dispose);
        update = await dock.NextAsync();
        Assert.False(update.Properties["urgent"].AsBoolean());

        // A dock that starts later asks.
        var queried = await dock.QueryAsync();
        Assert.Equal(update.AppUri, queried.AppUri);
        Assert.True(queried.Properties["progress-visible"].AsBoolean());

        // The run ends: the icon shows nothing of the app's.
        await session.StopAsync();
        update = await dock.NextAsync();
        Assert.False(update.Properties["count-visible"].AsBoolean());
        Assert.False(update.Properties["progress-visible"].AsBoolean());
        Assert.False(update.Properties["urgent"].AsBoolean());
        Assert.Equal("", update.Properties["quicklist"].AsString());
    }

    [Fact]
    public async Task The_tiles_menu_is_the_quicklist_the_dock_shows_and_chooses_from()
    {
        _bus.Require();
        await using var dock = await Dock.StartAsync(_bus);
        await using var session = await ShellSession.StartAsync(_bus);
        var chosen = new List<string>();
        await session.Ui.Run(() =>
        {
            var menu = session.Platform.AppTile!.Menu;
            var first = menu.Insert(0, NativeMenuItemKind.Command, () => chosen.Add("new"));
            first.Text = "New Reminder";
            menu.Insert(1, NativeMenuItemKind.Separator);
            var checkedOne = menu.Insert(2, NativeMenuItemKind.Command, () => chosen.Add("today"));
            checkedOne.Text = "Today";
            checkedOne.IsChecked = true;
            var hidden = menu.Insert(3, NativeMenuItemKind.Command, () => chosen.Add("hidden"));
            hidden.Text = "Hidden";
            hidden.IsVisible = false;
        });
        var update = await dock.NextAsync();
        var path = update.Properties["quicklist"].AsString();
        Assert.Equal(LinuxAppTile.QuicklistPath, path);

        var sender = session.Platform.SessionBus!.UniqueName!;
        var tray = await Tray.StartAsync(_bus);
        await using (tray)
        {
            var layout = await tray.MenuLayoutAsync(sender, path);
            Assert.Equal(4, layout.Children.Count);
            Assert.Equal("New Reminder", layout.Children[0].Label);
            Assert.Equal("separator", layout.Children[1].Type);
            Assert.Equal(1, layout.Children[2].ToggleState);
            Assert.False(layout.Children[3].Visible);

            await tray.ClickAsync(sender, path, layout.Children[2].Id);
            await BusChecks.Until(() => session.Ui.Run(() => chosen.Count).Result == 1, "the command to run");
            // Hidden, it isn't chosen.
            await tray.ClickAsync(sender, path, layout.Children[3].Id);
            await tray.ClickAsync(sender, path, layout.Children[0].Id);
            await BusChecks.Until(() => session.Ui.Run(() => chosen.Count).Result == 2, "the next command to run");
            Assert.Equal(["today", "new"], await session.Ui.Run(() => chosen.ToArray()));
        }
    }

    [Fact]
    public void Only_a_whole_number_is_a_count()
    {
        Assert.Equal(7, LinuxAppTile.CountOf("7"));
        Assert.Equal(0, LinuxAppTile.CountOf("0"));
        Assert.Null(LinuxAppTile.CountOf("-1"));
        Assert.Null(LinuxAppTile.CountOf(" 7"));
        Assert.Null(LinuxAppTile.CountOf("7+"));
        Assert.Null(LinuxAppTile.CountOf("!"));
        Assert.Null(LinuxAppTile.CountOf(null));
    }

    /// <summary>A dock of the test's own: hears the launcher entries' updates.</summary>
    private sealed class Dock : IAsyncDisposable
    {
        private readonly System.Threading.Channels.Channel<Entry> _updates = System.Threading.Channels.Channel.CreateUnbounded<Entry>();
        private IDisposable? _subscription;

        private Dock(DBusConnection connection) => Connection = connection;

        public DBusConnection Connection { get; }

        public static async Task<Dock> StartAsync(PrivateBus bus)
        {
            var dock = new Dock(await bus.ConnectAsync().Within());
            dock._subscription = await dock.Connection.AddMatchAsync(new DBusMatchRule { Interface = LinuxAppTile.EntryInterface, Member = "Update" },
                signal => dock._updates.Writer.TryWrite(Entry.Read(signal))).Within();
            return dock;
        }

        public Task<Entry> NextAsync() => _updates.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().Within();

        /// <summary>Asks the app's entry for its state, as a dock that started after it does.</summary>
        public async Task<Entry> QueryAsync()
        {
            foreach (var name in await Connection.ListNamesAsync(TestContext.Current.CancellationToken).Within())
            {
                if (!name.StartsWith(':') || name == Connection.UniqueName) continue;
                var call = DBusMessageWriter.MethodCall(name, LinuxAppTile.EntryPath, LinuxAppTile.EntryInterface, "Query");
                try
                {
                    return await Connection.CallAsync(call, Entry.Read, TestContext.Current.CancellationToken).Within();
                }
                catch (DBusException)
                {
                    // Not the app's connection.
                }
            }
            throw new InvalidOperationException("No connection serves a launcher entry.");
        }

        public async ValueTask DisposeAsync()
        {
            _subscription?.Dispose();
            Connection.Dispose();
            await Task.CompletedTask;
        }
    }

    private sealed record Entry(string AppUri, Dictionary<string, DBusValue> Properties)
    {
        public static Entry Read(DBusMessage message)
        {
            var reader = message.GetReader();
            var uri = reader.ReadString();
            var properties = reader.ReadValue("a{sv}");
            var map = new Dictionary<string, DBusValue>();
            for (var i = 0; i < properties.Count; i++) map[properties[i][0].AsString()] = properties[i][1].AsVariant();
            return new Entry(uri, map);
        }
    }
}
