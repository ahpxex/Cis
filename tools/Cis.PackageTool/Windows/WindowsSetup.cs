using System.IO.Compression;
using System.Reflection.PortableExecutable;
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
            throw new PackageException("A Windows installer is the app's own executable, which must run without the files beside it: publish with PublishAot.");
        }
        if (DependentLoadFlags(program) != SearchSystem32)
        {
            throw new PackageException("A Windows installer runs from where it was downloaded to, and this executable would load libraries from there. Publish with PublishAot, and without CisSystemImportsOnly set to false.");
        }
        if (Imports(program).Intersect(Forwarding, StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { } forwarding)
        {
            throw new PackageException($"A Windows installer runs from where it was downloaded to, and this executable imports {forwarding}, which loads libraries from there as it starts. Link it with /DELAYLOAD:{forwarding}, as Cis.targets does.");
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

    /// <summary><c>LOAD_LIBRARY_SEARCH_SYSTEM32</c>: a library is looked for in the system's folder alone.</summary>
    public const int SearchSystem32 = 0x800;

    /// <summary>
    /// The libraries .NET is linked to whose functions are another library's, which Windows looks for in its usual order
    /// (the executable's own folder first) whatever the executable's flags: secur32's are sspicli's, ncrypt's bcrypt's,
    /// some of crypt32's dpapi's. Those of other libraries are always the system's (its KnownDLLs).
    /// </summary>
    public static readonly string[] Forwarding = ["secur32.dll", "ncrypt.dll", "crypt32.dll"];

    /// <summary>The libraries the executable at <paramref name="program"/> has loaded as it starts: its import table, without those it loads when it first calls them.</summary>
    /// <exception cref="PackageException">It isn't a Windows program.</exception>
    public static IReadOnlyList<string> Imports(string program)
    {
        try
        {
            using var file = File.OpenRead(program);
            using var reader = new PEReader(file);
            var directory = reader.PEHeaders.PEHeader?.ImportTableDirectory ?? throw new BadImageFormatException("no optional header");
            var names = new List<string>();
            if (directory.RelativeVirtualAddress == 0) return names;
            // IMAGE_IMPORT_DESCRIPTOR: five 32-bit fields, the fourth the address of the library's name; one of zeros ends them.
            var descriptors = reader.GetSectionData(directory.RelativeVirtualAddress).GetReader();
            while (descriptors.RemainingBytes >= 20)
            {
                descriptors.Offset += 12;
                var name = descriptors.ReadInt32();
                descriptors.Offset += 4;
                if (name == 0) break;
                var text = reader.GetSectionData(name).GetReader();
                var length = text.IndexOf(0);
                names.Add(text.ReadUTF8(length < 0 ? throw new BadImageFormatException("an import without a name") : length));
            }
            return names;
        }
        catch (BadImageFormatException ex)
        {
            throw new PackageException($"{program} isn't a Windows program: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Where the executable at <paramref name="program"/> has Windows look for the libraries it imports (its load
    /// configuration's <c>DependentLoadFlags</c>, the linker's <c>/DEPENDENTLOADFLAG</c>); 0 where it doesn't say, for
    /// Windows' usual order, the executable's own folder first.
    /// </summary>
    /// <exception cref="PackageException">It isn't a Windows program.</exception>
    public static int DependentLoadFlags(string program)
    {
        try
        {
            using var file = File.OpenRead(program);
            using var reader = new PEReader(file);
            var header = reader.PEHeaders.PEHeader ?? throw new BadImageFormatException("no optional header");
            // IMAGE_LOAD_CONFIG_DIRECTORY's field, after pointers of the program's size; the structure says how long it is.
            var offset = header.Magic == PEMagic.PE32Plus ? 78 : 54;
            var directory = header.LoadConfigTableDirectory;
            if (directory.RelativeVirtualAddress == 0) return 0;
            var config = reader.GetSectionData(directory.RelativeVirtualAddress);
            if (config.Length < 4 || config.GetReader(0, 4).ReadInt32() < offset + 2 || config.Length < offset + 2) return 0;
            return config.GetReader(offset, 2).ReadUInt16();
        }
        catch (BadImageFormatException ex)
        {
            throw new PackageException($"{program} isn't a Windows program: {ex.Message}", ex);
        }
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
