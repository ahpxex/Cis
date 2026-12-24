using System.IO.Compression;
using Cis.Platform.Windows;

namespace Cis.PackageTool;

/// <summary>
/// The app's installer for Windows: the app's own executable with the app's folder zipped behind it
/// (<see cref="SetupPayload"/>), which installs itself for the user when it is run (Cis.Platform.Windows, WinSetup), as
/// it already uninstalls itself. There is no Windows Installer (MSI) database: that would hold the app's files as
/// components of its own, which an update that replaces the app's folder (IPlatform.Updates) breaks and a repair undoes.
/// </summary>
internal static class WindowsSetup
{
    public static string Write(AppDescription app, string folder, string archive)
    {
        var architecture = Architecture(app);
        var program = Path.Combine(app.App, app.Executable);
        if (!File.Exists(program)) throw new PackageException($"The app's executable {program} isn't there.");
        // The installer is the executable by itself, wherever it was downloaded to.
        if (File.Exists(Path.ChangeExtension(program, ".dll")))
        {
            throw new PackageException("A Windows installer is the app's own executable, which must run without the files beside it: publish with PublishAot, or with PublishSingleFile and SelfContained.");
        }
        var path = Path.Combine(folder, $"{app.FileName}-{app.Version}-{architecture}-Setup.exe");
        File.Copy(program, path, overwrite: true);
        try
        {
            using var output = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
            using var zip = File.OpenRead(archive);
            _ = SetupPayload.Append(output, zip);
        }
        catch (InvalidDataException ex)
        {
            throw new PackageException($"{program}: {ex.Message}", ex);
        }
        return path;
    }

    public static string Architecture(AppDescription app) => app.RuntimeIdentifier switch
    {
        "win-x64" => "x64",
        "win-arm64" => "arm64",
        var other => throw new PackageException($"There are no packages for {other}: publish for win-x64 or win-arm64."),
    };

    /// <summary>The app's folder zipped with its folder, as an update's archive is and as the installer unpacks it.</summary>
    public static void Zip(AppDescription app, string path, DateTimeOffset time)
    {
        // The format's times start in 1980.
        var written = time.Year < 1980 ? new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero) : time;
        using var output = File.Create(path);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create);
        foreach (var file in Directory.EnumerateFiles(app.App, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var entry = zip.CreateEntry($"{app.Name}/{Path.GetRelativePath(app.App, file).Replace('\\', '/')}", CompressionLevel.SmallestSize);
            entry.LastWriteTime = written;
            using var content = File.OpenRead(file);
            using var to = entry.Open();
            content.CopyTo(to);
        }
    }
}
