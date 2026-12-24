using System.Text;

namespace Cis.Graphics.Svg;

/// <summary>CSS's own properties (<c>--name</c>) and where values take them in (<c>var(--name, other)</c>).</summary>
internal static class SvgVariables
{
    /// <summary>A value that takes in more than this, or gets longer, is no value: variables of variables could go on for ever.</summary>
    private const int MaxTaken = 100;
    private const int MaxLength = 4096;

    /// <summary>The value with what its variables are in their place; null if one isn't there and has nothing given for it.</summary>
    public static string? Substitute(string value, Dictionary<string, string>? variables)
    {
        if (!value.Contains("var(", StringComparison.Ordinal)) return value;
        var text = new StringBuilder();
        var taken = 0;
        return Append(value) ? text.ToString() : null;

        bool Append(ReadOnlySpan<char> rest)
        {
            while (true)
            {
                var at = rest.IndexOf("var(");
                if (at < 0) break;
                text.Append(rest[..at]);
                rest = rest[(at + 4)..];
                var end = End(rest);
                if (end < 0 || ++taken > MaxTaken || text.Length > MaxLength) return false;
                var inside = rest[..end];
                rest = rest[(end + 1)..];
                var comma = inside.IndexOf(',');
                var name = (comma < 0 ? inside : inside[..comma]).Trim();
                if (variables is not null && variables.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out var known))
                {
                    if (!Append(known)) return false;
                }
                else if (comma < 0 || !Append(inside[(comma + 1)..].Trim()))
                {
                    return false;
                }
            }
            text.Append(rest);
            return text.Length <= MaxLength;
        }
    }

    /// <summary>Adds those an element declares to the ones around it, each with what its own variables are there.</summary>
    public static void Declare(ref Dictionary<string, string>? variables, List<(string Name, string Value, bool Important)> declarations)
    {
        Dictionary<string, string>? all = null;
        foreach (var (name, value, _) in declarations)
        {
            if (!name.StartsWith("--", StringComparison.Ordinal)) continue;
            all ??= variables is null ? [] : new(variables);
            all[name] = value;
        }
        if (all is null) return;
        foreach (var (name, _, _) in declarations)
        {
            if (!all.TryGetValue(name, out var value)) continue;
            if (Substitute(value, all) is { } known) all[name] = known;
            else all.Remove(name);
        }
        variables = all;
    }

    /// <summary>Where the bracket that was opened before <paramref name="text"/> closes.</summary>
    private static int End(ReadOnlySpan<char> text)
    {
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')' && depth-- == 0) return i;
        }
        return -1;
    }
}
