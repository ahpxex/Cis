namespace Cis.Platform.Linux;

/// <summary>
/// Which installed apps open a kind of content, as the freedesktop.org specifications have it: each app's desktop
/// entry (Desktop Entry Specification) lists the MIME types it opens (<c>MimeType=</c>; a URL scheme is the type
/// <c>x-scheme-handler/SCHEME</c>), and the users' and the system's <c>mimeapps.list</c> files (MIME Applications
/// Associations) add and remove associations.
/// </summary>
/// <remarks>
/// <para>
/// Desktop entries are read from <c>applications</c> under <c>$XDG_DATA_HOME</c> and each of <c>$XDG_DATA_DIRS</c>, in
/// that order, the first of an id (its path under <c>applications</c>, <c>/</c> as <c>-</c>) hiding the others; an
/// entry that is <c>Hidden=true</c> is deleted, and one whose <c>TryExec</c> program isn't installed doesn't count.
/// <c>mimeapps.list</c> files are read from <c>$XDG_CONFIG_HOME</c>, <c>$XDG_CONFIG_DIRS</c> and the same
/// <c>applications</c> folders (desktop-specific ones, <c>$desktop-mimeapps.list</c>, first): an app removed from a
/// type in one (<c>[Removed Associations]</c>) doesn't open it, one added (<c>[Added Associations]</c>) or made the
/// default (<c>[Default Applications]</c>) does.
/// </para>
/// <para>
/// This answers whether there is something to open a URL with, which the platform tells the app before handing the
/// URL on (<see cref="IPlatform.OpenUrl"/>); which app opens it is the desktop's to decide.
/// </para>
/// </remarks>
internal sealed class DesktopEntries
{
    private readonly IReadOnlyList<string> _applicationFolders;
    private readonly IReadOnlyList<string> _associationFiles;

    /// <param name="applicationFolders">The <c>applications</c> folders, the most important first.</param>
    /// <param name="associationFiles">The <c>mimeapps.list</c> files, the most important first.</param>
    public DesktopEntries(IReadOnlyList<string> applicationFolders, IReadOnlyList<string> associationFiles)
    {
        _applicationFolders = applicationFolders;
        _associationFiles = associationFiles;
    }

    /// <summary>The user's and the system's, as the environment names them.</summary>
    public static DesktopEntries ForUser()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dataHome = Absolute(Environment.GetEnvironmentVariable("XDG_DATA_HOME")) ?? Path.Join(home, ".local", "share");
        var configHome = Absolute(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")) ?? Path.Join(home, ".config");
        var dataDirs = Folders(Environment.GetEnvironmentVariable("XDG_DATA_DIRS"), ["/usr/local/share", "/usr/share"]);
        var configDirs = Folders(Environment.GetEnvironmentVariable("XDG_CONFIG_DIRS"), ["/etc/xdg"]);
        var applications = new List<string> { Path.Join(dataHome, "applications") };
        applications.AddRange(dataDirs.Select(dir => Path.Join(dir, "applications")));
        var lists = new List<string>();
        foreach (var dir in new[] { configHome }.Concat(configDirs).Concat(applications))
        {
            foreach (var desktop in LinuxDesktop.Current) lists.Add(Path.Join(dir, desktop.ToLowerInvariant() + "-mimeapps.list"));
            lists.Add(Path.Join(dir, "mimeapps.list"));
        }
        return new DesktopEntries(applications, lists);
    }

    /// <summary>Whether an installed app opens URLs of <paramref name="scheme"/> (<c>x-scheme-handler/SCHEME</c>).</summary>
    public bool HasSchemeHandler(string scheme)
    {
        ArgumentException.ThrowIfNullOrEmpty(scheme);
        return HasHandler("x-scheme-handler/" + scheme.ToLowerInvariant());
    }

    /// <summary>Whether an installed app opens content of <paramref name="mimeType"/>.</summary>
    public bool HasHandler(string mimeType)
    {
        var entries = ReadEntries();
        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in _associationFiles)
        {
            if (!TryReadLines(file, out var lines)) continue;
            string? group = null;
            foreach (var line in lines)
            {
                if (Group(line) is { } name)
                {
                    group = name;
                    continue;
                }
                if (group is null || KeyValue(line) is not (var key, var value) || !key.Equals(mimeType, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var id in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (group == "Removed Associations") removed.Add(id);
                    // A file of more importance removing it wins over one of less adding it.
                    else if (group is "Added Associations" or "Default Applications" && !removed.Contains(id) && entries.TryGetValue(id, out var entry) && entry.Usable) return true;
                }
            }
        }
        foreach (var (id, entry) in entries)
        {
            if (entry.Usable && !removed.Contains(id) && entry.MimeTypes.Contains(mimeType)) return true;
        }
        return false;
    }

    private Dictionary<string, Entry> ReadEntries()
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var folder in _applicationFolders)
        {
            IEnumerable<string> files;
            try
            {
                if (!Directory.Exists(folder)) continue;
                files = Directory.EnumerateFiles(folder, "*.desktop", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });
                foreach (var file in files)
                {
                    var id = Path.GetRelativePath(folder, file).Replace('/', '-');
                    if (entries.ContainsKey(id)) continue;
                    entries[id] = ReadEntry(file);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A folder that can't be read lists nothing.
            }
        }
        return entries;
    }

    private static Entry ReadEntry(string file)
    {
        var mimeTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!TryReadLines(file, out var lines)) return new Entry(false, mimeTypes);
        var inEntry = false;
        var hidden = false;
        var installed = true;
        foreach (var line in lines)
        {
            if (Group(line) is { } group)
            {
                // Only the main group counts; actions' groups come after it.
                if (inEntry) break;
                inEntry = group == "Desktop Entry";
                continue;
            }
            if (!inEntry || KeyValue(line) is not (var key, var value)) continue;
            switch (key)
            {
                case "Hidden":
                    hidden = value.Equals("true", StringComparison.Ordinal);
                    break;
                case "TryExec":
                    installed = IsInstalled(value);
                    break;
                case "MimeType":
                    foreach (var type in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) mimeTypes.Add(type);
                    break;
            }
        }
        return new Entry(inEntry && !hidden && installed, mimeTypes);
    }

    /// <summary>Whether <paramref name="program"/> (a path, or a name looked up in <c>PATH</c>) is an installed program.</summary>
    internal static bool IsInstalled(string program)
    {
        if (program.Length == 0) return false;
        if (program.Contains('/', StringComparison.Ordinal)) return File.Exists(program);
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            if (File.Exists(Path.Join(dir, program))) return true;
        }
        return false;
    }

    private static string? Group(string line)
    {
        var trimmed = line.AsSpan().Trim();
        return trimmed.Length > 2 && trimmed[0] == '[' && trimmed[^1] == ']' ? trimmed[1..^1].ToString() : null;
    }

    private static (string Key, string Value)? KeyValue(string line)
    {
        if (line.Length == 0 || line[0] == '#') return null;
        var equals = line.IndexOf('=', StringComparison.Ordinal);
        if (equals <= 0) return null;
        return (line[..equals].Trim(), line[(equals + 1)..].Trim());
    }

    private static bool TryReadLines(string file, out string[] lines)
    {
        try
        {
            lines = File.Exists(file) ? File.ReadAllLines(file) : [];
            return lines.Length > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            lines = [];
            return false;
        }
    }

    private static string? Absolute(string? path) => path is { Length: > 0 } && Path.IsPathFullyQualified(path) ? path : null;

    private static List<string> Folders(string? list, string[] defaults)
    {
        var folders = (list ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries).Where(Path.IsPathFullyQualified).ToList();
        return folders.Count > 0 ? folders : [.. defaults];
    }

    private sealed record Entry(bool Usable, HashSet<string> MimeTypes);
}
