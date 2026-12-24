using System.Text.Json;

namespace Cis.PackageTool;

/// <summary>
/// The publisher's signature on what is downloaded, and Apple's notarization of it, each when the app's project names
/// who by: a Developer ID Application identity in the keychain, and a profile notarytool's credentials are stored under.
/// Only those names pass through here; codesign and notarytool find the key and the credentials in the keychain.
/// Cis.targets signs the app's bundle itself as it makes it.
/// </summary>
internal static class MacSigning
{
    public static string Architecture(AppDescription app) => app.RuntimeIdentifier switch
    {
        "osx-arm64" => "arm64",
        "osx-x64" => "x64",
        var other => throw new PackageException($"There are no packages for {other}: publish for osx-arm64 or osx-x64."),
    };

    /// <summary>
    /// Has Apple notarize the app and staples the ticket to it, before it is packed: the app that is copied out of the
    /// disk image, or that an update puts in place, opens without asking Apple's servers.
    /// </summary>
    public static void NotarizeApp(AppDescription app, ICommandRunner runner, Action<string> say)
    {
        if (Profile(app) is not { } profile) return;
        // The notary takes a zip, not a folder, and the ticket is stapled to the app itself.
        var folder = Directory.CreateTempSubdirectory("cis-notarize-").FullName;
        try
        {
            var zip = Path.Combine(folder, $"{app.FileName}.zip");
            ZipApp(app, zip, runner);
            Submit(zip, profile, runner, say);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
        Staple(app.App, runner);
    }

    /// <summary>Signs a disk image, and has it notarized and stapled.</summary>
    public static void SignAndNotarize(AppDescription app, string image, ICommandRunner runner, Action<string> say)
    {
        if (app.SignIdentity is not { } identity) return;
        _ = runner.Require("Signing the disk image", "/usr/bin/codesign", "--sign", identity, "--timestamp", image);
        if (Profile(app) is not { } profile) return;
        Submit(image, profile, runner, say);
        Staple(image, runner);
    }

    /// <summary>The app zipped with its folder, as an update's archive is; ditto keeps its links and extended attributes.</summary>
    public static void ZipApp(AppDescription app, string path, ICommandRunner runner) =>
        _ = runner.Require("Zipping the app", "/usr/bin/ditto", "-c", "-k", "--keepParent", app.App, path);

    private static string? Profile(AppDescription app) =>
        app.NotaryProfile is not { } profile ? null
            : app.SignIdentity is not null ? profile
            : throw new PackageException("Apple notarizes only what a Developer ID signed: set CisCodeSignIdentity with CisNotaryProfile.");

    private static void Submit(string path, string profile, ICommandRunner runner, Action<string> say)
    {
        say($"Notarizing {Path.GetFileName(path)}, which takes Apple a few minutes…");
        var result = runner.Run("/usr/bin/xcrun", "notarytool", "submit", path, "--keychain-profile", profile, "--wait", "--output-format", "json");
        var (id, status) = Answer(result.Output);
        if (result.ExitCode == 0 && status == "Accepted") return;
        // The log says what of the app was refused, file by file.
        var log = id is null ? "" : runner.Run("/usr/bin/xcrun", "notarytool", "log", id, "--keychain-profile", profile).Said;
        throw new PackageException($"Apple didn't notarize {Path.GetFileName(path)} ({status ?? $"notarytool ended with {result.ExitCode}"}): {(log.Length > 0 ? log : result.Said)}");
    }

    private static (string? Id, string? Status) Answer(string output)
    {
        try
        {
            using var json = JsonDocument.Parse(output);
            string? Text(string name) => json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty(name, out var value) ? value.GetString() : null;
            return (Text("id"), Text("status"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static void Staple(string path, ICommandRunner runner) =>
        _ = runner.Require($"Stapling the notary's ticket to {Path.GetFileName(path)}", "/usr/bin/xcrun", "stapler", "staple", path);
}
