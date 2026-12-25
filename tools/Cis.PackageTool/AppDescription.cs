using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Cis.PackageTool;

/// <summary>
/// What is packaged and how: the app's folder or bundle as the publish wrote it, and what its project says about it. Read
/// from the file Cis.targets writes: a line for each value, its name, '=' and the value's UTF-8 in base64, so that no
/// character of a name or a path means anything to MSBuild or the shell on the way.
/// </summary>
internal sealed partial class AppDescription
{
    private readonly Dictionary<string, string> _values;

    public AppDescription(IEnumerable<KeyValuePair<string, string>> values)
    {
        _values = new Dictionary<string, string>(values, StringComparer.Ordinal);
        foreach (var name in _values.Keys)
        {
            if (!s_names.Contains(name)) throw new PackageException($"The description has '{name}', which this version of cis-package doesn't know.");
        }
        if (!IdentifierPattern().IsMatch(Identifier)) throw new PackageException($"'{Identifier}' isn't an app's identifier: a reverse-DNS name such as org.example.books.");
        if (Name.Length == 0 || Name.AsSpan().ContainsAny('/', '\\') || Name is "." or ".." || Name.Any(char.IsControl)) throw new PackageException($"'{Name}' can't name the app's folder.");
        if (!VersionPattern().IsMatch(Version)) throw new PackageException($"'{Version}' isn't a version: MAJOR.MINOR.PATCH, with or without a prerelease label.");
        if (!ExecutablePattern().IsMatch(Executable)) throw new PackageException($"'{Executable}' isn't an executable's name.");
        if (!PackageNamePattern().IsMatch(PackageName))
        {
            throw new PackageException($"'{PackageName}' can't name a Linux package: two or more of a to z, 0 to 9, '+', '-' and '.', starting with a letter or a digit (CisLinuxPackageName).");
        }
        // One line each in a package's headers.
        foreach (var name in (ReadOnlySpan<string>)["publisher", "maintainer", "homepage", "license", "debian-depends", "rpm-requires"])
        {
            if (Get(name).Any(char.IsControl)) throw new PackageException($"The app's {name} has a line break or another control character.");
        }
    }

    private static readonly HashSet<string> s_names =
    [
        "formats", "runtime-identifier", "app", "output", "name", "identifier", "version", "executable", "description",
        "publisher", "maintainer", "homepage", "license", "package-name", "debian-depends", "rpm-requires",
        "invariant-globalization", "appimage-runtime", "sign-identity", "notary-profile", "sign-thumbprint", "sign-timestamp-url",
        "sign-command",
    ];

    public static AppDescription Read(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0) continue;
            var equals = line.IndexOf('=', StringComparison.Ordinal);
            try
            {
                if (equals <= 0 || !values.TryAdd(line[..equals], Encoding.UTF8.GetString(Convert.FromBase64String(line[(equals + 1)..]))))
                {
                    throw new PackageException($"{path} has a line that isn't NAME=BASE64, or a name twice: {line}");
                }
            }
            catch (FormatException ex)
            {
                throw new PackageException($"{path} has a value that isn't base64: {line}", ex);
            }
        }
        return new AppDescription(values);
    }

    private string Get(string name) => _values.TryGetValue(name, out var value) ? value.Trim() : "";

    private string? Optional(string name) => Get(name) is { Length: > 0 } value ? value : null;

    /// <summary>The kinds asked for ("dmg", "deb"…); "true" is every kind the platform has.</summary>
    public IReadOnlyList<string> Formats => Get("formats").Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The platform it was published for ("linux-x64").</summary>
    public string RuntimeIdentifier => Get("runtime-identifier");

    /// <summary>The app: its bundle on macOS, its folder elsewhere.</summary>
    public string App => Path.TrimEndingDirectorySeparator(Get("app"));

    /// <summary>The folder the packages go into.</summary>
    public string Output => Get("output");

    /// <summary>The app's name as people read it, which its folder is named by.</summary>
    public string Name => Get("name");

    public string Identifier => Get("identifier");

    /// <summary>The app's version, with its prerelease label ("0.1.0-preview.1").</summary>
    public string Version => Get("version") is var version && version.IndexOf('+', StringComparison.Ordinal) is >= 0 and var plus ? version[..plus] : version;

    /// <summary>The executable's file name in the app's folder.</summary>
    public string Executable => Get("executable");

    /// <summary>What the app is, in a line; its name when nobody said.</summary>
    public string Summary => Text().Split('\n', 2)[0].Trim();

    /// <summary>All that is said of the app, its lines ended with '\n'.</summary>
    public string Text() => (Optional("description") ?? Name).ReplaceLineEndings("\n");

    public string Publisher => Optional("publisher") ?? Name;

    /// <summary>Who maintains the package, "Name &lt;mail&gt;"; the publisher alone when nobody said.</summary>
    public string Maintainer => Optional("maintainer") ?? Publisher;

    public string? Homepage => Optional("homepage");

    public string? License => Optional("license");

    /// <summary>The name of the Linux packages, and of the app's folder in /usr/lib.</summary>
    public string PackageName => Optional("package-name") ?? DefaultPackageName(Executable);

    /// <summary>More packages the app needs, as Debian's Depends lists them.</summary>
    public string? DebianDepends => Optional("debian-depends");

    /// <summary>More packages or capabilities the app needs, separated by commas, as an rpm spec's Requires has them.</summary>
    public string? RpmRequires => Optional("rpm-requires");

    /// <summary>Whether the app runs without ICU.</summary>
    public bool InvariantGlobalization => Get("invariant-globalization").Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>The AppImage runtime to use instead of the one <see cref="AppImageRuntime"/> pins.</summary>
    public string? AppImageRuntimeFile => Optional("appimage-runtime");

    /// <summary>The name of the Developer ID identity in the keychain the app is signed with.</summary>
    public string? SignIdentity => Optional("sign-identity");

    /// <summary>The keychain profile <c>xcrun notarytool store-credentials</c> keeps the notary's credentials under.</summary>
    public string? NotaryProfile => Optional("notary-profile");

    /// <summary>The SHA-1 thumbprint of the Authenticode certificate in the user's store.</summary>
    public string? SignThumbprint => Optional("sign-thumbprint");

    public string SignTimestampUrl => Optional("sign-timestamp-url") ?? "http://timestamp.digicert.com";

    /// <summary>A command that signs the file whose path takes the place of its %1.</summary>
    public string? SignCommand => Optional("sign-command");

    /// <summary>The name in a package's file name: no blanks, which a download's address would escape.</summary>
    public string FileName => string.Join('-', Name.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// The executable's name as a package's: lower case, whatever isn't a letter, a digit, '+', '-' or '.' a '-'.
    /// </summary>
    public static string DefaultPackageName(string executable) =>
        string.Concat(executable.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.' ? c : '-')).Trim('-', '.', '+');

    /// <summary>
    /// The time written into packages: SOURCE_DATE_EPOCH's when the environment has it, so the same input makes the
    /// same bytes; now otherwise.
    /// </summary>
    public static DateTimeOffset Time() =>
        long.TryParse(Environment.GetEnvironmentVariable("SOURCE_DATE_EPOCH"), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds <= uint.MaxValue
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    [GeneratedRegex(@"\A[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+\z")]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex(@"\A\d+(\.\d+){0,3}(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?\z")]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"\A[^/\\\x00-\x1F]+\z")]
    private static partial Regex ExecutablePattern();

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9+.-]+\z")]
    private static partial Regex PackageNamePattern();
}
