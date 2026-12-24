using System.Buffers;
using System.Text;

namespace Cis.Platform.Linux;

/// <summary>
/// The app's desktop entry (the Desktop Entry Specification's <c>.desktop</c> file): what the desktop knows an app by,
/// its name, icon and the command that starts it, and the MIME types and URL schemes (<c>x-scheme-handler/</c>) it
/// opens. Named by the app id (<see cref="LinuxApp.DesktopFileId"/>), which the windows carry as their app id, so the
/// dock and the window switcher find it.
/// </summary>
/// <remarks>
/// The command is <c>"app" --cis-open %U</c> (<see cref="LinuxSystemRun"/>): the launcher puts the links and files'
/// URIs opened in place of <c>%U</c>. An entry the app writes for itself (<see cref="LinuxLinks.Register"/>) carries
/// <see cref="OwnerKey"/>, so it rewrites only its own.
/// </remarks>
internal static class LinuxDesktopEntry
{
    /// <summary>The key of an entry the app wrote, the app's name its value: one without it, or with another's, isn't the app's to change.</summary>
    public const string OwnerKey = "X-Cis-App";

    private const string Group = "[Desktop Entry]";

    /// <summary>The characters the specification reserves in a command's arguments: an argument holding one is quoted.</summary>
    private static readonly SearchValues<char> s_reserved = SearchValues.Create(" \t\"'\\><~|&;$*?#()`");

    /// <summary>
    /// The entry of the app named <paramref name="name"/> whose command runs <paramref name="executable"/>, its windows'
    /// app id <paramref name="appId"/>, opening <paramref name="mimeTypes"/> (schemes as <c>x-scheme-handler/</c> ones),
    /// with the icon <paramref name="icon"/> (a theme's icon name or a full path; none for null), written by the app
    /// itself when <paramref name="owner"/> is given (<see cref="OwnerKey"/>).
    /// </summary>
    /// <exception cref="ArgumentException">The executable's path holds a control character, which no command can.</exception>
    public static string Of(string name, string appId, string executable, IReadOnlyList<string> mimeTypes, string? icon, string? owner)
    {
        var entry = new StringBuilder();
        entry.Append(Group).Append('\n');
        entry.Append("Type=Application\n");
        entry.Append("Version=1.5\n");
        entry.Append("Name=").Append(EscapeString(name)).Append('\n');
        if (icon is not null) entry.Append("Icon=").Append(EscapeString(icon)).Append('\n');
        // Launchers hide an entry whose program is gone, as when the app's folder was moved or deleted.
        if (Path.IsPathFullyQualified(executable)) entry.Append("TryExec=").Append(EscapeString(executable)).Append('\n');
        entry.Append("Exec=").Append(Exec(executable)).Append('\n');
        entry.Append("Terminal=false\n");
        // The app takes the launch's activation token (XDG_ACTIVATION_TOKEN) for its first window.
        entry.Append("StartupNotify=true\n");
        entry.Append("StartupWMClass=").Append(EscapeString(appId)).Append('\n');
        if (mimeTypes.Count > 0) entry.Append("MimeType=").Append(string.Join(';', mimeTypes)).Append(";\n");
        if (owner is not null) entry.Append(OwnerKey).Append('=').Append(EscapeString(owner)).Append('\n');
        return entry.ToString();
    }

    /// <summary>The <c>Exec</c> value that runs <paramref name="executable"/> with <see cref="LinuxSystemRun.OpenSwitch"/> and the URIs opened.</summary>
    public static string Exec(string executable) => EscapeString(QuoteArgument(executable)) + " " + LinuxSystemRun.OpenSwitch + " %U";

    /// <summary>
    /// <paramref name="argument"/> as one argument of an <c>Exec</c> command, before the value's own escapes: in double
    /// quotes with <c>"</c>, <c>`</c>, <c>$</c> and <c>\</c> escaped by a backslash when it holds a character the
    /// specification reserves, as is otherwise; a literal <c>%</c> doubled either way.
    /// </summary>
    /// <exception cref="ArgumentException">It holds a control character.</exception>
    internal static string QuoteArgument(string argument)
    {
        if (argument.Any(char.IsControl)) throw new ArgumentException($"\"{argument}\" holds a control character, which a desktop entry's command can't.", nameof(argument));
        var percent = argument.Replace("%", "%%", StringComparison.Ordinal);
        if (argument.Length > 0 && argument.AsSpan().IndexOfAny(s_reserved) < 0) return percent;
        var quoted = new StringBuilder("\"");
        foreach (var c in percent)
        {
            if (c is '"' or '`' or '$' or '\\') quoted.Append('\\');
            quoted.Append(c);
        }
        return quoted.Append('"').ToString();
    }

    /// <summary><paramref name="value"/> as a value of type string: backslashes, line breaks, tabs and returns escaped, and a leading space.</summary>
    internal static string EscapeString(string value)
    {
        var escaped = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '\\': escaped.Append(@"\\"); break;
                case '\n': escaped.Append(@"\n"); break;
                case '\t': escaped.Append(@"\t"); break;
                case '\r': escaped.Append(@"\r"); break;
                case ' ' when i == 0: escaped.Append(@"\s"); break;
                default: escaped.Append(c); break;
            }
        }
        return escaped.ToString();
    }

    /// <summary>A string value with its escapes (<c>\s \n \t \r \\</c>) undone.</summary>
    internal static string UnescapeString(string value)
    {
        if (!value.Contains('\\')) return value;
        var text = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i == value.Length - 1)
            {
                text.Append(value[i]);
                continue;
            }
            i++;
            text.Append(value[i] switch { 's' => ' ', 'n' => '\n', 't' => '\t', 'r' => '\r', '\\' => '\\', var other => other });
        }
        return text.ToString();
    }

    /// <summary>The keys and values of the entry at <paramref name="path"/> (<see cref="Read"/>); none when it can't be read.</summary>
    public static Dictionary<string, string> ReadFile(string path)
    {
        try
        {
            return Read(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    /// <summary>The keys and values of <paramref name="text"/>'s <c>[Desktop Entry]</c> group, the values unescaped; localized keys (<c>Name[de]</c>) as they are named.</summary>
    public static Dictionary<string, string> Read(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var inGroup = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[')
            {
                inGroup = line == Group;
                continue;
            }
            if (!inGroup) continue;
            var equals = line.IndexOf('=');
            if (equals <= 0) continue;
            // The first value of a key counts; the specification forbids repeating one.
            values.TryAdd(line[..equals].Trim(), UnescapeString(line[(equals + 1)..].TrimStart()));
        }
        return values;
    }

    /// <summary>
    /// The name of an entry (its keys and values, <see cref="Read"/>) in the language of messages <paramref name="variable"/>'s
    /// environment sets (<c>LC_ALL</c>, <c>LC_MESSAGES</c>, <c>LANG</c>), matched as the specification has it: by language,
    /// country and modifier, then without the modifier, then without the country, then the language alone, then the name
    /// for all; null for an entry without one.
    /// </summary>
    public static string? NameOf(IReadOnlyDictionary<string, string> entry, Func<string, string?> variable)
    {
        var locale = "";
        foreach (var name in (ReadOnlySpan<string>)["LC_ALL", "LC_MESSAGES", "LANG"])
        {
            locale = variable(name) ?? "";
            if (locale.Length > 0) break;
        }
        var at = locale.IndexOf('@');
        var modifier = at < 0 ? "" : locale[at..];
        var country = (at < 0 ? locale : locale[..at]).Split('.')[0];
        var language = country.Split('_')[0];
        foreach (var key in (ReadOnlySpan<string>)[country + modifier, country, language + modifier, language])
        {
            if (key.Length > 0 && entry.TryGetValue($"Name[{key}]", out var localized)) return localized;
        }
        return entry.GetValueOrDefault("Name");
    }

    /// <summary>
    /// The program an <c>Exec</c> value (unescaped as a string, see <see cref="Read"/>) runs: its first argument, its
    /// quotes undone; null for an empty one.
    /// </summary>
    public static string? ProgramOf(string exec)
    {
        exec = exec.TrimStart();
        if (exec.Length == 0) return null;
        var program = new StringBuilder();
        if (exec[0] != '"')
        {
            var end = exec.IndexOfAny([' ', '\t']);
            return (end < 0 ? exec : exec[..end]).Replace("%%", "%", StringComparison.Ordinal);
        }
        for (var i = 1; i < exec.Length; i++)
        {
            var c = exec[i];
            if (c == '"') return program.ToString().Replace("%%", "%", StringComparison.Ordinal);
            if (c == '\\' && i + 1 < exec.Length && exec[i + 1] is '"' or '`' or '$' or '\\') c = exec[++i];
            program.Append(c);
        }
        return null;
    }

    /// <summary>
    /// Where the entry with id <paramref name="desktopFileId"/> is among <paramref name="dataDirs"/>' <c>applications</c>
    /// folders, the first that has it: <c>a-b.desktop</c> also as <c>a/b.desktop</c>, as the specification derives ids
    /// of entries in subfolders; null where none has it.
    /// </summary>
    public static string? Find(string desktopFileId, IEnumerable<string> dataDirs)
    {
        foreach (var dir in dataDirs)
        {
            var applications = Path.Combine(dir, "applications");
            var path = Path.Combine(applications, desktopFileId);
            if (File.Exists(path)) return path;
            for (var dash = desktopFileId.IndexOf('-'); dash > 0; dash = desktopFileId.IndexOf('-', dash + 1))
            {
                path = Path.Combine(applications, desktopFileId[..dash], desktopFileId[(dash + 1)..]);
                if (File.Exists(path)) return path;
            }
        }
        return null;
    }

    /// <summary>
    /// Where the installed entry with id <paramref name="desktopFileId"/> is: the one the desktop has for the id
    /// (<see cref="Find"/>, the first folder's hiding the others'), when it is installed (<see cref="IsInstalled"/>);
    /// null otherwise. A user's entry deleting the id (<c>Hidden=true</c>) so leaves the system's out too.
    /// </summary>
    public static string? FindInstalled(string desktopFileId, IEnumerable<string> dataDirs) =>
        Find(desktopFileId, dataDirs) is { } path && IsInstalled(ReadFile(path)) ? path : null;

    /// <summary>
    /// Whether an entry (its keys and values, <see cref="Read"/>) is an installed app's, as the specification has it:
    /// it has a <c>[Desktop Entry]</c> group, it isn't deleted (<c>Hidden=true</c>), and the program its
    /// <c>TryExec</c> names, if any, is installed (<see cref="LinuxPrograms.Find"/>).
    /// </summary>
    public static bool IsInstalled(IReadOnlyDictionary<string, string> entry) =>
        entry.Count > 0 && entry.GetValueOrDefault("Hidden") != "true" && (!entry.TryGetValue("TryExec", out var tryExec) || LinuxPrograms.IsInstalled(tryExec));
}
