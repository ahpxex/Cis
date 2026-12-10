using Cis.UI.Testing;

namespace Cis.Todo.Tests;

public class WalkTests
{
    [Fact]
    public void The_walk_script_runs_through_the_automation_server_on_the_sample_data()
    {
        using var ui = new TodoHarness();
        var output = Directory.CreateTempSubdirectory("cis-todo-walk-").FullName;
        try
        {
            var replies = AutomationWalk.Run(ui.Platform, ui.App, Path.Combine(AppContext.BaseDirectory, "walk.cis-automate"),
                new Dictionary<string, string> { ["OUT"] = output });

            Assert.Equal("close", replies[^1].Step.Words[0]);
            ui.Platform.RunUntil(() => ui.View.IsClosed);
            Assert.Equal(5, Directory.GetFiles(output, "*.png").Length);
            // The walk's changes were made to the store, as a user's are.
            var reminders = ui.Store.Reminders.Peek();
            Assert.True(reminders.Single(r => r.Title.Peek() == "Water the plants").IsDone);
            Assert.Equal("Reminders", reminders.Single(r => r.Title.Peek() == "Buy milk").List.Name.Peek());
            Assert.DoesNotContain(reminders, r => r.IsBlank);
            Assert.DoesNotContain(ui.Store.Lists.Peek(), list => list.Name.Peek() == "Errands");
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }
}
