namespace Cis.Updates.Tests;

public sealed class ChoosingTests
{
    private static UpdateCheck Evaluate(UpdateFeed feed, UpdateOptions options) => UpdateClient.Evaluate(feed, options);

    [Fact]
    public void The_newest_newer_version_is_offered_with_the_notes_of_every_release_since()
    {
        var feed = Feeds.Feed(
            Feeds.Release("1.1.0", Feeds.Asset("macos-arm64")),
            Feeds.Release("1.3.0", Feeds.Asset("macos-arm64")),
            Feeds.Release("0.9.0", Feeds.Asset("macos-arm64")),
            Feeds.Release("1.2.0"),
            Feeds.Release("1.0.0", Feeds.Asset("macos-arm64")));

        var update = Evaluate(feed, Feeds.Options("1.0.0")).Update;

        Assert.NotNull(update);
        Assert.Equal("1.3.0", update.Version.Text);
        // 1.2.0 has no archive, but what it changed is in 1.3.0 too.
        Assert.Equal(["1.3.0", "1.2.0", "1.1.0"], update.NewReleases.Select(r => r.Version.Text));
    }

    [Fact]
    public void Nothing_is_offered_when_the_running_version_is_the_newest_so_an_old_feed_replayed_does_nothing()
    {
        var feed = Feeds.Feed(Feeds.Release("1.0.0", Feeds.Asset("macos-arm64")), Feeds.Release("0.9.0", Feeds.Asset("macos-arm64")));
        Assert.Null(Evaluate(feed, Feeds.Options("1.0.0")).Update);
        Assert.Null(Evaluate(feed, Feeds.Options("1.0.1")).Update);
        // Build metadata isn't a newer version.
        Assert.Null(Evaluate(Feeds.Feed(Feeds.Release("1.0.0+build.9", Feeds.Asset("macos-arm64"))), Feeds.Options("1.0.0+build.1")).Update);
    }

    [Fact]
    public void Prereleases_are_offered_only_when_asked_for()
    {
        var feed = Feeds.Feed(Feeds.Release("1.1.0", Feeds.Asset("macos-arm64")), Feeds.Release("2.0.0-beta.2", Feeds.Asset("macos-arm64")));
        Assert.Equal("1.1.0", Evaluate(feed, Feeds.Options("1.0.0")).Update?.Version.Text);
        Assert.Equal("2.0.0-beta.2", Evaluate(feed, Feeds.Options("1.0.0", prereleases: true)).Update?.Version.Text);
        // A prerelease running now goes on to the release after it.
        var released = Feeds.Feed(Feeds.Release("2.0.0", Feeds.Asset("macos-arm64")), Feeds.Release("2.0.0-beta.3", Feeds.Asset("macos-arm64")));
        Assert.Equal("2.0.0", Evaluate(released, Feeds.Options("2.0.0-beta.2")).Update?.Version.Text);
        Assert.Equal("2.0.0", Evaluate(released, Feeds.Options("2.0.0-beta.2", prereleases: true)).Update?.Version.Text);
    }

    [Fact]
    public void The_machines_own_processor_is_preferred_then_an_archive_for_any()
    {
        var both = Feeds.Feed(Feeds.Release("1.1.0", Feeds.Asset("macos"), Feeds.Asset("macos-x64"), Feeds.Asset("macos-arm64")));
        Assert.Equal("macos-arm64", Evaluate(both, Feeds.Options()).Update?.Asset.Platform);
        var universal = Feeds.Feed(Feeds.Release("1.1.0", Feeds.Asset("macos-x64"), Feeds.Asset("macos")));
        Assert.Equal("macos", Evaluate(universal, Feeds.Options()).Update?.Asset.Platform);
        var other = Feeds.Feed(Feeds.Release("1.1.0", Feeds.Asset("macos-x64"), Feeds.Asset("windows-arm64")));
        Assert.Null(Evaluate(other, Feeds.Options()).Update);
    }

    [Fact]
    public void A_version_the_system_is_too_old_for_gives_way_to_an_older_one_and_is_named()
    {
        var feed = Feeds.Feed(
            Feeds.Release("3.0.0", Feeds.Asset("macos-arm64", new Version(15, 0)), Feeds.Asset("macos", new Version(16, 0))),
            Feeds.Release("2.0.0", Feeds.Asset("macos-arm64", new Version(14, 0))),
            Feeds.Release("1.5.0", Feeds.Asset("macos-arm64", new Version(13, 0))));

        var onFourteen = Evaluate(feed, Feeds.Options(system: "14.0"));
        Assert.Equal("2.0.0", onFourteen.Update?.Version.Text);
        Assert.Equal("3.0.0", onFourteen.NeedsNewerSystem?.Version.Text);
        Assert.Equal(new Version(15, 0), onFourteen.SystemNeeded);
        // The notes of 3.0.0 aren't of what this update brings.
        Assert.Equal(["2.0.0", "1.5.0"], onFourteen.Update!.NewReleases.Select(r => r.Version.Text));

        var onThirteen = Evaluate(feed, Feeds.Options(system: "13.6.1"));
        Assert.Equal("1.5.0", onThirteen.Update?.Version.Text);
        Assert.Equal("3.0.0", onThirteen.NeedsNewerSystem?.Version.Text);

        var onTwelve = Evaluate(feed, Feeds.Options(system: "12.7"));
        Assert.Null(onTwelve.Update);
        Assert.Equal("3.0.0", onTwelve.NeedsNewerSystem?.Version.Text);

        var onSixteen = Evaluate(feed, Feeds.Options(system: "26.2"));
        Assert.Equal("3.0.0", onSixteen.Update?.Version.Text);
        Assert.Null(onSixteen.NeedsNewerSystem);
    }

    [Fact]
    public void A_feed_for_another_app_is_refused()
    {
        var feed = new UpdateFeed("org.example.other", [Feeds.Release("9.0.0", Feeds.Asset("macos-arm64"))]);
        Assert.Equal(UpdateProblem.WrongApp, Assert.Throws<UpdateException>(() => Evaluate(feed, Feeds.Options())).Problem);
    }

    [Fact]
    public void An_expired_feed_is_refused()
    {
        var expires = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var feed = new UpdateFeed(Feeds.App, [Feeds.Release("9.0.0", Feeds.Asset("macos-arm64"))], expires);
        Assert.NotNull(Evaluate(feed, Feeds.Options(time: new FixedTime(expires.AddSeconds(-1)))).Update);
        Assert.Equal(UpdateProblem.ExpiredFeed, Assert.Throws<UpdateException>(() => Evaluate(feed, Feeds.Options(time: new FixedTime(expires)))).Problem);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
