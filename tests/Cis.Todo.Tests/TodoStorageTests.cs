using System.Text;

namespace Cis.Todo.Tests;

/// <summary>The file the app keeps its data in: what goes in comes back out, and files from elsewhere still open.</summary>
public sealed class TodoStorageTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"cis-todo-{Guid.NewGuid():N}");

    private TodoStorage Storage => new(Path.Combine(_folder, "todos.json"));

    [Fact]
    public void Everything_written_reads_back_the_same()
    {
        var store = TodoHarness.Sample();
        var groceries = store.Lists.Value[1];
        groceries.ShowCompleted.Value = true;
        groceries.Color.Value = ListColor.Yellow;
        var storage = Storage;
        Assert.False(storage.Exists);
        storage.Write(TodoStorage.Serialize(store));
        Assert.True(storage.Exists);
        // Nothing is left beside the file.
        Assert.Equal([storage.Path], Directory.GetFiles(_folder));

        var loaded = TodoHarness.NewStore();
        storage.Load(loaded);
        Assert.Equal(TodoStorage.Serialize(store), TodoStorage.Serialize(loaded));
        Assert.Equal(store.NextId, loaded.NextId);
        var passport = loaded.Reminders.Value.Single(r => r.Title.Value == "Renew passport");
        Assert.Equal(Priority.High, passport.Priority.Value);
        Assert.Equal(TodoHarness.Today.AddDays(-2), passport.Due.Value);
        Assert.StartsWith("Photos", passport.Notes.Value, StringComparison.Ordinal);
        Assert.Same(loaded.Lists.Value[0], passport.List);
        Assert.True(loaded.Lists.Value[1].ShowCompleted.Value);
        Assert.Equal(ListColor.Yellow, loaded.Lists.Value[1].Color.Value);
        Assert.Equal(store.CountDone(), loaded.CountDone());
    }

    [Fact]
    public void Unknown_fields_are_skipped_and_missing_ones_take_their_defaults()
    {
        var loaded = Load("""
            {
              "version": 7,
              "theme": "dark",
              "lists": [ { "id": 4, "name": "Old", "color": "Turquoise", "icon": "star" } ],
              "reminders": [
                { "id": 9, "list": 4, "title": "Kept", "priority": "Urgent", "due": "tomorrow", "tags": ["x"] },
                { "id": 10, "list": 77, "title": "Of a list that is gone" }
              ]
            }
            """);
        var list = Assert.Single(loaded.Lists.Value);
        Assert.Equal(ListColor.Blue, list.Color.Value);
        var reminder = Assert.Single(loaded.Reminders.Value);
        Assert.Equal("Kept", reminder.Title.Value);
        Assert.Equal(Priority.None, reminder.Priority.Value);
        Assert.Null(reminder.Due.Value);
        // New ids go past every id in the file, though it named no next one.
        Assert.Equal(10, loaded.NextId);
        Assert.NotEqual(9, loaded.AddReminder(list).Id);
    }

    [Fact]
    public void Fields_of_the_wrong_kind_read_as_missing()
    {
        var loaded = Load("""
            {
              "nextId": "9",
              "lists": [ { "id": 1, "name": 5, "showCompleted": "yes" } ],
              "reminders": [ { "id": 2, "list": 1, "title": ["x"], "created": 5, "completed": true, "due": 20261209 } ]
            }
            """);
        var reminder = Assert.Single(loaded.Reminders.Value);
        Assert.Equal("", reminder.Title.Value);
        Assert.Null(reminder.Completed.Value);
        Assert.Null(reminder.Due.Value);
        Assert.Equal("", loaded.Lists.Value[0].Name.Value);
        Assert.Equal(3, loaded.NextId);
        Assert.Empty(Load("""{ "lists": 5, "reminders": {} }""").Lists.Value);
    }

    [Fact]
    public void The_app_keeps_its_file_in_application_support()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.Combine(home, "Library", "Application Support", "Cis Todo", "todos.json"), TodoStorage.Default().Path);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("""{ "lists": [ { "name": "No id" } ] }""")]
    [InlineData("""{ "lists": [ { "id": 1 }, { "id": 1 } ] }""")]
    [InlineData("""{ "lists": [ { "id": 1 } ], "reminders": [ { "id": 1, "list": 1 } ] }""")]
    [InlineData("""{ "lists": [ { "id": "x" } ] }""")]
    [InlineData("""{ "lists": [ 1 ] }""")]
    [InlineData("""{ "lists": [ { "id": 1 } ], "reminders": [ "milk" ] }""")]
    public void A_file_it_cannot_make_sense_of_is_refused(string json) =>
        Assert.Throws<InvalidDataException>(() => Load(json));

    [Fact]
    public void The_saver_writes_a_moment_after_the_last_change_and_at_once_when_done()
    {
        var store = TodoHarness.Sample();
        var storage = Storage;
        var clock = new ManualSchedule();
        var saver = new Saver(store, storage, TimeSpan.FromSeconds(0.5), clock.Schedule);
        // What was there to start with isn't written back.
        Assert.False(saver.HasPending);
        Assert.Equal(0, clock.Waiting);

        var milk = store.Reminders.Value.Single(r => r.Title.Value == "Oat milk");
        milk.Title.Value = "Oat milk (2)";
        milk.Title.Value = "Oat milk (3)";
        // Each change puts the write off again: one is waiting.
        Assert.Equal(1, clock.Waiting);
        Assert.Equal(TimeSpan.FromSeconds(0.5), clock.LastDelay);
        Assert.False(storage.Exists);
        clock.RunDue();
        Assert.True(storage.Exists);
        Assert.Contains("Oat milk (3)", File.ReadAllText(storage.Path), StringComparison.Ordinal);

        store.AddList("Later");
        Assert.True(saver.HasPending);
        saver.Dispose();
        Assert.False(saver.HasPending);
        Assert.Equal(0, clock.Waiting);
        Assert.Contains("Later", File.ReadAllText(storage.Path), StringComparison.Ordinal);
        // Gone, it no longer watches.
        store.AddList("Unsaved");
        Assert.Equal(0, clock.Waiting);
    }

    [Fact]
    public void A_write_that_fails_waits_for_the_next_one()
    {
        var store = TodoHarness.Sample();
        // A file where the folder should be: the write can't make it.
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "blocked"), "");
        var storage = new TodoStorage(Path.Combine(_folder, "blocked", "todos.json"));
        var clock = new ManualSchedule();
        using var saver = new Saver(store, storage, TimeSpan.Zero, clock.Schedule);
        store.AddList("New");
        clock.RunDue();
        Assert.True(saver.HasPending);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private TodoStore Load(string json)
    {
        Directory.CreateDirectory(_folder);
        var storage = Storage;
        File.WriteAllBytes(storage.Path, Encoding.UTF8.GetBytes(json));
        var store = TodoHarness.NewStore();
        storage.Load(store);
        return store;
    }
}

/// <summary>A schedule that runs nothing until told: what is waiting runs on <see cref="RunDue"/>.</summary>
internal sealed class ManualSchedule
{
    private readonly List<Entry> _entries = new();

    public int Waiting => _entries.Count(entry => !entry.Cancelled);

    /// <summary>The delay last asked for.</summary>
    public TimeSpan LastDelay { get; private set; }

    public IDisposable Schedule(TimeSpan delay, Action action)
    {
        LastDelay = delay;
        var entry = new Entry(action);
        _entries.Add(entry);
        return entry;
    }

    public void RunDue()
    {
        var due = _entries.ToList();
        _entries.Clear();
        foreach (var entry in due.Where(entry => !entry.Cancelled))
        {
            entry.Cancelled = true;
            entry.Action();
        }
    }

    private sealed class Entry(Action action) : IDisposable
    {
        public Action Action { get; } = action;

        public bool Cancelled { get; set; }

        public void Dispose() => Cancelled = true;
    }
}
