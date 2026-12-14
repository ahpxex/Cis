using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cis.Storage;
using Cis.Updates;

namespace Cis.UpdateTool;

/// <summary>The commands of <c>cis-update</c> (Program.cs says what each does).</summary>
internal static class Tool
{
    private sealed class UsageException(string message) : Exception(message);

    private sealed class Failure(string message) : Exception(message);

    /// <summary>Runs one command: 0 when it succeeded, 1 when it failed, 2 when the command line is wrong.</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            if (args.Length == 0) throw new UsageException("Give a command: keygen, public-key, release, sign, verify or show.");
            var rest = args[1..];
            switch (args[0])
            {
                case "keygen":
                    Keygen(Arguments.Read(rest, flags: [], options: []), output);
                    break;
                case "public-key":
                    PublicKey(Arguments.Read(rest, flags: [], options: ["--key", "--key-env"]), output);
                    break;
                case "release":
                    Release(Arguments.Read(rest, flags: ["--no-expiry"], options:
                        ["--address", "--app", "--version", "--key", "--key-env", "--archive", "--url", "--minimum-os", "--notes", "--published", "--expires", "--expires-in", "--trust"]), output);
                    break;
                case "sign":
                    Sign(Arguments.Read(rest, flags: [], options: ["--out", "--key", "--key-env"]), output);
                    break;
                case "verify":
                    Verify(Arguments.Read(rest, flags: [], options: ["--address", "--trust", "--archive", "--version"]), output);
                    break;
                case "show":
                    Show(Arguments.Read(rest, flags: [], options: []), output);
                    break;
                default:
                    throw new UsageException($"There is no command '{args[0]}': keygen, public-key, release, sign, verify or show.");
            }
            return 0;
        }
        catch (UsageException ex)
        {
            error.WriteLine(ex.Message);
            return 2;
        }
        catch (Exception ex) when (ex is Failure or UpdateException or FormatException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static void Keygen(Arguments arguments, TextWriter output)
    {
        var path = arguments.Single("the file to write the key to");
        using var key = UpdateSigningKey.Create();
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        // Readable by its owner alone, from the moment it exists.
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using var file = new StreamWriter(path, Encoding.ASCII, options);
            file.Write(key.ToPem());
        }
        catch (IOException) when (File.Exists(path))
        {
            throw new Failure($"{path} is there already: a key is never written over.");
        }
        output.WriteLine($"Wrote the signing key {key.PublicKey.Id} to {path}. Keep it secret; the app carries its public key:");
        output.WriteLine(key.PublicKey.ToBase64());
    }

    private static void PublicKey(Arguments arguments, TextWriter output)
    {
        arguments.None();
        var keys = SigningKeys(arguments);
        try
        {
            foreach (var key in keys) output.WriteLine(key.PublicKey.ToBase64());
        }
        finally
        {
            foreach (var key in keys) key.Dispose();
        }
    }

    private static void Release(Arguments arguments, TextWriter output)
    {
        var path = arguments.Single("the signed feed to add the release to");
        var address = Address(arguments.Required("--address"));
        var app = arguments.Required("--app");
        var versionText = arguments.Required("--version");
        if (!UpdateVersion.TryParse(versionText, out var version)) throw new UsageException($"'{versionText}' is not a version (MAJOR.MINOR.PATCH).");
        var archives = Pairs(arguments.All("--archive"), "--archive");
        if (archives.Count == 0) throw new UsageException("Give each archive: --archive PLATFORM=FILE.");
        var urls = Pairs(arguments.All("--url"), "--url");
        var minimums = Pairs(arguments.All("--minimum-os"), "--minimum-os");
        foreach (var platform in urls.Keys.Concat(minimums.Keys))
        {
            if (!archives.ContainsKey(platform)) throw new UsageException($"There is no archive for {platform}.");
        }
        var notes = arguments.Optional("--notes") is { } notesFile ? File.ReadAllText(notesFile).TrimEnd() : "";
        if (notes.Length > UpdateFeed.MaxNotesLength) throw new Failure($"The notes are longer than {UpdateFeed.MaxNotesLength} characters.");
        DateTimeOffset? published = arguments.Optional("--published") switch
        {
            null => null,
            "now" => DateTimeOffset.UtcNow,
            var text => Time(text, "--published"),
        };
        var keys = SigningKeys(arguments);
        try
        {
            var trusted = keys.Select(k => k.PublicKey).Concat(arguments.All("--trust").Select(ReadPublicKey)).ToList();
            UpdateFeed? existing = null;
            if (File.Exists(path))
            {
                existing = SignedFeed.Read(File.ReadAllBytes(path), trusted, address);
                if (existing.App != app) throw new Failure($"{path} is the feed of {existing.App}, not of {app}.");
            }
            var assets = new List<UpdateAsset>();
            foreach (var (platform, file) in archives)
            {
                if (!UpdatePlatform.IsValidName(platform)) throw new UsageException($"'{platform}' is not a platform name (macos-arm64, macos, windows-x64…).");
                var url = urls.TryGetValue(platform, out var given) ? new Uri(address, given) : new Uri(address, Uri.EscapeDataString(Path.GetFileName(file)));
                if (!UpdateFeed.IsAllowedAddress(url)) throw new UsageException($"The {platform} archive's address {url} isn't https.");
                Version? minimum = null;
                if (minimums.TryGetValue(platform, out var os) && !UpdateFeed.TryParseSystemVersion(os, out minimum))
                {
                    throw new UsageException($"'{os}' isn't an operating system version (13.0).");
                }
                using var stream = File.OpenRead(file);
                var size = stream.Length;
                if (size == 0) throw new Failure($"{file} is empty.");
                var hash = SHA256.HashData(stream);
                assets.Add(new UpdateAsset(platform, url, size, hash, minimum));
                output.WriteLine($"{platform}: {file}, {size} bytes, SHA-256 {Convert.ToHexStringLower(hash)}, at {url}");
            }
            var release = new UpdateRelease(version, assets, notes, published);
            var releases = (existing?.Releases ?? []).Where(r => r.Version != version).Append(release).OrderByDescending(r => r.Version).ToList();
            if (releases.Count > UpdateFeed.MaxReleases) throw new Failure($"A feed lists at most {UpdateFeed.MaxReleases} releases; take old ones out first.");
            var expires = arguments.Has("--no-expiry") ? null
                : arguments.Optional("--expires") is { } expiresText ? Time(expiresText, "--expires")
                : arguments.Optional("--expires-in") is { } days ? DateTimeOffset.UtcNow.AddDays(Days(days))
                : existing?.Expires;
            var feed = new UpdateFeed(app, releases, expires);
            var json = feed.ToJson(address);
            var signed = SignedFeed.Create(json, keys);
            // Read back as an app would, before it is written: what is published is what apps read.
            _ = SignedFeed.Read(signed, trusted, address);
            AtomicFile.Write(path, signed);
            output.WriteLine($"{path}: {app} {version} added ({releases.Count} release{(releases.Count == 1 ? "" : "s")}), signed with {string.Join(", ", keys.Select(k => k.PublicKey.Id))}.");
        }
        finally
        {
            foreach (var key in keys) key.Dispose();
        }
    }

    private static void Sign(Arguments arguments, TextWriter output)
    {
        var input = arguments.Single("the feed's JSON to sign");
        var path = arguments.Required("--out");
        var json = File.ReadAllBytes(input);
        // Checked for what it is first, so a feed apps can't read is never published.
        var feed = UpdateFeed.Parse(json, new Uri("https://localhost/"));
        var keys = SigningKeys(arguments);
        try
        {
            AtomicFile.Write(path, SignedFeed.Create(json, keys));
            output.WriteLine($"{path}: the feed of {feed.App} ({feed.Releases.Count} releases), signed with {string.Join(", ", keys.Select(k => k.PublicKey.Id))}.");
        }
        finally
        {
            foreach (var key in keys) key.Dispose();
        }
    }

    private static void Verify(Arguments arguments, TextWriter output)
    {
        var path = arguments.Single("the signed feed to check");
        var address = Address(arguments.Required("--address"));
        var trusted = arguments.All("--trust").Select(ReadPublicKey).ToList();
        if (trusted.Count == 0) throw new UsageException("Give the public keys an app trusts: --trust PUBLIC-KEY.");
        var feed = SignedFeed.Read(File.ReadAllBytes(path), trusted, address);
        output.WriteLine($"{path}: the feed of {feed.App}, signed by a trusted key{(feed.Expires is { } e ? $", expires {e:u}" : "")}.");
        foreach (var release in feed.Releases.OrderByDescending(r => r.Version))
        {
            output.WriteLine($"  {release.Version}{(release.Published is { } p ? $" ({p:u})" : "")}");
            foreach (var asset in release.Assets)
            {
                output.WriteLine($"    {asset.Platform}{(asset.MinimumOS is { } os ? $" (macOS {os}+)" : "")}: {asset.Url} {asset.Size} bytes");
            }
        }
        var archives = Pairs(arguments.All("--archive"), "--archive");
        if (archives.Count == 0) return;
        var chosen = arguments.Optional("--version") is { } versionText
            ? feed.Releases.FirstOrDefault(r => r.Version == UpdateVersion.Parse(versionText)) ?? throw new Failure($"The feed has no version {versionText}.")
            : feed.Releases.MaxBy(r => r.Version) ?? throw new Failure("The feed has no release.");
        foreach (var (platform, file) in archives)
        {
            var asset = chosen.Assets.FirstOrDefault(a => a.Platform == platform) ?? throw new Failure($"Version {chosen.Version} has no {platform} archive.");
            using var stream = File.OpenRead(file);
            if (stream.Length != asset.Size) throw new Failure($"{file} is {stream.Length} bytes; the feed says {asset.Size}.");
            if (!SHA256.HashData(stream).AsSpan().SequenceEqual(asset.Sha256.Span)) throw new Failure($"{file} isn't the {platform} archive of {chosen.Version}: its SHA-256 differs.");
            output.WriteLine($"{file} is the {platform} archive of {chosen.Version}.");
        }
    }

    private static void Show(Arguments arguments, TextWriter output)
    {
        var bytes = File.ReadAllBytes(arguments.Single("the feed to show"));
        try
        {
            using var json = JsonDocument.Parse(bytes);
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("feed", out var inner) && inner.TryGetBytesFromBase64(out var feed))
            {
                bytes = feed;
            }
        }
        catch (JsonException ex)
        {
            throw new Failure($"It isn't JSON: {ex.Message}");
        }
        output.Write(Encoding.UTF8.GetString(bytes));
    }

    private static List<UpdateSigningKey> SigningKeys(Arguments arguments)
    {
        var pems = arguments.All("--key").Select(File.ReadAllText)
            .Concat(arguments.All("--key-env").Select(name => Environment.GetEnvironmentVariable(name) ?? throw new Failure($"The environment has no {name}.")))
            .ToList();
        if (pems.Count == 0) throw new UsageException("Give the signing key: --key KEY.pem, or --key-env NAME for one in the environment.");
        var keys = new List<UpdateSigningKey>();
        try
        {
            foreach (var pem in pems) keys.Add(UpdateSigningKey.FromPem(pem));
            if (keys.Count > SignedFeed.MaxSignatures) throw new UsageException($"A feed is signed with at most {SignedFeed.MaxSignatures} keys.");
            return keys;
        }
        catch
        {
            foreach (var key in keys) key.Dispose();
            throw;
        }
    }

    private static UpdatePublicKey ReadPublicKey(string text) => UpdatePublicKey.Parse(File.Exists(text) ? File.ReadAllText(text) : text);

    private static Uri Address(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var address) && UpdateFeed.IsAllowedAddress(address)
            ? address
            : throw new UsageException($"'{text}' isn't the https address the feed is served at.");

    private static DateTimeOffset Time(string text, string option) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time
            : throw new UsageException($"{option} '{text}' isn't a date and time (2027-06-01T00:00:00Z).");

    private static int Days(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days > 0
            ? days
            : throw new UsageException($"--expires-in '{text}' isn't a number of days.");

    private static Dictionary<string, string> Pairs(List<string> values, string option)
    {
        var pairs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            var equals = value.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0 || equals == value.Length - 1) throw new UsageException($"{option} takes PLATFORM=VALUE, not '{value}'.");
            if (!pairs.TryAdd(value[..equals], value[(equals + 1)..])) throw new UsageException($"{option} gives {value[..equals]} twice.");
        }
        return pairs;
    }

    /// <summary>A command's positional arguments and options, each option one the command takes.</summary>
    private sealed class Arguments
    {
        private readonly List<string> _positional = [];
        private readonly Dictionary<string, List<string>> _options = new(StringComparer.Ordinal);
        private readonly HashSet<string> _flags = new(StringComparer.Ordinal);

        public static Arguments Read(string[] args, string[] flags, string[] options)
        {
            var arguments = new Arguments();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (flags.Contains(arg))
                {
                    arguments._flags.Add(arg);
                }
                else if (options.Contains(arg))
                {
                    if (i + 1 == args.Length) throw new UsageException($"{arg} needs a value.");
                    if (!arguments._options.TryGetValue(arg, out var values)) arguments._options[arg] = values = [];
                    values.Add(args[++i]);
                }
                else if (arg.StartsWith("--", StringComparison.Ordinal))
                {
                    throw new UsageException($"This command has no {arg}; it takes {string.Join(", ", flags.Concat(options).DefaultIfEmpty("no options"))}.");
                }
                else
                {
                    arguments._positional.Add(arg);
                }
            }
            return arguments;
        }

        public string Single(string what) => _positional.Count == 1 ? _positional[0] : throw new UsageException($"Give {what}, once.");

        public void None()
        {
            if (_positional.Count > 0) throw new UsageException($"This command takes no '{_positional[0]}'.");
        }

        public bool Has(string flag) => _flags.Contains(flag);

        public List<string> All(string option) => _options.TryGetValue(option, out var values) ? values : [];

        public string? Optional(string option) => All(option) switch
        {
            [] => null,
            [var one] => one,
            _ => throw new UsageException($"Give {option} once."),
        };

        public string Required(string option) => Optional(option) ?? throw new UsageException($"Give {option}.");
    }
}
