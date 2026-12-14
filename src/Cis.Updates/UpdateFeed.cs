using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Unicode;

namespace Cis.Updates;

/// <summary>
/// What a publisher says about an app's versions: for each release, its version, notes and archives (one for each
/// platform it is built for), each with where to get it, how long it is and its SHA-256. The feed is signed as a whole
/// (<see cref="SignedFeed"/>), so all of it is the publisher's word, and an archive is the publisher's when its length
/// and hash are the feed's.
/// </summary>
/// <remarks>
/// <para>The feed's JSON (the bytes <see cref="SignedFeed"/> signs):</para>
/// <code>
/// {
///   "format": 1,
///   "app": "org.example.notes",
///   "expires": "2027-06-01T00:00:00Z",                 // optional: after it, the feed isn't believed
///   "releases": [
///     {
///       "version": "1.4.0",                            // Semantic Versioning
///       "published": "2026-12-01T09:00:00Z",           // optional
///       "notes": "Notes in plain text.",               // optional
///       "assets": [
///         {
///           "platform": "macos-arm64",                 // see UpdatePlatform
///           "minimumOS": "13.0",                       // optional
///           "url": "Notes-1.4.0-arm64.zip",            // https, or relative to the feed's address
///           "size": 48213504,
///           "sha256": "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08"
///         }
///       ]
///     }
///   ]
/// }
/// </code>
/// <para>
/// Read as untrusted, though it comes signed (a publisher's mistake shouldn't become the app's): at most
/// <see cref="MaxReleases"/> releases of <see cref="MaxAssets"/> archives, texts of bounded length, no field twice, every
/// field of its kind; fields it doesn't know are skipped, so a later format can add some. Addresses are <c>https</c>
/// (<c>http</c> only to the machine itself, for tests and local servers).
/// </para>
/// </remarks>
public sealed class UpdateFeed
{
    /// <summary>The format this reads and writes.</summary>
    public const int Format = 1;

    /// <summary>The most releases a feed lists.</summary>
    public const int MaxReleases = 1000;

    /// <summary>The most archives a release has.</summary>
    public const int MaxAssets = 32;

    /// <summary>The longest release notes, in characters.</summary>
    public const int MaxNotesLength = 64 * 1024;

    /// <summary>The longest of any other text (an app's identifier, a platform, an address), in characters.</summary>
    public const int MaxTextLength = 2048;

    public UpdateFeed(string app, IReadOnlyList<UpdateRelease> releases, DateTimeOffset? expires = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(app);
        ArgumentNullException.ThrowIfNull(releases);
        App = app;
        Releases = releases;
        Expires = expires;
    }

    /// <summary>The app the feed is for: its bundle identifier, which the app checks is its own.</summary>
    public string App { get; }

    /// <summary>When the feed stops being believed, or null if it never does.</summary>
    public DateTimeOffset? Expires { get; }

    /// <summary>The releases, as the feed lists them.</summary>
    public IReadOnlyList<UpdateRelease> Releases { get; }

    /// <summary>Reads a feed's JSON. Relative archive addresses are resolved against <paramref name="address"/>.</summary>
    /// <exception cref="UpdateException">It isn't a feed (<see cref="UpdateProblem.InvalidFeed"/>).</exception>
    public static UpdateFeed Parse(ReadOnlyMemory<byte> json, Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        // Checked whole first: the JSON reader leaves the text of strings to be decoded as they are read.
        if (!Utf8.IsValid(json.Span)) throw Invalid("it isn't UTF-8 text");
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            return ReadFeed(document.RootElement, address);
        }
        catch (JsonException ex)
        {
            throw Invalid($"it isn't JSON ({ex.Message})");
        }
    }

    private static UpdateFeed ReadFeed(JsonElement root, Uri address)
    {
        var fields = Fields(root, "the feed");
        var format = Integer(fields, "format", "the feed");
        if (format != Format) throw Invalid($"its format is {format}, and this app reads format {Format}");
        var app = Text(fields, "app", "the feed", MaxTextLength);
        var expires = OptionalTime(fields, "expires", "the feed");
        var list = Array(fields, "releases", "the feed", MaxReleases);
        var releases = new List<UpdateRelease>(list.Count);
        var versions = new HashSet<UpdateVersion>();
        foreach (var item in list)
        {
            var release = ReadRelease(item, address);
            if (!versions.Add(release.Version)) throw Invalid($"it lists version {release.Version} twice");
            releases.Add(release);
        }
        return new UpdateFeed(app, releases, expires);
    }

    private static UpdateRelease ReadRelease(JsonElement element, Uri address)
    {
        var fields = Fields(element, "a release");
        var versionText = Text(fields, "version", "a release", UpdateVersion.MaxLength);
        if (!UpdateVersion.TryParse(versionText, out var version)) throw Invalid($"'{UpdateVersion.Shorten(versionText)}' is not a version");
        var where = $"version {version}";
        var published = OptionalTime(fields, "published", where);
        var notes = OptionalText(fields, "notes", where, MaxNotesLength) ?? "";
        var list = Array(fields, "assets", where, MaxAssets);
        var assets = new List<UpdateAsset>(list.Count);
        var platforms = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list)
        {
            var asset = ReadAsset(item, address, where);
            if (!platforms.Add(asset.Platform)) throw Invalid($"{where} has two archives for {asset.Platform}");
            assets.Add(asset);
        }
        return new UpdateRelease(version, assets, notes, published);
    }

    private static UpdateAsset ReadAsset(JsonElement element, Uri address, string release)
    {
        var where = $"an archive of {release}";
        var fields = Fields(element, where);
        var platform = Text(fields, "platform", where, MaxTextLength);
        if (!UpdatePlatform.IsValidName(platform)) throw Invalid($"'{UpdateVersion.Shorten(platform)}' is not a platform name");
        where = $"the {platform} archive of {release}";
        Version? minimumOS = null;
        if (OptionalText(fields, "minimumOS", where, 64) is { } os && !TryParseSystemVersion(os, out minimumOS))
        {
            throw Invalid($"{where} has '{os}' for its minimum OS version, which isn't one to four numbers with dots between");
        }
        var urlText = Text(fields, "url", where, MaxTextLength);
        if (!Uri.TryCreate(address, urlText, out var url) || !IsAllowedAddress(url)) throw Invalid($"{where} is at '{UpdateVersion.Shorten(urlText)}', which isn't an https address");
        var size = Integer(fields, "size", where);
        if (size <= 0) throw Invalid($"{where} has a size of {size}");
        var hashText = Text(fields, "sha256", where, 64);
        if (hashText.Length != 64 || !IsHex(hashText)) throw Invalid($"{where} has '{hashText}' for its SHA-256, which isn't 64 hexadecimal digits");
        return new UpdateAsset(platform, url, size, Convert.FromHexString(hashText), minimumOS);
    }

    /// <summary>Whether an update may come from <paramref name="address"/>: https, or http to this machine.</summary>
    public static bool IsAllowedAddress(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.IsAbsoluteUri) return false;
        if (address.Scheme == Uri.UriSchemeHttps) return true;
        return address.Scheme == Uri.UriSchemeHttp && address.IsLoopback;
    }

    /// <summary>An operating system's version: one to four numbers with dots between (<c>13</c>, <c>13.5</c>, <c>10.0.19041</c>).</summary>
    public static bool TryParseSystemVersion(string text, [NotNullWhen(true)] out Version? version)
    {
        ArgumentNullException.ThrowIfNull(text);
        version = null;
        Span<int> parts = stackalloc int[4];
        var count = 0;
        foreach (var range in text.AsSpan().Split('.'))
        {
            var part = text.AsSpan()[range];
            if (count == 4 || part.IsEmpty || part.Length > 9) return false;
            foreach (var c in part)
            {
                if (!char.IsAsciiDigit(c)) return false;
            }
            parts[count++] = int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture);
        }
        version = count switch
        {
            1 => new Version(parts[0], 0),
            2 => new Version(parts[0], parts[1]),
            3 => new Version(parts[0], parts[1], parts[2]),
            _ => new Version(parts[0], parts[1], parts[2], parts[3]),
        };
        return true;
    }

    private static bool IsHex(string text)
    {
        foreach (var c in text)
        {
            if (!char.IsAsciiHexDigit(c)) return false;
        }
        return true;
    }

    /// <summary>An object's properties by name; a name given twice is refused, as which one counts would be a guess.</summary>
    private static Dictionary<string, JsonElement> Fields(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Invalid($"{where} isn't an object");
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!fields.TryAdd(property.Name, property.Value)) throw Invalid($"{where} has '{UpdateVersion.Shorten(property.Name)}' twice");
        }
        return fields;
    }

    private static string Text(Dictionary<string, JsonElement> fields, string name, string where, int maxLength) =>
        OptionalText(fields, name, where, maxLength) is { Length: > 0 } text ? text : throw Invalid($"{where} has no '{name}'");

    private static string? OptionalText(Dictionary<string, JsonElement> fields, string name, string where, int maxLength)
    {
        if (!fields.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String) throw Invalid($"{where} has a '{name}' that isn't text");
        var text = value.GetString()!;
        return text.Length <= maxLength ? text : throw Invalid($"{where} has a '{name}' longer than {maxLength} characters");
    }

    private static long Integer(Dictionary<string, JsonElement> fields, string name, string where)
    {
        if (!fields.TryGetValue(name, out var value)) throw Invalid($"{where} has no '{name}'");
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : throw Invalid($"{where} has a '{name}' that isn't a whole number");
    }

    private static DateTimeOffset? OptionalTime(Dictionary<string, JsonElement> fields, string name, string where)
    {
        if (OptionalText(fields, name, where, 64) is not { } text) return null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time
            : throw Invalid($"{where} has '{text}' for its '{name}', which isn't a date and time");
    }

    private static List<JsonElement> Array(Dictionary<string, JsonElement> fields, string name, string where, int maxCount)
    {
        if (!fields.TryGetValue(name, out var value)) throw Invalid($"{where} has no '{name}'");
        if (value.ValueKind != JsonValueKind.Array) throw Invalid($"{where} has a '{name}' that isn't a list");
        var length = value.GetArrayLength();
        if (length > maxCount) throw Invalid($"{where} has {length} '{name}', more than the {maxCount} read");
        return [.. value.EnumerateArray()];
    }

    private static UpdateException Invalid(string why) => new(UpdateProblem.InvalidFeed, $"The update feed can't be read: {why}.");

    /// <summary>
    /// The feed as JSON, as <see cref="Parse"/> reads it. Archive addresses are written relative to
    /// <paramref name="address"/> where they are beside or below it, so the feed and its archives can move together.
    /// </summary>
    public byte[] ToJson(Uri? address = null)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("format", Format);
            json.WriteString("app", App);
            if (Expires is { } expires) json.WriteString("expires", Time(expires));
            json.WriteStartArray("releases");
            foreach (var release in Releases)
            {
                json.WriteStartObject();
                json.WriteString("version", release.Version.Text);
                if (release.Published is { } published) json.WriteString("published", Time(published));
                if (release.Notes.Length > 0) json.WriteString("notes", release.Notes);
                json.WriteStartArray("assets");
                foreach (var asset in release.Assets)
                {
                    json.WriteStartObject();
                    json.WriteString("platform", asset.Platform);
                    if (asset.MinimumOS is { } os) json.WriteString("minimumOS", os.ToString());
                    json.WriteString("url", Relative(asset.Url, address));
                    json.WriteNumber("size", asset.Size);
                    json.WriteString("sha256", Convert.ToHexStringLower(asset.Sha256.Span));
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    private static string Time(DateTimeOffset time) => time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Relative(Uri url, Uri? address)
    {
        if (address is null) return url.AbsoluteUri;
        var relative = address.MakeRelativeUri(url);
        // Only beside or below the feed: a path up out of its folder is written whole.
        return relative.IsAbsoluteUri || relative.OriginalString.StartsWith("../", StringComparison.Ordinal) || relative.OriginalString.Length == 0
            ? url.AbsoluteUri
            : relative.OriginalString;
    }
}

/// <summary>One version of the app in a feed (<see cref="UpdateFeed.Releases"/>).</summary>
public sealed class UpdateRelease
{
    public UpdateRelease(UpdateVersion version, IReadOnlyList<UpdateAsset> assets, string notes = "", DateTimeOffset? published = null)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(notes);
        Version = version;
        Assets = assets;
        Notes = notes;
        Published = published;
    }

    public UpdateVersion Version { get; }

    /// <summary>What changed, in plain text; empty if the feed says nothing.</summary>
    public string Notes { get; }

    /// <summary>When it was published, if the feed says.</summary>
    public DateTimeOffset? Published { get; }

    /// <summary>The archives, one for each platform.</summary>
    public IReadOnlyList<UpdateAsset> Assets { get; }
}

/// <summary>The archive of a release for one platform (<see cref="UpdateRelease.Assets"/>).</summary>
public sealed class UpdateAsset
{
    public UpdateAsset(string platform, Uri url, long size, ReadOnlyMemory<byte> sha256, Version? minimumOS = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(platform);
        ArgumentNullException.ThrowIfNull(url);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        if (sha256.Length != 32) throw new ArgumentException("A SHA-256 is 32 bytes.", nameof(sha256));
        Platform = platform;
        Url = url;
        Size = size;
        Sha256 = sha256;
        MinimumOS = minimumOS;
    }

    /// <summary>The platform it is for (<see cref="UpdatePlatform"/>): <c>macos-arm64</c>, or <c>macos</c> for one that runs on any Mac.</summary>
    public string Platform { get; }

    /// <summary>The oldest version of the operating system it runs on, or null if the feed says none.</summary>
    public Version? MinimumOS { get; }

    /// <summary>Where to download it.</summary>
    public Uri Url { get; }

    /// <summary>Its length in bytes.</summary>
    public long Size { get; }

    /// <summary>Its SHA-256.</summary>
    public ReadOnlyMemory<byte> Sha256 { get; }
}
