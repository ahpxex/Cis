using System.Globalization;
using System.Text;

namespace Cis.Todo;

/// <summary>
/// What a link of the app's scheme (<see cref="Scheme"/>) asks, as another app or a web page opens it:
/// <list type="bullet">
/// <item><c>cis-todo://show/today</c> (or <c>scheduled</c>, <c>all</c>, <c>flagged</c>, <c>completed</c>) shows that smart list;</item>
/// <item><c>cis-todo://show/list?name=Groceries</c> shows the user's list of that name;</item>
/// <item><c>cis-todo://new?title=Milk&amp;list=Groceries&amp;due=2026-12-24&amp;notes=…&amp;flagged=true</c> offers to add
/// that reminder (the app asks the user first: anyone can write a link).</item>
/// </list>
/// A link is read as untrusted: one that isn't of these forms reads as nothing, a parameter of the wrong kind as
/// missing, and the texts are cut to <see cref="MaxTitleLength"/> and <see cref="MaxNotesLength"/>, without control
/// characters in the title.
/// </summary>
public abstract record TodoLink
{
    /// <summary>The scheme the app declares (<c>CisUrlScheme</c> in its project).</summary>
    public const string Scheme = "cis-todo";

    public const int MaxTitleLength = 500, MaxNotesLength = 5000;

    /// <summary>Shows a smart list.</summary>
    public sealed record ShowSmart(SmartList List) : TodoLink;

    /// <summary>Shows the user's list named <paramref name="Name"/>, if there is one.</summary>
    public sealed record ShowList(string Name) : TodoLink;

    /// <summary>Offers to add <paramref name="Draft"/> to the list named <paramref name="ListName"/> (or where new ones go).</summary>
    public sealed record Add(ReminderDraft Draft, string? ListName) : TodoLink;

    private protected TodoLink()
    {
    }

    /// <summary>What <paramref name="url"/> asks; null for a link of another scheme or one that isn't of the forms above.</summary>
    public static TodoLink? Parse(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || url.Scheme != Scheme) return null;
        var query = Query(url.Query);
        var path = url.AbsolutePath.Trim('/');
        switch (url.Host)
        {
            case "show" when path == "list":
                return query.TryGetValue("name", out var name) && Line(name, MaxTitleLength) is { Length: > 0 } listName ? new ShowList(listName) : null;
            case "show":
                foreach (var smart in Enum.GetValues<SmartList>())
                {
                    if (string.Equals(path, smart.ToString(), StringComparison.OrdinalIgnoreCase)) return new ShowSmart(smart);
                }
                return null;
            case "new" when path.Length == 0:
                if (!query.TryGetValue("title", out var title) || Line(title, MaxTitleLength) is not { Length: > 0 } line) return null;
                var notes = query.TryGetValue("notes", out var text) ? Cut(text.Trim(), MaxNotesLength) : "";
                DateOnly? due = query.TryGetValue("due", out var day) &&
                    DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
                var flagged = query.TryGetValue("flagged", out var flag) && flag is "true" or "1";
                var list = query.TryGetValue("list", out var listText) && Line(listText, MaxTitleLength) is { Length: > 0 } named ? named : null;
                return new Add(new ReminderDraft(line, notes, due, flagged), list);
            default:
                return null;
        }
    }

    /// <summary>The query's parameters, unescaped (a '+' is a space, as forms write it); the first of a name repeated.</summary>
    private static Dictionary<string, string> Query(string query)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            var key = Unescape(equals < 0 ? pair : pair[..equals]);
            if (key.Length > 0) parameters.TryAdd(key, equals < 0 ? "" : Unescape(pair[(equals + 1)..]));
        }
        return parameters;

        static string Unescape(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));
    }

    /// <summary><paramref name="text"/> as one line: control characters (line breaks among them) as spaces, trimmed, cut to <paramref name="max"/>.</summary>
    private static string Line(string text, int max)
    {
        var line = new StringBuilder(text.Length);
        foreach (var c in text) line.Append(char.IsControl(c) ? ' ' : c);
        return Cut(line.ToString().Trim(), max);
    }

    /// <summary>At most <paramref name="max"/> characters of <paramref name="text"/>, not cutting a surrogate pair in two.</summary>
    private static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        var end = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return text[..end];
    }
}
