using System.Security.Cryptography;
using System.Text;

namespace Cis.Updates.Tests;

/// <summary>Feeds and archives the tests make: one publisher key for the whole run (making keys is slow-ish), and ways to write feeds by hand.</summary>
internal static class Feeds
{
    public const string App = "org.example.notes";

    public static readonly Uri Address = new("https://updates.example.org/notes/feed.json");

    public static UpdateSigningKey Publisher { get; } = UpdateSigningKey.Create();

    public static UpdateSigningKey Stranger { get; } = UpdateSigningKey.Create();

    public static UpdateAsset Asset(string platform, byte[] data, string? url = null, Version? minimumOS = null) =>
        new(platform, new Uri(Address, url ?? $"Notes-{platform}.zip"), data.Length, SHA256.HashData(data), minimumOS);

    public static UpdateAsset Asset(string platform, Version? minimumOS = null) => Asset(platform, Encoding.UTF8.GetBytes(platform), minimumOS: minimumOS);

    public static UpdateRelease Release(string version, params UpdateAsset[] assets) => new(UpdateVersion.Parse(version), assets, $"What's new in {version}.");

    public static UpdateFeed Feed(params UpdateRelease[] releases) => new(App, releases);

    public static byte[] Sign(UpdateFeed feed, params UpdateSigningKey[] keys) =>
        SignedFeed.Create(feed.ToJson(Address), keys.Length == 0 ? [Publisher] : keys);

    /// <summary>A feed's JSON written by hand, signed by the publisher.</summary>
    public static byte[] SignJson(string json) => SignedFeed.Create(Encoding.UTF8.GetBytes(json), [Publisher]);

    public static UpdateOptions Options(string current = "1.0.0", Uri? feed = null, bool prereleases = false, string system = "14.0",
        IReadOnlyList<string>? platforms = null, TimeProvider? time = null) => new()
        {
            Feed = feed ?? Address,
            App = App,
            CurrentVersion = UpdateVersion.Parse(current),
            TrustedKeys = [Publisher.PublicKey],
            Platforms = platforms ?? ["macos-arm64", "macos"],
            SystemVersion = Version.Parse(system),
            Prereleases = prereleases,
            Time = time ?? TimeProvider.System,
        };
}
