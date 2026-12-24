using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// What the app plays as an MPRIS player (<see cref="LinuxNowPlaying"/>) on a bus of the tests' own, read and asked as a
/// desktop's media controls do: over another connection.
/// </summary>
public sealed class NowPlayingTests(PrivateBus bus) : IClassFixture<PrivateBus>, IDisposable
{
    private readonly string _cache = Directory.CreateTempSubdirectory("cis-now-playing-").FullName;

    public void Dispose() => Directory.Delete(_cache, recursive: true);

    private static string Name => LinuxNowPlaying.BusNameOf(LinuxApp.Id);

    [Theory]
    [InlineData("com.example.Player", "org.mpris.MediaPlayer2.com.example.Player")]
    [InlineData("my player", "org.mpris.MediaPlayer2.my_player")]
    [InlineData("org.7zip.App-1", "org.mpris.MediaPlayer2.org._7zip.App-1")]
    public void The_bus_name_is_one_whatever_the_id(string id, string name) => Assert.Equal(name, LinuxNowPlaying.BusNameOf(id));

    [Fact]
    public async Task Players_read_what_plays_and_ask_for_what_the_app_takes()
    {
        bus.Require();
        await using var session = await ShellSession.StartAsync(bus);
        using var player = await bus.ConnectAsync();
        var asked = new List<MediaCommandRequest>();
        var cover = BusChecks.SquareTemplate(8);
        var playing = await session.Ui.Run(() =>
        {
            var playing = new LinuxNowPlaying(session.Platform, _cache) { Commands = MediaCommands.Play | MediaCommands.Pause | MediaCommands.Next | MediaCommands.Seek };
            playing.CommandReceived += asked.Add;
            playing.Show(new NowPlayingInfo
            {
                Title = "Clair de lune",
                Artist = "Debussy",
                Album = "Suite",
                Artwork = cover,
                Duration = TimeSpan.FromSeconds(300),
                Position = TimeSpan.FromSeconds(10),
                State = NowPlayingState.Paused,
            });
            return playing;
        });
        DBusValue metadata = default;
        await BusChecks.Until(async () =>
        {
            try
            {
                metadata = (await player.GetPropertyAsync(Name, LinuxNowPlaying.ObjectPath, LinuxNowPlaying.PlayerInterface, "Metadata")).WithoutVariants();
                return metadata.TryGetValue("mpris:artUrl", out _);
            }
            catch (DBusException)
            {
                // Its name isn't there yet.
                return false;
            }
        }, "the player with its cover");
        Assert.Equal("Clair de lune", Of("xesam:title").AsString());
        Assert.Equal("Suite", Of("xesam:album").AsString());
        Assert.Equal(DBusValue.StringArray("Debussy"), Of("xesam:artist"));
        Assert.Equal(300_000_000, Of("mpris:length").AsInt64());
        var file = new Uri(Of("mpris:artUrl").AsString()).LocalPath;
        Assert.StartsWith(_cache, file, StringComparison.Ordinal);
        Assert.Equal(8, PngDecoder.Decode(File.ReadAllBytes(file)).Width);

        Assert.Equal("Paused", (await Property("PlaybackStatus")).AsString());
        Assert.Equal(10_000_000, (await Property("Position")).AsInt64());
        Assert.True((await Property("CanGoNext")).AsBoolean());
        Assert.False((await Property("CanGoPrevious")).AsBoolean());
        Assert.True((await Property("CanSeek")).AsBoolean());
        Assert.Equal(LinuxApp.Name, (await player.GetPropertyAsync(Name, LinuxNowPlaying.ObjectPath, LinuxNowPlaying.RootInterface, "Identity")).WithoutVariants().AsString());

        await Call("Next");
        await Call("Previous");
        await Call("PlayPause");
        await Call("Seek", "x", writer => writer.WriteInt64(5_000_000));
        var track = Of("mpris:trackid").AsString();
        await Call("SetPosition", "ox", writer =>
        {
            writer.WriteObjectPath(track);
            writer.WriteInt64(60_000_000);
        });
        // Beyond its end, and about another track: ignored.
        await Call("SetPosition", "ox", writer =>
        {
            writer.WriteObjectPath(track);
            writer.WriteInt64(301_000_000);
        });
        await Call("SetPosition", "ox", writer =>
        {
            writer.WriteObjectPath("/another");
            writer.WriteInt64(1_000_000);
        });
        await BusChecks.Until(() => session.Ui.Run(() => asked.Count >= 4), "the commands");
        // What isn't offered isn't asked.
        Assert.Equal([new(MediaCommands.Next), new(MediaCommands.Play), new(MediaCommands.Seek, TimeSpan.FromSeconds(15)), new(MediaCommands.Seek, TimeSpan.FromSeconds(60))],
            await session.Ui.Run(() => asked.ToArray()));

        // Nothing shown: the app is no player, and its cover is gone.
        await session.Ui.Run(() => playing.Show(null));
        await BusChecks.Until(async () => !await IsOwned(player, Name), "the name to be given up");
        Assert.False(File.Exists(file));
        await session.Ui.Run(playing.Dispose);

        DBusValue Of(string key) => metadata.TryGetValue(key, out var value) ? value.WithoutVariants() : throw new InvalidOperationException($"No {key} in {metadata}.");

        async Task<DBusValue> Property(string name) =>
            (await player.GetPropertyAsync(Name, LinuxNowPlaying.ObjectPath, LinuxNowPlaying.PlayerInterface, name)).WithoutVariants();

        Task Call(string method, string signature = "", Action<DBusMessageWriter>? write = null)
        {
            var call = DBusMessageWriter.MethodCall(Name, LinuxNowPlaying.ObjectPath, LinuxNowPlaying.PlayerInterface, method, signature);
            write?.Invoke(call);
            return player.CallAsync(call).Within();
        }
    }

    [Fact]
    public async Task A_second_instance_is_a_player_of_its_own_and_the_run_ends_it()
    {
        bus.Require();
        using var first = await bus.ConnectAsync();
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await first.RequestNameAsync(Name, cancellationToken: TestContext.Current.CancellationToken).Within());
        await using var session = await ShellSession.StartAsync(bus);
        await session.Ui.Run(() => session.Platform.NowPlaying!.Show(new NowPlayingInfo { Title = "Another" }));
        var own = $"{Name}.instance{Environment.ProcessId}";
        await BusChecks.Until(() => IsOwned(first, own), "the second player's name");
        await session.StopAsync();
        await BusChecks.Until(async () => !await IsOwned(first, own), "the name to be given up");
    }

    private static Task<bool> IsOwned(DBusConnection connection, string name)
    {
        var call = DBusMessageWriter.MethodCall("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NameHasOwner", "s");
        call.WriteString(name);
        return connection.CallAsync(call, static reply =>
        {
            var reader = reply.GetReader();
            return reader.ReadBoolean();
        }).Within();
    }
}
