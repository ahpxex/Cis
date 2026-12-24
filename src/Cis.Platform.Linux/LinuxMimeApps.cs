namespace Cis.Platform.Linux;

/// <summary>
/// Which app the desktop opens a MIME type (or a URL scheme's <c>x-scheme-handler/</c> type) with, as the
/// Association between MIME types and applications specification orders them, and the MIME type the shared MIME-info
/// database gives a file by its name.
/// </summary>
/// <remarks>
/// <para>
/// Apps are their desktop entries (<see cref="LinuxDesktopEntry"/>), in <c>applications</c> under the user's data
/// folder and the system's, the first of an id hiding the others; one counts only while it is installed
/// (<see cref="LinuxDesktopEntry.IsInstalled"/>: not deleted, its <c>TryExec</c> program there). The
/// <c>mimeapps.list</c> files (<see cref="ListFiles"/>) make apps the default for a type, add them to it and remove
/// them from it. MIME types are matched without regard to case, as they are named.
/// </para>
/// <para>
/// The platform asks it whether something opens a URL before handing the URL on (<see cref="IPlatform.OpenUrl"/>) and
/// which of the app's schemes the desktop sends it (<see cref="LinuxLinks.Served"/>).
/// </para>
/// </remarks>
internal static class LinuxMimeApps
{
    /// <summary>The MIME type of URLs of <paramref name="scheme"/>: <c>x-scheme-handler/</c> and the scheme in lowercase.</summary>
    public static string SchemeType(string scheme)
    {
        ArgumentException.ThrowIfNullOrEmpty(scheme);
        return "x-scheme-handler/" + scheme.ToLowerInvariant();
    }

    /// <summary>
    /// The desktop file id of the app that opens <paramref name="mimeType"/>: the first installed default of the
    /// <c>mimeapps.list</c> files (and the older <c>defaults.list</c>) in the specification's order, else the first
    /// installed app associated with it (the lists' added associations, then the entries that list it, the user's
    /// before the system's), leaving out those the lists remove; null for none.
    /// </summary>
    public static string? DefaultFor(string mimeType, XdgDirectories dirs)
    {
        ArgumentException.ThrowIfNullOrEmpty(mimeType);
        mimeType = mimeType.ToLowerInvariant();
        var removed = new HashSet<string>(StringComparer.Ordinal);
        var added = new List<string>();
        foreach (var file in ListFiles(dirs))
        {
            if (!File.Exists(file)) continue;
            var groups = ReadLists(file);
            // A file's removals apply to its own associations and those of the files after it.
            removed.UnionWith(groups.GetValueOrDefault(("Removed Associations", mimeType), []));
            foreach (var id in groups.GetValueOrDefault(("Default Applications", mimeType), []))
            {
                if (!removed.Contains(id) && LinuxDesktopEntry.FindInstalled(id, dirs.DataSearchPath) is not null) return id;
            }
            added.AddRange(groups.GetValueOrDefault(("Added Associations", mimeType), []).Where(id => !removed.Contains(id)));
        }
        foreach (var id in added)
        {
            if (LinuxDesktopEntry.FindInstalled(id, dirs.DataSearchPath) is not null) return id;
        }
        foreach (var dir in dirs.DataSearchPath)
        {
            var applications = Path.Combine(dir, "applications");
            foreach (var id in AppsListing(applications, mimeType))
            {
                // The entry the id stands for is this folder's, not one of a more important folder that takes its place.
                if (!removed.Contains(id) && LinuxDesktopEntry.FindInstalled(id, dirs.DataSearchPath) is { } path
                    && path.StartsWith(applications + "/", StringComparison.Ordinal))
                {
                    return id;
                }
            }
        }
        return null;
    }

    /// <summary>The <c>mimeapps.list</c> files in the order they count: the user's configuration, the system's, the user's data and the system's, each desktop's own list before the common one.</summary>
    internal static IEnumerable<string> ListFiles(XdgDirectories dirs)
    {
        var desktops = dirs.CurrentDesktops.Select(desktop => desktop.ToLowerInvariant()).ToArray();
        IEnumerable<string> In(string folder)
        {
            foreach (var desktop in desktops) yield return Path.Combine(folder, desktop + "-mimeapps.list");
            yield return Path.Combine(folder, "mimeapps.list");
        }
        foreach (var file in In(dirs.ConfigHome)) yield return file;
        foreach (var dir in dirs.ConfigDirs)
        {
            foreach (var file in In(dir)) yield return file;
        }
        foreach (var file in In(Path.Combine(dirs.DataHome, "applications"))) yield return file;
        foreach (var dir in dirs.DataDirs)
        {
            foreach (var file in In(Path.Combine(dir, "applications"))) yield return file;
            // The list GLib and xdg-utils still read, after the folder's mimeapps.list.
            yield return Path.Combine(dir, "applications", "defaults.list");
        }
    }

    /// <summary>The desktop file ids <paramref name="file"/> lists, by group and MIME type (in lowercase).</summary>
    internal static Dictionary<(string Group, string MimeType), string[]> ReadLists(string file)
    {
        var lists = new Dictionary<(string, string), string[]>();
        string? group = null;
        foreach (var raw in ReadLines(file))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                group = line[1..^1];
                continue;
            }
            var equals = line.IndexOf('=');
            if (group is null || equals <= 0) continue;
            lists.TryAdd((group, line[..equals].Trim().ToLowerInvariant()), line[(equals + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        return lists;
    }

    /// <summary>
    /// The ids of the entries in <paramref name="applications"/> that list <paramref name="mimeType"/> (in lowercase):
    /// as its <c>mimeinfo.cache</c> has them where <c>update-desktop-database</c> wrote one, else read from the entries
    /// themselves, in their ids' order. Whether each is installed is the caller's to ask.
    /// </summary>
    internal static IEnumerable<string> AppsListing(string applications, string mimeType)
    {
        if (!Directory.Exists(applications)) yield break;
        var cache = Path.Combine(applications, "mimeinfo.cache");
        if (File.Exists(cache))
        {
            foreach (var id in ReadLists(cache).GetValueOrDefault(("MIME Cache", mimeType), [])) yield return id;
            yield break;
        }
        string[] files;
        try
        {
            files = Directory.GetFiles(applications, "*.desktop", SearchOption.AllDirectories);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (var (id, path) in files.Select(path => (Id: Path.GetRelativePath(applications, path).Replace('/', '-'), Path: path)).OrderBy(file => file.Id, StringComparer.Ordinal))
        {
            var entry = LinuxDesktopEntry.ReadFile(path);
            if (entry.TryGetValue("MimeType", out var types) && types.Split(';').Contains(mimeType, StringComparer.OrdinalIgnoreCase)) yield return id;
        }
    }

    /// <summary>
    /// The MIME type the shared MIME-info database gives a file named <paramref name="fileName"/> by its name: the
    /// <c>globs2</c> pattern of the highest weight, the longest at equal weights, of the user's database and the
    /// system's; null where no pattern matches. Only literal names and <c>*.suffix</c> patterns are matched.
    /// </summary>
    public static string? MimeTypeOf(string fileName, XdgDirectories dirs)
    {
        string? best = null;
        var (bestWeight, bestLength) = (-1, -1);
        foreach (var dir in dirs.DataSearchPath)
        {
            foreach (var line in ReadLines(Path.Combine(dir, "mime", "globs2")))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var parts = line.Split(':');
                if (parts.Length < 3 || !int.TryParse(parts[0], out var weight)) continue;
                var (type, pattern) = (parts[1], parts[2]);
                var comparison = parts.Length > 3 && parts[3].Split(',').Contains("cs") ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                bool matches;
                if (pattern.StartsWith("*.", StringComparison.Ordinal) && pattern.AsSpan(1).IndexOfAny("*?[") < 0)
                    matches = fileName.Length > pattern.Length - 1 && fileName.EndsWith(pattern[1..], comparison);
                else if (pattern.AsSpan().IndexOfAny("*?[") < 0)
                    matches = string.Equals(fileName, pattern, comparison);
                else
                    continue;
                if (!matches || weight < bestWeight || (weight == bestWeight && pattern.Length <= bestLength)) continue;
                (best, bestWeight, bestLength) = (type, weight, pattern.Length);
            }
        }
        return best;
    }

    /// <summary>The lines of the file at <paramref name="path"/>; none where it can't be read.</summary>
    internal static IEnumerable<string> ReadLines(string path)
    {
        string text;
        try
        {
            if (!File.Exists(path)) return [];
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        return text.Split('\n').Select(line => line.TrimEnd('\r'));
    }
}
