using Cis.Desktop;
using Cis.Todo;

// With --sample, the app opens on sample data kept in memory only; otherwise on the user's own, read from and written
// to its file.
var store = TodoStore.FromClock();
TodoStorage? storage = null;
if (args.Contains("--sample"))
{
    SampleData.Fill(store);
}
else
{
    storage = TodoStorage.Default();
    if (storage.Exists)
    {
        try
        {
            storage.Load(store);
        }
        catch (InvalidDataException e)
        {
            // Never written over: the file is set aside for the user to look at, and the app starts afresh.
            var aside = storage.Path + ".unreadable";
            File.Move(storage.Path, aside, overwrite: true);
            Console.Error.WriteLine($"{e.Message} It was moved to {aside}.");
            store = TodoStore.FromClock();
        }
    }
    if (store.Lists.Peek().Count == 0) store.AddList("Reminders");
}
// Automation is allowed: CIS_AUTOMATION=<socket> lets tools/Cis.Automate (or an agent) drive the window.
DesktopApp.Run(new TodoApp(store, storage, followClock: true), new DesktopOptions { AllowAutomation = true });
