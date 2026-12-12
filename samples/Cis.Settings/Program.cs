using Cis.Desktop;
using Cis.Settings;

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
            var aside = storage.Path + ".unreadable";
            File.Move(storage.Path, aside, overwrite: true);
            Console.Error.WriteLine($"{e.Message} It was moved to {aside}.");
        }
    }
}
// Automation is allowed: CIS_AUTOMATION=<socket> lets tools/Cis.Automate (or an agent) drive the window.
DesktopApp.Run(new SettingsApp(preferences, storage), new DesktopOptions { AllowAutomation = true });
