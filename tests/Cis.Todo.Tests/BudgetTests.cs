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
public class BudgetTests(ITestOutputHelper output)
{
    private const int Reminders = 5000;

    /// <summary>
    /// Ticking one reminder off among five thousand, and the frame that shows it (the row going, the counts in the
    /// sidebar and the list's heading changing), on the list the user is looking at: once the reactive graph matched a
    /// computation's reads by position, rather than looking each one up, the model alone went from 1.8 s to 2.3 ms.
    /// </summary>
    [Fact]
    public void Ticking_one_of_five_thousand_reminders_takes_less_than_a_frame()
    {
        var store = TodoHarness.NewStore();
        var lists = Enumerable.Range(0, 5).Select(i => store.AddList($"List {i}")).ToArray();
        for (var i = 0; i < Reminders; i++)
        {
            var reminder = store.AddReminder(lists[i % lists.Length], $"Reminder {i}");
            reminder.Due.Value = TodoHarness.Today.AddDays(i % 30);
            reminder.Flagged.Value = i % 7 == 0;
        }
        using var ui = new TodoHarness(store, checkFrames: false);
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

        Allocations.SkipUnlessOptimized();
        Assert.True(median < 16, $"Ticking one of {Reminders} reminders and showing it took {median:F2} ms (median), more than a frame at 60 Hz.");
    }
}
