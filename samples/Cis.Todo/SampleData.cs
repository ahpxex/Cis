namespace Cis.Todo;

/// <summary>Lists and reminders to show the app with: what a few weeks of use might leave, dated around today.</summary>
public static class SampleData
{
    public static void Fill(TodoStore store)
    {
        var today = store.Today.Peek();
        var reminders = store.AddList("Reminders", ListColor.Blue);
        var groceries = store.AddList("Groceries", ListColor.Green);
        var work = store.AddList("Work", ListColor.Orange);
        var home = store.AddList("Home", ListColor.Purple);

        Add(reminders, "Call the dentist about the cleaning", due: today, flagged: true);
        Add(reminders, "Renew passport", due: today.AddDays(-2), priority: Priority.High,
            notes: "Photos are in the top drawer; the form wants the old passport too.");
        Add(reminders, "Pay the electricity bill", due: today.AddDays(3));
        Add(reminders, "Book a table for Friday", due: today.AddDays(1));
        Add(reminders, "Back up the laptop", done: true);

        Add(groceries, "Oat milk");
        Add(groceries, "Eggs");
        Add(groceries, "Sourdough loaf");
        Add(groceries, "Lemons", notes: "Three, for the tart.");
        Add(groceries, "Olive oil", done: true);
        Add(groceries, "Coffee beans", done: true);

        Add(work, "Review the layout pull request", due: today, priority: Priority.Medium, flagged: true);
        Add(work, "Write the release notes", due: today.AddDays(2), notes: "Cover the new check box styles and hover events.");
        Add(work, "Plan next sprint", due: ReminderRow.NextMonday(today));
        Add(work, "Reply to the design feedback", due: today.AddDays(-1));
        Add(work, "Update the roadmap", done: true);

        Add(home, "Fix the squeaky door", priority: Priority.Low);
        Add(home, "Water the plants", due: today);
        Add(home, "Return the library books", due: today.AddDays(6), flagged: true);

        void Add(ReminderList list, string title, DateOnly? due = null, bool flagged = false, Priority priority = Priority.None,
            string notes = "", bool done = false)
        {
            var reminder = store.AddReminder(list, title);
            reminder.Due.Value = due;
            reminder.Flagged.Value = flagged;
            reminder.Priority.Value = priority;
            reminder.Notes.Value = notes;
            if (done) store.SetDone(reminder, true);
        }
    }
}
