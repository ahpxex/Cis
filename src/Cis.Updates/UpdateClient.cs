using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Cis.Updates;

/// <summary>What an app says about itself and its publisher, to check for updates (<see cref="UpdateClient"/>).</summary>
public sealed class UpdateOptions
{
    /// <summary>Where the signed feed is (<see cref="SignedFeed"/>): https, or http to this machine.</summary>
    public required Uri Feed { get; init; }

    /// <summary>The app's identifier (its bundle identifier), which the feed must be for.</summary>
    public required string App { get; init; }

    /// <summary>The version running now: only newer ones are offered, so an old feed served again offers nothing.</summary>
    public required UpdateVersion CurrentVersion { get; init; }

    /// <summary>The publisher's keys the app trusts, carried in its code.</summary>
    public required IReadOnlyList<UpdatePublicKey> TrustedKeys { get; init; }

    /// <summary>The platforms an archive may be for, the best first (<see cref="UpdatePlatform.Current"/>).</summary>
    public IReadOnlyList<string> Platforms { get; init; } = UpdatePlatform.Current;

    /// <summary>The operating system's version, against each archive's minimum.</summary>
    public Version SystemVersion { get; init; } = Environment.OSVersion.Version;

    /// <summary>Whether prereleases (<c>2.0.0-beta.1</c>) are offered. A prerelease running now is updated to newer releases either way.</summary>
    public bool Prereleases { get; init; }

    /// <summary>The longest archive downloaded, in bytes, whatever the feed says.</summary>
    public long MaxArchiveBytes { get; init; } = 4L * 1024 * 1024 * 1024;

    /// <summary>The clock a feed's expiry is read against.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>What a check for updates found (<see cref="UpdateClient.CheckAsync"/>).</summary>
public sealed class UpdateCheck
{
    internal UpdateCheck(UpdateFeed feed, AvailableUpdate? update, UpdateRelease? needsNewerSystem, Version? systemNeeded)
    {
        Feed = feed;
        Update = update;
        NeedsNewerSystem = needsNewerSystem;
        SystemNeeded = systemNeeded;
    }

    /// <summary>The feed, checked and read.</summary>
    public UpdateFeed Feed { get; }

    /// <summary>The newest version this machine can run that is newer than the one running, or null if there is none.</summary>
    public AvailableUpdate? Update { get; }

    /// <summary>
    /// A version newer than <see cref="Update"/> (or than the one running) that this machine's operating system is too
    /// old for, so the app can say so; null if there is none.
    /// </summary>
    public UpdateRelease? NeedsNewerSystem { get; }

    /// <summary>The operating system version <see cref="NeedsNewerSystem"/> needs.</summary>
    public Version? SystemNeeded { get; }
}

/// <summary>A newer version, and its archive for this machine.</summary>
public sealed class AvailableUpdate
{
    internal AvailableUpdate(UpdateRelease release, UpdateAsset asset, IReadOnlyList<UpdateRelease> newReleases)
    {
        Release = release;
        Asset = asset;
        NewReleases = newReleases;
    }

    public UpdateVersion Version => Release.Version;

    public UpdateRelease Release { get; }

    /// <summary>The archive to download.</summary>
    public UpdateAsset Asset { get; }

    /// <summary>
    /// Every release since the one running, up to this one, the newest first: their notes together are what changes
    /// (a release for no archive of this machine's still has notes that apply).
    /// </summary>
    public IReadOnlyList<UpdateRelease> NewReleases { get; }
}

/// <summary>An update's archive on disk, whole, of the length and SHA-256 its signed feed says (<see cref="UpdateClient.DownloadAsync"/>).</summary>
public sealed class DownloadedUpdate
{
    internal DownloadedUpdate(AvailableUpdate update, string path)
    {
        Update = update;
        Path = path;
    }

    public AvailableUpdate Update { get; }

    /// <summary>The archive's file.</summary>
    public string Path { get; }
}

/// <summary>How much of an archive is on disk (<see cref="UpdateClient.DownloadAsync"/>).</summary>
public readonly record struct UpdateProgress(long Received, long Total)
{
    /// <summary>The share done, 0 to 1.</summary>
    public double Fraction => Total <= 0 ? 0 : (double)Received / Total;
}

/// <summary>
/// Checks an app's signed update feed and downloads the archive of the newest version: the publisher's signature over
/// the feed is checked before anything in it is read, and the archive's length and SHA-256 must be the feed's, so what
/// comes is what the publisher signed. Installing the archive (with its code signature checked against the running
/// app's) is the platform's part.
/// </summary>
/// <remarks>
/// Safe to use from any thread; its work is done off the calling thread (with <c>ConfigureAwait(false)</c>), and the
/// app brings results back to the UI thread itself. The <see cref="HttpClient"/> is the app's, used and not disposed.
/// </remarks>
public sealed class UpdateClient
{
    // Bytes copied at a time, and how often progress is told.
    private const int BufferSize = 64 * 1024;

    // A connection that breaks before anything more came, this many times in a row, ends a download (kept for later).
    private const int MaxFruitlessTries = 3;

    private readonly HttpClient _http;

    public UpdateClient(UpdateOptions options, HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(http);
        if (!UpdateFeed.IsAllowedAddress(options.Feed)) throw new ArgumentException("The feed's address must be https (or http to this machine).", nameof(options));
        if (options.TrustedKeys.Count == 0) throw new ArgumentException("The app must trust at least one key.", nameof(options));
        Options = options;
        _http = http;
    }

    public UpdateOptions Options { get; }

    /// <summary>Downloads the feed, checks it is signed by a trusted key and for this app, and finds the update this machine would get.</summary>
    /// <exception cref="UpdateException">The feed couldn't be had, or isn't believed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> was cancelled.</exception>
    public async Task<UpdateCheck> CheckAsync(CancellationToken cancellation = default)
    {
        byte[] signed;
        try
        {
            using var response = await _http.GetAsync(Options.Feed, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw ServerError(response.StatusCode, "the update feed");
            if (response.Content.Headers.ContentLength > SignedFeed.MaxBytes) throw TooLongFeed();
            using var body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            // One byte more than allowed, to tell a feed of the longest length from a longer one, whatever the header said.
            var buffer = new byte[SignedFeed.MaxBytes + 1];
            var read = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellation).ConfigureAwait(false);
            if (read > SignedFeed.MaxBytes) throw TooLongFeed();
            signed = buffer[..read];
        }
        catch (Exception ex) when (IsNetworkFailure(ex, cancellation))
        {
            throw new UpdateException(UpdateProblem.Network, "The update feed couldn't be downloaded. Check the connection, then try again.", ex);
        }
        var feed = SignedFeed.Read(signed, [.. Options.TrustedKeys], Options.Feed);
        return Evaluate(feed, Options);
    }

    private static UpdateException TooLongFeed() =>
        new(UpdateProblem.InvalidFeed, $"The update feed can't be read: it is longer than {SignedFeed.MaxBytes} bytes.");

    /// <summary>
    /// What a feed, checked already, offers an app described by <paramref name="options"/>: it must be for the app and
    /// not expired; then the newest release newer than the running one with an archive for one of its platforms whose
    /// minimum operating system it meets.
    /// </summary>
    /// <exception cref="UpdateException">The feed is for another app, or expired.</exception>
    public static UpdateCheck Evaluate(UpdateFeed feed, UpdateOptions options)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(options);
        if (!string.Equals(feed.App, options.App, StringComparison.Ordinal))
        {
            throw new UpdateException(UpdateProblem.WrongApp, $"The update feed is for '{UpdateVersion.Shorten(feed.App)}', not this app ({options.App}).");
        }
        if (feed.Expires is { } expires && options.Time.GetUtcNow() >= expires)
        {
            throw new UpdateException(UpdateProblem.ExpiredFeed, $"The update feed expired on {expires:u}: it is an old one, or the publisher hasn't signed a new one.");
        }
        // Newer than the running version, newest first; prereleases only when asked for.
        var newer = feed.Releases
            .Where(release => release.Version > options.CurrentVersion && (options.Prereleases || !release.Version.IsPrerelease))
            .OrderByDescending(release => release.Version)
            .ToList();
        UpdateRelease? needsNewerSystem = null;
        Version? systemNeeded = null;
        for (var i = 0; i < newer.Count; i++)
        {
            var release = newer[i];
            var asset = Pick(release, options, out var tooOld);
            if (asset is not null) return new UpdateCheck(feed, new AvailableUpdate(release, asset, newer[i..]), needsNewerSystem, systemNeeded);
            if (needsNewerSystem is null && tooOld is not null)
            {
                needsNewerSystem = release;
                systemNeeded = tooOld;
            }
        }
        return new UpdateCheck(feed, null, needsNewerSystem, systemNeeded);
    }

    /// <summary>The release's archive for the best of the platforms that the system meets; else null, with the least system an archive for one of them needs.</summary>
    private static UpdateAsset? Pick(UpdateRelease release, UpdateOptions options, out Version? tooOld)
    {
        tooOld = null;
        foreach (var platform in options.Platforms)
        {
            foreach (var asset in release.Assets)
            {
                if (!string.Equals(asset.Platform, platform, StringComparison.Ordinal)) continue;
                if (asset.MinimumOS is null || options.SystemVersion >= asset.MinimumOS) return asset;
                if (tooOld is null || asset.MinimumOS < tooOld) tooOld = asset.MinimumOS;
            }
        }
        return null;
    }

    /// <summary>
    /// Downloads the update's archive into <paramref name="folder"/>, carrying on from what an earlier try left there,
    /// and checks its length and SHA-256 against the feed's. A connection that breaks partway is taken up again where it
    /// broke (an HTTP range); a server that sends the whole file instead is read from the start.
    /// </summary>
    /// <param name="folder">The app's own folder for downloads (its caches); made if it isn't there.</param>
    /// <param name="progress">Told how much is on disk as it comes, on whichever thread the download runs.</param>
    /// <returns>The archive, whole and checked. Its file is named for its SHA-256, so a second download of it finds it there.</returns>
    /// <exception cref="UpdateException">It couldn't be had whole, or isn't what the feed says.</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellation"/> was cancelled; what came is kept, and the next download carries on from it.
    /// </exception>
    public async Task<DownloadedUpdate> DownloadAsync(AvailableUpdate update, string folder, IProgress<UpdateProgress>? progress = null,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var asset = update.Asset;
        if (asset.Size > Options.MaxArchiveBytes)
        {
            throw new UpdateException(UpdateProblem.SizeMismatch, $"The update is {asset.Size} bytes, more than the {Options.MaxArchiveBytes} the app downloads.");
        }
        if (!UpdateFeed.IsAllowedAddress(asset.Url)) throw new UpdateException(UpdateProblem.InvalidFeed, "The update's address isn't https.");
        var name = Convert.ToHexStringLower(asset.Sha256.Span);
        string done;
        string part;
        try
        {
            Directory.CreateDirectory(folder);
            done = System.IO.Path.Combine(folder, name + ".archive");
            part = System.IO.Path.Combine(folder, name + ".part");
            if (File.Exists(done))
            {
                if (await IsWhole(done, asset, cancellation).ConfigureAwait(false)) return new DownloadedUpdate(update, done);
                File.Delete(done);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw StorageFailure(ex);
        }
        var resumed = false;
        var startedOver = false;
        var refusals = 0;
        var fruitless = 0;
        long? brokenAt = null;
        while (true)
        {
            long have;
            try
            {
                have = File.Exists(part) ? new FileInfo(part).Length : 0;
                if (have > asset.Size)
                {
                    File.Delete(part);
                    have = 0;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw StorageFailure(ex);
            }
            if (brokenAt is { } before)
            {
                // A try that brought nothing more counts against the download; one that did starts the count again.
                fruitless = have > before ? 0 : fruitless + 1;
                if (fruitless >= MaxFruitlessTries)
                {
                    throw new UpdateException(UpdateProblem.Interrupted,
                        $"The connection kept breaking during the download ({have} of {asset.Size} bytes came). Try again to carry on.");
                }
                brokenAt = null;
            }
            if (have < asset.Size)
            {
                var outcome = await Fetch(asset, part, have, progress, cancellation).ConfigureAwait(false);
                switch (outcome)
                {
                    case FetchOutcome.Whole:
                        break;
                    case FetchOutcome.Appended:
                        resumed = true;
                        break;
                    case FetchOutcome.StartOver:
                        // The server wouldn't carry on from what is here (or sent a range of nothing asked for): from
                        // the start, as long as it doesn't refuse that too.
                        if (++refusals > 2)
                        {
                            throw new UpdateException(UpdateProblem.Server, "The server wouldn't send the update as asked (it answered with the wrong part of it).");
                        }
                        Delete(part);
                        continue;
                    default:
                        resumed |= outcome == FetchOutcome.BrokenAfterAppending;
                        brokenAt = have;
                        continue;
                }
            }
            bool whole;
            try
            {
                whole = await IsWhole(part, asset, cancellation).ConfigureAwait(false);
                if (whole)
                {
                    File.Move(part, done, overwrite: true);
                    return new DownloadedUpdate(update, done);
                }
                File.Delete(part);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw StorageFailure(ex);
            }
            // Joined from two tries, the file may be the halves of two different ones: once more, whole, from the start.
            if (!resumed || startedOver)
            {
                throw new UpdateException(UpdateProblem.HashMismatch,
                    "The downloaded update isn't the one its publisher signed (its SHA-256 differs), so it was thrown away.");
            }
            startedOver = true;
            resumed = false;
        }
    }

    private enum FetchOutcome : byte
    {
        Whole,
        Appended,
        StartOver,
        Broken,
        BrokenAfterAppending,
    }

    /// <summary>One request: the archive from <paramref name="have"/> on, into <paramref name="part"/>.</summary>
    private async Task<FetchOutcome> Fetch(UpdateAsset asset, string part, long have, IProgress<UpdateProgress>? progress, CancellationToken cancellation)
    {
        HttpResponseMessage response;
        using var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
        if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsNetworkFailure(ex, cancellation))
        {
            throw new UpdateException(UpdateProblem.Network, "The update couldn't be downloaded. Check the connection, then try again.", ex);
        }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) return FetchOutcome.StartOver;
            if (!response.IsSuccessStatusCode) throw ServerError(response.StatusCode, "the update");
            long start;
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                // The rest of the file, from where the part ends; anything else isn't the rest of it.
                var range = response.Content.Headers.ContentRange;
                if (have == 0 || range?.From != have) return FetchOutcome.StartOver;
                if (range.Length is { } length && length != asset.Size) throw SizeMismatch(length, asset.Size, part);
                start = have;
            }
            else
            {
                // The whole file: no range asked for, or the server ignored it.
                if (response.Content.Headers.ContentLength is { } length && length != asset.Size) throw SizeMismatch(length, asset.Size, part);
                start = 0;
            }
            var appending = start > 0;
            Stream body;
            try
            {
                body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsNetworkFailure(ex, cancellation))
            {
                return appending ? FetchOutcome.BrokenAfterAppending : FetchOutcome.Broken;
            }
            using (body)
            {
                FileStream file;
                try
                {
                    file = new FileStream(part, start == 0 ? FileMode.Create : FileMode.Open, FileAccess.Write, FileShare.None, 1, useAsync: true);
                    file.SetLength(start);
                    file.Position = start;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw StorageFailure(ex);
                }
                using (file)
                {
                    var buffer = new byte[BufferSize];
                    var received = start;
                    progress?.Report(new UpdateProgress(received, asset.Size));
                    while (true)
                    {
                        int read;
                        try
                        {
                            read = await body.ReadAsync(buffer, cancellation).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (IsNetworkFailure(ex, cancellation))
                        {
                            // Failing to read the body is the network's doing; failing to write the part, the disk's.
                            return appending ? FetchOutcome.BrokenAfterAppending : FetchOutcome.Broken;
                        }
                        if (read == 0) break;
                        // The signed length holds whatever the server says or sends.
                        if (received + read > asset.Size)
                        {
                            file.Dispose();
                            throw SizeMismatch(null, asset.Size, part);
                        }
                        try
                        {
                            await file.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            throw StorageFailure(ex);
                        }
                        received += read;
                        progress?.Report(new UpdateProgress(received, asset.Size));
                    }
                    // The connection ended before the whole file came: what came is kept.
                    if (received < asset.Size) return appending ? FetchOutcome.BrokenAfterAppending : FetchOutcome.Broken;
                    return appending ? FetchOutcome.Appended : FetchOutcome.Whole;
                }
            }
        }
    }

    /// <summary>Whether the file at <paramref name="path"/> is of the asset's length and SHA-256.</summary>
    private static async Task<bool> IsWhole(string path, UpdateAsset asset, CancellationToken cancellation)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, useAsync: true);
        if (file.Length != asset.Size) return false;
        var hash = await SHA256.HashDataAsync(file, cancellation).ConfigureAwait(false);
        return CryptographicOperations.FixedTimeEquals(hash, asset.Sha256.Span);
    }

    private static UpdateException SizeMismatch(long? said, long size, string part)
    {
        Delete(part);
        return new UpdateException(UpdateProblem.SizeMismatch, said is { } length
            ? $"The server says the update is {length} bytes, and its publisher says {size}: it isn't the update that was signed."
            : $"The server sent more than the {size} bytes the update's publisher says it is: it isn't the update that was signed.");
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw StorageFailure(ex);
        }
    }

    private static UpdateException StorageFailure(Exception ex) =>
        new(UpdateProblem.Storage, $"The update couldn't be saved: {ex.Message}", ex);

    private static UpdateException ServerError(HttpStatusCode status, string what) => new(UpdateProblem.Server, status switch
    {
        HttpStatusCode.NotFound or HttpStatusCode.Gone => $"The server doesn't have {what} (error {(int)status}).",
        HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable => $"The server is busy (error {(int)status}). Try again in a while.",
        _ => $"The server answered with an error ({(int)status}) for {what}.",
    });

    /// <summary>
    /// A failure of the network, or the client's own time limit: not the caller's cancellation, which goes on as it is.
    /// </summary>
    private static bool IsNetworkFailure(Exception ex, CancellationToken cancellation) => ex switch
    {
        OperationCanceledException => !cancellation.IsCancellationRequested,
        HttpRequestException or IOException => true,
        _ => false,
    };
}
