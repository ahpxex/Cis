using System.Collections.Concurrent;
using System.Globalization;

namespace Cis.Platform.Linux;

/// <summary>
/// Where the desktop's icons are: finds the file of an icon by its name and size in the user's icon theme, as the Icon
/// Theme Specification has it, in the themes it inherits from, and in <c>hicolor</c>, where apps put their own.
/// </summary>
/// <remarks>
/// Themes are folders of the user's <c>~/.icons</c> and the <c>icons</c> of the data folders, one theme's files spread
/// over all of them; its first <c>index.theme</c> lists its folders and the sizes they hold. Read on any thread; an index
/// is read once.
/// </remarks>
/// <param name="dirs">Where the data folders are.</param>
/// <param name="home">The user's home folder.</param>
internal sealed class LinuxIconTheme(XdgDirectories dirs, string home)
{
    private const string Fallback = "hicolor";

    private readonly ConcurrentDictionary<string, Theme?> _themes = new(StringComparer.Ordinal);

    /// <summary>The kinds of files read, in the order the specification prefers them: many themes have only SVGs.</summary>
    internal static IReadOnlyList<string> Extensions { get; } = [".png", ".svg"];

    private IEnumerable<string> BaseFolders => dirs.DataSearchPath.Select(dir => Path.Combine(dir, "icons")).Prepend(Path.Combine(home, ".icons"));

    /// <summary>
    /// The file of the first of <paramref name="names"/> that has one, at the size nearest <paramref name="pixels"/>: in
    /// the theme <paramref name="theme"/> (null: the desktop doesn't say which) and those it inherits from, each name
    /// looked for in all of them before the next, then loose in the icon folders and <c>pixmaps</c>; null for none.
    /// </summary>
    public string? Find(IEnumerable<string> names, int pixels, string? theme)
    {
        var themes = Inherited(theme);
        foreach (var name in names)
        {
            // A name is a file's, never a path: an entry could hold anything.
            if (name.Length == 0 || name.Contains('/')) continue;
            foreach (var candidate in themes)
            {
                if (FindIn(candidate, name, pixels) is { } path) return path;
            }
            foreach (var folder in BaseFolders.Concat(dirs.DataDirs.Select(dir => Path.Combine(dir, "pixmaps"))))
            {
                if (FileOf(folder, name) is { } path) return path;
            }
        }
        return null;
    }

    /// <summary>The theme, those it inherits from, depth first, each once, and <c>hicolor</c> last.</summary>
    private List<Theme> Inherited(string? theme)
    {
        var found = new List<Theme>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { Fallback };
        Add(theme ?? "Adwaita");
        if (Get(Fallback) is { } last) found.Add(last);
        return found;

        void Add(string name)
        {
            if (name.Length == 0 || name.Contains('/') || !seen.Add(name) || Get(name) is not { } read) return;
            found.Add(read);
            foreach (var parent in read.Inherits) Add(parent);
        }
    }

    private Theme? Get(string name) => _themes.GetOrAdd(name, Read);

    private Theme? Read(string name)
    {
        string[] folders = [.. BaseFolders.Select(folder => Path.Combine(folder, name)).Where(Directory.Exists)];
        foreach (var folder in folders)
        {
            if (ReadGroups(Path.Combine(folder, "index.theme")) is not { } groups || !groups.TryGetValue("Icon Theme", out var about)) continue;
            var sizes = new List<SizeFolder>();
            foreach (var directory in List(about, "Directories").Concat(List(about, "ScaledDirectories")).Distinct(StringComparer.Ordinal))
            {
                if (groups.TryGetValue(directory, out var values) && SizeFolder.Of(directory, values) is { } size) sizes.Add(size);
            }
            return new Theme(folders, sizes, [.. List(about, "Inherits")]);
        }
        return null;
    }

    private static string[] List(Dictionary<string, string> group, string key) =>
        group.GetValueOrDefault(key, "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static Dictionary<string, Dictionary<string, string>>? ReadGroups(string file)
    {
        string[] lines;
        try
        {
            if (!File.Exists(file)) return null;
            lines = File.ReadAllLines(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        var groups = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        Dictionary<string, string>? group = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                groups[line[1..^1]] = group = new Dictionary<string, string>(StringComparer.Ordinal);
                continue;
            }
            var equals = line.IndexOf('=');
            if (group is not null && equals > 0) group.TryAdd(line[..equals].TrimEnd(), line[(equals + 1)..].TrimStart());
        }
        return groups;
    }

    /// <summary>The icon's file in the folder of <paramref name="theme"/> nearest <paramref name="pixels"/>: at a tie the larger, whose picture loses nothing.</summary>
    private static string? FindIn(Theme theme, string name, int pixels)
    {
        foreach (var size in theme.Sizes.OrderBy(size => size.DistanceTo(pixels)).ThenByDescending(size => size.Largest))
        {
            foreach (var folder in theme.Folders)
            {
                if (FileOf(Path.Combine(folder, size.Path), name) is { } path) return path;
            }
        }
        return null;
    }

    private static string? FileOf(string folder, string name)
    {
        foreach (var extension in Extensions)
        {
            var path = Path.Combine(folder, name + extension);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private sealed record Theme(IReadOnlyList<string> Folders, IReadOnlyList<SizeFolder> Sizes, IReadOnlyList<string> Inherits);

    /// <summary>A folder of a theme, and the sides of the icons it holds, in pixels: its size times its scale.</summary>
    private sealed record SizeFolder(string Path, int Smallest, int Largest)
    {
        public static SizeFolder? Of(string path, Dictionary<string, string> values)
        {
            if (Number("Size") is not { } size) return null;
            var scale = Number("Scale") ?? 1;
            var (smallest, largest) = values.GetValueOrDefault("Type", "Threshold") switch
            {
                "Fixed" => (size, size),
                "Scalable" => (Number("MinSize") ?? size, Number("MaxSize") ?? size),
                _ => (size - (Number("Threshold") ?? 2), size + (Number("Threshold") ?? 2)),
            };
            return new SizeFolder(path, smallest * scale, largest * scale);

            // Sizes no icon has (a hostile index) would overflow the sums.
            int? Number(string key) => int.TryParse(values.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is > 0 and <= 4096 ? number : null;
        }

        public int DistanceTo(int pixels) => pixels < Smallest ? Smallest - pixels : Math.Max(pixels - Largest, 0);
    }
}
