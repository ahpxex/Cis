using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Cis.UI.Automation;

/// <summary>
/// Commands for <see cref="AutomationServer"/> written as words, the way a shell is written: a command's name, then
/// <c>NAME=VALUE</c> arguments. A script is one command a line; <c>tools/Cis.Automate</c> runs scripts and single
/// commands from the command line, and tests run the samples' walk scripts with it on the headless platform.
/// </summary>
/// <remarks>
/// <para>
/// Words are split as a shell splits them: spaces separate, <c>"…"</c> (with <c>\</c> escapes) and <c>'…'</c> keep
/// spaces in, <c>#</c> outside quotes starts a comment, and <c>${NAME}</c> outside <c>'…'</c> is a variable, so a
/// script can write its screenshots where it is told.
/// </para>
/// <para>
/// An argument whose name has dots sets a field of an object: <c>from.label=Books to.x=40</c>. Arguments the
/// commands read as numbers (<c>x</c>, <c>y</c>, <c>dx</c>, <c>dy</c>, <c>width</c>, <c>height</c>, <c>count</c>,
/// <c>steps</c>, <c>timeout</c>, <c>settle</c>, <c>element</c>, <c>windowId</c>, <c>depth</c>, <c>level</c>, <c>pad</c>, <c>zoom</c>) or as true and false (<c>gone</c>, <c>checked</c>, <c>selected</c>, <c>expanded</c>, <c>clear</c>, <c>on</c>, <c>overlay</c>, <c>cancel</c>, <c>reveal</c>) are sent as such;
/// <c>window</c> is a number if it is one (an index) and a title otherwise; everything else is text.
/// </para>
/// </remarks>
public static class AutomationScript
{
    /// <summary>
    /// The commands of a script, with the line each is on; blank and comment lines are left out.
    /// </summary>
    /// <param name="variables">The value of <c>${NAME}</c>, or null if there is no such variable (which fails).</param>
    /// <exception cref="FormatException">A line isn't well formed; the message says which.</exception>
    public static IReadOnlyList<AutomationStep> Parse(string script, Func<string, string?> variables)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(variables);
        var steps = new List<AutomationStep>();
        var number = 0;
        foreach (var line in script.Split('\n'))
        {
            number++;
            List<string> words;
            try
            {
                words = Words(line.TrimEnd('\r'), variables);
            }
            catch (FormatException ex)
            {
                throw new FormatException($"line {number}: {ex.Message}", ex);
            }
            if (words.Count == 0) continue;
            try
            {
                steps.Add(new AutomationStep(number, words, Request(words)));
            }
            catch (FormatException ex)
            {
                throw new FormatException($"line {number}: {ex.Message}", ex);
            }
        }
        return steps;
    }

    /// <summary>The words of one line.</summary>
    /// <exception cref="FormatException">A quote isn't closed, or a variable is unknown.</exception>
    public static List<string> Words(string line, Func<string, string?> variables)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(variables);
        var words = new List<string>();
        var word = new StringBuilder();
        var inWord = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '#' && !inWord) break;
            if (char.IsWhiteSpace(c))
            {
                if (inWord) words.Add(word.ToString());
                word.Clear();
                inWord = false;
                continue;
            }
            inWord = true;
            if (c == '\'')
            {
                var end = line.IndexOf('\'', i + 1);
                if (end < 0) throw new FormatException($"' isn't closed: {line}");
                word.Append(line, i + 1, end - i - 1);
                i = end;
            }
            else if (c == '"')
            {
                for (i++; ; i++)
                {
                    if (i >= line.Length) throw new FormatException($"\" isn't closed: {line}");
                    if (line[i] == '"') break;
                    if (line[i] == '\\' && i + 1 < line.Length) word.Append(line[++i]);
                    else if (line[i] != '$' || !Variable(line, ref i, word, variables)) word.Append(line[i]);
                }
            }
            else if (c != '$' || !Variable(line, ref i, word, variables))
            {
                word.Append(c);
            }
        }
        if (inWord) words.Add(word.ToString());
        return words;
    }

    /// <summary>
    /// The request for a command and its arguments: a JSON object on one line, without the line break, with no
    /// <c>"id"</c> (the client adds one).
    /// </summary>
    /// <exception cref="FormatException">An argument isn't <c>NAME=VALUE</c>, or its value isn't of its kind.</exception>
    public static string Request(IReadOnlyList<string> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        if (words.Count == 0) throw new FormatException("A command has a name.");
        var fields = new SortedDictionary<string, object>(StringComparer.Ordinal);
        for (var w = 1; w < words.Count; w++)
        {
            var word = words[w];
            var equals = word.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0) throw new FormatException($"'{word}' isn't NAME=VALUE.");
            var path = word[..equals].Split('.');
            var target = fields;
            for (var i = 0; i < path.Length - 1; i++)
            {
                if (!target.TryGetValue(path[i], out var inner)) target[path[i]] = inner = new SortedDictionary<string, object>(StringComparer.Ordinal);
                target = inner as SortedDictionary<string, object> ?? throw new FormatException($"'{path[i]}' is given a value and fields.");
            }
            if (target.ContainsKey(path[^1])) throw new FormatException($"'{word[..equals]}' is given twice.");
            target[path[^1]] = Value(path[^1], word[(equals + 1)..]);
        }
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("command", words[0]);
            Write(json, fields);
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Write(Utf8JsonWriter json, SortedDictionary<string, object> fields)
    {
        foreach (var (name, value) in fields)
        {
            switch (value)
            {
                case double number:
                    json.WriteNumber(name, number);
                    break;
                case bool flag:
                    json.WriteBoolean(name, flag);
                    break;
                case SortedDictionary<string, object> inner:
                    json.WriteStartObject(name);
                    Write(json, inner);
                    json.WriteEndObject();
                    break;
                default:
                    json.WriteString(name, (string)value);
                    break;
            }
        }
    }

    private static object Value(string name, string value)
    {
        switch (name)
        {
            case "x" or "y" or "dx" or "dy" or "width" or "height" or "count" or "steps" or "timeout" or "settle" or "element" or "windowId" or "depth" or "level" or "pad" or "zoom":
                return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    ? number
                    : throw new FormatException($"{name} is a number, not '{value}'.");
            case "window":
                // A window is an index, or else a title.
                return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? (double)index : value;
            case "gone" or "checked" or "selected" or "expanded" or "clear" or "on" or "overlay" or "cancel" or "reveal":
                return value switch
                {
                    "true" => true,
                    "false" => false,
                    _ => throw new FormatException($"{name} is true or false, not '{value}'."),
                };
            default:
                return value;
        }
    }

    // ${NAME} at line[i]: appends the variable's value and leaves i on the '}'; false if it isn't ${NAME}.
    private static bool Variable(string line, ref int i, StringBuilder word, Func<string, string?> variables)
    {
        if (i + 1 >= line.Length || line[i + 1] != '{') return false;
        var end = line.IndexOf('}', i + 2);
        if (end < 0) throw new FormatException($"${{ isn't closed: {line}");
        var name = line[(i + 2)..end];
        word.Append(variables(name) ?? throw new FormatException($"there is no variable {name} for ${{{name}}}."));
        i = end;
        return true;
    }
}

/// <summary>One command of a script: the line it is on, its words, and the request they make.</summary>
public sealed class AutomationStep
{
    internal AutomationStep(int line, IReadOnlyList<string> words, string request)
    {
        Line = line;
        Words = words;
        Request = request;
    }

    /// <summary>The line it is on, from 1.</summary>
    public int Line { get; }

    public IReadOnlyList<string> Words { get; }

    /// <summary>The request, as <see cref="AutomationScript.Request"/> makes it.</summary>
    public string Request { get; }

    public override string ToString() => string.Join(' ', Words);
}
