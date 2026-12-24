using System.Text.Json;

namespace Cis.PackageTool;

/// <summary>One file, folder or symbolic link of a package, all owned by root.</summary>
/// <param name="Path">Where it is installed, from the root and without the leading slash ("usr/bin/books").</param>
/// <param name="Mode">Its permission bits.</param>
internal sealed record PackageEntry(string Path, UnixFileMode Mode)
{
    /// <summary>What everyone may read and only root change (0644).</summary>
    public const UnixFileMode PlainMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    /// <summary>A program everyone may run (0755).</summary>
    public const UnixFileMode ProgramMode = PlainMode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>A folder everyone may look into (0755).</summary>
    public const UnixFileMode FolderMode = ProgramMode;

    /// <summary>A symbolic link, whose own bits mean nothing (0777).</summary>
    public const UnixFileMode LinkMode = ProgramMode | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;

    /// <summary>The file on disk its content comes from.</summary>
    public string? Source { get; init; }

    /// <summary>Its content, when it comes from no file.</summary>
    public byte[]? Content { get; init; }

    /// <summary>What a symbolic link says.</summary>
    public string? Target { get; init; }

    public bool IsDirectory => Source is null && Content is null && Target is null;

    public bool IsLink => Target is not null;

    public bool IsFile => Source is not null || Content is not null;

    public long Length => Source is not null ? new FileInfo(Source).Length : Content?.Length ?? 0;

    public Stream Open() => Source is not null ? File.OpenRead(Source) : new MemoryStream(Content ?? [], writable: false);

    /// <summary>The type and permission bits as <c>stat</c> gives them.</summary>
    public int StatMode => (int)Mode | (IsDirectory ? 0x4000 : IsLink ? 0xA000 : 0x8000);
}

/// <summary>
/// An app as a Linux package installs it: the app's folder in <c>/usr/lib/&lt;package&gt;</c>, its executable on the
/// PATH as a link in <c>/usr/bin</c>, and what is in its <c>share</c> folder (the desktop entry, icon, MIME types and
/// polkit's actions, which Cis.targets wrote) in <c>/usr/share</c>, with the icon also in each size of the icon theme.
/// The app reads from <c>cis-app.json</c> in a folder of the system's that it was installed by a package, and leaves
/// updating to that (IPlatform.Updates is null).
/// </summary>
internal sealed class PackageTree
{
    private readonly SortedDictionary<string, PackageEntry> _entries = new(StringComparer.Ordinal);
    private readonly List<(string Path, Elf Elf)> _code = [];

    /// <summary>Everything in it, a folder before what is in it, in the order of the paths' bytes.</summary>
    public IReadOnlyCollection<PackageEntry> Entries => _entries.Values;

    /// <summary>The folder the app itself is in ("usr/lib/books").</summary>
    public string AppFolder { get; }

    /// <summary>The app's native code: its executable and the libraries beside it.</summary>
    public IReadOnlyList<Elf> Code => [.. _code.Select(c => c.Elf)];

    /// <summary>Whether the app needs the .NET runtime installed: its assemblies are there and the runtime isn't.</summary>
    public bool NeedsRuntime { get; }

    public PackageTree(AppDescription app)
    {
        AppFolder = $"usr/lib/{app.PackageName}";
        var folder = app.App;
        if (!Directory.Exists(folder)) throw new PackageException($"The app's folder {folder} isn't there.");
        var executable = System.IO.Path.Combine(folder, app.Executable);
        if (!File.Exists(executable)) throw new PackageException($"The app's executable {executable} isn't there.");
        if (!Elf.IsElf(Start(executable))) throw new PackageException($"{executable} isn't a Linux program: publish the app for linux-x64 or linux-arm64.");

        foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            var relative = System.IO.Path.GetRelativePath(folder, info.FullName).Replace('\\', '/');
            var path = relative.StartsWith("share/", StringComparison.Ordinal) ? $"usr/{relative}" : $"{AppFolder}/{relative}";
            if (relative == "share") continue;
            if (info.LinkTarget is { } target) Add(new PackageEntry(path, PackageEntry.LinkMode) { Target = target });
            else if (info is FileInfo) AddFile(path, info.FullName, relative == app.Executable);
            else AddFolder(path);
        }
        NeedsRuntime = _entries.ContainsKey($"{AppFolder}/{app.Executable}.dll") && !_entries.ContainsKey($"{AppFolder}/libhostfxr.so");
        AddLink($"usr/bin/{app.Executable}", $"../lib/{app.PackageName}/{app.Executable}");

        var picture = $"usr/share/pixmaps/{app.Identifier}.png";
        if (_entries.TryGetValue(picture, out var icon) && icon.Source is { } source)
        {
            // Icon themes are looked in before pixmaps, and by size: small ones are drawn from a picture scaled well
            // once, not by each program that shows them.
            var bitmap = IconSet.Read(source);
            foreach (var (pixels, png) in IconSet.Theme(bitmap)) AddContent($"usr/share/icons/hicolor/{pixels}x{pixels}/apps/{app.Identifier}.png", png);
        }
    }

    public PackageEntry? Find(string path) => _entries.GetValueOrDefault(path);

    public void AddContent(string path, byte[] content) => Add(new PackageEntry(path, PackageEntry.PlainMode) { Content = content });

    public void AddLink(string path, string target) => Add(new PackageEntry(path, PackageEntry.LinkMode) { Target = target });

    private void AddFile(string path, string source, bool isExecutable)
    {
        Add(new PackageEntry(path, ModeOf(source, isExecutable, out var elf)) { Source = source });
        if (elf is not null) _code.Add((path, elf));
    }

    /// <summary>
    /// A file's mode: a program's for the app's executable, any other ELF program and a script marked as one; not the
    /// file's own bits, which the umask of whoever published decided, and which Windows doesn't have.
    /// </summary>
    private static UnixFileMode ModeOf(string source, bool isExecutable, out Elf? elf)
    {
        var start = Start(source);
        elf = Elf.IsElf(start) ? Elf.Read(source) : null;
        isExecutable |= elf is { IsProgram: true }
            || (start.StartsWith("#!"u8) && !OperatingSystem.IsWindows() && (File.GetUnixFileMode(source) & UnixFileMode.UserExecute) != 0);
        return isExecutable ? PackageEntry.ProgramMode : PackageEntry.PlainMode;
    }

    /// <summary>The app's folder as it was published, under its own name, in the order of the paths.</summary>
    public static IEnumerable<PackageEntry> Published(AppDescription app)
    {
        yield return new PackageEntry(app.Name, PackageEntry.FolderMode);
        foreach (var info in new DirectoryInfo(app.App).EnumerateFileSystemInfos("*", SearchOption.AllDirectories).OrderBy(i => i.FullName, StringComparer.Ordinal))
        {
            var relative = System.IO.Path.GetRelativePath(app.App, info.FullName).Replace('\\', '/');
            var path = $"{app.Name}/{relative}";
            yield return info.LinkTarget is { } target ? new PackageEntry(path, PackageEntry.LinkMode) { Target = target }
                : info is FileInfo ? new PackageEntry(path, ModeOf(info.FullName, relative == app.Executable, out _)) { Source = info.FullName }
                : new PackageEntry(path, PackageEntry.FolderMode);
        }
    }

    private void AddFolder(string path)
    {
        if (!_entries.ContainsKey(path)) Add(new PackageEntry(path, PackageEntry.FolderMode));
    }

    private void Add(PackageEntry entry)
    {
        if (entry.Path.Any(char.IsControl)) throw new PackageException($"A file of the app has a control character in its name: {entry.Path}");
        for (var slash = entry.Path.IndexOf('/', StringComparison.Ordinal); slash >= 0; slash = entry.Path.IndexOf('/', slash + 1)) AddFolder(entry.Path[..slash]);
        if (!_entries.TryAdd(entry.Path, entry)) throw new PackageException($"The package would have {entry.Path} twice.");
    }

    private static ReadOnlySpan<byte> Start(string path)
    {
        using var file = File.OpenRead(path);
        var start = new byte[4];
        return start.AsSpan(0, file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false));
    }

    /// <summary>What the desktop's own folders are: a package doesn't own those it shares with others.</summary>
    public bool IsOwnFolder(string path) => path == AppFolder || path.StartsWith($"{AppFolder}/", StringComparison.Ordinal);

    /// <summary>
    /// The system's libraries the app's code is linked to, less those it brings itself, with the newest GLIBC version
    /// it needs a symbol of.
    /// </summary>
    public (IReadOnlyList<string> Libraries, IReadOnlyList<(string Library, string Version)> Versions) Needs()
    {
        var own = _entries.Values.Where(e => e.IsFile).Select(e => e.Path[(e.Path.LastIndexOf('/') + 1)..]).ToHashSet(StringComparer.Ordinal);
        // The runtime's LTTng tracing plugin is loaded only where LTTng is installed: its needs aren't the app's.
        var code = _code.Where(c => !c.Path.EndsWith("/libcoreclrtraceptprovider.so", StringComparison.Ordinal)).Select(c => c.Elf).ToList();
        var libraries = code.SelectMany(c => c.Needed).Where(l => !own.Contains(l)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var versions = code.SelectMany(c => c.Versions).Where(v => !own.Contains(v.Library)).Distinct().Order().ToList();
        return (libraries, versions);
    }

    /// <summary>The architecture the app was published for, as <paramref name="names"/> calls it (x64, then arm64).</summary>
    public static string Architecture(AppDescription app, (string X64, string Arm64) names) => app.RuntimeIdentifier switch
    {
        "linux-x64" => names.X64,
        "linux-arm64" => names.Arm64,
        var other => throw new PackageException($"There are no packages for {other}: publish for linux-x64 or linux-arm64."),
    };

    /// <summary>
    /// The version as deb and rpm order it: the prerelease label after a '~', which sorts before the version without it
    /// (0.1.0~preview.1 comes before 0.1.0); a '-' in the label, which separates the package's own release, a '.'.
    /// </summary>
    public static string PackageVersion(string version)
    {
        var dash = version.IndexOf('-', StringComparison.Ordinal);
        return dash < 0 ? version : $"{version[..dash]}~{version[(dash + 1)..].Replace('-', '.')}";
    }

    /// <summary>The runtime a framework-dependent app asks for ("10.0"), from its runtimeconfig.json.</summary>
    public string RuntimeVersion(AppDescription app)
    {
        if (Find($"{AppFolder}/{app.Executable}.runtimeconfig.json")?.Source is not { } path) throw new PackageException("The app needs the .NET runtime, and has no runtimeconfig.json saying which.");
        using var json = JsonDocument.Parse(File.ReadAllBytes(path));
        if (json.RootElement.TryGetProperty("runtimeOptions", out var options) && options.TryGetProperty("framework", out var framework)
            && framework.TryGetProperty("version", out var version) && Version.TryParse(version.GetString(), out var parsed))
        {
            return $"{parsed.Major}.{parsed.Minor}";
        }
        throw new PackageException($"{path} doesn't say which .NET runtime the app needs.");
    }
}
