using System.Diagnostics;
using Cis.Testing;

namespace Cis.Todo.Tests;

/// <summary>
/// Tests that time work, and so must not run alongside others: the collection keeps this assembly's other tests off,
/// and the <c>Category=Timed</c> trait lets a run keep other test assemblies off too.
/// </summary>
[CollectionDefinition(nameof(Timed), DisableParallelization = true)]
public sealed class Timed;

/// <summary>The app over many reminders: what the user does with one takes no longer than a frame.</summary>
[Collection(nameof(Timed))]
[Trait("Category", "Timed")]
public sealed class BudgetTests(ITestOutputHelper output) : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-todo-budget-");

    private const int Reminders = 5000;

    /// <summary>
    /// Ticking one reminder off among five thousand, and the frame that shows it (the row going, the counts in the
    /// sidebar and the list's heading changing), on the list the user is looking at; and, half a second on, saving them
    /// (serializing all of them on the UI thread; the write is off it). Once the reactive graph matched a computation's
    /// reads by position, rather than looking each one up, the model alone went from 1.8 s to 2.3 ms; the old saver
    /// serialized everything at every change. The Dock icon counts today's reminders and the notifications follow
    /// them throughout, as in the app, and once changes have settled for <see cref="TodoAlerts.Settle"/> the
    /// notifications they touched are posted, saving with them: that is timed too.
    /// </summary>
    [Fact]
    public void Ticking_one_of_five_thousand_reminders_and_saving_them_each_take_less_than_a_frame()
    {
        var store = TodoHarness.NewStore();
        var lists = Enumerable.Range(0, 5).Select(i => store.AddList($"List {i}")).ToArray();
        for (var i = 0; i < Reminders; i++)
        {
            var reminder = store.AddReminder(lists[i % lists.Length], $"Reminder {i}");
            reminder.Due.Value = TodoHarness.Today.AddDays(i % 30);
            reminder.Flagged.Value = i % 7 == 0;
        }
        var storage = new TodoStorage(Path.Combine(_folder.FullName, "todos.json"));
        using var ui = new TodoHarness(store, storage: storage, checkFrames: false, alerts: true);
        ui.ShowList("List 0");
        var shown = store.Reminders.Peek().Where(r => r.List == lists[0]).ToArray();

        // Ticked and unticked in turn, each followed by the frames it asks for; warm before it is timed.
        var next = 0;
        double Tick()
        {
            var reminder = shown[next++ % 40];
            var stopwatch = Stopwatch.StartNew();
            store.SetDone(reminder, reminder.Completed.Peek() is null);
            ui.Frames();
            return stopwatch.Elapsed.TotalMilliseconds;
        }
        for (var i = 0; i < 80; i++) Tick();
        var times = Enumerable.Range(0, 40).Select(_ => Tick()).Order().ToArray();
        var median = times[times.Length / 2];
        output.WriteLine($"Ticking one of {Reminders} reminders and showing it: median {median:F2} ms, fastest {times[0]:F2} ms, slowest {times[^1]:F2} ms");

        // The clock moved on to when the save is due: what runs then on the UI thread, with the frames it asks for.
        double Save()
        {
            Tick();
            var stopwatch = Stopwatch.StartNew();
            ui.Platform.AdvanceTime(TodoApp.SaveDelay);
            ui.Frames();
            return stopwatch.Elapsed.TotalMilliseconds;
        }
        for (var i = 0; i < 10; i++) Save();
        var saves = Enumerable.Range(0, 20).Select(_ => Save()).Order().ToArray();
        var saveMedian = saves[saves.Length / 2];
        output.WriteLine($"Saving {Reminders} reminders on the UI thread: median {saveMedian:F2} ms, fastest {saves[0]:F2} ms, slowest {saves[^1]:F2} ms");

        // The clock moved on to when the notifications settle (the save falling due on the way).
        double Settle()
        {
            Tick();
            var stopwatch = Stopwatch.StartNew();
            ui.Platform.AdvanceTime(TodoAlerts.Settle);
            ui.Frames();
            return stopwatch.Elapsed.TotalMilliseconds;
        }
        var posts = ui.Platform.Notifications!.PostCount;
        for (var i = 0; i < 10; i++) Settle();
        Assert.True(ui.Platform.Notifications!.PostCount > posts, "Ticking reminders off and on never posted their notifications again.");
        var settles = Enumerable.Range(0, 20).Select(_ => Settle()).Order().ToArray();
        var settleMedian = settles[settles.Length / 2];
        output.WriteLine($"Saving and settling the notifications of {Reminders} reminders: median {settleMedian:F2} ms, fastest {settles[0]:F2} ms, slowest {settles[^1]:F2} ms");
        Assert.True(SpinWait.SpinUntil(() => storage.Exists, Platform.Headless.HeadlessPlatform.DefaultWait), "The reminders were never written.");

        Allocations.SkipUnlessOptimized();
        Assert.True(median < 16, $"Ticking one of {Reminders} reminders and showing it took {median:F2} ms (median), more than a frame at 60 Hz.");
        Assert.True(saveMedian < 16, $"Saving {Reminders} reminders took {saveMedian:F2} ms (median) on the UI thread, more than a frame at 60 Hz.");
        Assert.True(settleMedian < 16, $"Saving and settling the notifications of {Reminders} reminders took {settleMedian:F2} ms (median) on the UI thread, more than a frame at 60 Hz.");
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
