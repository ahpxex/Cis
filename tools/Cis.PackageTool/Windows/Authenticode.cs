using System.Text;

namespace Cis.PackageTool;

/// <summary>
/// Signs Windows programs, when the app's project says with what: a certificate in the user's store by its thumbprint
/// (Microsoft's signtool, on Windows), or a command of the publisher's own (a cloud signing service, osslsigncode on
/// another system). Neither a key nor a password passes through here: signtool finds the certificate, on its token or
/// in the store, and a command finds its own.
/// </summary>
internal static class Authenticode
{
    public static bool IsAsked(AppDescription app) => app.SignThumbprint is not null || app.SignCommand is not null;

    /// <summary>Signs the program at <paramref name="path"/> in place; does nothing when the app says nothing of signing.</summary>
    public static void Sign(AppDescription app, string path, ICommandRunner runner, Func<string> signTool)
    {
        if (app.SignCommand is { } command)
        {
            var parts = Split(command);
            if (!parts.Skip(1).Any(p => p.Contains("%1", StringComparison.Ordinal))) throw new PackageException("CisWindowsSignCommand has no %1, which the path of the file to sign takes the place of.");
            _ = runner.Require($"Signing {Path.GetFileName(path)}", parts[0], [.. parts.Skip(1).Select(p => p.Replace("%1", path, StringComparison.Ordinal))]);
        }
        else if (app.SignThumbprint is { } thumbprint)
        {
            var hash = string.Concat(thumbprint.Where(c => !char.IsWhiteSpace(c)));
            if (hash.Length != 40 || !hash.All(char.IsAsciiHexDigit)) throw new PackageException($"CisWindowsSignThumbprint '{thumbprint}' isn't a certificate's thumbprint: 40 hexadecimal digits.");
            // A timestamp keeps the signature good after the certificate has expired.
            _ = runner.Require($"Signing {Path.GetFileName(path)}", signTool(), "sign", "/sha1", hash, "/fd", "SHA256", "/tr", app.SignTimestampUrl, "/td", "SHA256", path);
        }
    }

    /// <summary>Signs every program in the app's folder that isn't signed (the runtime's libraries are, by Microsoft), before it is packed.</summary>
    public static void SignFolder(AppDescription app, ICommandRunner runner, Func<string> signTool)
    {
        if (!IsAsked(app)) return;
        foreach (var file in Directory.EnumerateFiles(app.App, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (IsUnsignedProgram(file)) Sign(app, file, runner, signTool);
        }
    }

    private static bool IsUnsignedProgram(string path)
    {
        using var file = File.OpenRead(path);
        try
        {
            return Platform.Windows.SetupPayload.Signature(file).Offset == 0;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>signtool of the newest Windows SDK installed, or the one on the PATH.</summary>
    public static string FindSignTool()
    {
        if (!OperatingSystem.IsWindows()) throw new PackageException("signtool runs on Windows only: elsewhere sign with CisWindowsSignCommand (osslsigncode, or a signing service's tool).");
        var architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
        var kits = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windows Kits", "10", "bin");
        var newest = !Directory.Exists(kits) ? null : Directory.EnumerateDirectories(kits)
            .Select(d => (Version: Version.TryParse(Path.GetFileName(d), out var v) ? v : null, Tool: Path.Combine(d, architecture, "signtool.exe")))
            .Where(d => d.Version is not null && File.Exists(d.Tool)).OrderByDescending(d => d.Version).Select(d => d.Tool).FirstOrDefault();
        return newest ?? "signtool.exe";
    }

    /// <summary>A command's program and arguments, split at blanks outside quotation marks; no shell reads it.</summary>
    internal static List<string> Split(string command)
    {
        var parts = new List<string>();
        var part = new StringBuilder();
        var quoted = false;
        var started = false;
        foreach (var c in command)
        {
            if (c == '"')
            {
                quoted = !quoted;
                started = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (started) parts.Add(part.ToString());
                _ = part.Clear();
                started = false;
            }
            else
            {
                _ = part.Append(c);
                started = true;
            }
        }
        if (quoted) throw new PackageException($"CisWindowsSignCommand has a quotation mark that isn't closed: {command}");
        if (started) parts.Add(part.ToString());
        return parts.Count > 0 ? parts : throw new PackageException("CisWindowsSignCommand is empty.");
    }
}
