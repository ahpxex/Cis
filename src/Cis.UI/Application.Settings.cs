using Cis.Platform;
using Cis.Storage;

namespace Cis.UI;

// The app's own settings file, in its data folder (IPlatform.Folders).
public partial class Application
{
    /// <summary>The settings file's name in <see cref="AppFolders.Data"/>.</summary>
    public const string SettingsFileName = "settings.json";

    private KeyValueStore? _settings;
    private bool _exited;

    /// <summary>
    /// The app's settings, kept under names in <c>settings.json</c> in its data folder (<see cref="Folders"/>): each is a
    /// signal to read, bind and set, and the file follows (<see cref="KeyValueStore"/>). Opened as it is first asked for,
    /// from launch on, and written at the latest as the app ends.
    /// </summary>
    /// <example>
    /// <code>
    /// var fontSize = app.Settings.Get("fontSize", 13.0);
    /// NumberBox(fontSize, minimum: 9, maximum: 24);
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet, or has ended.</exception>
    /// <exception cref="IOException">The file is there but can't be read.</exception>
    public KeyValueStore Settings
    {
        get
        {
            if (_settings is null)
            {
                if (_platform is null) throw new InvalidOperationException("The app hasn't launched yet.");
                if (_exited) throw new InvalidOperationException("The app has ended.");
                _settings = new KeyValueStore(Dispatcher, Path.Combine(Folders.Data, SettingsFileName), OnSettingsNotSaved);
            }
            return _settings;
        }
    }

    /// <summary>
    /// <see cref="Settings"/> couldn't be written (a full disk, a folder made read-only), for the app to tell the user;
    /// they are tried again with the next change. Without a handler, said on standard error.
    /// </summary>
    public event Action<Exception>? SettingsNotSaved;

    private void OnSettingsNotSaved(Exception exception)
    {
        if (SettingsNotSaved is { } handler) handler(exception);
        else Console.Error.WriteLine($"cis: the settings weren't saved: {exception.Message}");
    }

    /// <summary>Writes the settings as the app ends, after the app's own ending, which may still have set some.</summary>
    private void CloseSettings()
    {
        _exited = true;
        _settings?.Dispose();
    }
}
