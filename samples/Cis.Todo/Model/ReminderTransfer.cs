using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Cis.Platform;

namespace Cis.Todo;

/// <summary>What a reminder is apart from where it is: what a copy or a drag carries, and makes a reminder of.</summary>
public sealed record ReminderDraft(string Title, string Notes = "", DateOnly? Due = null, bool Flagged = false, Priority Priority = Priority.None);

/// <summary>
/// Reminders as the clipboard and drags carry them: their titles as text (a line each) and as an HTML list, for any app,
/// and in full as the app's own kind (<see cref="DataType"/>), JSON with each one's title, notes, day, flag and
/// priority, for this app (another copy of it too). What comes in is read as untrusted: a field of the wrong kind
/// reads as missing, and at most <see cref="MaxReminders"/> are made.
/// </summary>
public static class ReminderTransfer
{
    /// <summary>The app's own kind of data: reminders in full.</summary>
    public const string DataType = "io.github.ahpxex.cis.todo.reminders";

    /// <summary>The most reminders one paste or drop makes.</summary>
    public const int MaxReminders = 1000;

    /// <summary>What the clipboard or a drag carries of <paramref name="reminders"/>.</summary>
    public static ClipboardContent Content(IReadOnlyList<Reminder> reminders)
    {
        ArgumentNullException.ThrowIfNull(reminders);
        if (reminders.Count == 0) throw new ArgumentException("There is no reminder to carry.", nameof(reminders));
        var text = new StringBuilder();
        var html = new StringBuilder("<ul>");
        foreach (var reminder in reminders)
        {
            var title = reminder.Title.Peek();
            if (text.Length > 0) text.Append('\n');
            text.Append(title);
            html.Append("<li>").Append(WebUtility.HtmlEncode(title)).Append("</li>");
        }
        html.Append("</ul>");
        return new ClipboardContent
        {
            Text = text.ToString(),
            Html = html.ToString(),
            Data = new Dictionary<string, byte[]> { [DataType] = Serialize(reminders) },
        };
    }

    private static byte[] Serialize(IReadOnlyList<Reminder> reminders)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartArray();
            foreach (var reminder in reminders)
            {
                json.WriteStartObject();
                json.WriteString("title", reminder.Title.Peek());
                if (reminder.Notes.Peek().Length > 0) json.WriteString("notes", reminder.Notes.Peek());
                if (reminder.Due.Peek() is { } due) json.WriteString("due", due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                if (reminder.Flagged.Peek()) json.WriteBoolean("flagged", true);
                if (reminder.Priority.Peek() != Priority.None) json.WriteString("priority", reminder.Priority.Peek().ToString());
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        return stream.ToArray();
    }

    /// <summary>The reminders in the app's own kind of data, those with a title; none where it can't be read.</summary>
    public static IReadOnlyList<ReminderDraft> Read(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 4 });
        }
        catch (JsonException)
        {
            return [];
        }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
            var drafts = new List<ReminderDraft>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                // A reminder with no title is one never meant: the app drops those as their title is left.
                if (item.ValueKind != JsonValueKind.Object || String(item, "title") is not { } title || string.IsNullOrWhiteSpace(title)) continue;
                drafts.Add(new ReminderDraft(title, String(item, "notes"), Date(item, "due"),
                    item.TryGetProperty("flagged", out var flagged) && flagged.ValueKind == JsonValueKind.True,
                    PriorityOf(String(item, "priority"))));
                if (drafts.Count == MaxReminders) break;
            }
            return drafts;
        }
    }

    /// <summary>Reminders titled by the lines of <paramref name="text"/> that hold more than spaces.</summary>
    public static IReadOnlyList<ReminderDraft> FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var drafts = new List<ReminderDraft>();
        foreach (var line in text.Split('\n'))
        {
            var title = line.Trim();
            if (title.Length == 0) continue;
            drafts.Add(new ReminderDraft(title));
            if (drafts.Count == MaxReminders) break;
        }
        return drafts;
    }

    /// <summary>What <paramref name="content"/> makes: the app's own kind where it is there, else the text's lines.</summary>
    public static IReadOnlyList<ReminderDraft> From(ClipboardContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Data.TryGetValue(DataType, out var data) && Read(data) is { Count: > 0 } drafts) return drafts;
        return content.Text is { } text ? FromText(text) : [];
    }

    /// <summary>The priority named <paramref name="name"/>; none for another word, or a number (which names none here).</summary>
    private static Priority PriorityOf(string name)
    {
        foreach (var priority in Enum.GetValues<Priority>())
        {
            if (priority.ToString() == name) return priority;
        }
        return Priority.None;
    }

    private static string String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static DateOnly? Date(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
        DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
}
