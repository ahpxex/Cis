using Cis.Testing;

namespace Cis.Todo.Tests;

/// <summary>Scrolling a long view of reminders, with the pointer over it: once warm, a frame allocates nothing.</summary>
public class ScrollTests
{
    [Fact]
    public void Scrolling_the_reminders_allocates_nothing_once_warm()
    {
        var store = TodoHarness.Sample();
        // Enough to scroll well past a screen, with flags, priorities, notes and days on many of them.
        var list = store.Lists.Value[0];
        for (var i = 0; i < 40; i++)
        {
            var reminder = store.AddReminder(list, $"Reminder {i}");
            reminder.Due.Value = TodoHarness.Today.AddDays(i % 9);
            reminder.Flagged.Value = i % 3 == 0;
            reminder.Priority.Value = (Priority)(i % 4);
            if (i % 5 == 0) reminder.Notes.Value = "A note under it.";
        }
        using var ui = new TodoHarness(store, checkFrames: false);
        // Scheduled: headings for each day and a row for every dated reminder; the pointer rests over the list.
        ui.Click(190, 92);
        ui.Move(600, 400);

        // Down a long way and back, by trackpad-sized steps, the rows under the pointer changing as they pass.
        void Scroll(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                ui.Scroll(600, 400, i % 60 < 30 ? 23 : -23);
                ui.Frame();
            }
        }
        Scroll(240);

        Allocations.SkipUnlessOptimized();
        var frames = ui.View.FrameCount;
        Assert.Equal(0, Allocations.Measure(() => Scroll(120)));
        Assert.True(ui.View.FrameCount >= frames + 120);
    }
}
