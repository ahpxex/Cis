using System.Security.Cryptography;

namespace Cis.Updates.Tests;

/// <summary>Checking and downloading against a server on the loopback interface, never the network.</summary>
public sealed class DownloadTests : IDisposable
{
    private static readonly byte[] s_archive = RandomNumberGenerator.GetBytes(300 * 1024 + 17);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"cis-updates-{Guid.NewGuid():N}");
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public void Dispose()
    {
        _http.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The update to <paramref name="data"/> at the server's <c>/Notes.zip</c>, as a feed at <c>/feed.json</c> would offer it.</summary>
    private (UpdateClient Client, AvailableUpdate Update) Offer(LoopbackServer server, byte[] data, string path = "Notes.zip")
    {
        var feedAddress = new Uri(server.Address, "feed.json");
        var options = Feeds.Options(feed: feedAddress);
        var asset = new UpdateAsset("macos-arm64", new Uri(server.Address, path), data.Length, SHA256.HashData(data));
        var feed = new UpdateFeed(Feeds.App, [new UpdateRelease(UpdateVersion.Parse("1.4.0"), [asset])]);
        return (new UpdateClient(options, _http), UpdateClient.Evaluate(feed, options).Update!);
    }

    private string Part(byte[] data) => Path.Combine(_folder, Convert.ToHexStringLower(SHA256.HashData(data)) + ".part");

    [Fact]
    public async Task A_check_reads_the_signed_feed_and_offers_its_update()
    {
        var feed = Feeds.Feed(Feeds.Release("1.4.0", Feeds.Asset("macos-arm64", s_archive, url: "Notes.zip")));
        await using var server = new LoopbackServer(r => new LoopbackResponse { Body = SignedFeed.Create(feed.ToJson(), [Feeds.Publisher]) });
        var client = new UpdateClient(Feeds.Options(feed: new Uri(server.Address, "feed.json")), _http);

        var check = await client.CheckAsync(Token);

        Assert.Equal("1.4.0", check.Update?.Version.Text);
        Assert.Equal("/feed.json", Assert.Single(server.Requests).Path);
    }

    [Fact]
    public async Task A_check_of_a_feed_signed_by_a_stranger_or_too_long_is_refused()
    {
        var feed = Feeds.Feed(Feeds.Release("1.4.0", Feeds.Asset("macos-arm64")));
        await using var stranger = new LoopbackServer(r => new LoopbackResponse { Body = SignedFeed.Create(feed.ToJson(), [Feeds.Stranger]) });
        var client = new UpdateClient(Feeds.Options(feed: new Uri(stranger.Address, "feed.json")), _http);
        Assert.Equal(UpdateProblem.UntrustedFeed, (await Assert.ThrowsAsync<UpdateException>(() => client.CheckAsync(Token))).Problem);

        // Too long, whether the server says so or not.
        var huge = new byte[SignedFeed.MaxBytes + 10];
        await using var said = new LoopbackServer(r => new LoopbackResponse { Body = huge });
        var saidClient = new UpdateClient(Feeds.Options(feed: new Uri(said.Address, "feed.json")), _http);
        Assert.Equal(UpdateProblem.InvalidFeed, (await Assert.ThrowsAsync<UpdateException>(() => saidClient.CheckAsync(Token))).Problem);
        await using var unsaid = new LoopbackServer(r => new LoopbackResponse { Body = huge, SendLength = false });
        var unsaidClient = new UpdateClient(Feeds.Options(feed: new Uri(unsaid.Address, "feed.json")), _http);
        Assert.Equal(UpdateProblem.InvalidFeed, (await Assert.ThrowsAsync<UpdateException>(() => unsaidClient.CheckAsync(Token))).Problem);
    }

    [Fact]
    public async Task A_check_that_cant_reach_the_server_or_gets_an_error_says_which()
    {
        await using var missing = new LoopbackServer(r => new LoopbackResponse { Status = 404 });
        var client = new UpdateClient(Feeds.Options(feed: new Uri(missing.Address, "feed.json")), _http);
        Assert.Equal(UpdateProblem.Server, (await Assert.ThrowsAsync<UpdateException>(() => client.CheckAsync(Token))).Problem);

        Uri gone;
        await using (var server = new LoopbackServer(r => new LoopbackResponse()))
        {
            gone = new Uri(server.Address, "feed.json");
        }
        var nowhere = new UpdateClient(Feeds.Options(feed: gone), _http);
        Assert.Equal(UpdateProblem.Network, (await Assert.ThrowsAsync<UpdateException>(() => nowhere.CheckAsync(Token))).Problem);
    }

    [Fact]
    public void A_feed_not_on_https_is_refused_before_any_request()
    {
        Assert.Throws<ArgumentException>(() => new UpdateClient(Feeds.Options(feed: new Uri("http://updates.example.org/feed.json")), _http));
    }

    [Fact]
    public async Task An_archive_comes_whole_and_checked_telling_its_progress()
    {
        await using var server = new LoopbackServer(r => LoopbackServer.Serve(r, s_archive));
        var (client, update) = Offer(server, s_archive);
        var progress = new Recorded();

        var downloaded = await client.DownloadAsync(update, _folder, progress, Token);

        Assert.Equal(s_archive, await File.ReadAllBytesAsync(downloaded.Path, Token));
        Assert.Same(update, downloaded.Update);
        Assert.False(File.Exists(Part(s_archive)));
        Assert.Equal(new UpdateProgress(0, s_archive.Length), progress.Reports[0]);
        Assert.Equal(new UpdateProgress(s_archive.Length, s_archive.Length), progress.Reports[^1]);
        Assert.True(progress.Reports.Zip(progress.Reports.Skip(1)).All(pair => pair.First.Received <= pair.Second.Received));

        // Asked again, the archive is there: nothing is downloaded.
        var again = await client.DownloadAsync(update, _folder, null, Token);
        Assert.Equal(downloaded.Path, again.Path);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task A_connection_that_breaks_partway_is_taken_up_where_it_broke()
    {
        var cut = 100 * 1024;
        var answered = 0;
        await using var server = new LoopbackServer(r => Interlocked.Increment(ref answered) == 1
            ? LoopbackServer.Serve(r, s_archive, cutAfter: cut)
            : LoopbackServer.Serve(r, s_archive));
        var (client, update) = Offer(server, s_archive);

        var downloaded = await client.DownloadAsync(update, _folder, null, Token);

        Assert.Equal(s_archive, await File.ReadAllBytesAsync(downloaded.Path, Token));
        var requests = server.Requests.ToArray();
        Assert.Equal(2, requests.Length);
        Assert.Null(requests[0].RangeFrom);
        Assert.Equal(cut, requests[1].RangeFrom);
    }

    [Fact]
    public async Task A_connection_that_keeps_breaking_with_nothing_new_ends_the_download_and_keeps_what_came()
    {
        var cut = 50 * 1024;
        var good = false;
        await using var server = new LoopbackServer(r => good
            ? LoopbackServer.Serve(r, s_archive)
            : LoopbackServer.Serve(r, s_archive, cutAfter: r.RangeFrom is null ? cut : 0));
        var (client, update) = Offer(server, s_archive);

        var refusal = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(update, _folder, null, Token));
        Assert.Equal(UpdateProblem.Interrupted, refusal.Problem);
        Assert.Equal(cut, new FileInfo(Part(s_archive)).Length);

        // Later, the server mended: the download carries on from what came.
        good = true;
        var before = server.Requests.Count;
        var downloaded = await client.DownloadAsync(update, _folder, null, Token);
        Assert.Equal(s_archive, await File.ReadAllBytesAsync(downloaded.Path, Token));
        Assert.Equal(cut, server.Requests.Skip(before).First().RangeFrom);
    }

    [Fact]
    public async Task A_cancelled_download_keeps_what_came_and_the_next_carries_on()
    {
        var release = new TaskCompletionSource();
        var held = 64 * 1024;
        await using var server = new LoopbackServer(r => r.RangeFrom is null
            ? new LoopbackResponse { Body = s_archive, HoldAfter = held, Release = release.Task }
            : LoopbackServer.Serve(r, s_archive));
        var (client, update) = Offer(server, s_archive);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var progress = new Recorded(p =>
        {
            if (p.Received >= held) cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.DownloadAsync(update, _folder, progress, cancellation.Token));
        release.SetResult();
        var kept = new FileInfo(Part(s_archive)).Length;
        Assert.InRange(kept, 1, held);

        var downloaded = await client.DownloadAsync(update, _folder, null, Token);
        Assert.Equal(s_archive, await File.ReadAllBytesAsync(downloaded.Path, Token));
        Assert.Equal(kept, server.Requests.Last().RangeFrom);
    }

    [Fact]
    public async Task A_server_that_ignores_the_range_sends_it_all_again_and_that_is_read_from_the_start()
    {
        Directory.CreateDirectory(_folder);
        // Half of it, from an earlier try.
        await File.WriteAllBytesAsync(Part(s_archive), s_archive[..1000], Token);
        await using var server = new LoopbackServer(r => new LoopbackResponse { Body = s_archive });
        var (client, update) = Offer(server, s_archive);

        var downloaded = await client.DownloadAsync(update, _folder, null, Token);

        Assert.Equal(s_archive, await File.ReadAllBytesAsync(downloaded.Path, Token));
        Assert.Equal(1000, Assert.Single(server.Requests).RangeFrom);
    }

    [Fact]
    public async Task An_archive_that_isnt_what_the_feed_says_is_thrown_away()
    {
        var other = (byte[])s_archive.Clone();
        other[^1] ^= 1;
        await using var server = new LoopbackServer(r => LoopbackServer.Serve(r, other));
        var (client, update) = Offer(server, s_archive);

        var refusal = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(update, _folder, null, Token));

        Assert.Equal(UpdateProblem.HashMismatch, refusal.Problem);
        Assert.Empty(Directory.GetFiles(_folder));
        // Downloaded whole in one go, it isn't tried again.
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task A_file_joined_from_two_versions_is_downloaded_once_more_whole()
    {
        Directory.CreateDirectory(_folder);
        // What came before is of another file the server had then.
        var stale = RandomNumberGenerator.GetBytes(1000);
        await File.WriteAllBytesAsync(Part(s_archive), stale, Token);
        await using var server = new LoopbackServer(r => LoopbackServer.Serve(r, s_archive));
        var (client, update) = Offer(server, s_archive);

        var downloaded = await client.DownloadAsync(update, _folder, null, Token);

        Assert.Equal(s_archive, await File.ReadAllBytesAsync(downloaded.Path, Token));
        Assert.Equal([1000L, null], server.Requests.Select(r => r.RangeFrom));
    }

    [Fact]
    public async Task A_length_other_than_the_feeds_is_refused_whether_said_or_sent()
    {
        await using var says = new LoopbackServer(r => new LoopbackResponse { Body = s_archive, ClaimedLength = s_archive.Length + 1, CutAfter = 10 });
        var (client, update) = Offer(says, s_archive);
        Assert.Equal(UpdateProblem.SizeMismatch, (await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(update, _folder, null, Token))).Problem);

        // Sent with no length said: more than the feed's is never written.
        var longer = s_archive.Concat(new byte[4096]).ToArray();
        await using var sends = new LoopbackServer(r => new LoopbackResponse { Body = longer, SendLength = false });
        var (client2, update2) = Offer(sends, s_archive);
        Assert.Equal(UpdateProblem.SizeMismatch, (await Assert.ThrowsAsync<UpdateException>(() => client2.DownloadAsync(update2, _folder, null, Token))).Problem);
        Assert.False(File.Exists(Part(s_archive)));
    }

    [Fact]
    public async Task An_archive_longer_than_the_app_takes_is_not_downloaded()
    {
        await using var server = new LoopbackServer(r => LoopbackServer.Serve(r, s_archive));
        var options = Feeds.Options(feed: new Uri(server.Address, "feed.json"));
        options = new UpdateOptions
        {
            Feed = options.Feed,
            App = options.App,
            CurrentVersion = options.CurrentVersion,
            TrustedKeys = options.TrustedKeys,
            Platforms = options.Platforms,
            SystemVersion = options.SystemVersion,
            MaxArchiveBytes = 1000,
        };
        var feed = new UpdateFeed(Feeds.App, [Feeds.Release("2.0.0", Feeds.Asset("macos-arm64", s_archive))]);
        var update = UpdateClient.Evaluate(feed, options).Update!;

        var refusal = await Assert.ThrowsAsync<UpdateException>(() => new UpdateClient(options, _http).DownloadAsync(update, _folder, null, Token));

        Assert.Equal(UpdateProblem.SizeMismatch, refusal.Problem);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task A_missing_archive_is_the_servers_error()
    {
        await using var server = new LoopbackServer(r => new LoopbackResponse { Status = 404 });
        var (client, update) = Offer(server, s_archive);
        Assert.Equal(UpdateProblem.Server, (await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(update, _folder, null, Token))).Problem);
    }

    [Fact]
    public async Task A_finished_archive_damaged_since_is_downloaded_again()
    {
        await using var server = new LoopbackServer(r => LoopbackServer.Serve(r, s_archive));
        var (client, update) = Offer(server, s_archive);
        var first = await client.DownloadAsync(update, _folder, null, Token);
        await File.WriteAllBytesAsync(first.Path, s_archive[..10], Token);

        var second = await client.DownloadAsync(update, _folder, null, Token);

        Assert.Equal(s_archive, await File.ReadAllBytesAsync(second.Path, Token));
        Assert.Equal(2, server.Requests.Count);
    }

    /// <summary>Progress told as it happens, on the download's own thread (<see cref="Progress{T}"/> would post it elsewhere).</summary>
    private sealed class Recorded(Action<UpdateProgress>? then = null) : IProgress<UpdateProgress>
    {
        public List<UpdateProgress> Reports { get; } = [];

        public void Report(UpdateProgress value)
        {
            lock (Reports) Reports.Add(value);
            then?.Invoke(value);
        }
    }
}
