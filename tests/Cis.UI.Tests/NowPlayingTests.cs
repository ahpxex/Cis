using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>What the app plays as the system shows it (<see cref="Application.NowPlaying"/>): a player followed, driven by the system's controls.</summary>
public sealed class NowPlayingTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"cis-playing-{Guid.NewGuid():N}.mp4");

    public NowPlayingTests() => File.WriteAllBytes(_file, [0]);

    public void Dispose() => File.Delete(_file);

    private static AppSession Launch(Action content, HeadlessOptions? options = null) =>
        AppSession.Launch(new Application(() => Window("Playing", size: new Size(200, 120), content: () => content())),
            new AppSessionOptions { Platform = TestSystemFonts.With(options ?? new HeadlessOptions()) });

    [Fact]
    public void A_player_followed_is_shown_as_it_plays_and_does_what_the_system_asks()
    {
        MediaPlayer? player = null;
        var title = new Signal<string>("First");
        using var ui = Launch(() => player = UseMediaPlayer());
        var app = ui.Application!;
        var system = ui.Platform.NowPlaying!;
        var skipped = 0;
        using var following = app.NowPlaying.Follow(player!, () => new NowPlayingInfo { Title = title.Value, Artist = "Cis" }, next: () => skipped++);
        Assert.Null(system.Shown);

        player!.Open(new Uri(_file));
        ui.Frames();
        Assert.Equal(NowPlayingState.Paused, system.Shown?.State);
        Assert.Equal(TimeSpan.FromSeconds(2), system.Shown?.Duration);
        Assert.Equal(MediaCommands.Play | MediaCommands.Pause | MediaCommands.Stop | MediaCommands.Seek | MediaCommands.Next, system.Offered);

        system.PressPlayPause();
        ui.Frames();
        Assert.True(player.IsPlaying);
        Assert.Equal(NowPlayingState.Playing, system.Shown?.State);
        // As time goes by nothing is shown again, and the system counts on to the same place.
        ui.AdvanceTime(TimeSpan.Zero);
        var shows = system.ShowCount;
        ui.AdvanceTime(TimeSpan.FromMilliseconds(500));
        Assert.Equal(shows, system.ShowCount);
        Assert.Equal(player.Position.Peek().TotalSeconds, system.Position.TotalSeconds, 0.1);

        system.Press(MediaCommands.Seek, TimeSpan.FromSeconds(1.5));
        system.Press(MediaCommands.Next);
        title.Value = "Second";
        ui.Frames();
        Assert.Equal(1, skipped);
        Assert.Equal("Second", system.Shown?.Title);
        Assert.Equal(1.5, system.Shown!.Position.TotalSeconds, 0.1);
        player.Rate = 2;
        Assert.Equal(2, system.Shown.Rate);

        system.Press(MediaCommands.Stop);
        ui.Frames();
        Assert.False(player.IsPlaying);
        Assert.Equal(TimeSpan.Zero, system.Shown.Position);

        player.Close();
        Assert.Null(system.Shown);
        player.Open(new Uri(_file));
        ui.Frames();
        Assert.NotNull(system.Shown);
        following.Dispose();
        Assert.Null(system.Shown);
        Assert.Equal(MediaCommands.None, system.Commands);
        player.Close();
        Assert.Null(system.Shown);
    }

    [Fact]
    public void Something_else_that_plays_is_shown_by_the_app_and_goes_as_the_app_exits()
    {
        var ui = Launch(() => { });
        var playing = ui.Application!.NowPlaying;
        var asked = new List<MediaCommands>();
        Assert.True(playing.IsSupported);
        playing.CommandReceived += request => asked.Add(request.Command);
        playing.Commands = MediaCommands.Previous;
        playing.Show(new NowPlayingInfo { Title = "Radio", State = NowPlayingState.Playing });
        var system = ui.Platform.NowPlaying!;
        system.Press(MediaCommands.Previous);
        ui.Frames();
        Assert.Equal([MediaCommands.Previous], asked);
        ui.Dispose();
        Assert.Null(system.Shown);
    }

    [Fact]
    public void Without_the_systems_controls_showing_does_nothing()
    {
        using var ui = Launch(() => { }, new HeadlessOptions { HasNowPlaying = false });
        var playing = ui.Application!.NowPlaying;
        Assert.False(playing.IsSupported);
        playing.Commands = MediaCommands.Play;
        playing.Show(new NowPlayingInfo { Title = "Radio" });
        Assert.Equal(MediaCommands.None, playing.Commands);
    }
}
