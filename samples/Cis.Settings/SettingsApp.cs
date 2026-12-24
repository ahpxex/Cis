using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Storage;
using Cis.UI;

namespace Cis.Settings;

/// <summary>
/// The settings app: one window over the preferences, which are written to <paramref name="storage"/> (if any) at most
/// half a second after a change, off the UI thread, and when the window closes, timed on the platform's dispatcher (so
/// on a test platform, on the clock the test moves); a save that fails is told in the window, with a way to try again.
/// </summary>
public sealed class SettingsApp(Preferences preferences, PreferencesStorage? storage = null)
    : Application(app => CreateWindow(app, preferences, storage))
{
    /// <summary>How long after a change the settings are written, at most: what changes meanwhile goes with them.</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(0.5);

    public SettingsApp()
        : this(new Preferences())
    {
    }

    public Preferences Preferences => preferences;

    /// <summary>The section shown; kept outside the window's content, so it stays when hot reload builds it again.</summary>
    public Signal<Section> Section { get; } = new(Cis.Settings.Section.General);

    protected override void OnStarted()
    {
        Icon = LoadIcon();
        // The system accent follows the user's choice, read in the appearance the window is drawn in.
        preferences.SystemColors = GetSystemColors;
        base.OnStarted();
    }

    /// <summary>The app was started again on the same settings while it runs: the window comes forward.</summary>
    protected override void OnSecondInstance(SecondInstance instance)
    {
        base.OnSecondInstance(instance);
        MainWindow?.Activate();
    }

    private static Window CreateWindow(Application app, Preferences preferences, PreferencesStorage? storage)
    {
        Window? window = null;
        AutoSave? save = null;
        Toast? told = null;
        if (storage is not null)
        {
            save = new AutoSave(app.Dispatcher, storage.Path, () => PreferencesStorage.Serialize(preferences), SaveDelay, failure =>
            {
                Console.Error.WriteLine($"Couldn't save to {storage.Path}: {failure.Message}");
                // One notice at a time, while the window is there to show it: another failure meanwhile is the same trouble.
                if (window is not { IsOpen: true } || told is { IsClosed: false }) return;
                told = window.ShowToast(new Toast($"Couldn't save your settings. {failure.Message}")
                {
                    Style = NoticeStyle.Error,
                    ActionText = "Try Again",
                    Action = () => save!.Flush(),
                });
            });
        }
        window = SettingsWindow.Create(preferences, ((SettingsApp)app).Section, app, onClosed: () => save?.Dispose());
        return window;
    }

    /// <summary>
    /// The app's icon as it shows while it runs: <c>Assets/AppIcon.png</c>, built into the app. <c>Cis.Generators
    /// app-icons</c> draws it, and the <c>.icns</c> beside it that a bundle carries.
    /// </summary>
    private static Bitmap LoadIcon()
    {
        using var stream = typeof(SettingsApp).Assembly.GetManifestResourceStream("AppIcon.png")
            ?? throw new InvalidOperationException("The app's icon isn't built into it (Assets/AppIcon.png).");
        var png = new byte[stream.Length];
        stream.ReadExactly(png);
        return PngDecoder.Decode(png);
    }
}
