using Cis.Desktop;
using Cis.Settings;
using Cis.Storage;

// With --defaults, the app opens on the settings as they start, kept in memory only; otherwise on the user's own, read
// from and written to their file.
var preferences = new Preferences();
PreferencesStorage? storage = null;
if (!args.Contains("--defaults"))
{
    storage = PreferencesStorage.Default();
    if (storage.Exists)
    {
        try
        {
            storage.Load(preferences);
        }
        catch (InvalidDataException e)
        {
            // Never written over: the file is set aside for the user to look at, and the app starts from the defaults.
            var aside = AtomicFile.SetAside(storage.Path);
            Console.Error.WriteLine($"{e.Message} It was moved to {aside}.");
        }
    }
}
// Automation is allowed: CIS_AUTOMATION=<socket> lets tools/Cis.Automate (or an agent) drive the window. One run per
// settings file (the defaults in memory are a run's own): started again, the run brings the one running forward.
DesktopApp.Run(new SettingsApp(preferences, storage), new DesktopOptions
{
    AllowAutomation = true,
    SingleInstance = storage is null ? null : "io.github.ahpxex.cis.settings:" + storage.Path,
});
