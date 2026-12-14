using System.Security.Cryptography;
using System.Text;

namespace Cis.Updates.Tests;

public sealed class FeedTests
{
    private const string Hash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    private static UpdateFeed Parse(string json) => UpdateFeed.Parse(Encoding.UTF8.GetBytes(json), Feeds.Address);

    private static string Asset(string fields = "") =>
        $$"""{ "platform": "macos-arm64", "url": "Notes.zip", "size": 10, "sha256": "{{Hash}}"{{fields}} }""";

    private static string Feed(string releases, string fields = "") =>
        $$"""{ "format": 1, "app": "org.example.notes"{{fields}}, "releases": [{{releases}}] }""";

    private static string Release(string version = "1.4.0", string? assets = null, string fields = "") =>
        $$"""{ "version": "{{version}}"{{fields}}, "assets": [{{assets ?? Asset()}}] }""";

    [Fact]
    public void A_feed_is_read_whole()
    {
        var feed = Parse(Feed(Release(fields: """, "notes": "Faster search.\nFewer crashes.", "published": "2026-12-01T09:00:00Z" """,
            assets: Asset(""", "minimumOS": "13.5" """) + ", " + """{ "platform": "macos-x64", "url": "https://cdn.example.net/x64.zip", "size": 11, "sha256": "AA00000000000000000000000000000000000000000000000000000000000000" }"""),
            """, "expires": "2027-01-01T00:00:00Z" """));

        Assert.Equal("org.example.notes", feed.App);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), feed.Expires);
        var release = Assert.Single(feed.Releases);
        Assert.Equal(UpdateVersion.Parse("1.4.0"), release.Version);
        Assert.Equal("Faster search.\nFewer crashes.", release.Notes);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), release.Published);
        Assert.Equal(2, release.Assets.Count);
        var arm = release.Assets[0];
        Assert.Equal("macos-arm64", arm.Platform);
        // A relative address is the feed's neighbour.
        Assert.Equal(new Uri("https://updates.example.org/notes/Notes.zip"), arm.Url);
        Assert.Equal(10, arm.Size);
        Assert.Equal(Convert.FromHexString(Hash), arm.Sha256.ToArray());
        Assert.Equal(new Version(13, 5), arm.MinimumOS);
        Assert.Equal(new Uri("https://cdn.example.net/x64.zip"), release.Assets[1].Url);
        Assert.Null(release.Assets[1].MinimumOS);
    }

    [Fact]
    public void Fields_of_a_later_format_are_skipped()
    {
        var feed = Parse(Feed(Release(fields: """, "channel": { "name": "beta", "deep": [1, 2] } """), """, "mirror": "https://elsewhere" """));
        Assert.Single(feed.Releases);
    }

    [Fact]
    public void A_feed_written_is_read_back_the_same()
    {
        var data = Encoding.UTF8.GetBytes("archive");
        var original = new UpdateFeed(Feeds.App,
        [
            new UpdateRelease(UpdateVersion.Parse("2.0.0-beta.1+sha.1"), [Feeds.Asset("macos", data, minimumOS: new Version(13, 0))], "Notes \"quoted\" ✓", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)),
            new UpdateRelease(UpdateVersion.Parse("1.0.0"), [Feeds.Asset("windows-x64", data, url: "https://other.example.org/a.zip")]),
        ], new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var json = original.ToJson(Feeds.Address);
        // Beside the feed: written relative, so the feed and its archives move together.
        Assert.Contains("\"url\": \"Notes-macos.zip\"", Encoding.UTF8.GetString(json), StringComparison.Ordinal);

        var read = UpdateFeed.Parse(json, Feeds.Address);
        Assert.Equal(original.App, read.App);
        Assert.Equal(original.Expires, read.Expires);
        Assert.Equal(original.Releases.Count, read.Releases.Count);
        for (var i = 0; i < original.Releases.Count; i++)
        {
            var (a, b) = (original.Releases[i], read.Releases[i]);
            Assert.Equal(a.Version.Text, b.Version.Text);
            Assert.Equal(a.Notes, b.Notes);
            Assert.Equal(a.Published, b.Published);
            var (x, y) = (Assert.Single(a.Assets), Assert.Single(b.Assets));
            Assert.Equal(x.Platform, y.Platform);
            Assert.Equal(x.Url, y.Url);
            Assert.Equal(x.Size, y.Size);
            Assert.Equal(x.Sha256.ToArray(), y.Sha256.ToArray());
            Assert.Equal(x.MinimumOS, y.MinimumOS);
        }
    }

    [Theory]
    [InlineData("not json", "isn't JSON")]
    [InlineData("[]", "the feed isn't an object")]
    [InlineData("""{ "format": 2, "app": "a", "releases": [] }""", "format is 2")]
    [InlineData("""{ "format": "1", "app": "a", "releases": [] }""", "'format' that isn't a whole number")]
    [InlineData("""{ "format": 1, "releases": [] }""", "no 'app'")]
    [InlineData("""{ "format": 1, "app": "", "releases": [] }""", "no 'app'")]
    [InlineData("""{ "format": 1, "app": 5, "releases": [] }""", "'app' that isn't text")]
    [InlineData("""{ "format": 1, "app": "a" }""", "no 'releases'")]
    [InlineData("""{ "format": 1, "app": "a", "releases": {} }""", "'releases' that isn't a list")]
    [InlineData("""{ "format": 1, "app": "a", "app": "b", "releases": [] }""", "'app' twice")]
    [InlineData("""{ "format": 1, "app": "a", "releases": [], "expires": "soon" }""", "isn't a date and time")]
    [InlineData("""{ "format": 1, "app": "a", "releases": [5] }""", "a release isn't an object")]
    [InlineData("""{ "format": 1, "app": "a", "releases": [{ "version": "1.0", "assets": [] }] }""", "is not a version")]
    [InlineData("""{ "format": 1, "app": "a", "releases": [{ "version": "1.0.0" }] }""", "no 'assets'")]
    [InlineData("""{ "format": 1, "app": "a", "releases": [{ "version": "1.0.0", "assets": [] }, { "version": "1.0.0+b", "assets": [] }] }""", "version 1.0.0+b twice")]
    public void What_isnt_a_feed_is_refused_saying_why(string json, string why)
    {
        var refusal = Assert.Throws<UpdateException>(() => Parse(json));
        Assert.Equal(UpdateProblem.InvalidFeed, refusal.Problem);
        Assert.Contains(why, refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "platform": "MacOS", "url": "a.zip", "size": 1, "sha256": "HASH" }""", "not a platform name")]
    [InlineData("""{ "platform": "macos-", "url": "a.zip", "size": 1, "sha256": "HASH" }""", "not a platform name")]
    [InlineData("""{ "platform": "macos", "url": "http://example.org/a.zip", "size": 1, "sha256": "HASH" }""", "isn't an https address")]
    [InlineData("""{ "platform": "macos", "url": "file:///etc/passwd", "size": 1, "sha256": "HASH" }""", "isn't an https address")]
    [InlineData("""{ "platform": "macos", "url": "ftp://example.org/a.zip", "size": 1, "sha256": "HASH" }""", "isn't an https address")]
    [InlineData("""{ "platform": "macos", "url": "a.zip", "size": 0, "sha256": "HASH" }""", "size of 0")]
    [InlineData("""{ "platform": "macos", "url": "a.zip", "size": -5, "sha256": "HASH" }""", "size of -5")]
    [InlineData("""{ "platform": "macos", "url": "a.zip", "size": 1.5, "sha256": "HASH" }""", "isn't a whole number")]
    [InlineData("""{ "platform": "macos", "url": "a.zip", "size": 99999999999999999999, "sha256": "HASH" }""", "isn't a whole number")]
    [InlineData("""{ "platform": "macos", "url": "a.zip", "size": 1, "sha256": "abc" }""", "isn't 64 hexadecimal digits")]
    [InlineData("""{ "platform": "macos", "url": "a.zip", "size": 1, "sha256": "zz86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08" }""", "isn't 64 hexadecimal digits")]
    [InlineData("""{ "platform": "macos", "url": "a.zip", "size": 1, "sha256": "HASH", "minimumOS": "13.x" }""", "minimum OS version")]
    [InlineData("""{ "platform": "macos", "url": "a.zip", "size": 1, "sha256": "HASH", "minimumOS": "1.2.3.4.5" }""", "minimum OS version")]
    [InlineData("""{ "platform": "macos", "url": "a.zip", "size": 1, "sha256": "HASH", "minimumOS": "-13" }""", "minimum OS version")]
    [InlineData("""{ "platform": "macos", "url": "a.zip", "size": 1 }""", "no 'sha256'")]
    public void An_archive_that_isnt_one_is_refused_saying_why(string asset, string why)
    {
        var refusal = Assert.Throws<UpdateException>(() => Parse(Feed(Release(assets: asset.Replace("HASH", Hash, StringComparison.Ordinal)))));
        Assert.Equal(UpdateProblem.InvalidFeed, refusal.Problem);
        Assert.Contains(why, refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_feed_that_isnt_utf8_is_refused_before_it_is_read()
    {
        var json = Encoding.UTF8.GetBytes(Feed(Release(fields: """, "notes": "ab" """)));
        var at = Array.IndexOf(json, (byte)'a', Encoding.UTF8.GetString(json).IndexOf("\"ab\"", StringComparison.Ordinal));
        json[at] = 0xBE;
        var refusal = Assert.Throws<UpdateException>(() => UpdateFeed.Parse(json, Feeds.Address));
        Assert.Contains("isn't UTF-8", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_archives_of_one_platform_are_refused()
    {
        var refusal = Assert.Throws<UpdateException>(() => Parse(Feed(Release(assets: Asset() + "," + Asset()))));
        Assert.Contains("two archives for macos-arm64", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_archive_on_this_machine_may_be_http()
    {
        var feed = UpdateFeed.Parse(Encoding.UTF8.GetBytes(Feed(Release(assets: $$"""{ "platform": "macos", "url": "http://127.0.0.1:8080/a.zip", "size": 1, "sha256": "{{Hash}}" }"""))),
            new Uri("http://127.0.0.1:8080/feed.json"));
        Assert.Equal(new Uri("http://127.0.0.1:8080/a.zip"), feed.Releases[0].Assets[0].Url);
    }

    [Fact]
    public void Limits_hold_against_a_feed_too_large_or_too_deep()
    {
        var releases = string.Join(",", Enumerable.Range(0, UpdateFeed.MaxReleases + 1).Select(i => $$"""{ "version": "1.0.{{i}}", "assets": [] }"""));
        Assert.Contains("more than the 1000 read", Assert.Throws<UpdateException>(() => Parse(Feed(releases))).Message, StringComparison.Ordinal);

        var assets = string.Join(",", Enumerable.Range(0, UpdateFeed.MaxAssets + 1).Select(i => $$"""{ "platform": "p{{i}}", "url": "a.zip", "size": 1, "sha256": "{{Hash}}" }"""));
        Assert.Contains("more than the 32 read", Assert.Throws<UpdateException>(() => Parse(Feed(Release(assets: assets)))).Message, StringComparison.Ordinal);

        var notes = new string('n', UpdateFeed.MaxNotesLength + 1);
        Assert.Contains("longer than", Assert.Throws<UpdateException>(() => Parse(Feed(Release(fields: $$""", "notes": "{{notes}}" """)))).Message, StringComparison.Ordinal);

        var deep = string.Concat(Enumerable.Repeat("[", 64)) + string.Concat(Enumerable.Repeat("]", 64));
        Assert.Equal(UpdateProblem.InvalidFeed, Assert.Throws<UpdateException>(() => Parse(Feed(Release(fields: $$""", "extra": {{deep}} """)))).Problem);
    }

    [Fact]
    public void Random_damage_to_a_feed_is_refused_or_read_never_anything_else()
    {
        var json = Encoding.UTF8.GetBytes(Feed(Release(fields: """, "notes": "n", "published": "2026-12-01T09:00:00Z" """) + "," + Release("1.5.0-rc.1")));
        var random = new Random(20261215);
        for (var round = 0; round < 3000; round++)
        {
            var damaged = (byte[])json.Clone();
            var changes = random.Next(1, 4);
            for (var i = 0; i < changes; i++) damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            if (random.Next(4) == 0) damaged = damaged[..random.Next(damaged.Length)];
            try
            {
                _ = UpdateFeed.Parse(damaged, Feeds.Address);
            }
            catch (UpdateException ex)
            {
                Assert.Equal(UpdateProblem.InvalidFeed, ex.Problem);
            }
        }
    }

    [Fact]
    public void Operating_system_versions_are_read_strictly()
    {
        Assert.True(UpdateFeed.TryParseSystemVersion("13", out var v13));
        Assert.Equal(new Version(13, 0), v13);
        Assert.True(UpdateFeed.TryParseSystemVersion("10.0.19041", out var windows));
        Assert.Equal(new Version(10, 0, 19041), windows);
        foreach (var text in new[] { "", ".", "13.", ".13", "13..1", "1.2.3.4.5", "13a", " 13", "1234567890" })
        {
            Assert.False(UpdateFeed.TryParseSystemVersion(text, out _), text);
        }
    }

    [Fact]
    public void Platform_names_are_lowercase_words()
    {
        Assert.True(UpdatePlatform.IsValidName("macos-arm64"));
        Assert.True(UpdatePlatform.IsValidName("macos"));
        Assert.False(UpdatePlatform.IsValidName("macOS"));
        Assert.False(UpdatePlatform.IsValidName("macos--arm64"));
        Assert.False(UpdatePlatform.IsValidName("macos/arm64"));
        Assert.False(UpdatePlatform.IsValidName(""));
        // This machine's, the best first, then one for any processor.
        Assert.Equal(2, UpdatePlatform.Current.Count);
        Assert.StartsWith(UpdatePlatform.Current[1] + "-", UpdatePlatform.Current[0], StringComparison.Ordinal);
        if (OperatingSystem.IsMacOS()) Assert.Equal("macos", UpdatePlatform.Current[1]);
    }

    [Fact]
    public void An_asset_must_have_a_whole_hash()
    {
        Assert.Throws<ArgumentException>(() => new UpdateAsset("macos", Feeds.Address, 1, new byte[31]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UpdateAsset("macos", Feeds.Address, 0, SHA256.HashData([])));
    }
}
