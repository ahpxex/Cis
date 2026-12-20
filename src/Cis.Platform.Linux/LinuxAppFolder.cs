using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cis.Platform.Linux;

/// <summary>
/// A Cis app's folder on Linux, what a bundle is on macOS: the folder <c>dotnet publish</c> makes for an app that sets
/// <c>CisAppBundle</c> (<c>&lt;CisAppName&gt;/</c> in the publish folder), holding all of the app, its <c>share</c>
/// folder for a package, and a description of it, <see cref="MarkerName"/>: its identifier, name, version and
/// executable, as on Windows. The description is what makes a folder the app's own, so an update may replace it whole:
/// an executable copied into <c>~/bin</c> is in a folder that isn't the app's (and holds the user's files), and isn't
/// updated.
/// </summary>
/// <param name="Path">The folder.</param>
/// <param name="Identifier">The app's identifier (<c>CisBundleIdentifier</c>), which is also its windows' app id and its desktop entry's name.</param>
/// <param name="Name">The app's name (<c>CisAppName</c>).</param>
/// <param name="Version">The app's version, its numbers (<c>CisAppVersion</c>).</param>
/// <param name="Executable">The file name of the app's executable, in the folder.</param>
internal sealed partial record LinuxAppFolder(string Path, string Identifier, string Name, string Version, string Executable)
{
    /// <summary>The file that describes the app, in its folder: the same as Windows'.</summary>
    public const string MarkerName = "cis-app.json";

    private const int MaxMarkerLength = 16 * 1024;

    /// <summary>The executable's full path.</summary>
    public string ExecutablePath => System.IO.Path.Combine(Path, Executable);

    /// <summary>
    /// The folder of the running app: the one its executable is in (with every link resolved, as the kernel names the
    /// process's executable), when that describes this app (the executable's name, and the identifier the app was built
    /// with, <see cref="LinuxApp.Id"/>); null for a process run by the <c>dotnet</c> host, an app published without its
    /// folder, or one whose folder doesn't describe it.
    /// </summary>
    public static LinuxAppFolder? OfRunningApp() =>
        LinuxSystemRun.ThisExecutable() is { } executable && AppContext.GetData(LinuxApp.IdOption) is string { Length: > 0 } identifier
            ? Of(executable, identifier)
            : null;

    /// <summary>The folder <paramref name="executable"/> is in, when it describes the app <paramref name="identifier"/> run as that executable; null otherwise.</summary>
    internal static LinuxAppFolder? Of(string executable, string identifier)
    {
        if (System.IO.Path.GetDirectoryName(executable) is not { } folder) return null;
        LinuxAppFolder app;
        try
        {
            app = Read(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
        return app.Identifier == identifier && app.Executable == System.IO.Path.GetFileName(executable) ? app : null;
    }

    /// <summary>The app <paramref name="folder"/> describes.</summary>
    /// <exception cref="FileNotFoundException">It describes no app: it has no <see cref="MarkerName"/>.</exception>
    /// <exception cref="InvalidDataException">Its description can't be read.</exception>
    /// <exception cref="IOException">The disk failed.</exception>
    public static LinuxAppFolder Read(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder));
        byte[] bytes;
        using (var file = new FileStream(System.IO.Path.Combine(path, MarkerName), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (file.Length > MaxMarkerLength) throw new InvalidDataException($"{MarkerName} is longer than {MaxMarkerLength} bytes.");
            bytes = new byte[file.Length];
            file.ReadExactly(bytes);
        }
        return Parse(path, bytes);
    }

    /// <summary>Reads a description: a JSON object with the four strings, nothing else required, others ignored.</summary>
    internal static LinuxAppFolder Parse(string path, ReadOnlySpan<byte> json)
    {
        string? identifier = null, name = null, version = null, executable = null;
        if (json.StartsWith("\uFEFF"u8)) json = json[3..];
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 4 });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new InvalidDataException($"{MarkerName} isn't a JSON object.");
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var property = reader.GetString();
                if (!reader.Read()) break;
                if (reader.TokenType == JsonTokenType.String)
                {
                    var value = reader.GetString();
                    switch (property)
                    {
                        case "identifier": identifier = value; break;
                        case "name": name = value; break;
                        case "version": version = value; break;
                        case "executable": executable = value; break;
                    }
                }
                else
                {
                    reader.Skip();
                }
            }
            if (reader.TokenType != JsonTokenType.EndObject) throw new InvalidDataException($"{MarkerName} isn't a JSON object.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{MarkerName} isn't JSON: {ex.Message}", ex);
        }
        if (string.IsNullOrEmpty(identifier) || identifier.Length > 128 || !IdentifierPattern().IsMatch(identifier)) throw new InvalidDataException($"{MarkerName} has no app identifier.");
        if (string.IsNullOrEmpty(name)) throw new InvalidDataException($"{MarkerName} has no app name.");
        if (string.IsNullOrEmpty(version)) throw new InvalidDataException($"{MarkerName} has no version.");
        if (string.IsNullOrEmpty(executable) || executable is "." or ".." || executable.Contains('/', StringComparison.Ordinal) || executable.Any(char.IsControl))
        {
            throw new InvalidDataException($"{MarkerName} names no executable in the app's folder.");
        }
        return new LinuxAppFolder(path, identifier, name, version, executable);
    }

    /// <summary>A reverse-DNS identifier, as <c>Cis.targets</c> checks <c>CisBundleIdentifier</c>.</summary>
    [GeneratedRegex("^[A-Za-z0-9-]+(\\.[A-Za-z0-9-]+)+$")]
    private static partial Regex IdentifierPattern();
}
