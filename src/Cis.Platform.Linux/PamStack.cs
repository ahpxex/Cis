namespace Cis.Platform.Linux;

/// <summary>
/// Reads the PAM configuration (Linux-PAM's <c>pam.d</c> folders) to tell whether a service's stack of a type runs a
/// module: whether polkit's (<c>polkit-1</c>) authentication asks for a fingerprint through <c>pam_fprintd</c>.
/// </summary>
/// <remarks>
/// <para>
/// A service's file is the first of the folders that has it (<c>/etc/pam.d</c>, the administrator's, before the
/// distribution's <c>/usr/lib/pam.d</c> and <c>/usr/share/pam.d</c>), else the <c>other</c> service's, as Linux-PAM
/// looks it up. A line is <c>type control module arguments</c>, the type with a leading <c>-</c> when a missing module
/// is to be skipped, the control a word or a bracketed list (<c>[success=1 default=ignore]</c>); comments start with
/// <c>#</c> and a line ending in <c>\</c> goes on to the next. A stack takes in other files' lines of its type with
/// the controls <c>include</c> and <c>substack</c> (the module being the file, relative to the folders or a full path)
/// and, on Debian and Ubuntu, with <c>@include</c> lines; each file is read once.
/// </para>
/// <para>
/// A module is named by its file ("pam_fprintd.so"), whether a line gives it bare or by its full path. A module that
/// runs whatever the result ("optional", "sufficient") counts as running: the question is whether the prompt offers
/// it, not whether it decides.
/// </para>
/// </remarks>
internal sealed class PamStack(IReadOnlyList<string> folders)
{
    /// <summary>The folders Linux-PAM reads services from, in its order.</summary>
    public static PamStack System { get; } = new(["/etc/pam.d", "/usr/lib/pam.d", "/usr/share/pam.d"]);

    private const int MaxFiles = 64;

    /// <summary>Whether <paramref name="service"/>'s stack of <paramref name="type"/> ("auth") runs <paramref name="module"/> ("pam_fprintd.so").</summary>
    public bool Runs(string service, string type, string module)
    {
        var file = Find(service) ?? Find("other");
        return file is not null && Runs(file, type, module, new HashSet<string>(StringComparer.Ordinal));
    }

    private string? Find(string name)
    {
        if (Path.IsPathRooted(name)) return File.Exists(name) ? name : null;
        if (name.Length == 0 || name.Contains('/', StringComparison.Ordinal) || name is "." or "..") return null;
        foreach (var folder in folders)
        {
            var path = Path.Combine(folder, name);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private bool Runs(string file, string type, string module, HashSet<string> read)
    {
        if (!read.Add(file) || read.Count > MaxFiles) return false;
        foreach (var line in Lines(file))
        {
            if (line.StartsWith('@'))
            {
                var directive = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
                if (directive[0] == "@include" && directive.Length == 2 && Find(directive[1].Trim()) is { } included && Runs(included, type, module, read)) return true;
                continue;
            }
            var (lineType, control, modulePath) = Parse(line);
            if (lineType != type || modulePath is null) continue;
            if (control is "include" or "substack")
            {
                if (Find(modulePath) is { } included && Runs(included, type, module, read)) return true;
                continue;
            }
            if (Path.GetFileName(modulePath) == module) return true;
        }
        return false;
    }

    // A line's type (without a leading '-'), its control and its module; a module of null for a line that isn't one.
    private static (string Type, string Control, string? Module) Parse(string line)
    {
        var position = 0;
        var type = Word(line, ref position);
        if (type.StartsWith('-')) type = type[1..];
        Skip(line, ref position);
        string control;
        if (position < line.Length && line[position] == '[')
        {
            var close = line.IndexOf(']', position);
            if (close < 0) return (type, "", null);
            control = line[position..(close + 1)];
            position = close + 1;
        }
        else
        {
            control = Word(line, ref position);
        }
        Skip(line, ref position);
        var module = Word(line, ref position);
        return (type, control, module.Length == 0 ? null : module);

        static string Word(string line, ref int position)
        {
            Skip(line, ref position);
            var start = position;
            while (position < line.Length && !char.IsWhiteSpace(line[position])) position++;
            return line[start..position];
        }

        static void Skip(string line, ref int position)
        {
            while (position < line.Length && char.IsWhiteSpace(line[position])) position++;
        }
    }

    // The file's lines without comments, joined where one ends in a backslash; none where it can't be read.
    private static List<string> Lines(string file)
    {
        var lines = new List<string>();
        string[] raw;
        try
        {
            raw = File.ReadAllLines(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return lines;
        }
        var pending = "";
        foreach (var each in raw)
        {
            var comment = each.IndexOf('#', StringComparison.Ordinal);
            var text = comment < 0 ? each : each[..comment];
            if (text.EndsWith('\\'))
            {
                pending += text[..^1] + " ";
                continue;
            }
            text = (pending + text).Trim();
            pending = "";
            if (text.Length > 0) lines.Add(text);
        }
        if (pending.Trim().Length > 0) lines.Add(pending.Trim());
        return lines;
    }
}
