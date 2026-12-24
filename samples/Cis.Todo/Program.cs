using Cis.Desktop;
using Cis.Storage;
using Cis.Todo;
using Cis.UI;

// With --sample, the app opens on sample data kept in memory only; otherwise on the user's own, read from and written
// to its file, which --data <folder> keeps in that folder instead (a run that must not touch the user's, as an agent's).
// --update-feed <url> --update-key <key> give the app a feed to update itself from (TodoUpdates); without them it has none.
// A run Windows started to open a link of the app's scheme has the system's arguments, not the app's: the link can put
// options among them, so it reads none (the link itself comes to OnOpenUrls).
var arguments = DesktopApp.AppArguments(args);
var updateOptions = TodoUpdates.Read(arguments, out var updateError);
if (updateError is not null)
{
    Console.Error.WriteLine(updateError);
    return 2;
}
var store = TodoStore.FromClock();
TodoStorage? storage = null;
if (arguments.Contains("--sample"))
{
    SampleData.Fill(store);
}
else
{
    var at = Array.IndexOf(arguments, "--data");
    if (at >= 0 && at + 1 >= arguments.Length)
    {
        Console.Error.WriteLine("--data needs the folder to keep the reminders in.");
        return 2;
    }
    storage = at < 0 ? TodoStorage.Default() : new TodoStorage(Path.Combine(Path.GetFullPath(arguments[at + 1]), "todos.json"));
    if (storage.Exists)
    {
        try
        {
            storage.Load(store);
        }
        catch (InvalidDataException e)
        {
            // Never written over: the file is set aside for the user to look at, and the app starts afresh.
            var aside = AtomicFile.SetAside(storage.Path);
            Console.Error.WriteLine($"{e.Message} It was moved to {aside}.");
            store = TodoStore.FromClock();
        }
    }
    if (store.Lists.Peek().Count == 0) store.AddList("Reminders");
}
// Automation is allowed: CIS_AUTOMATION=<socket> lets tools/Cis.Automate (or an agent) drive the window. One run per
// data file (sample data in memory is a run's own): started again on it, the run hands its links to the one running.
// A run that ends badly leaves a report the next run on the same data shows: the user's go to the app's logs folder,
// those of a run on --data to a folder beside its reminders; a run on sample data keeps none.
// The sample's app bundle is signed ad hoc, so is the one it updates to: the archive is then trusted by its SHA-256,
// which the feed signed with the publisher's key carries.
var app = new TodoApp(store, storage, followClock: true, alerts: storage is not null)
{
    Updates = updateOptions is null ? null : new UpdateCenter(updateOptions) { AllowAdHocSigned = true },
};
// The window opens where it was last: kept with the user's other apps' unless the run is one apart from the user's.
if (storage is null) app.WindowPlacements.KeepForThisRun();
else if (arguments.Contains("--data")) app.WindowPlacements.File = Path.Combine(Path.GetDirectoryName(storage.Path)!, "window-placements.json");
DesktopApp.Run(app, new DesktopOptions
{
    AllowAutomation = true,
    SingleInstance = storage is null ? null : "io.github.ahpxex.cis.todo:" + storage.Path,
    CrashReports = storage is null ? null : new CrashReportOptions
    {
        Folder = Array.IndexOf(arguments, "--data") < 0 ? null : Path.Combine(Path.GetDirectoryName(storage.Path)!, "Crash Reports"),
    },
});
return 0;
