using System.Globalization;
using System.Text.Json;

namespace Cis.Todo;

/// <summary>
/// Keeps a store in a JSON file: read once at start, written whole after changes (<see cref="Cis.Storage.AutoSave"/>,
/// all or nothing, so a crash mid-write leaves the last complete one).
/// </summary>
/// <remarks>
/// Written and read by hand with the JSON writer and document (no reflection, so trimming and NativeAOT keep it).
/// Unknown fields are skipped and missing ones take their defaults, so older and newer files still open.
/// </remarks>
public sealed class TodoStorage(string path)
{
    private const int Version = 1;

    public string Path { get; } = path;

    /// <summary>Where the app keeps its data: <c>~/Library/Application Support/Cis Todo/todos.json</c> on macOS.</summary>
    public static TodoStorage Default()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        return new TodoStorage(System.IO.Path.Combine(folder, "Cis Todo", "todos.json"));
    }

    /// <summary>Whether there is a file to read.</summary>
    public bool Exists => File.Exists(Path);

    /// <summary>Fills <paramref name="store"/> (which must be empty) from the file.</summary>
    /// <exception cref="InvalidDataException">The file isn't a todo file this app can read.</exception>
    public void Load(TodoStore store)
    {
        using var document = ReadDocument();
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"{Path} doesn't hold a todo file.");
        var lists = new List<ReminderList>();
        var byId = new Dictionary<int, ReminderList>();
        foreach (var item in Array(root, "lists"))
        {
            Entry(item, "list");
            var list = new ReminderList(Int(item, "id"), String(item, "name"), Enum(item, "color", ListColor.Blue));
            list.ShowCompleted.Value = Bool(item, "showCompleted");
            if (!byId.TryAdd(list.Id, list)) throw new InvalidDataException($"{Path} has two lists with the id {list.Id}.");
            lists.Add(list);
        }
        var reminders = new List<Reminder>();
        var ids = new HashSet<int>(byId.Keys);
        foreach (var item in Array(root, "reminders"))
        {
            Entry(item, "reminder");
            var id = Int(item, "id");
            // A reminder of a list that is gone (an edit by hand) is dropped rather than shown nowhere.
            if (!byId.TryGetValue(Int(item, "list"), out var list)) continue;
            if (!ids.Add(id)) throw new InvalidDataException($"{Path} has two items with the id {id}.");
            var reminder = new Reminder(id, list, String(item, "title"), Time(item, "created") ?? store.Now);
            reminder.Notes.Value = String(item, "notes");
            reminder.Due.Value = Date(item, "due");
            reminder.Flagged.Value = Bool(item, "flagged");
            reminder.Priority.Value = Enum(item, "priority", Priority.None);
            reminder.Completed.Value = Time(item, "completed");
            reminders.Add(reminder);
        }
        Reactive.Reactive.Batch(() =>
        {
            store.Lists.Reset(lists);
            store.Reminders.Reset(reminders);
            // Past every id in the file, whatever it says.
            store.NextId = Math.Max(Number(root, "nextId") ?? 1, ids.Count == 0 ? 1 : ids.Max() + 1);
            store.LastExport.Value = Export(root);
        });
    }

    private JsonDocument ReadDocument()
    {
        try
        {
            return JsonDocument.Parse(File.ReadAllBytes(Path));
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{Path} isn't valid JSON: {e.Message}", e);
        }
    }

    /// <summary>The store as the file holds it. Reads every signal, so an effect calling it reruns on any change.</summary>
    /// <param name="store">The store.</param>
    /// <param name="withLastExport">
    /// Whether to keep where the reminders were last exported (<see cref="TodoStore.LastExport"/>): this run's data
    /// file does, an export of the reminders doesn't (a bookmark of where they went is no part of them).
    /// </param>
    public static byte[] Serialize(TodoStore store, bool withLastExport = true)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("version", Version);
            json.WriteNumber("nextId", store.NextId);
            json.WriteStartArray("lists");
            foreach (var list in store.Lists)
            {
                json.WriteStartObject();
                json.WriteNumber("id", list.Id);
                json.WriteString("name", list.Name.Value);
                json.WriteString("color", list.Color.Value.ToString());
                json.WriteBoolean("showCompleted", list.ShowCompleted.Value);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("reminders");
            foreach (var reminder in store.Reminders)
            {
                json.WriteStartObject();
                json.WriteNumber("id", reminder.Id);
                json.WriteNumber("list", reminder.List.Id);
                json.WriteString("title", reminder.Title.Value);
                if (reminder.Notes.Value.Length > 0) json.WriteString("notes", reminder.Notes.Value);
                if (reminder.Due.Value is { } due) json.WriteString("due", due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                if (reminder.Flagged.Value) json.WriteBoolean("flagged", true);
                if (reminder.Priority.Value != Priority.None) json.WriteString("priority", reminder.Priority.Value.ToString());
                json.WriteString("created", reminder.Created);
                if (reminder.Completed.Value is { } completed) json.WriteString("completed", completed);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            if (withLastExport && store.LastExport.Value is { } export)
            {
                json.WriteStartObject("lastExport");
                json.WriteString("name", export.Name);
                json.WriteBase64String("bookmark", export.Bookmark);
                json.WriteEndObject();
            }
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    // ---- Reading fields ---------------------------------------------------------------------------------------------
    // Every reader checks the kind of value before reading it (the document's Try methods throw on the wrong kind), so
    // a field of the wrong kind reads as missing, and only what can't be done without (an entry's id) is refused.

    private static JsonElement.ArrayEnumerator Array(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : s_emptyArray.RootElement.EnumerateArray();

    // What a missing or malformed array reads as.
    private static readonly JsonDocument s_emptyArray = JsonDocument.Parse("[]");

    private void Entry(JsonElement item, string what)
    {
        if (item.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"{Path} has a {what} that isn't an object.");
    }

    private static int? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

    private static int Int(JsonElement element, string name) =>
        Number(element, name) ?? throw new InvalidDataException($"An entry has no whole number \"{name}\".");

    // A last export without a name or a readable bookmark is forgotten: Export Again only needs one when there is one.
    private static ExportTarget? Export(JsonElement root) =>
        root.TryGetProperty("lastExport", out var export) && export.ValueKind == JsonValueKind.Object
            && String(export, "name") is { Length: > 0 } name
            && export.TryGetProperty("bookmark", out var bookmark) && bookmark.ValueKind == JsonValueKind.String
            && bookmark.TryGetBytesFromBase64(out var bytes) && bytes.Length > 0
            ? new ExportTarget(name, bytes)
            : null;

    private static string String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static T Enum<T>(JsonElement element, string name, T fallback)
        where T : struct, Enum =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
        System.Enum.TryParse<T>(value.GetString(), ignoreCase: false, out var parsed) && System.Enum.IsDefined(parsed)
            ? parsed
            : fallback;

    private static DateOnly? Date(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
        DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    private static DateTimeOffset? Time(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var time)
            ? time
            : null;
}
